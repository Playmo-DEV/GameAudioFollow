using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using GameAudioFollow.Audio;
using GameAudioFollow.Games;
using GameAudioFollow.Interop;

namespace GameAudioFollow.Core
{
    internal enum RowLevel { Neutral, Ok, Pending, Warning, Error }

    internal sealed class ProcessRow
    {
        public int Pid;
        public string Name;
        public string Path;
        public GameSource Source;
        public bool Excluded;
        public bool IsGame;
        public string SourceName;   // source audio dont fait partie l'application (null : aucune)
        public bool ManualSource;   // sa source est en mode Manuel
        public ListenInfo Listen;   // ligne d'écoute d'une entrée (Pid = -1), sinon null
        public bool SystemSounds;   // ligne de la session partagée "Sons système" (Pid = -2)
        public string Sessions;
        public string AppOutput;
        public string Status;
        public RowLevel Level;
    }

    internal sealed class EngineSnapshot
    {
        public bool Enabled;
        public bool PolicyAvailable;
        public string PolicyInfo;
        public string DefaultDeviceName;
        public string TargetDeviceName;
        public string ModeSummary;      // "Windows = X  ⇒  Jeux → ..., Music → ..."
        public string TargetNote;
        public bool TargetWarning;
        public List<ProcessRow> Rows;
        public List<SourceRow> Sources;
        public List<AudioDeviceInfo> Devices;
        public List<AudioDeviceInfo> Captures;  // entrées actives (pour l'interface ; jamais modifiées sauf l'écoute)
        public List<LibraryRoot> Roots;
        public int RememberedOriginals;
    }

    // Moteur de réconciliation. Tout le travail COM se fait sur UN thread MTA dédié ;
    // les notifications Windows et le minuteur ne font que déposer du travail dans la file.
    //
    // État souhaité, par ordre de priorité :
    //   1. application d'une source en mode Manuel -> la sortie choisie par l'utilisateur ;
    //   2. jeu, source "Jeux" en Automatique, suivi activé -> destination déduite de la sortie Windows ;
    //   3. sinon -> jamais modifié, sauf pour rétablir un réglage que cette application avait changé.
    internal sealed class RoutingEngine : IDisposable
    {
        private const int SwitchGraceSeconds = 6;
        public const int SystemSoundsPid = -2;
        private static readonly TimeSpan RootsRefreshInterval = TimeSpan.FromMinutes(5);

        private sealed class Failure
        {
            public string Target;
            public string Message;
            public DateTime RetryAt;
        }

        private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

        // Décision pour une source pendant une passe : où envoyer ses applications (et entrées écoutées).
        private sealed class SourcePlan
        {
            public bool Managed;      // false : jamais modifiée (on rétablit seulement nos propres changements)
            public string Desired;    // sortie voulue (null si en attente)
            public string Waiting;    // raison de l'attente
            public string Unmanaged;  // libellé quand la source n'est pas gérée
        }

        private static readonly SourcePlan NoPlan = new SourcePlan();

        private readonly BlockingCollection<Action> queue = new BlockingCollection<Action>();
        private readonly GameDetector detector = new GameDetector();
        private readonly Dictionary<int, string> pathCache = new Dictionary<int, string>();
        private readonly Dictionary<int, Failure> failures = new Dictionary<int, Failure>();
        private readonly Dictionary<int, DateTime> switchedAt = new Dictionary<int, DateTime>();
        private readonly Dictionary<int, string> lastSet = new Dictionary<int, string>();
        private readonly Dictionary<int, DateTime> restoreFailures = new Dictionary<int, DateTime>();
        private readonly Dictionary<string, Failure> listenFailures = new Dictionary<string, Failure>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> listenSwitchedAt = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Timer debounceTimer;

        private AppConfig config;
        private readonly RoutingState state;
        private Thread worker;
        private Timer pollTimer;
        private int pollQueued;
        private IMMDeviceEnumerator enumerator;
        private EndpointNotifications notifications;
        private AudioPolicyConfig policy;
        private PolicyConfig listenPolicy;
        private string policyInfo;
        private string lastDefaultId = "<init>";
        private string lastTargetKey = "<init>";
        private List<DestinationRule> destinationRules = new List<DestinationRule>();
        private volatile List<SourceMatcher> sourceMatchers = new List<SourceMatcher>();
        private DateTime rootsLoadedAt;
        private string lastSystemSoundsKey;

        public event Action<EngineSnapshot> SnapshotReady;

        // Carte "processus -> source" de la dernière passe, lue par le pont des volumes GoXLR.
        private volatile ProcessMap map = ProcessMap.Empty;
        public ProcessMap Map { get { return map; } }

        public RoutingEngine(AppConfig config, RoutingState state)
        {
            this.config = config;
            this.state = state;
            debounceTimer = new Timer(_ => Post(() => Reconcile()), null, Timeout.Infinite, Timeout.Infinite);
        }

        public void Start()
        {
            worker = new Thread(Run) { IsBackground = true, Name = "GameAudioFollow.Engine" };
            worker.SetApartmentState(ApartmentState.MTA);
            worker.Start();
        }

        public void UpdateConfig(AppConfig newConfig)
        {
            Post(() =>
            {
                bool intervalChanged = newConfig.PollIntervalMs != config.PollIntervalMs;
                config = newConfig;
                LoadRoots();
                failures.Clear();
                restoreFailures.Clear();
                listenFailures.Clear();
                if (intervalChanged && pollTimer != null)
                    pollTimer.Change(config.PollIntervalMs, config.PollIntervalMs);
                Reconcile();
            });
        }

