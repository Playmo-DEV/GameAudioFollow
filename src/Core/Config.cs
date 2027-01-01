using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using Microsoft.Win32;

namespace GameAudioFollow.Core
{
    [DataContract]
    internal sealed class AppConfig
    {
        [DataMember] public bool Enabled;
        [DataMember] public bool DetectSteam;
        [DataMember] public bool DetectEpic;
        [DataMember] public bool DetectGog;
        // Dossiers contenant des jeux (un sous-dossier par jeu). Tout .exe dessous est considéré comme un jeu.
        [DataMember] public List<string> CustomFolders;
        // Entrées : nom d'exe ("eldenring.exe"), motif ("*-Win64-Shipping.exe") ou chemin complet.
        [DataMember] public List<string> Allowlist;
        [DataMember] public List<string> Blocklist;
        [DataMember] public int PollIntervalMs;
        // "sortie Windows => sortie des jeux" (motifs * et ?, insensibles à la casse). La première règle
        // qui correspond à la sortie Windows actuelle l'emporte ; sans règle, les jeux suivent la sortie Windows.
        [DataMember] public List<string> DestinationRules;
        // Sources audio (onglet "Sources audio"), dans l'ordre de priorité : la première source dont une
        // entrée correspond à l'application l'emporte. La source "Jeux" regroupe les jeux détectés.
        [DataMember] public List<SourceConfig> Sources;
        // Pont des volumes GoXLR : quand une application joue HORS de la GoXLR (enceintes), le potard de son
        // canal GoXLR règle son volume Windows. Lecture seule de GoXLR Utility.
        [DataMember] public bool VolumeBridge;
        // Courbe potard -> volume Windows : volume = (potard / 255) ^ VolumeCurve. 1 = linéaire.
        [DataMember] public double VolumeCurve;
        // Sorties qui passent par la GoXLR (jamais touchées par le pont).
        [DataMember] public string GoXlrOutputs;
        // Canal des applications sans source (et volume de base de Windows).
        [DataMember] public string OtherAppsChannel;
        // Thème de l'interface : "clair" ou "sombre". Au premier lancement : celui des applications Windows.
        [DataMember] public string UiTheme;
        // Lance GoXLR Utility au démarrage de l'appli s'il ne tourne pas (jamais si l'appli officielle tourne).
        [DataMember] public bool GoXlrAutoStart;
        // Chemin de goxlr-daemon.exe (vide = recherche automatique).
        [DataMember] public string GoXlrUtilityPath;
        // Mémoire des potards par sortie Windows (casque GoXLR / enceintes) : quand la sortie par défaut change,
        // les volumes retenus pour la nouvelle sortie sont renvoyés à GoXLR Utility (potards.json).
        [DataMember] public bool GoXlrFaderMemory;
        // Bouton FX de la GoXLR rallumé à chaque connexion (démarrage du PC, GoXLR rebranchée) et à chaque
        // changement de profil. Choix de l'utilisateur : désactivé par défaut.
        [DataMember] public bool GoXlrFxAlwaysOn;
        // Ordre des onglets de la barre latérale (titres), choisi en les faisant glisser.
        [DataMember] public List<string> PageOrder;
        // Fenêtre des logiciels d'origine (Voicemeeter, GG…) masquée de la barre des tâches, rendue à la
        // fermeture (page Cartes son). Activé par défaut, comme dans Centre PC.
        [DataMember] public bool AudioTakeover;

        public const string ThemeLight = "clair";
        public const string ThemeDark = "sombre";

        public bool DarkTheme { get { return UiTheme == ThemeDark; } }

        public AppConfig()
        {
            ApplyDefaults();
        }

        [OnDeserializing]
        private void OnDeserializing(StreamingContext context)
        {
            ApplyDefaults();
        }

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (CustomFolders == null) CustomFolders = new List<string>();
            if (Allowlist == null) Allowlist = new List<string>();
            if (Blocklist == null) Blocklist = new List<string>();
            if (DestinationRules == null) DestinationRules = new List<string>();
            if (Sources == null) Sources = new List<SourceConfig>();
            if (!Sources.Any(s => s != null && s.IsGames))
                Sources.Insert(0, SourceConfig.Defaults()[0]);
            Sources.RemoveAll(s => s == null || string.IsNullOrWhiteSpace(s.Name));
            SourceConfig.AddMissingDefaults(Sources);
            if (PollIntervalMs < 500) PollIntervalMs = 2000;
            if (VolumeCurve < 0.5 || VolumeCurve > 5) VolumeCurve = 2.0;
            if (string.IsNullOrWhiteSpace(GoXlrOutputs)) GoXlrOutputs = "*TC-HELICON*";
            if (string.IsNullOrWhiteSpace(OtherAppsChannel)) OtherAppsChannel = "System";
            if (UiTheme != ThemeLight && UiTheme != ThemeDark) UiTheme = WindowsThemeName();
        }

