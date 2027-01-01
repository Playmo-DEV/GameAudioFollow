using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using GameAudioFollow.Core;
using Microsoft.Win32;

namespace GameAudioFollow.GoXlr
{
    // Commandes envoyées à GoXLR Utility, UNIQUEMENT sur une action explicite de l'utilisateur (page GoXLR,
    // Stream Deck). Format de GoXLR Utility (ipc/src/lib.rs, enum DaemonRequest, sérialisation serde) :
    //   {"Command": ["<numéro de série>", {"SetRouter": ["Music", "LineOut", true]}]}
    //   {"Command": ["<numéro de série>", {"LoadProfile": ["Mon profil", true]}]}
    //   {"Command": ["<numéro de série>", {"SetFaderMuteState": ["A", "MutedToAll"]}]}
    //   {"Command": ["<numéro de série>", {"SetVolume": ["Music", 200]}]}
    //   {"Daemon": "OpenUi"}
    // Réponse : "Ok" ou {"Error": "..."}.
    internal static class GoXlrControl
    {
        // Noms exacts attendus par GoXLR Utility (goxlr-types).
        public static readonly string[] Inputs = { "Microphone", "Chat", "Music", "Game", "Console", "LineIn", "System", "Samples" };
        public static readonly string[] Outputs = { "Headphones", "BroadcastMix", "ChatMic", "Sampler", "LineOut", "StreamMix2" };
        public static readonly string[] VolumeChannels = { "Mic", "LineIn", "Console", "System", "Game", "Chat", "Sample", "Music", "Headphones", "MicMonitor", "LineOut" };
        public static readonly string[] FaderNames = { "A", "B", "C", "D" };

        // Libellés français des sorties du routeur (affichage seulement).
        public static string OutputLabel(string output)
        {
            switch (output)
            {
                case "Headphones": return "Casque";
                case "BroadcastMix": return "Stream";
                case "ChatMic": return "Chat Mic";
                case "Sampler": return "Sampler";
                case "LineOut": return "Line Out";
                case "StreamMix2": return "Stream Mix 2";
                default: return output;
            }
        }

        // Retrouve le nom exact dans une liste, sans tenir compte de la casse ni des espaces ("line out" -> "LineOut").
        public static string Canonical(string[] names, string value)
        {
            if (value == null)
                return null;
            string wanted = value.Replace(" ", "").Replace("-", "").Replace("_", "");
            string found = names.FirstOrDefault(n => string.Equals(n, wanted, StringComparison.OrdinalIgnoreCase));
            if (found != null)
                return found;
            // Alias pratiques.
            switch (wanted.ToLowerInvariant())
            {
                case "casque": case "phones": return names.Contains("Headphones") ? "Headphones" : null;
                case "stream": case "broadcast": return names.Contains("BroadcastMix") ? "BroadcastMix" : null;
                case "mic": case "micro": return names.Contains("Microphone") ? "Microphone" : names.Contains("Mic") ? "Mic" : null;
                case "sample": case "samples": return names.Contains("Samples") ? "Samples" : names.Contains("Sample") ? "Sample" : null;
                default: return null;
            }
        }

        // ---------------- Construction des requêtes ----------------

        private static string Serialize(object value)
        {
            return new JavaScriptSerializer().Serialize(value);
        }

        public static string CommandJson(string serial, string command, params object[] arguments)
        {
            // Variante sans argument (ex. "SaveProfile") : {"SaveProfile": []}. Une seule valeur : pas de tableau.
            object payload = arguments.Length == 1 ? arguments[0] : (object)arguments;
            var inner = new Dictionary<string, object> { { command, payload } };
            return Serialize(new Dictionary<string, object> { { "Command", new object[] { serial, inner } } });
        }

        public static string SetRouterJson(string serial, string input, string output, bool enabled)
        {
            return CommandJson(serial, "SetRouter", input, output, enabled);
        }