        // Active ou désactive "Écouter ce périphérique" d'une entrée (jamais un micro), à la demande de l'utilisateur.
        public void SetListenEnabled(string captureId, bool enabled)
        {
            Post(() =>
            {
                if (listenPolicy == null)
                    return;
                AudioDeviceInfo capture = AudioDevices.ListCapture(enumerator, DeviceState.Active)
                    .FirstOrDefault(c => string.Equals(c.Id, captureId, StringComparison.OrdinalIgnoreCase));
                if (capture == null || capture.IsMicrophone)
                    return;
                int hr = ListenControl.SetEnabled(listenPolicy, captureId, enabled);
                Logger.Write("« Écouter ce périphérique » " + (enabled ? "activé" : "désactivé") + " pour " + capture.Name +
                             (hr < 0 ? " : échec (0x" + hr.ToString("X8") + ")" : ""));
                Reconcile();
            });
        }

        // "Réappliquer maintenant" : oublie les échecs mémorisés et relance une passe complète.
        public void ForceApply()
        {
            Post(() =>
            {
                failures.Clear();
                restoreFailures.Clear();
                listenFailures.Clear();
                Logger.Write("Réapplication manuelle demandée.");
                Reconcile();
            });
        }

        // Appelé depuis les callbacks Windows (thread quelconque) : regroupe les rafales
        // d'événements (Windows envoie un événement par rôle Console/Multimedia/Communications).
        // Les trois événements d'un changement de sortie arrivent en quelques millisecondes : 30 ms suffisent
        // à les regrouper (300 ms avant : les applications routées jouaient ce temps-là sur la mauvaise sortie).
        internal void RequestReconcile()
        {
            debounceTimer.Change(30, Timeout.Infinite);
        }

        // Sortie Windows par défaut changée (signal brut, fil de Windows) : le pont des volumes s'y réveille.
        public static event Action DefaultRenderChanged;

        internal static void RaiseDefaultRenderChanged()
        {
            Action handler = DefaultRenderChanged;
            if (handler != null)
            {
                try { handler(); } catch (Exception) { }
            }
        }

        private void Post(Action action)
        {
            try
            {
                if (!queue.IsAddingCompleted)
                    queue.Add(action);
            }
            catch (InvalidOperationException)
            {
                // Arrêt en cours.
            }
        }

