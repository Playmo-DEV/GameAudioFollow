using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using System.Threading;
using GameAudioFollow.Audio;
using GameAudioFollow.GoXlr;
using GameAudioFollow.Interop;

namespace GameAudioFollow.Core
{
    // Qui est qui, d'après la dernière passe du moteur : processus -> (chemin, source) et
    // entrée écoutée (GUID) -> source. Objet immuable partagé entre threads.
    internal sealed class ProcessMap
    {
        public static readonly ProcessMap Empty = new ProcessMap(new Dictionary<int, KeyValuePair<string, string>>(), new Dictionary<string, string>());

        private readonly Dictionary<int, KeyValuePair<string, string>> processes;
        private readonly Dictionary<string, string> listens;

        public ProcessMap(Dictionary<int, KeyValuePair<string, string>> processes, Dictionary<string, string> listens)
        {
            this.processes = processes;
            this.listens = listens;
        }

        // Chemin et source (null si aucune) d'un processus connu.
        public bool TryGetProcess(int pid, out string path, out string source)
        {
            KeyValuePair<string, string> entry;
            bool found = processes.TryGetValue(pid, out entry);
            path = found ? entry.Key : null;
            source = found ? entry.Value : null;
            return found;
        }

        public string ListenSource(string captureGuid)
        {
            string source;
            return captureGuid != null && listens.TryGetValue(captureGuid, out source) ? source : null;
        }
    }

    internal sealed class BridgeSettings
    {
        public bool Enabled;
        public double Curve = 2.0;
        public Regex GoXlrOutputs;
        public string OtherAppsChannel;
        public bool FaderMemory;            // potards retenus par sortie Windows et remis au changement de sortie
        public bool FxAlwaysOn;             // bouton FX rallumé à la connexion et au changement de profil
        public string SystemSoundsSource;  // source "Système" : son potard règle aussi la session "Sons système"
        public Dictionary<string, string> ChannelOfSource = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static BridgeSettings From(AppConfig config)
        {
            var settings = new BridgeSettings
            {
                Enabled = config.VolumeBridge,
                Curve = config.VolumeCurve,
                GoXlrOutputs = Glob.ToRegex(config.GoXlrOutputs),
                OtherAppsChannel = config.OtherAppsChannel,
                FaderMemory = config.GoXlrFaderMemory,
                FxAlwaysOn = config.GoXlrFxAlwaysOn
            };
            foreach (SourceConfig source in config.Sources)
            {
                settings.ChannelOfSource[source.Name] = source.GoXlrChannel;
                if (source.IsSystem && settings.SystemSoundsSource == null)
                    settings.SystemSoundsSource = source.Name;
            }
            return settings;
        }

        public string ChannelFor(string sourceName)
        {
            string channel;
            if (sourceName == null || !ChannelOfSource.TryGetValue(sourceName, out channel))
                channel = OtherAppsChannel;
            return string.IsNullOrEmpty(channel) || channel == SourceConfig.NoChannel ? null : channel;
        }
    }

    // Volume Windows d'une session avant que le pont ne le change (application ou écoute, par périphérique).
    [DataContract]
    internal sealed class OriginalVolume
    {
        [DataMember] public string Key;       // chemin de l'exe, ou "listen:<GUID de l'entrée>"
        [DataMember] public string DeviceId;
        [DataMember] public float Volume;
        [DataMember] public bool Mute;
    }