        public static string LoadProfileJson(string serial, string profile)
        {
            // Second argument : true = garder le profil chargé comme profil courant (comme l'interface GoXLR Utility).
            return CommandJson(serial, "LoadProfile", profile, true);
        }

        public static string SetFaderMuteJson(string serial, string fader, bool muted)
        {
            return CommandJson(serial, "SetFaderMuteState", fader, muted ? "MutedToAll" : "Unmuted");
        }

        public static string SetVolumeJson(string serial, string channel, int volume255)
        {
            return CommandJson(serial, "SetVolume", channel, Math.Max(0, Math.Min(255, volume255)));
        }

        // Submix (GoXLR Full) : volume du mix B d'une entrée, lien entre ses volumes A et B.
        public static string SetSubMixVolumeJson(string serial, string channel, int volume255)
        {
            return CommandJson(serial, "SetSubMixVolume", channel, Math.Max(0, Math.Min(255, volume255)));
        }

        public static string SetSubMixLinkedJson(string serial, string channel, bool linked)
        {
            return CommandJson(serial, "SetSubMixLinked", channel, linked);
        }

        public const string OpenUiJson = "{\"Daemon\":\"OpenUi\"}";

        // null si "Ok", sinon le message d'erreur.
        public static string ErrorOf(string response)
        {
            if (response == null)
                return "pas de réponse";
            string trimmed = response.Trim();
            if (trimmed == "\"Ok\"" || trimmed == "Ok")
                return null;
            try
            {
                var root = new JavaScriptSerializer().DeserializeObject(trimmed) as Dictionary<string, object>;
                if (root != null && root.ContainsKey("Error"))
                    return Convert.ToString(root["Error"]);
                if (root != null && (root.ContainsKey("Status") || root.ContainsKey("Patch")))
                    return null;
            }
            catch (Exception)
            {
            }
            return "réponse inattendue : " + (trimmed.Length > 200 ? trimmed.Substring(0, 200) + "…" : trimmed);
        }

        // ---------------- Exécution ----------------

        // Lit l'état, construit la requête à partir de cet état (numéro de série, route actuelle…), l'envoie.
        // Renvoie un message à afficher. Bloquant (≈ 50 ms, 500 ms au plus si GoXLR Utility est absent) :
        // à appeler hors du thread de l'interface.
        public static string Execute(Func<GoXlrState, KeyValuePair<string, string>> build, out bool ok)
        {
            ok = false;
            using (var connection = new GoXlrConnection())
            {
                GoXlrState state = connection.Poll();
                if (!state.Connected)
                    return state.Error;
                KeyValuePair<string, string> request; // Key = requête JSON (null = erreur), Value = message
                try
                {
                    request = build(state);
                }
                catch (ArgumentException ex)
                {
                    return ex.Message;
                }
                if (request.Key == null)
                    return request.Value;
                string error;
                try
                {
                    error = ErrorOf(connection.Send(request.Key));
                }
                catch (Exception ex)
                {
                    error = ex.Message;
                }
                if (error != null)
                    return "GoXLR Utility a refusé la commande : " + error;
                ok = true;
                return request.Value;
            }
        }