        // Thème des applications choisi dans Windows (Paramètres > Personnalisation > Couleurs). Lecture seule.
        public static string WindowsThemeName()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object value = key == null ? null : key.GetValue("AppsUseLightTheme");
                    return value is int && (int)value == 0 ? ThemeDark : ThemeLight;
                }
            }
            catch (Exception)
            {
                return ThemeLight;
            }
        }

        private void ApplyDefaults()
        {
            Enabled = true;
            DetectSteam = true;
            DetectEpic = true;
            DetectGog = true;
            PollIntervalMs = 2000;
            CustomFolders = new List<string> { @"C:\XboxGames" };
            Allowlist = new List<string>();
            // GoXLR / GoXLR Mini : Windows sur System, Chat, Music... -> jeux sur la sortie "Game".
            DestinationRules = new List<string> { "*TC-HELICON* => Game (*TC-HELICON*)" };
            Sources = SourceConfig.Defaults();
            VolumeBridge = true;
            VolumeCurve = 2.0;
            GoXlrOutputs = "*TC-HELICON*";
            OtherAppsChannel = "System";
            UiTheme = WindowsThemeName();
            GoXlrAutoStart = true;
            GoXlrUtilityPath = "";
            GoXlrFaderMemory = true;
            AudioTakeover = true;
            // Lanceurs, navigateurs intégrés, outils de crash et redistribuables présents dans les
            // bibliothèques de jeux mais qui ne sont pas des jeux.
            Blocklist = new List<string>
            {
                "steam.exe", "steamwebhelper.exe", "steamerrorreporter*.exe", "steamservice.exe",
                "EpicGamesLauncher.exe", "EpicWebHelper.exe", "EpicOnlineServices*.exe",
                "GalaxyClient*.exe", "GOG Galaxy*.exe",
                "*CrashHandler*.exe", "*CrashReport*.exe", "*CrashSender*.exe",
                "EasyAntiCheat*.exe", "BEService*.exe", "BattlEye*.exe",
                "vc_redist*.exe", "vcredist*.exe", "DXSETUP.exe", "dotNetFx*.exe", "UE4PrereqSetup*.exe",
                "CefSharp.BrowserSubprocess.exe", "QtWebEngineProcess.exe",
                "wallpaper32.exe", "wallpaper64.exe", "UnrealEditor*.exe", "UE4Editor*.exe"
            };
        }
    }

    [DataContract]
    internal sealed class OriginalRoute
    {
        [DataMember] public string ExePath;
        // null = l'application suivait "Par défaut" avant notre intervention.
        [DataMember] public string OriginalDeviceId;
        [DataMember] public string RecordedUtc;
    }

    // Réglages par application tels qu'ils étaient AVANT notre premier changement, pour pouvoir les rétablir.
    [DataContract]
    internal sealed class RoutingState
    {
        [DataMember] public List<OriginalRoute> Originals = new List<OriginalRoute>();
        [DataMember] public List<OriginalListen> OriginalListens = new List<OriginalListen>();

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (Originals == null) Originals = new List<OriginalRoute>();
            if (OriginalListens == null) OriginalListens = new List<OriginalListen>();
        }
    }

    internal static class Storage
    {
        public static readonly string Directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameAudioFollow");

        public static string ConfigPath { get { return Path.Combine(Directory, "config.json"); } }
        public static string StatePath { get { return Path.Combine(Directory, "state.json"); } }
        public static string LogPath { get { return Path.Combine(Directory, "log.txt"); } }
        public static string VolumesPath { get { return Path.Combine(Directory, "volumes.json"); } }
        public static string FadersPath { get { return Path.Combine(Directory, "potards.json"); } }

        public static T Load<T>(string path) where T : class
        {
            if (!File.Exists(path))
                return null;
            try
            {
                using (var stream = File.OpenRead(path))
                    return (T)new DataContractJsonSerializer(typeof(T)).ReadObject(stream);
            }
            catch (Exception ex)
            {
                Logger.Write("Fichier illisible " + path + " (" + ex.Message + "), copie dans .bad et valeurs par défaut utilisées.");
                try { File.Copy(path, path + ".bad", true); } catch { }
                return null;
            }
        }

        public static void Save<T>(string path, T value)
        {
            System.IO.Directory.CreateDirectory(Directory);
            string temp = path + ".tmp";
            using (var stream = File.Create(temp))
            using (var writer = JsonReaderWriterFactory.CreateJsonWriter(stream, Encoding.UTF8, false, true))
            {
                new DataContractJsonSerializer(typeof(T)).WriteObject(writer, value);
                writer.Flush();
            }
            if (File.Exists(path))
                File.Replace(temp, path, null);
            else
                File.Move(temp, path);
        }

        public static T Clone<T>(T value)
        {
            var serializer = new DataContractJsonSerializer(typeof(T));
            using (var stream = new MemoryStream())
            {
                serializer.WriteObject(stream, value);
                stream.Position = 0;
                return (T)serializer.ReadObject(stream);
            }
        }
    }

    internal static class Logger
    {
        private static readonly object Sync = new object();
        public static event Action<string> Message;

        public static void Write(string message)
        {
            string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message;
            lock (Sync)
            {
                try
                {
                    System.IO.Directory.CreateDirectory(Storage.Directory);
                    var info = new FileInfo(Storage.LogPath);
                    if (info.Exists && info.Length > 1024 * 1024)
                    {
                        File.Copy(info.FullName, Path.Combine(Storage.Directory, "log.old.txt"), true);
                        File.Delete(info.FullName);
                    }
                    File.AppendAllText(Storage.LogPath, line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Le journal ne doit jamais faire tomber l'application.
                }
            }
            var handler = Message;
            if (handler != null)
                handler(line);
        }
    }
}