        private void Run()
        {
            NativeMethods.RoInitialize(NativeMethods.RO_INIT_MULTITHREADED);
            try
            {
                Initialize();
            }
            catch (Exception ex)
            {
                Logger.Write("Initialisation impossible : " + ex);
            }

            foreach (Action action in queue.GetConsumingEnumerable())
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Logger.Write("Erreur : " + ex.Message);
                }
            }
            Shutdown();
        }

        private void Initialize()
        {
            enumerator = AudioDevices.CreateEnumerator();
            notifications = new EndpointNotifications(this);
            int hr = enumerator.RegisterEndpointNotificationCallback(notifications);
            if (hr < 0)
                Logger.Write("Abonnement aux changements de périphérique impossible (0x" + hr.ToString("X8") + ") ; le sondage périodique prend le relais.");

            string error;
            policy = AudioPolicyConfig.TryCreate(out error);
            policyInfo = policy != null ? policy.Description : error;
            Logger.Write(policy != null ? "API de routage par application disponible : " + policyInfo : "API de routage indisponible : " + error);

            listenPolicy = PolicyConfig.TryCreate(out error);
            if (listenPolicy == null)
                Logger.Write("Contrôle de « Écouter ce périphérique » indisponible : " + error);

            LoadRoots();
            pollTimer = new Timer(_ =>
            {
                if (Interlocked.Exchange(ref pollQueued, 1) == 0)
                    Post(() => { Interlocked.Exchange(ref pollQueued, 0); Reconcile(); });
            }, null, 0, config.PollIntervalMs);
        }

        private void LoadRoots()
        {
            detector.Reload(config);
            destinationRules = DestinationRule.Parse(config.DestinationRules);
            sourceMatchers = SourceMatcher.Build(config.Sources);
            rootsLoadedAt = DateTime.UtcNow;
            Logger.Write("Sources : " + string.Join(" | ", config.Sources.Select(s =>
                s.Name + (s.Manual ? " → " + (s.DeviceName ?? "?") + " (manuel)" : " (automatique)"))));
            Logger.Write("Règles de destination : " +
                (destinationRules.Count == 0 ? "aucune" : string.Join(" | ", destinationRules.Select(r => r.Text))));
            Logger.Write("Bibliothèques de jeux : " +
                (detector.Roots.Count == 0 ? "aucune" : string.Join(" | ", detector.Roots.Select(r => r.Path))));
        }

        private SourceMatcher FindSource(string path, bool isGame)
        {
            List<SourceMatcher> matchers = sourceMatchers;
            SourceMatcher source = path == null ? null : matchers.FirstOrDefault(m => !m.Config.IsGames && m.Matches(path));
            return source == null && isGame ? matchers.FirstOrDefault(m => m.Config.IsGames) : source;
        }

        // Source d'une application qui vient de s'ouvrir, sans attendre la prochaine passe (appelé par le pont des
        // volumes, depuis son fil : lecture seule).
        public string SourceOf(string path)
        {
            if (string.IsNullOrEmpty(path))
                return null;
            SourceMatcher source = FindSource(path, detector.Classify(path).IsGame);
            return source != null ? source.Config.Name : null;
        }

        private void Reconcile()
        {
            if (enumerator == null)
                return;
            if (DateTime.UtcNow - rootsLoadedAt > RootsRefreshInterval)
            {
                detector.Reload(config); // prend en compte les jeux installés depuis
                rootsLoadedAt = DateTime.UtcNow;
            }

            List<AudioDeviceInfo> allDevices = AudioDevices.ListRender(enumerator, DeviceState.All);
            List<AudioDeviceInfo> activeDevices = allDevices.Where(d => d.State == DeviceState.Active).ToList();
            var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (AudioDeviceInfo d in allDevices)
                names[d.Id] = d.Name;

            string defaultId = AudioDevices.GetDefaultRenderId(enumerator, ERole.Console);
            if (!string.Equals(defaultId, lastDefaultId, StringComparison.OrdinalIgnoreCase))
            {
                Logger.Write(defaultId == null
                    ? "Aucune sortie audio par défaut dans Windows : routage en pause."
                    : "Sortie Windows par défaut : " + NameOf(names, defaultId));
                lastDefaultId = defaultId;
                failures.Clear();
            }
            string activeDefault = defaultId != null && activeDevices.Any(d => string.Equals(d.Id, defaultId, StringComparison.OrdinalIgnoreCase))
                ? defaultId
                : null;
            // La sortie Windows n'est qu'un signal : chaque source en déduit sa destination (déclencheur global).
            Destination destination = DestinationResolver.Resolve(destinationRules, activeDefault, activeDevices);
            string target = destination.DeviceId;
            var plans = new Dictionary<SourceMatcher, SourcePlan>();
            var autoDestinations = new Dictionary<SourceMatcher, Destination>();
            foreach (SourceMatcher m in sourceMatchers)
            {
                autoDestinations[m] = m.Config.IsGames ? destination : DestinationResolver.Resolve(m.Rules, activeDefault, activeDevices);
                plans[m] = PlanFor(m, autoDestinations[m], activeDevices);
            }
            string targetKey = defaultId + "|" + string.Join("|", sourceMatchers.Select(m => m.Config.Name + "=" + plans[m].Desired));
            var summaryParts = sourceMatchers.Where(m => plans[m].Managed && plans[m].Desired != null)
                .Select(m => m.Config.Name + " → " + NameOf(names, plans[m].Desired) + (m.Config.Manual ? " (manuel)" : ""))
                .ToList();
            string modeSummary = "Windows = " + (defaultId == null ? "(aucune)" : NameOf(names, defaultId)) + "  ⇒  " +
                                 (summaryParts.Count == 0 ? "aucune source gérée" : string.Join(",  ", summaryParts));
            if (targetKey != lastTargetKey)
            {
                lastTargetKey = targetKey;
                failures.Clear();
                Logger.Write("Mode : " + modeSummary);
                if (activeDevices.Count > 0)
                    Logger.Write("Sorties actives : " + string.Join(" | ", activeDevices.Select(d => d.Name)));
            }

            // Les sessions "Écouter ce périphérique" (svchost.exe) sont rattachées à leur entrée, pas à svchost.
            // La session partagée "Sons système" est rattachée à la source Système (surveillée, jamais routée).
            List<SessionInfo> allSessions = AudioDevices.ListRenderSessions(enumerator, activeDevices, true);
            List<SessionInfo> systemSoundSessions = allSessions.Where(s => s.IsSystemSounds).ToList();
            List<SessionInfo> listenSessions = allSessions.Where(s => !s.IsSystemSounds && ListenControl.CaptureGuidFromSession(s.Identifier) != null).ToList();
            var sessionsByPid = allSessions.Except(listenSessions).Except(systemSoundSessions)
                .GroupBy(s => s.ProcessId)
                .ToDictionary(g => g.Key, g => g.ToList());

            var rows = new List<ProcessRow>();
            var alive = new HashSet<int>();
            foreach (Process process in Process.GetProcesses())
            {
                int pid;
                string processName;
                try
                {
                    pid = process.Id;
                    processName = process.ProcessName;
                }
                catch (Exception)
                {
                    continue;
                }
                finally
                {
                    process.Dispose();
                }
                alive.Add(pid);

                string path;
                if (!pathCache.TryGetValue(pid, out path))
                {
                    path = NativeMethods.TryGetProcessPath(pid);
                    pathCache[pid] = path;
                }
                List<SessionInfo> sessions;
                sessionsByPid.TryGetValue(pid, out sessions);

                Classification cls = path != null ? detector.Classify(path) : new Classification();
                if (cls.Source == GameSource.None && sessions == null)
                    continue; // ni jeu, ni audio : sans intérêt

                var row = new ProcessRow
                {
                    Pid = pid,
                    Name = path != null ? System.IO.Path.GetFileName(path) : processName + ".exe",
                    Path = path,
                    Source = cls.Source,
                    Excluded = cls.Excluded,
                    IsGame = cls.IsGame,
                    Sessions = DescribeSessions(sessions, names)
                };

                // Windows refuse (E_INVALIDARG) de lire ou d'écrire la sortie d'un processus qui n'a
                // pas encore ouvert l'audio : on attend que le jeu ait au moins une session.
                bool hasAudio = sessions != null;
                string current = null;
                int getHr = -1;
                if (policy != null && path != null && hasAudio)
                    getHr = policy.GetRenderEndpoint((uint)pid, out current);
                row.AppOutput = !hasAudio ? "— (pas encore d'audio)"
                    : getHr < 0 ? "?"
                    : current == null ? "Par défaut" : NameOf(names, current);

                // Source de l'application : la première source qui la reconnaît, sinon "Jeux" pour un jeu.
                SourceMatcher source = FindSource(path, row.IsGame);
                row.SourceName = source != null ? source.Config.Name : null;
                row.ManualSource = source != null && source.Config.Manual;

                SourcePlan plan = source == null ? NoPlan : plans[source];
                bool managed = plan.Managed;
                string desired = plan.Desired;
                string waiting = plan.Waiting;

                string error = null;
                if (path != null && policy != null && hasAudio)
                {
                    if (managed)
                    {
                        if (desired != null)
                            error = Route(row, desired, current, getHr, names);
                    }
                    else if (FindOriginal(path) != null)
                    {
                        Restore(row, names);
                    }
                }
                SetStatus(row, sessions, managed, desired, waiting, plan.Unmanaged, error, names);
                rows.Add(row);
            }

            ProcessRow systemRow = BuildSystemSoundsRow(plans, systemSoundSessions, activeDefault, names);
            if (systemRow != null)
                rows.Add(systemRow);

            List<AudioDeviceInfo> captures = AudioDevices.ListCapture(enumerator, DeviceState.Active);
            List<ProcessRow> listenRows = ReconcileListens(activeDevices, captures, names, listenSessions, plans);

            var processes = new Dictionary<int, KeyValuePair<string, string>>();
            foreach (ProcessRow r in rows.Where(r => r.Path != null))
                processes[r.Pid] = new KeyValuePair<string, string>(r.Path, r.SourceName);
            var listens = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (ProcessRow r in listenRows)
                listens[ListenControl.GuidOfEndpoint(r.Listen.CaptureId).ToLowerInvariant()] = r.SourceName;
            map = new ProcessMap(processes, listens);

            Prune(pathCache, alive);
            Prune(failures, alive);
            Prune(switchedAt, alive);
            Prune(lastSet, alive);
            Prune(restoreFailures, alive);

            Publish(new EngineSnapshot
            {
                Enabled = config.Enabled,
                PolicyAvailable = policy != null,
                PolicyInfo = policyInfo,
                DefaultDeviceName = defaultId == null ? "(aucune)" : NameOf(names, defaultId),
                TargetDeviceName = target == null ? "(aucune)" : NameOf(names, target),
                ModeSummary = modeSummary,
                TargetNote = destination.Note,
                TargetWarning = destination.Warning,
                Rows = rows.OrderByDescending(r => r.IsGame).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                Sources = BuildSourceRows(rows, listenRows, activeDevices, autoDestinations, activeDefault, names),
                Devices = allDevices,
                Captures = captures,
                Roots = detector.Roots.ToList(),
                RememberedOriginals = state.Originals.Count
            });
        }

        // Retourne un message d'erreur, ou null.
        private string Route(ProcessRow row, string target, string current, int getHr, Dictionary<string, string> names)
        {
            if (getHr >= 0 && string.Equals(current, target, StringComparison.OrdinalIgnoreCase))
                return null; // déjà sur la bonne sortie

            // Si Windows refuse la lecture (processus protégé), on n'écrit qu'une fois par cible.
            string lastTarget;
            if (getHr < 0 && lastSet.TryGetValue(row.Pid, out lastTarget) && string.Equals(lastTarget, target, StringComparison.OrdinalIgnoreCase))
                return null;

            // Après un échec, nouvel essai toutes les RetryDelay (le jeu peut finir d'initialiser
            // son audio), sans réécrire le même message dans le journal.
            Failure failure;
            bool sameTarget = failures.TryGetValue(row.Pid, out failure) &&
                              string.Equals(failure.Target, target, StringComparison.OrdinalIgnoreCase);
            if (sameTarget && DateTime.UtcNow < failure.RetryAt)
                return failure.Message;

            if (FindOriginal(row.Path) == null)
            {
                state.Originals.Add(new OriginalRoute
                {
                    ExePath = row.Path,
                    OriginalDeviceId = getHr >= 0 ? current : null,
                    RecordedUtc = DateTime.UtcNow.ToString("o")
                });
                SaveState();
            }

            int hr = policy.SetRenderEndpoint((uint)row.Pid, target);
            if (hr < 0)
            {
                string message = "Échec du routage (HRESULT 0x" + hr.ToString("X8") + "), nouvel essai automatique";
                failures[row.Pid] = new Failure { Target = target, Message = message, RetryAt = DateTime.UtcNow + RetryDelay };
                if (!sameTarget)
                    Logger.Write(row.Name + " (PID " + row.Pid + ") : " + message);
                return message;
            }
            if (sameTarget)
                failures.Remove(row.Pid);
            switchedAt[row.Pid] = DateTime.UtcNow;
            lastSet[row.Pid] = target;
            row.AppOutput = NameOf(names, target);
            Logger.Write(row.Name + " (PID " + row.Pid + ") → " + NameOf(names, target));
            return null;
        }

        private void Restore(ProcessRow row, Dictionary<string, string> names)
        {
            DateTime retryAt;
            if (restoreFailures.TryGetValue(row.Pid, out retryAt) && DateTime.UtcNow < retryAt)
                return;
            OriginalRoute original = FindOriginal(row.Path);
            int hr = policy.SetRenderEndpoint((uint)row.Pid, original.OriginalDeviceId);
            string label = original.OriginalDeviceId == null ? "Par défaut" : NameOf(names, original.OriginalDeviceId);
            if (hr < 0)
            {
                if (!restoreFailures.ContainsKey(row.Pid))
                    Logger.Write(row.Name + " : impossible de rétablir le réglage d'origine (0x" + hr.ToString("X8") + "), nouvel essai automatique");
                restoreFailures[row.Pid] = DateTime.UtcNow + RetryDelay;
                return;
            }
            state.Originals.Remove(original);
            SaveState();
            switchedAt.Remove(row.Pid);
            lastSet.Remove(row.Pid);
            row.AppOutput = label;
            Logger.Write(row.Name + " (PID " + row.Pid + ") : réglage d'origine rétabli → " + label);
        }

        // Lignes de l'onglet "Sources audio" : chaque source configurée, puis chaque application qui joue
        // du son sans appartenir à une source (pour pouvoir lui choisir une sortie).
        private SourcePlan PlanFor(SourceMatcher m, Destination auto, List<AudioDeviceInfo> activeDevices)
        {
            var plan = new SourcePlan();
            if (m.Config.Manual)
            {
                plan.Managed = true;
                AudioDeviceInfo chosen = m.ResolveDevice(activeDevices);
                if (chosen != null)
                    plan.Desired = chosen.Id;
                else
                    plan.Waiting = "Sortie choisie indisponible (" + (m.Config.DeviceName ?? "aucune") +
                                   ") : choix conservé, en attente de son retour";
                return plan;
            }
            if (!m.Config.Follow)
            {
                plan.Unmanaged = "Non géré : jamais modifié";
                return plan;
            }
            if (!config.Enabled)
            {
                plan.Unmanaged = "Suivi désactivé";
                return plan;
            }
            plan.Managed = true;
            plan.Desired = auto.DeviceId;
            if (auto.DeviceId == null)
                plan.Waiting = "Aucune sortie Windows active : en attente";
            return plan;
        }

        private string AutoText(Destination auto, Dictionary<string, string> names)
        {
            if (!config.Enabled)
                return "Automatique (suivi désactivé)";
            return "Automatique (→ " + (auto.DeviceId == null ? "aucune sortie" : NameOf(names, auto.DeviceId)) + ")";
        }

        private List<SourceRow> BuildSourceRows(List<ProcessRow> rows, List<ProcessRow> listenRows, List<AudioDeviceInfo> activeDevices,
                                                Dictionary<SourceMatcher, Destination> autoDestinations, string activeDefault,
                                                Dictionary<string, string> names)
        {
            var result = new List<SourceRow>();
            foreach (SourceMatcher matcher in sourceMatchers)
            {
                SourceConfig cfg = matcher.Config;
                List<ProcessRow> listens = listenRows.Where(r => r.SourceName == cfg.Name).ToList();
                List<ProcessRow> members = rows.Where(r => r.SourceName == cfg.Name).Concat(listens).ToList();
                var sr = new SourceRow
                {
                    Key = cfg.Name,
                    Name = cfg.Name,
                    IsGames = cfg.IsGames,
                    IsSystem = cfg.IsSystem,
                    IsCustom = cfg.Custom,
                    Manual = cfg.Manual,
                    Follow = cfg.Follow,
                    DeviceName = cfg.DeviceName,
                    DeviceAvailable = matcher.ResolveDevice(activeDevices) != null,
                    AutoText = AutoText(autoDestinations[matcher], names),
                    Apps = DescribeApps(members),
                    Listens = listens.Select(l => l.Listen).ToList(),
                    HasToggle = cfg.HasToggle,
                    GoXlrChannel = cfg.GoXlrChannel
                };
                SummarizeStatus(sr, members);
                result.Add(sr);
            }
            foreach (var app in rows.Where(r => r.SourceName == null && r.Path != null && r.Sessions != "—")
                                    .GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase)
                                    .OrderBy(g => g.First().Name, StringComparer.OrdinalIgnoreCase))
            {
                var sr = new SourceRow
                {
                    Key = SourceRow.AppKeyPrefix + app.Key,
                    Name = app.First().Name,
                    Path = app.Key,
                    AutoText = AutoText(new Destination { DeviceId = activeDefault }, names),
                    Apps = "Sans source (clic droit : ajouter à une source)",
                    GoXlrChannel = config.OtherAppsChannel
                };
                SummarizeStatus(sr, app.ToList());
                result.Add(sr);
            }
            return result;
        }

        private static string DescribeApps(List<ProcessRow> members)
        {
            if (members.Count == 0)
                return "Aucune application ouverte";
            return string.Join(", ", members.GroupBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First().Listen != null
                    ? g.Key + (g.First().Listen.Enabled ? "" : " (écoute désactivée)")
                    : g.Count() > 1 ? g.Key + " (" + g.Count() + ")" : g.Key));
        }

        // "Écouter ce périphérique" des entrées rattachées à une source (cartes d'acquisition...). Une source en
        // Manuel fixe la sortie d'écoute ; sinon on rétablit le réglage d'origine si on l'avait changé.
        // Les micros et casques-micros ne sont jamais concernés.
        private List<ProcessRow> ReconcileListens(List<AudioDeviceInfo> activeDevices, List<AudioDeviceInfo> captures,
                                                  Dictionary<string, string> names, List<SessionInfo> listenSessions,
                                                  Dictionary<SourceMatcher, SourcePlan> plans)
        {
            var result = new List<ProcessRow>();
            if (listenPolicy == null || !sourceMatchers.Any(m => m.Config.CaptureMatch != null && m.Config.CaptureMatch.Count > 0))
                return result;
            var claimed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (SourceMatcher matcher in sourceMatchers)
            {
                foreach (AudioDeviceInfo capture in captures)
                {
                    if (claimed.Contains(capture.Id) || !matcher.MatchesCapture(capture))
                        continue;
                    claimed.Add(capture.Id);
                    bool enabled = ListenControl.IsEnabled(listenPolicy, capture.Id);
                    string current = ListenControl.GetTarget(listenPolicy, capture.Id);
                    var row = new ProcessRow
                    {
                        Pid = -1,
                        Name = "Écoute « " + capture.Name + " »",
                        SourceName = matcher.Config.Name,
                        ManualSource = matcher.Config.Manual,
                        AppOutput = current == null ? "Par défaut" : NameOf(names, current),
                        Listen = new ListenInfo { CaptureId = capture.Id, Name = capture.Name, Enabled = enabled }
                    };

                    SourcePlan plan = plans[matcher];
                    bool managed = plan.Managed;
                    string desired = plan.Desired, waiting = plan.Waiting, error = null;
                    if (managed && desired != null && !string.Equals(current, desired, StringComparison.OrdinalIgnoreCase))
                        error = RetargetListen(capture, current, desired, row, names);
                    else if (!managed)
                        RestoreListen(capture, row, names);

                    string guid = ListenControl.GuidOfEndpoint(capture.Id);
                    List<SessionInfo> sessions = listenSessions.Where(s =>
                        string.Equals(ListenControl.CaptureGuidFromSession(s.Identifier), guid, StringComparison.OrdinalIgnoreCase)).ToList();
                    SetListenStatus(row, enabled, managed, desired, waiting, error, sessions, names);
                    result.Add(row);
                }
            }
            return result;
        }

        // Session partagée "Sons système" de Windows (bips, notifications). Elle n'appartient à aucun processus :
        // l'API de routage par application ne peut pas la déplacer. Elle joue sur la sortie Windows par défaut,
        // sauf réglage « Sons système » fait à la main dans le mélangeur de volume de Windows. On la SURVEILLE :
        // la ligne dit sur quelle sortie elle joue et prévient si ce n'est pas celle que la source Système demande.
        private ProcessRow BuildSystemSoundsRow(Dictionary<SourceMatcher, SourcePlan> plans, List<SessionInfo> sessions,
                                                string activeDefault, Dictionary<string, string> names)
        {
            SourceMatcher system = sourceMatchers.FirstOrDefault(m => m.Config.IsSystem);
            if (system == null)
                return null;
            List<SessionInfo> live = sessions.Where(s => s.State != AudioSessionState.Expired).ToList();
            SessionInfo playing = live.FirstOrDefault(s => s.State == AudioSessionState.Active);
            // Sans son en cours, Windows utilisera normalement la sortie par défaut.
            string soundsDevice = playing != null ? playing.DeviceId : activeDefault;
            var row = new ProcessRow
            {
                Pid = SystemSoundsPid,
                Name = "Sons système Windows",
                SourceName = system.Config.Name,
                ManualSource = system.Config.Manual,
                SystemSounds = true,
                Sessions = DescribeSessions(live.Count == 0 ? null : live, names),
                AppOutput = soundsDevice == null ? "(aucune)" : NameOf(names, soundsDevice) + (playing == null ? " (sortie Windows)" : "")
            };

            SourcePlan plan = plans[system];
            if (!plan.Managed)
            {
                row.Status = plan.Unmanaged ?? "Non géré : jamais modifié";
                row.Level = RowLevel.Neutral;
            }
            else if (plan.Desired == null)
            {
                row.Status = plan.Waiting;
                row.Level = RowLevel.Warning;
            }
            else if (playing != null)
            {
                bool ok = string.Equals(playing.DeviceId, plan.Desired, StringComparison.OrdinalIgnoreCase);
                row.Status = ok
                    ? "OK : les sons système sortent sur " + NameOf(names, plan.Desired)
                    : "Sons système sur " + NameOf(names, playing.DeviceId) + " au lieu de " + NameOf(names, plan.Desired) +
                      " : Windows ne permet pas de les déplacer seuls (clic droit › mélangeur de volume de Windows)";
                row.Level = ok ? RowLevel.Ok : RowLevel.Warning;
            }
            else if (string.Equals(activeDefault, plan.Desired, StringComparison.OrdinalIgnoreCase))
            {
                row.Status = "Prêt : les sons système suivent la sortie Windows → " + NameOf(names, plan.Desired);
                row.Level = RowLevel.Ok;
            }
            else
            {
                row.Status = "À vérifier : les sons système iront sur la sortie Windows (" + NameOf(names, activeDefault) +
                             "), pas sur " + NameOf(names, plan.Desired) + ", sauf réglage dans le mélangeur de volume de Windows";
                row.Level = RowLevel.Pending;
            }

            string key = row.Level + "|" + soundsDevice; // pas de journal à chaque son : seulement quand la situation change
            if (key != lastSystemSoundsKey)
            {
                lastSystemSoundsKey = key;
                Logger.Write("Sons système Windows : " + row.Status);
            }
            return row;
        }

        private string RetargetListen(AudioDeviceInfo capture, string current, string desired, ProcessRow row, Dictionary<string, string> names)
        {
            Failure failure;
            bool sameTarget = listenFailures.TryGetValue(capture.Id, out failure) &&
                              string.Equals(failure.Target, desired, StringComparison.OrdinalIgnoreCase);
            if (sameTarget && DateTime.UtcNow < failure.RetryAt)
                return failure.Message;
            if (!state.OriginalListens.Any(o => string.Equals(o.CaptureId, capture.Id, StringComparison.OrdinalIgnoreCase)))
            {
                state.OriginalListens.Add(new OriginalListen
                {
                    CaptureId = capture.Id,
                    OriginalTargetId = current,
                    RecordedUtc = DateTime.UtcNow.ToString("o")
                });
                SaveState();
            }
            int hr = ListenControl.Retarget(listenPolicy, capture.Id, desired);
            if (hr < 0)
            {
                string message = "Échec du réglage de l'écoute (HRESULT 0x" + hr.ToString("X8") + "), nouvel essai automatique";
                listenFailures[capture.Id] = new Failure { Target = desired, Message = message, RetryAt = DateTime.UtcNow + RetryDelay };
                if (!sameTarget)
                    Logger.Write(row.Name + " : " + message);
                return message;
            }
            listenFailures.Remove(capture.Id);
            listenSwitchedAt[capture.Id] = DateTime.UtcNow;
            row.AppOutput = NameOf(names, desired);
            Logger.Write(row.Name + " → " + NameOf(names, desired));
            return null;
        }

        private void RestoreListen(AudioDeviceInfo capture, ProcessRow row, Dictionary<string, string> names)
        {
            OriginalListen original = state.OriginalListens.FirstOrDefault(o =>
                string.Equals(o.CaptureId, capture.Id, StringComparison.OrdinalIgnoreCase));
            if (original == null)
                return;
            int hr = ListenControl.Retarget(listenPolicy, capture.Id, original.OriginalTargetId);
            if (hr < 0)
                return; // nouvel essai à la passe suivante
            state.OriginalListens.Remove(original);
            SaveState();
            listenSwitchedAt.Remove(capture.Id);
            row.AppOutput = original.OriginalTargetId == null ? "Par défaut" : NameOf(names, original.OriginalTargetId);
            Logger.Write(row.Name + " : réglage d'origine rétabli → " + row.AppOutput);
        }

        private void SetListenStatus(ProcessRow row, bool enabled, bool managed, string desired, string waiting, string error,
                                     List<SessionInfo> sessions, Dictionary<string, string> names)
        {
            if (!enabled)
            {
                row.Status = "« Écouter ce périphérique » désactivé (clic droit pour l'activer)";
                row.Level = RowLevel.Neutral;
                return;
            }
            if (!managed)
            {
                row.Status = "Non modifié : écoute sur " + row.AppOutput;
                row.Level = RowLevel.Neutral;
                return;
            }
            if (desired == null) { row.Status = waiting; row.Level = RowLevel.Warning; return; }
            if (error != null) { row.Status = error; row.Level = RowLevel.Error; return; }
            List<SessionInfo> active = sessions.Where(s => s.State == AudioSessionState.Active).ToList();
            if (active.Count == 0)
            {
                row.Status = "Prêt (aucun son en cours) → " + NameOf(names, desired);
                row.Level = RowLevel.Ok;
            }
            else if (active.Any(s => string.Equals(s.DeviceId, desired, StringComparison.OrdinalIgnoreCase)))
            {
                row.Status = "OK : le son sort sur " + NameOf(names, desired);
                row.Level = RowLevel.Ok;
            }
            else
            {
                DateTime when;
                bool recent = listenSwitchedAt.TryGetValue(row.Listen.CaptureId, out when) &&
                              (DateTime.UtcNow - when).TotalSeconds < SwitchGraceSeconds;
                row.Status = recent ? "Basculement en cours…" : "Écoute encore sur " + NameOf(names, active[0].DeviceId);
                row.Level = recent ? RowLevel.Pending : RowLevel.Warning;
            }
        }

        // État résumé d'une source : celui de l'application la plus problématique.
        private static void SummarizeStatus(SourceRow sr, List<ProcessRow> members)
        {
            if (members.Count == 0)
            {
                sr.Status = sr.Manual && !sr.DeviceAvailable
                    ? "Sortie choisie indisponible : choix conservé"
                    : "—";
                sr.Level = sr.Manual && !sr.DeviceAvailable ? RowLevel.Warning : RowLevel.Neutral;
                return;
            }
            ProcessRow worst = members.OrderByDescending(m => Severity(m.Level)).First();
            sr.Status = worst.Status;
            sr.Level = worst.Level;
            if (worst.Level == RowLevel.Neutral && worst.Listen == null && !worst.SystemSounds && worst.Status != "Suivi désactivé")
                sr.Status = "Non modifié : sortie actuelle de l'app = " + worst.AppOutput;
        }

        private static int Severity(RowLevel level)
        {
            switch (level)
            {
                case RowLevel.Error: return 4;
                case RowLevel.Warning: return 3;
                case RowLevel.Pending: return 2;
                case RowLevel.Ok: return 1;
                default: return 0;
            }
        }

        private void SetStatus(ProcessRow row, List<SessionInfo> sessions, bool managed, string target, string waiting,
                               string unmanaged, string error, Dictionary<string, string> names)
        {
            if (!managed)
            {
                if (row.SourceName != null && unmanaged != null)
                    row.Status = unmanaged;
                else
                    row.Status = row.Excluded ? "Exclu : jamais modifié" : "Pas un jeu : jamais modifié";
                row.Level = RowLevel.Neutral;
                return;
            }
            if (policy == null) { row.Status = "API de routage indisponible"; row.Level = RowLevel.Error; return; }
            if (target == null) { row.Status = waiting; row.Level = RowLevel.Warning; return; }
            if (error != null) { row.Status = error; row.Level = RowLevel.Error; return; }
            if (sessions == null)
            {
                row.Status = "En attente : l'application n'a pas encore ouvert l'audio";
                row.Level = RowLevel.Pending;
                return;
            }

            List<SessionInfo> active = sessions == null
                ? new List<SessionInfo>()
                : sessions.Where(s => s.State == AudioSessionState.Active).ToList();
            if (active.Count == 0)
            {
                row.Status = "Prêt (aucun son en cours) → " + NameOf(names, target);
                row.Level = RowLevel.Ok;
            }
            else if (active.Any(s => string.Equals(s.DeviceId, target, StringComparison.OrdinalIgnoreCase)))
            {
                row.Status = "OK : le son sort sur " + NameOf(names, target);
                row.Level = RowLevel.Ok;
            }
            else
            {
                DateTime when;
                if (switchedAt.TryGetValue(row.Pid, out when) && (DateTime.UtcNow - when).TotalSeconds < SwitchGraceSeconds)
                {
                    row.Status = "Basculement en cours…";
                    row.Level = RowLevel.Pending;
                }
                else
                {
                    row.Status = "N'a pas suivi : son encore sur " + NameOf(names, active[0].DeviceId) +
                                 " (périphérique choisi dans l'application, mode exclusif, ou redémarrage nécessaire)";
                    row.Level = RowLevel.Warning;
                }
            }
        }

        private static string DescribeSessions(List<SessionInfo> sessions, Dictionary<string, string> names)
        {
            if (sessions == null)
                return "—";
            var parts = sessions
                .Where(s => s.State != AudioSessionState.Expired)
                .OrderByDescending(s => s.State == AudioSessionState.Active)
                .Select(s => NameOf(names, s.DeviceId) + (s.State == AudioSessionState.Active ? " (actif)" : " (inactif)"))
                .Distinct()
                .ToList();
            return parts.Count == 0 ? "—" : string.Join(", ", parts);
        }

        private static string NameOf(Dictionary<string, string> names, string id)
        {
            string name;
            return id != null && names.TryGetValue(id, out name) ? name : "Périphérique indisponible";
        }

        private OriginalRoute FindOriginal(string exePath)
        {
            return state.Originals.FirstOrDefault(o => string.Equals(o.ExePath, exePath, StringComparison.OrdinalIgnoreCase));
        }

        private void SaveState()
        {
            try
            {
                Storage.Save(Storage.StatePath, state);
            }
            catch (Exception ex)
            {
                Logger.Write("Sauvegarde de l'état impossible : " + ex.Message);
            }
        }

        private static void Prune<T>(Dictionary<int, T> map, HashSet<int> alive)
        {
            foreach (int pid in map.Keys.Where(k => !alive.Contains(k)).ToList())
                map.Remove(pid);
        }

        private void Publish(EngineSnapshot snapshot)
        {
            var handler = SnapshotReady;
            if (handler != null)
                handler(snapshot);
        }

        private void Shutdown()
        {
            if (pollTimer != null)
                pollTimer.Dispose();
            if (enumerator != null && notifications != null)
                enumerator.UnregisterEndpointNotificationCallback(notifications);
            if (policy != null)
                policy.Dispose();
            if (listenPolicy != null)
                listenPolicy.Dispose();
            if (enumerator != null)
                Marshal.ReleaseComObject(enumerator);
        }

        public void Dispose()
        {
            debounceTimer.Dispose();
            queue.CompleteAdding();
            if (worker != null)
                worker.Join(3000);
        }
    }

    // Callbacks IMMNotificationClient : appelés par Windows sur ses propres threads. Ils ne doivent
    // ni bloquer ni rappeler l'API MMDevice : on se contente de demander une réconciliation.
    public sealed class EndpointNotifications : IMMNotificationClient
    {
        private readonly RoutingEngine owner;

        internal EndpointNotifications(RoutingEngine owner)
        {
            this.owner = owner;
        }

        public int OnDefaultDeviceChanged(EDataFlow flow, ERole role, string defaultDeviceId)
        {
            // Seul le signal "sortie par défaut" (Render/Console) nous intéresse. Les changements
            // d'entrée (micro) sont ignorés.
            if (flow == EDataFlow.Render && role == ERole.Console)
            {
                owner.RequestReconcile();
                RoutingEngine.RaiseDefaultRenderChanged();
            }
            return 0;
        }

        public int OnDeviceStateChanged(string deviceId, DeviceState newState)
        {
            owner.RequestReconcile();
            return 0;
        }

        public int OnDeviceAdded(string deviceId)
        {
            owner.RequestReconcile();
            return 0;
        }

        public int OnDeviceRemoved(string deviceId)
        {
            owner.RequestReconcile();
            return 0;
        }

        public int OnPropertyValueChanged(string deviceId, PropertyKey key)
        {
            return 0;
        }
    }
}