        // Commandes Stream Deck (voir Commands.Extract) : command[0] = goxlr-route / goxlr-profile / goxlr-mute / goxlr-volume.
        public static Func<GoXlrState, KeyValuePair<string, string>> FromCommand(string[] command)
        {
            string verb = command[0];
            if (verb == Commands.GoXlrRoute)
            {
                string input = Canonical(Inputs, Arg(command, 1));
                string output = Canonical(Outputs, Arg(command, 2));
                string mode = (Arg(command, 3) ?? "toggle").ToLowerInvariant();
                if (input == null)
                    throw new ArgumentException("Entrée GoXLR inconnue : « " + Arg(command, 1) + " » (" + string.Join(", ", Inputs) + ")");
                if (output == null)
                    throw new ArgumentException("Sortie GoXLR inconnue : « " + Arg(command, 2) + " » (" + string.Join(", ", Outputs) + ")");
                return state =>
                {
                    bool? current = state.Route(input, output);
                    bool target = mode == "on" ? true : mode == "off" ? false : !(current ?? false);
                    return new KeyValuePair<string, string>(SetRouterJson(state.Serial, input, output, target),
                        "Route GoXLR " + input + " → " + OutputLabel(output) + " : " + (target ? "activée" : "coupée"));
                };
            }
            if (verb == Commands.GoXlrProfile)
            {
                string wanted = Arg(command, 1);
                if (string.IsNullOrWhiteSpace(wanted))
                    throw new ArgumentException("Nom de profil GoXLR manquant");
                return state =>
                {
                    string profile = state.Profiles.FirstOrDefault(p => string.Equals(p, wanted, StringComparison.OrdinalIgnoreCase));
                    if (profile == null && state.Profiles.Count > 0)
                        return new KeyValuePair<string, string>(null, "Profil GoXLR introuvable : « " + wanted + " » (profils : " + string.Join(", ", state.Profiles) + ")");
                    return new KeyValuePair<string, string>(LoadProfileJson(state.Serial, profile ?? wanted), "Profil GoXLR chargé : " + (profile ?? wanted));
                };
            }
            if (verb == Commands.GoXlrMute)
            {
                string target = Arg(command, 1);
                string mode = (Arg(command, 2) ?? "toggle").ToLowerInvariant();
                if (string.IsNullOrWhiteSpace(target))
                    throw new ArgumentException("Potard ou canal GoXLR manquant (A, B, C, D ou Game, Music…)");
                return state =>
                {
                    // Potard par sa lettre, ou par le canal qu'il porte.
                    GoXlrFader fader = state.Faders.FirstOrDefault(f => string.Equals(f.Name, target, StringComparison.OrdinalIgnoreCase)) ??
                                       state.Faders.FirstOrDefault(f => string.Equals(f.Channel, Canonical(VolumeChannels, target) ?? target, StringComparison.OrdinalIgnoreCase));
                    if (fader == null)
                        return new KeyValuePair<string, string>(null, "Aucun potard GoXLR ne correspond à « " + target + " »");
                    bool mute = mode == "on" ? true : mode == "off" ? false : !fader.IsMuted;
                    return new KeyValuePair<string, string>(SetFaderMuteJson(state.Serial, fader.Name, mute),
                        "Potard " + fader.Name + " (" + fader.Channel + ") : " + (mute ? "coupé" : "rétabli"));
                };
            }
            if (verb == Commands.GoXlrVolume)
            {
                string channel = Canonical(VolumeChannels, Arg(command, 1));
                int percent;
                if (channel == null)
                    throw new ArgumentException("Canal GoXLR inconnu : « " + Arg(command, 1) + " » (" + string.Join(", ", VolumeChannels) + ")");
                if (!int.TryParse((Arg(command, 2) ?? "").TrimEnd('%'), out percent) || percent < 0 || percent > 100)
                    throw new ArgumentException("Volume attendu entre 0 et 100 (pourcentage)");
                return state => new KeyValuePair<string, string>(
                    SetVolumeJson(state.Serial, channel, (int)Math.Round(percent * 255 / 100.0)),
                    "Volume GoXLR " + channel + " : " + percent + " %");
            }
            throw new ArgumentException("Commande GoXLR inconnue : " + verb);
        }

        private static string Arg(string[] command, int index)
        {
            return index < command.Length ? command[index] : null;
        }

        // ---------------- Lancement de GoXLR Utility ----------------

        public static bool UtilityRunning()
        {
            int count = 0;
            foreach (string name in new[] { "goxlr-daemon", "goxlr-launcher", "goxlr-utility" })
            {
                Process[] found = Process.GetProcessesByName(name);
                count += found.Length;
                foreach (Process p in found)
                    p.Dispose();
            }
            return count > 0;
        }