    [DataContract]
    internal sealed class VolumeState
    {
        [DataMember] public List<OriginalVolume> Originals = new List<OriginalVolume>();

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (Originals == null) Originals = new List<OriginalVolume>();
        }
    }

    // Pont des volumes GoXLR (lecture seule de GoXLR Utility) :
    //   - une application qui joue sur une sortie de la GoXLR n'est jamais touchée : la GoXLR règle déjà son volume ;
    //   - une application qui joue AILLEURS (enceintes) prend comme volume Windows la position du potard de son
    //     canal GoXLR (Game, Music, Chat...), et la sourdine du potard.
    // Windows mémorise le volume par application ET par périphérique : régler le côté enceintes ne change jamais
    // le côté GoXLR. Les sessions inactives côté enceintes sont tenues à jour aussi, si bien qu'au moment de basculer
    // le volume est déjà le bon (pas de coup de volume).
    internal sealed class VolumeBridge : IDisposable
    {
        private const float MaxStep = 0.10f;      // lissage : 10 % max par pas (~100 ms) => 1 s du silence au maximum
        private const float Tolerance = 0.004f;
        private const string SystemSoundsKey = "system-sounds";
        private static Guid eventContext = new Guid("6a3c1f6e-4b8a-4d55-9a0e-8a2c7f2b9d41");

        private readonly Func<ProcessMap> map;
        private readonly Thread thread;
        private readonly ManualResetEvent stop = new ManualResetEvent(false);
        // Réveil immédiat du pont quand la sortie Windows par défaut change (au lieu d'attendre la passe suivante).
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        // Sessions vues lors des passes précédentes (par ouverture de l'application). Lissage seulement si le volume
        // est encore celui qu'on a mis (potard bougé) ; session nouvelle ou volume changé par l'application : réglée
        // d'un coup, sinon elle joue trop fort le temps du lissage.
        private sealed class SeenSession
        {
            public DateTime Since;
            public float LastSet = -1;
        }
        private Dictionary<string, SeenSession> seenSessions = new Dictionary<string, SeenSession>();
        // Une session récente sans potard n'est pas touchée : son rattachement n'est peut-être pas encore connu
        // (lui « rendre son volume d'origine » la faisait jouer à 100 % à l'ouverture).
        private static readonly TimeSpan RestoreGrace = TimeSpan.FromSeconds(5);
        private readonly Func<string, string> sourceOf;
        private SessionWatcher watcher;
        private DateTime fastUntil;
        private string lastSeenDefault;
        private readonly Dictionary<int, string> pathCache = new Dictionary<int, string>();
        private volatile BridgeSettings settings;
        private VolumeState state;
        private bool stateDirty;
        private string lastKey;
        private string lastDescription;
        private readonly FaderMemory faderMemory;
        private DateTime nextFaderSave;
        private string lastDefaultId;
        private string lastDefaultName;

        public event Action<string> StatusChanged;
        // État complet de la GoXLR (potards, profil, routes) pour la page GoXLR. Publié aussi quand le pont
        // est désactivé (lecture seule, une fois par seconde), seulement quand quelque chose change.
        public event Action<GoXlrState> GoXlrStateChanged;
        private string lastStateKey;

        // Force la republication de l'état (après une commande envoyée à GoXLR Utility).
        public void RefreshGoXlrState()
        {
            lastStateKey = null;
            lastDescription = null; // texte d'état republié aussi (fenêtre créée après la première publication)
        }

        private void PublishState(GoXlrState gox)
        {
            string key = gox.DisplayKey;
            if (key == lastStateKey)
                return;
            lastStateKey = key;
            Action<GoXlrState> handler = GoXlrStateChanged;
            if (handler != null)
                handler(gox);
        }

        // sourceOf : source d'un exécutable que la carte ne connaît pas encore (application tout juste ouverte).
        public VolumeBridge(BridgeSettings settings, Func<ProcessMap> map, Func<string, string> sourceOf = null)
        {
            this.sourceOf = sourceOf;
            this.settings = settings;
            this.map = map;
            state = Storage.Load<VolumeState>(Storage.VolumesPath) ?? new VolumeState();
            faderMemory = new FaderMemory(Storage.Load<FaderMemoryState>(Storage.FadersPath));
            thread = new Thread(Run) { IsBackground = true, Name = "GameAudioFollow.VolumeBridge" };
            thread.SetApartmentState(ApartmentState.MTA);
            RoutingEngine.DefaultRenderChanged += Wake;
        }

        // Appelé par la notification Windows (n'importe quel fil) : ne fait que réveiller le pont.
        private void Wake()
        {
            fastUntil = DateTime.UtcNow.AddMilliseconds(1500);
            wake.Set();
        }

        public void Start()
        {
            thread.Start();
        }

        public void Update(BridgeSettings newSettings)
        {
            settings = newSettings;
            lastKey = null; // réappliquer tout de suite
        }

        private void Run()
        {
            IMMDeviceEnumerator enumerator = AudioDevices.CreateEnumerator();
            using (watcher = new SessionWatcher(Wake))
            using (var goxlr = new GoXlrConnection())
            {
                DateTime nextFullPass = DateTime.MinValue;
                bool ramping = false;
                while (!stop.WaitOne(0))
                {
                    int wait = 100;
                    try
                    {
                        BridgeSettings s = settings;
                        if (!s.Enabled)
                        {
                            Publish("Potards GoXLR → volumes : désactivé");
                            if (state.Originals.Count > 0)
                                RestoreVisible(enumerator, s);
                            GoXlrState idle = goxlr.Poll();
                            KeepFxOn(goxlr, idle, s);
                            if (RememberFaders(enumerator, goxlr, idle, s, AudioDevices.GetDefaultRenderId(enumerator, ERole.Console)))
                                idle = goxlr.Poll();
                            PublishState(idle); // affichage seulement
                            wait = s.FaderMemory ? 250 : 1000;
                        }
                        else
                        {
                            GoXlrState gox = goxlr.Poll();
                            KeepFxOn(goxlr, gox, s);
                            // Une seule lecture de la sortie par défaut par tour (mémoire des potards + détection du changement).
                            string def = gox.Connected ? AudioDevices.GetDefaultRenderId(enumerator, ERole.Console) : null;
                            if (RememberFaders(enumerator, goxlr, gox, s, def))
                                gox = goxlr.Poll(); // volumes remis : on applique tout de suite la nouvelle position
                            PublishState(gox);
                            Publish(gox.Connected ? gox.Describe() : gox.Error + " — volumes laissés tels quels");
                            if (!gox.Connected)
                            {
                                wait = 2000; // on réessaie, sans toucher aux volumes
                            }
                            else
                            {
                                // Sortie par défaut changée (vue ici même sans notification) : passes rapprochées
                                // pendant 1,5 s, le temps que Windows déplace les flux des applications.
                                if (def != lastSeenDefault)
                                {
                                    lastSeenDefault = def;
                                    fastUntil = DateTime.UtcNow.AddMilliseconds(1500);
                                }
                                bool fast = DateTime.UtcNow < fastUntil;
                                string key = gox.Key;
                                if (key != lastKey || ramping || fast || DateTime.UtcNow >= nextFullPass)
                                {
                                    ramping = Apply(enumerator, gox, s);
                                    lastKey = key;
                                    nextFullPass = DateTime.UtcNow.AddMilliseconds(500); // applis apparues / disparues (~10 ms la passe)
                                }
                                wait = fast ? 15 : ramping ? 60 : 100;
                            }
                        }
                        SaveIfDirty();
                    }
                    catch (Exception ex)
                    {
                        Publish("Potards GoXLR : erreur " + ex.Message);
                        Logger.Write("Pont des volumes : " + ex.Message);
                        wait = 2000;
                    }
                    if (WaitHandle.WaitAny(new WaitHandle[] { stop, wake }, wait) == 0)
                        break;
                }
            }
            SaveIfDirty();
            SaveFaders(true);
        }

        // Mémoire des potards par sortie (voir FaderMemory). Seul endroit où l'application envoie d'elle-même une
        // commande à GoXLR Utility : SetVolume, au changement de la sortie Windows par défaut, si l'option est active.
        // Renvoie vrai si des volumes ont été envoyés.
        private bool RememberFaders(IMMDeviceEnumerator enumerator, GoXlrConnection goxlr, GoXlrState gox, BridgeSettings s, string id)
        {
            if (!s.FaderMemory || gox == null || !gox.Connected)
                return false;
            if (id == null)
                return false;
            if (id != lastDefaultId)
            {
                AudioDeviceInfo device = AudioDevices.ListRender(enumerator, DeviceState.Active).FirstOrDefault(d => d.Id == id);
                lastDefaultName = device != null ? device.Name : id;
                lastDefaultId = id;
            }
            bool onGoXlr = s.GoXlrOutputs.IsMatch(lastDefaultName);
            string key = onGoXlr ? FaderMemory.GoXlrKey : id;
            string name = onGoXlr ? "GoXLR (casque)" : lastDefaultName;
            string message;
            Dictionary<string, int> send = faderMemory.Observe(key, name, gox, DateTime.UtcNow, out message);
            if (message != null)
                Logger.Write(message);
            SaveFaders(false);
            if (send == null)
                return false;
            foreach (KeyValuePair<string, int> kv in send)
            {
                string error;
                try
                {
                    error = GoXlrControl.ErrorOf(goxlr.Send(GoXlrControl.SetVolumeJson(gox.Serial, kv.Key, kv.Value)));
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                if (error != null)
                    Logger.Write("Potards : GoXLR Utility a refusé le volume " + kv.Key + " (" + error + ")");
            }
            RefreshGoXlrState();
            return true;
        }

        // Option « FX toujours activé » : rallume le bouton FX à chaque connexion de la GoXLR (démarrage du PC,
        // GoXLR Utility relancé, GoXLR rebranchée) et à chaque changement de profil. Entre-temps, appuyer sur FX
        // pour l'éteindre reste possible : on ne se bat pas avec l'utilisateur.
        private string fxCheckedFor; // série + profil déjà vérifiés
        private void KeepFxOn(GoXlrConnection goxlr, GoXlrState gox, BridgeSettings s)
        {
            if (gox == null || !gox.Connected)
            {
                fxCheckedFor = null;
                return;
            }
            string key = gox.Serial + "|" + gox.Profile;
            if (!s.FxAlwaysOn || gox.FxEnabled == null || key == fxCheckedFor)
                return;
            fxCheckedFor = key;
            if (gox.FxEnabled == true)
                return;
            string error;
            try
            {
                error = GoXlrControl.ErrorOf(goxlr.Send(GoXlrControl.CommandJson(gox.Serial, "SetFXEnabled", true)));
            }
            catch (Exception ex)
            {
                error = ex.Message;
            }
            Logger.Write(error == null ? "Bouton FX de la GoXLR rallumé (option « FX toujours activé »)."
                                       : "Bouton FX : GoXLR Utility a refusé de l'allumer (" + error + ")");
            RefreshGoXlrState();
        }

        // Enregistre potards.json au plus toutes les 2 s pendant qu'on bouge un potard.
        private void SaveFaders(bool force)
        {
            if (!faderMemory.Dirty || (!force && DateTime.UtcNow < nextFaderSave))
                return;
            try
            {
                Storage.Save(Storage.FadersPath, faderMemory.State);
                faderMemory.Dirty = false;
            }
            catch (Exception ex)
            {
                Logger.Write("Sauvegarde des potards impossible : " + ex.Message);
            }
            nextFaderSave = DateTime.UtcNow.AddSeconds(2);
        }

        // Applique les potards aux sessions hors GoXLR. Renvoie vrai si un lissage est encore en cours.
        private bool Apply(IMMDeviceEnumerator enumerator, GoXlrState gox, BridgeSettings s)
        {
            bool ramping = false;
            ProcessMap processes = map() ?? ProcessMap.Empty;
            if (ReferenceEquals(processes, ProcessMap.Empty))
                return false; // moteur pas encore prêt (démarrage) : aucune source connue, on ne touche à rien
            List<AudioDeviceInfo> outside = AudioDevices.ListRender(enumerator, DeviceState.Active)
                .Where(d => !s.GoXlrOutputs.IsMatch(d.Name)).ToList();
            watcher.Sync(enumerator, outside);
            var alive = new HashSet<int>();
            var seen = new Dictionary<string, SeenSession>();
            AudioDevices.VisitRenderSessions(enumerator, outside, (info, volume) =>
            {
                if (volume == null)
                    return;
                if (!info.IsSystemSounds)
                    alive.Add(info.ProcessId);
                string key, channel;
                Identify(info, processes, s, out key, out channel);
                if (key == null)
                    return;
                string sessionKey = (info.Instance ?? key) + "|" + info.DeviceId;
                SeenSession session;
                if (!seenSessions.TryGetValue(sessionKey, out session))
                    session = new SeenSession { Since = DateTime.UtcNow };
                seen[sessionKey] = session;
                int level;
                if (channel == null || !gox.Volumes.TryGetValue(channel, out level))
                {
                    session.LastSet = -1;
                    if (DateTime.UtcNow - session.Since > RestoreGrace)
                        RestoreOne(key, info.DeviceId, volume); // source sans potard : on rend son volume d'origine
                    return;
                }
                Remember(key, info.DeviceId, volume);
                float target = (float)Math.Pow(level / 255.0, s.Curve);
                float current;
                if (volume.GetMasterVolume(out current) >= 0 && Math.Abs(current - target) > Tolerance)
                {
                    bool smooth = session.LastSet >= 0 && Math.Abs(current - session.LastSet) <= Tolerance;
                    float next = !smooth || Math.Abs(target - current) <= MaxStep ? target : current + Math.Sign(target - current) * MaxStep;
                    volume.SetMasterVolume(next, ref eventContext);
                    session.LastSet = next;
                    if (Math.Abs(next - target) > Tolerance)
                        ramping = true;
                }
                else
                {
                    session.LastSet = current;
                }
                bool muted;
                bool wantMute = gox.IsMuted(channel);
                if (volume.GetMute(out muted) >= 0 && muted != wantMute)
                    volume.SetMute(wantMute, ref eventContext);
            }, true); // true : session "Sons système" comprise (potard de la source Système)
            foreach (int pid in pathCache.Keys.Where(p => !alive.Contains(p)).ToList())
                pathCache.Remove(pid);
            seenSessions = seen;
            return ramping;
        }

        // Clé de mémorisation et canal GoXLR d'une session.
        private void Identify(SessionInfo info, ProcessMap processes, BridgeSettings s, out string key, out string channel)
        {
            if (info.IsSystemSounds)
            {
                // Session partagée "Sons système" : potard de la source Système (sinon celui des applis sans source).
                key = SystemSoundsKey;
                channel = s.ChannelFor(s.SystemSoundsSource);
                return;
            }
            string captureGuid = ListenControl.CaptureGuidFromSession(info.Identifier);
            if (captureGuid != null)
            {
                // "Écouter ce périphérique" (svchost) : la source de l'entrée écoutée (ex. Elgato 4K).
                key = "listen:" + captureGuid.ToLowerInvariant();
                string listenSource = processes.ListenSource(captureGuid.ToLowerInvariant());
                channel = listenSource != null ? s.ChannelFor(listenSource) : null;
                return;
            }
            string path, source;
            if (!processes.TryGetProcess(info.ProcessId, out path, out source))
            {
                // Application apparue depuis la dernière passe du moteur : source cherchée tout de suite.
                if (!pathCache.TryGetValue(info.ProcessId, out path))
                    pathCache[info.ProcessId] = path = NativeMethods.TryGetProcessPath(info.ProcessId);
                source = sourceOf != null ? sourceOf(path) : null;
            }
            key = path;
            channel = path == null ? null : s.ChannelFor(source);
        }

        private void Remember(string key, string deviceId, ISimpleAudioVolume volume)
        {
            if (state.Originals.Any(o => Same(o, key, deviceId)))
                return;
            float level;
            bool muted;
            volume.GetMasterVolume(out level);
            volume.GetMute(out muted);
            state.Originals.Add(new OriginalVolume { Key = key, DeviceId = deviceId, Volume = level, Mute = muted });
            stateDirty = true;
        }

        private void RestoreOne(string key, string deviceId, ISimpleAudioVolume volume)
        {
            OriginalVolume original = state.Originals.FirstOrDefault(o => Same(o, key, deviceId));
            if (original == null)
                return;
            if (volume.SetMasterVolume(original.Volume, ref eventContext) >= 0)
            {
                volume.SetMute(original.Mute, ref eventContext);
                state.Originals.Remove(original);
                stateDirty = true;
            }
        }

        // Rend leur volume d'origine aux sessions présentes (pont désactivé, désinstallation).
        private void RestoreVisible(IMMDeviceEnumerator enumerator, BridgeSettings s)
        {
            ProcessMap processes = map() ?? ProcessMap.Empty;
            AudioDevices.VisitRenderSessions(enumerator, AudioDevices.ListRender(enumerator, DeviceState.Active), (info, volume) =>
            {
                if (volume == null)
                    return;
                string key, channel;
                Identify(info, processes, s, out key, out channel);
                if (key != null)
                    RestoreOne(key, info.DeviceId, volume);
            }, true); // true : session "Sons système" comprise (potard de la source Système)
        }

        // Utilisé par la désinstallation (--restore) : rend tous les volumes encore visibles.
        public static int RestoreAll(ProcessMap processes)
        {
            var bridge = new VolumeBridge(new BridgeSettings { Enabled = false, GoXlrOutputs = new Regex("^$"), OtherAppsChannel = SourceConfig.NoChannel },
                                          () => processes);
            IMMDeviceEnumerator enumerator = AudioDevices.CreateEnumerator();
            bridge.RestoreVisible(enumerator, bridge.settings);
            bridge.SaveIfDirty();
            return bridge.state.Originals.Count;
        }

        private static bool Same(OriginalVolume o, string key, string deviceId)
        {
            return string.Equals(o.Key, key, StringComparison.OrdinalIgnoreCase) &&
                   string.Equals(o.DeviceId, deviceId, StringComparison.OrdinalIgnoreCase);
        }

        private void SaveIfDirty()
        {
            if (!stateDirty)
                return;
            try
            {
                Storage.Save(Storage.VolumesPath, state);
                stateDirty = false;
            }
            catch (Exception ex)
            {
                Logger.Write("Sauvegarde des volumes d'origine impossible : " + ex.Message);
            }
        }

        private void Publish(string description)
        {
            if (description == lastDescription)
                return;
            lastDescription = description;
            var handler = StatusChanged;
            if (handler != null)
                handler(description);
        }

        public void Dispose()
        {
            RoutingEngine.DefaultRenderChanged -= Wake;
            stop.Set();
            if (thread.IsAlive)
                thread.Join(3000);
        }
    }
}
