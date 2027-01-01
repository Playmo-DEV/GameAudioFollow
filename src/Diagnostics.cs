using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using GameAudioFollow.Audio;
using GameAudioFollow.Core;
using GameAudioFollow.Games;
using GameAudioFollow.Interop;

namespace GameAudioFollow
{
    // GameAudioFollow.exe --diag [fichier]
    // Rapport en lecture seule : périphériques de sortie, sortie par défaut, sessions audio par
    // processus, préférence de sortie par application, et classement jeu / pas jeu.
    // N'appelle AUCUNE méthode d'écriture.
    internal static class Diagnostics
    {
        private static string outputPathForRaw;

        public static void Run(string outputPath)
        {
            outputPathForRaw = outputPath;
            var sb = new StringBuilder();
            try
            {
                Write(sb);
            }
            catch (Exception ex)
            {
                sb.AppendLine("ERREUR : " + ex);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath)));
            File.WriteAllText(outputPath, sb.ToString(), Encoding.UTF8);
        }

        private static void Write(StringBuilder sb)
        {
            NativeMethods.RoInitialize(NativeMethods.RO_INIT_MULTITHREADED);
            sb.AppendLine("GameAudioFollow – diagnostic (lecture seule) – " + DateTime.Now);
            sb.AppendLine("Windows " + Environment.OSVersion.Version + ", processus " + (Environment.Is64BitProcess ? "64" : "32") + " bits");
            sb.AppendLine();

            IMMDeviceEnumerator enumerator = AudioDevices.CreateEnumerator();
            string defConsole = AudioDevices.GetDefaultRenderId(enumerator, ERole.Console);
            string defMultimedia = AudioDevices.GetDefaultRenderId(enumerator, ERole.Multimedia);
            string defComms = AudioDevices.GetDefaultRenderId(enumerator, ERole.Communications);
            List<AudioDeviceInfo> devices = AudioDevices.ListRender(enumerator, DeviceState.All);
            var names = devices.ToDictionary(d => d.Id, d => d.Name, StringComparer.OrdinalIgnoreCase);

            sb.AppendLine("== Sorties audio ==");
            foreach (AudioDeviceInfo d in devices.OrderBy(d => d.State).ThenBy(d => d.Name))
            {
                var flags = new List<string>();
                if (Same(d.Id, defConsole)) flags.Add("DÉFAUT");
                if (Same(d.Id, defMultimedia)) flags.Add("défaut multimédia");
                if (Same(d.Id, defComms)) flags.Add("défaut communications");
                sb.AppendLine(string.Format("  [{0}] {1}{2}", d.State, d.Name, flags.Count > 0 ? "  <" + string.Join(", ", flags) + ">" : ""));
                sb.AppendLine("        " + d.Id);
            }
            sb.AppendLine();

            string error;
            AudioPolicyConfig policy = AudioPolicyConfig.TryCreate(out error);
            sb.AppendLine("== API de routage par application ==");
            sb.AppendLine("  " + (policy != null ? "OK : " + policy.Description : "INDISPONIBLE : " + error));
            sb.AppendLine();

            AppConfig config = Storage.Load<AppConfig>(Storage.ConfigPath) ?? new AppConfig();
            var detector = new GameDetector();
            detector.Reload(config);
            sb.AppendLine("== Bibliothèques de jeux détectées ==");
            foreach (LibraryRoot root in detector.Roots)
                sb.AppendLine("  " + GameDetector.SourceLabel(root.Source) + " : " + root.Path);
            if (detector.Roots.Count == 0)
                sb.AppendLine("  (aucune)");
            sb.AppendLine();

            var active = devices.Where(d => d.State == DeviceState.Active).ToList();

            sb.AppendLine("== Destination des jeux (règles) ==");
            List<DestinationRule> rules = DestinationRule.Parse(config.DestinationRules);
            if (rules.Count == 0)
                sb.AppendLine("  (aucune règle : les jeux suivent la sortie Windows)");
            foreach (DestinationRule rule in rules)
            {
                sb.AppendLine("  Règle : " + rule.Text);
                var when = active.Where(d => rule.When.IsMatch(d.Name)).Select(d => d.Name).ToList();
                var target = active.Where(d => rule.Target.IsMatch(d.Name)).Select(d => d.Name).ToList();
                sb.AppendLine("    s'applique si Windows est sur : " + (when.Count == 0 ? "(aucune sortie active ne correspond)" : string.Join(" | ", when)));
                sb.AppendLine("    envoie les jeux vers          : " + (target.Count == 0 ? "(AUCUNE sortie active ne correspond !)" : target[0] + (target.Count > 1 ? "   [autres correspondances ignorées : " + string.Join(" | ", target.Skip(1)) + "]" : "")));
            }
            string activeDefault = active.Any(d => Same(d.Id, defConsole)) ? defConsole : null;
            Destination destination = DestinationResolver.Resolve(rules, activeDefault, active);
            sb.AppendLine("  => Maintenant : Windows = " + (defConsole != null && names.ContainsKey(defConsole) ? names[defConsole] : "(aucune)") +
                          "  ->  jeux = " + (destination.DeviceId != null && names.ContainsKey(destination.DeviceId) ? names[destination.DeviceId] : "(aucune)") +
                          "   (" + destination.Note + ")");
            sb.AppendLine();

            sb.AppendLine("== Entrées (seule « Écouter ce périphérique » d'une entrée non-micro peut être modifiée) ==");
            string listenError;
            List<SourceMatcher> matchers = SourceMatcher.Build(config.Sources);
            using (PolicyConfig listenPolicy = PolicyConfig.TryCreate(out listenError))
            {
                if (listenPolicy == null)
                    sb.AppendLine("  Contrôle de l'écoute indisponible : " + listenError);
                foreach (AudioDeviceInfo capture in AudioDevices.ListCapture(enumerator, DeviceState.Active).OrderBy(c => c.Name))
                {
                    SourceMatcher owner = matchers.FirstOrDefault(m => m.MatchesCapture(capture));
                    string listen = "";
                    if (listenPolicy != null && !capture.IsMicrophone)
                    {
                        string target = ListenControl.GetTarget(listenPolicy, capture.Id);
                        listen = "  écoute " + (ListenControl.IsEnabled(listenPolicy, capture.Id) ? "ACTIVÉE" : "désactivée") +
                                 " → " + (target == null ? "sortie par défaut" : names.ContainsKey(target) ? names[target] : target);
                    }
                    sb.AppendLine("  " + capture.Name + (capture.IsMicrophone ? "  [micro : jamais modifié]" : "") + listen +
                                  (owner != null ? "  <source « " + owner.Config.Name + " »>" : ""));
                }
            }
            sb.AppendLine();

            sb.AppendLine("== GoXLR Utility (lecture seule) ==");
            using (var goxlr = new GameAudioFollow.GoXlr.GoXlrConnection())
            {
                GameAudioFollow.GoXlr.GoXlrState gox = goxlr.Poll();
                sb.AppendLine("  " + (gox.Connected ? gox.Describe() : gox.Error));
                if (gox.Connected)
                {
                    sb.AppendLine("  volumes : " + string.Join(", ", gox.Volumes.Select(v => v.Key + "=" + v.Value)));
                    sb.AppendLine("  potards : " + string.Join(", ", gox.FaderOf.Select(f => f.Value + "=" + f.Key + (gox.IsMuted(f.Key) ? " (muet)" : ""))));
                }
                if (goxlr.LastRawJson != null)
                {
                    string raw = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outputPathForRaw)), "GameAudioFollow-goxlr-status.json");
                    File.WriteAllText(raw, goxlr.LastRawJson, Encoding.UTF8);
                    sb.AppendLine("  Réponse brute de GoXLR Utility enregistrée : " + raw);
                }
            }
            sb.AppendLine("  Pont des volumes : " + (config.VolumeBridge ? "activé" : "désactivé") + ", courbe " + config.VolumeCurve +
                          ", sorties GoXLR = " + config.GoXlrOutputs + ", applis sans source → " + config.OtherAppsChannel);
            foreach (SourceConfig source in config.Sources)
                sb.AppendLine("    " + source.Name + " → potard " + source.GoXlrChannel);
            sb.AppendLine();

            List<SessionInfo> sessions = AudioDevices.ListRenderSessions(enumerator, active);
            sb.AppendLine("== Sessions audio (sortie) par processus ==");
            foreach (var group in sessions.GroupBy(s => s.ProcessId).OrderBy(g => g.Key))
            {
                string path = NativeMethods.TryGetProcessPath(group.Key);
                string processName = SafeName(group.Key);
                Classification cls = detector.Classify(path);
                string persisted = "?";
                if (policy != null)
                {
                    string current;
                    int hr = policy.GetRenderEndpoint((uint)group.Key, out current);
                    persisted = hr < 0 ? "erreur 0x" + hr.ToString("X8") : current == null ? "Par défaut" : (names.ContainsKey(current) ? names[current] : current);
                }
                sb.AppendLine(string.Format("  PID {0}  {1}", group.Key, processName));
                sb.AppendLine("        chemin      : " + (path ?? "(inaccessible)"));
                sb.AppendLine("        classement  : " + (cls.IsGame ? "JEU (" + GameDetector.SourceLabel(cls.Source) + ")" : cls.Excluded ? "exclu" : "pas un jeu"));
                sb.AppendLine("        réglage app : " + persisted);
                foreach (SessionInfo s in group)
                {
                    string listened = ListenControl.CaptureGuidFromSession(s.Identifier);
                    sb.AppendLine("        session     : " + (names.ContainsKey(s.DeviceId) ? names[s.DeviceId] : s.DeviceId) + " [" + s.State + "]" +
                                  (listened != null ? "  (« Écouter ce périphérique » de l'entrée {" + listened + "})" : ""));
                }
            }

            // Session partagée "Sons système" (source Système) : surveillée, jamais routée par application.
            sb.AppendLine();
            sb.AppendLine("== Sons système Windows (session partagée) ==");
            List<SessionInfo> systemSounds = AudioDevices.ListRenderSessions(enumerator, active, true).Where(x => x.IsSystemSounds).ToList();
            if (systemSounds.Count == 0)
                sb.AppendLine("  aucune session ouverte (elles apparaissent au premier son système)");
            foreach (SessionInfo snd in systemSounds)
                sb.AppendLine("  session : " + (names.ContainsKey(snd.DeviceId) ? names[snd.DeviceId] : snd.DeviceId) + " [" + snd.State + "]");

            if (policy != null)
                policy.Dispose();
        }

        private static bool Same(string a, string b)
        {
            return a != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }

        private static string SafeName(int pid)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                    return p.ProcessName;
            }
            catch (Exception)
            {
                return "(terminé)";
            }
        }
    }
}