        private static readonly System.Text.RegularExpressions.Regex UtilityExe =
            new System.Text.RegularExpressions.Regex(@"goxlr-(daemon|launcher|utility)[^\\/]*\.exe", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        // GoXLR Utility a-t-il son propre lancement avec Windows (actif) ? Dossiers Démarrage et clés Run, en tenant
        // compte des entrées désactivées dans le Gestionnaire des tâches (StartupApproved). Lecture seule.
        public static bool HasOwnAutostart()
        {
            try
            {
                foreach (Environment.SpecialFolder special in new[] { Environment.SpecialFolder.Startup, Environment.SpecialFolder.CommonStartup })
                {
                    string folder = Environment.GetFolderPath(special);
                    if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
                        continue;
                    foreach (string link in Directory.GetFiles(folder, "*.lnk"))
                    {
                        string target = ShortcutTarget(link) ?? "";
                        if (UtilityExe.IsMatch(target) && Approved(Registry.CurrentUser, "StartupFolder", Path.GetFileName(link)) &&
                            Approved(Registry.LocalMachine, "StartupFolder", Path.GetFileName(link)))
                            return true;
                    }
                }
                foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
                    using (RegistryKey run = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                    {
                        if (run == null)
                            continue;
                        foreach (string name in run.GetValueNames())
                            if (UtilityExe.IsMatch(Convert.ToString(run.GetValue(name)) ?? "") && Approved(hive, "Run", name))
                                return true;
                    }
            }
            catch (Exception)
            {
                // Lecture impossible : on garde l'ancien comportement (lancement si absent).
            }
            return false;
        }

        // StartupApproved : premier octet pair = activé (absence de valeur = activé).
        private static bool Approved(RegistryKey hive, string kind, string name)
        {
            using (RegistryKey key = hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\" + kind))
            {
                var data = key == null ? null : key.GetValue(name) as byte[];
                return data == null || data.Length == 0 || (data[0] & 1) == 0;
            }
        }

        private static string ShortcutTarget(string link)
        {
            Type type = Type.GetTypeFromProgID("WScript.Shell");
            if (type == null)
                return null;
            object shell = Activator.CreateInstance(type);
            try
            {
                object shortcut = type.InvokeMember("CreateShortcut", System.Reflection.BindingFlags.InvokeMethod, null, shell, new object[] { link });
                try
                {
                    return shortcut.GetType().InvokeMember("TargetPath", System.Reflection.BindingFlags.GetProperty, null, shortcut, null) as string;
                }
                finally
                {
                    System.Runtime.InteropServices.Marshal.ReleaseComObject(shortcut);
                }
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.ReleaseComObject(shell);
            }
        }

        // Chemin de goxlr-daemon.exe : réglage manuel, sinon l'entrée « GoXLR Utility » des applications
        // installées, sinon les dossiers d'installation habituels. null si introuvable.
        public static string FindDaemon(string configuredPath)
        {
            var candidates = new List<string>();
            if (!string.IsNullOrWhiteSpace(configuredPath))
                candidates.Add(Environment.ExpandEnvironmentVariables(configuredPath.Trim().Trim('"')));
            foreach (string folder in InstalledFolders())
                candidates.Add(Path.Combine(folder, "goxlr-daemon.exe"));
            foreach (Environment.SpecialFolder special in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            {
                string root = Environment.GetFolderPath(special);
                if (!string.IsNullOrEmpty(root))
                    candidates.Add(Path.Combine(root, "GoXLR Utility", "goxlr-daemon.exe"));
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "GoXLR Utility", "goxlr-daemon.exe"));
            foreach (string candidate in candidates)
            {
                try
                {
                    // Un chemin réglé à la main peut viser le dossier plutôt que l'exe.
                    string path = Directory.Exists(candidate) ? Path.Combine(candidate, "goxlr-daemon.exe") : candidate;
                    if (File.Exists(path))
                        return path;
                }
                catch (Exception)
                {
                }
            }
            return null;
        }

        private static IEnumerable<string> InstalledFolders()
        {
            var result = new List<string>();
            var hives = new[] { Registry.CurrentUser, Registry.LocalMachine };
            var views = new[] { RegistryView.Registry64, RegistryView.Registry32 };
            foreach (RegistryKey hive in hives)
            {
                foreach (RegistryView view in views)
                {
                    try
                    {
                        using (RegistryKey root = RegistryKey.OpenBaseKey(hive == Registry.CurrentUser ? RegistryHive.CurrentUser : RegistryHive.LocalMachine, view))
                        using (RegistryKey uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall"))
                        {
                            if (uninstall == null)
                                continue;
                            foreach (string name in uninstall.GetSubKeyNames())
                            {
                                using (RegistryKey app = uninstall.OpenSubKey(name))
                                {
                                    string display = app == null ? null : app.GetValue("DisplayName") as string;
                                    if (display == null || display.IndexOf("GoXLR Utility", StringComparison.OrdinalIgnoreCase) < 0)
                                        continue;
                                    string location = app.GetValue("InstallLocation") as string;
                                    if (!string.IsNullOrWhiteSpace(location))
                                        result.Add(location.Trim().Trim('"'));
                                    string icon = app.GetValue("DisplayIcon") as string;
                                    if (!string.IsNullOrWhiteSpace(icon))
                                    {
                                        string iconPath = icon.Split(',')[0].Trim().Trim('"');
                                        string dir = Path.GetDirectoryName(iconPath);
                                        if (!string.IsNullOrEmpty(dir))
                                            result.Add(dir);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception)
                    {
                    }
                }
            }
            return result.Distinct(StringComparer.OrdinalIgnoreCase);
        }

        // Lance GoXLR Utility s'il ne tourne pas. Ne fait rien si l'application officielle GoXLR tourne :
        // les deux se disputeraient la GoXLR. Renvoie un message pour le journal.
        public static string StartIfNeeded(string configuredPath)
        {
            return StartIfNeeded(configuredPath, false);
        }

        // atStartup : lancement automatique au démarrage de GameAudioFollow. Si GoXLR Utility démarre déjà avec Windows
        // (raccourci du dossier Démarrage ou clé Run, non désactivé), on le laisse faire : le lancer avant lui
        // provoquait son erreur « The GoXLR Utility is already running ». Juste après l'allumage, on attend aussi
        // un peu que les programmes de démarrage se lancent avant de vérifier.
        public static string StartIfNeeded(string configuredPath, bool atStartup)
        {
            if (atStartup)
            {
                if (HasOwnAutostart())
                    return "GoXLR Utility démarre déjà avec Windows : GameAudioFollow ne le lance pas.";
                if (Environment.TickCount >= 0 && Environment.TickCount < 3 * 60 * 1000)
                    System.Threading.Thread.Sleep(30000);
            }
            if (UtilityRunning())
                return null;
            if (GoXlrConnection.OfficialAppRunning())
                return "GoXLR Utility non lancé : l'application officielle GoXLR tourne (les deux ne peuvent pas piloter la GoXLR en même temps).";
            string daemon = FindDaemon(configuredPath);
            if (daemon == null)
                return "GoXLR Utility introuvable (goxlr-daemon.exe). Indique son chemin dans la page GoXLR.";
            try
            {
                Process.Start(new ProcessStartInfo(daemon)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(daemon)
                }).Dispose();
                return "GoXLR Utility lancé : " + daemon;
            }
            catch (Exception ex)
            {
                return "Impossible de lancer GoXLR Utility (" + daemon + ") : " + ex.Message;
            }
        }

        // Ouvre l'interface de GoXLR Utility (le démon ouvre son interface web ou son application).
        public static string OpenUi()
        {
            try
            {
                using (var connection = new GoXlrConnection())
                {
                    string error = ErrorOf(connection.Send(OpenUiJson));
                    return error == null ? null : error;
                }
            }
            catch (Exception ex)
            {
                return "GoXLR Utility injoignable : " + ex.Message;
            }
        }
    }
}
