using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using System.Text.RegularExpressions;
using GameAudioFollow.Audio;

namespace GameAudioFollow.Core
{
    // Une source audio = un groupe d'applications (et d'entrées écoutées) qui partagent le même routage.
    //   Automatique (Follow) : la source suit la sortie Windows. Ses règles "sortie Windows => sortie" disent
    //                          où aller (ex. GoXLR -> canal Chat) ; sans règle correspondante, elle va sur la
    //                          sortie Windows elle-même (ex. G560). Les jeux utilisent les règles de destination.
    //   Non géré             : jamais modifiée (on rétablit seulement ce que l'application avait changé).
    //   Manuel               : sortie fixe choisie par l'utilisateur, prioritaire sur tout le reste ;
    //                          l'application ne change jamais ce choix d'elle-même.
    [DataContract]
    internal sealed class SourceConfig
    {
        public const string KindGames = "games";
        public const string KindApps = "apps";
        // Source "Système" : programmes de Windows (explorateur, paramètres, notifications) et session
        // partagée "Sons système". Une seule source de ce type.
        public const string KindSystem = "system";
        public const string SystemSourceName = "Système";

        [DataMember] public string Name;
        [DataMember] public string Kind;
        // Même syntaxe que les listes de jeux : nom d'exe, motif (*, ?) ou chemin complet.
        [DataMember] public List<string> Match;
        [DataMember] public bool Manual;
        // Sortie choisie : identifiant Windows, avec le nom affiché en secours (l'identifiant change
        // si le pilote est réinstallé, le nom reste généralement le même).
        [DataMember] public string DeviceId;
        [DataMember] public string DeviceName;
        // Créée depuis l'interface pour une application précise (supprimable).
        [DataMember] public bool Custom;
        // Entrées (cartes d'acquisition...) dont "Écouter ce périphérique" suit la sortie de la source.
        // Motifs sur le nom affiché de l'entrée. Les micros et casques-micros sont toujours ignorés.
        [DataMember] public List<string> CaptureMatch;
        // Bascule Stream Deck (--toggle) : alterne entre ces deux sorties (motifs sur le nom affiché).
        [DataMember] public string ToggleA;
        [DataMember] public string ToggleB;
        // Mode Automatique : suit la sortie Windows (sinon : Non géré).
        [DataMember] public bool Follow;
        // Règles du mode Automatique, "motif de la sortie Windows => motif de la sortie de la source".
        // Ignorées pour "Jeux", qui utilise les règles de destination globales.
        [DataMember] public List<string> AutoRules;
        // Canal GoXLR (Game, Music, Chat, System...) dont le potard règle le volume de la source quand elle
        // joue hors de la GoXLR (enceintes). "Aucun" = le volume n'est pas touché.
        [DataMember] public string GoXlrChannel;

        public const string NoChannel = "Aucun";

        public bool IsGames { get { return Kind == KindGames; } }
        public bool IsSystem { get { return Kind == KindSystem; } }
        public bool HasToggle { get { return !string.IsNullOrWhiteSpace(ToggleA) && !string.IsNullOrWhiteSpace(ToggleB); } }

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (Match == null) Match = new List<string>();
            if (string.IsNullOrEmpty(Kind)) Kind = KindApps;
        }

        // Complète une configuration d'une version précédente avec les nouveautés des sources par défaut
        // (entrées Elgato, bascule Music), sans toucher à ce que l'utilisateur a déjà réglé.
        public static void AddMissingDefaults(List<SourceConfig> sources)
        {
            foreach (SourceConfig def in Defaults())
            {
                SourceConfig existing = sources.FirstOrDefault(s => string.Equals(s.Name, def.Name, StringComparison.OrdinalIgnoreCase));
                if (existing == null)
                    continue;
                if (existing.CaptureMatch == null)
                    existing.CaptureMatch = def.CaptureMatch;
                if (existing.ToggleA == null && existing.ToggleB == null)
                {
                    existing.ToggleA = def.ToggleA;
                    existing.ToggleB = def.ToggleB;
                }
                if (existing.GoXlrChannel == null) // configuration d'avant la 0.7
                    existing.GoXlrChannel = def.GoXlrChannel;
                if (existing.AutoRules == null) // configuration d'avant la 0.6
                {
                    existing.AutoRules = def.AutoRules;
                    existing.Follow = def.Follow;
                }
            }
            // Source "Système" (0.8) : ajoutée aux configurations existantes, juste avant "Navigateur".
            if (!sources.Any(s => s.IsSystem))
            {
                SourceConfig system = Defaults().First(s => s.IsSystem);
                if (sources.Any(s => string.Equals(s.Name, system.Name, StringComparison.OrdinalIgnoreCase)))
                    system.Name = system.Name + " (Windows)"; // une source perso porte déjà ce nom
                int browser = sources.FindIndex(s => string.Equals(s.Name, "Navigateur", StringComparison.OrdinalIgnoreCase));
                if (browser >= 0)
                    sources.Insert(browser, system);
                else
                    sources.Add(system);
            }
            foreach (SourceConfig s in sources)
            {
                if (s.CaptureMatch == null)
                    s.CaptureMatch = new List<string>();
                if (s.AutoRules == null)
                    s.AutoRules = new List<string>();
                if (s.GoXlrChannel == null)
                    s.GoXlrChannel = "System"; // source créée pour une appli : comme les autres applis
            }
        }

        public static List<SourceConfig> Defaults()
        {
            return new List<SourceConfig>
            {
                new SourceConfig { Name = "Jeux", Kind = KindGames, Match = new List<string>(), Follow = true, AutoRules = new List<string>(), GoXlrChannel = "Game" },
                new SourceConfig
                {
                    Name = "Elgato 4K", Kind = KindApps,
                    Match = new List<string> { "*4K Capture Utility*.exe", "4KCaptureUtility*.exe", "Elgato*Capture*.exe" },
                    // Son de la carte d'acquisition joué par "Écouter ce périphérique" (apparaît sous svchost.exe).
                    CaptureMatch = new List<string> { "*4K S*", "Elgato 4K*", "*Game Capture*", "*4K Capture*" },
                    // GoXLR : la console va sur le canal Game ; ailleurs (G560...), sur la sortie Windows.
                    Follow = true,
                    AutoRules = new List<string> { "*TC-HELICON* => Game (*TC-HELICON*)" },
                    GoXlrChannel = "Game"
                },
                new SourceConfig
                {
                    Name = "Music", Kind = KindApps,
                    Match = new List<string>
                    {
                        "Spotify.exe", "Deezer.exe", "TIDAL.exe", "AppleMusic.exe", "iTunes.exe", "Amazon Music.exe",
                        "Qobuz.exe", "YouTube Music*.exe", "foobar2000.exe", "MusicBee.exe", "AIMP.exe"
                    },
                    // Touche Stream Deck : canal Music de la GoXLR <-> enceintes G560.
                    ToggleA = "Music (*TC-HELICON*)",
                    ToggleB = "*G560*",
                    Follow = true,
                    AutoRules = new List<string> { "*TC-HELICON* => Music (*TC-HELICON*)" },
                    GoXlrChannel = "Music"
                },
                new SourceConfig
                {
                    Name = "Discord", Kind = KindApps,
                    Match = new List<string> { "Discord.exe", "DiscordPTB.exe", "DiscordCanary.exe" },
                    // Sortie seulement : le micro de Discord n'est jamais modifié.
                    Follow = true,
                    AutoRules = new List<string> { "*TC-HELICON* => Chat (*TC-HELICON*)" },
                    GoXlrChannel = "Chat"
                },
                new SourceConfig
                {
                    // Son de Windows : programmes du système qui jouent du son, plus la session partagée
                    // "Sons système" (surveillée : Windows ne permet pas de la déplacer seule).
                    Name = SystemSourceName, Kind = KindSystem,
                    Match = new List<string>
                    {
                        "explorer.exe", "ShellExperienceHost.exe", "ShellHost.exe", "StartMenuExperienceHost.exe",
                        "SystemSettings.exe", "SearchHost.exe", "SearchApp.exe"
                    },
                    // GoXLR : le son de Windows va sur le canal System ; ailleurs (G560...), sur la sortie Windows.
                    Follow = true,
                    AutoRules = new List<string> { "*TC-HELICON* => System (*TC-HELICON*)" },
                    GoXlrChannel = "System"
                },
                new SourceConfig
                {
                    Name = "Navigateur", Kind = KindApps,
                    Match = new List<string> { "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "brave.exe", "vivaldi.exe", "Arc.exe", "zen.exe" },
                    Follow = false,
                    AutoRules = new List<string>(),
                    GoXlrChannel = "System"
                }
            };
        }
    }

    internal sealed class SourceMatcher
    {
        public SourceConfig Config;
        public List<DestinationRule> Rules = new List<DestinationRule>();
        private readonly List<Regex> capturePatterns = new List<Regex>();
        private readonly HashSet<string> exactPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<Regex> namePatterns = new List<Regex>();
        private readonly List<Regex> pathPatterns = new List<Regex>();

        public static List<SourceMatcher> Build(IEnumerable<SourceConfig> sources)
        {
            var result = new List<SourceMatcher>();
            foreach (SourceConfig source in sources ?? Enumerable.Empty<SourceConfig>())
            {
                var matcher = new SourceMatcher { Config = source, Rules = DestinationRule.Parse(source.AutoRules) };
                foreach (string raw in source.Match)
                {
                    if (string.IsNullOrWhiteSpace(raw))
                        continue;
                    string entry = raw.Trim().Replace('/', '\\');
                    bool hasPath = entry.IndexOf('\\') >= 0;
                    bool hasWildcard = entry.IndexOfAny(new[] { '*', '?' }) >= 0;
                    if (hasPath && !hasWildcard)
                        matcher.exactPaths.Add(entry);
                    else if (hasPath)
                        matcher.pathPatterns.Add(Glob.ToRegex(entry));
                    else
                        matcher.namePatterns.Add(Glob.ToRegex(entry));
                }
                foreach (string pattern in source.CaptureMatch ?? new List<string>())
                {
                    if (!string.IsNullOrWhiteSpace(pattern))
                        matcher.capturePatterns.Add(Glob.ToRegex(pattern));
                }
                result.Add(matcher);
            }
            return result;
        }

        public bool Matches(string exePath)
        {
            if (string.IsNullOrEmpty(exePath))
                return false;
            if (exactPaths.Contains(exePath))
                return true;
            string fileName = System.IO.Path.GetFileName(exePath);
            return namePatterns.Any(r => r.IsMatch(fileName)) || pathPatterns.Any(r => r.IsMatch(exePath));
        }

        // Entrée dont l'écoute appartient à cette source (jamais un micro).
        public bool MatchesCapture(AudioDeviceInfo capture)
        {
            return !capture.IsMicrophone && capturePatterns.Any(r => r.IsMatch(capture.Name));
        }

        // Sortie choisie si elle est active : par identifiant, sinon par nom affiché.
        public AudioDeviceInfo ResolveDevice(List<AudioDeviceInfo> active)
        {
            AudioDeviceInfo byId = active.FirstOrDefault(d => string.Equals(d.Id, Config.DeviceId, StringComparison.OrdinalIgnoreCase));
            if (byId != null)
                return byId;
            return string.IsNullOrEmpty(Config.DeviceName)
                ? null
                : active.FirstOrDefault(d => string.Equals(d.Name, Config.DeviceName, StringComparison.OrdinalIgnoreCase));
        }
    }

    // Ligne de l'onglet "Sources audio".
    internal sealed class SourceRow
    {
        public const string AppKeyPrefix = "app:";

        public string Key;          // nom de la source, ou "app:<chemin>" pour une application sans source
        public string Name;
        public bool IsGames;
        public bool IsSystem;
        public bool IsCustom;
        public string Path;         // pour une application sans source
        public bool Manual;
        public bool Follow;         // mode Automatique (suit la sortie Windows) ; sinon Non géré
        public string DeviceName;   // sortie choisie (mode Manuel)
        public bool DeviceAvailable;
        public string AutoText;     // ce que fait le mode Automatique pour cette source
        public string Apps;
        public string Status;
        public RowLevel Level;
        public List<ListenInfo> Listens = new List<ListenInfo>();
        public bool HasToggle;
        public string GoXlrChannel;
    }

    // Entrée écoutée par une source ("Écouter ce périphérique").
    internal sealed class ListenInfo
    {
        public string CaptureId;
        public string Name;
        public bool Enabled;
    }

    // Réglage "Lire sur ce périphérique" d'une entrée avant que l'application ne le change.
    [DataContract]
    internal sealed class OriginalListen
    {
        [DataMember] public string CaptureId;
        [DataMember] public string OriginalTargetId; // null = sortie par défaut de Windows
        [DataMember] public string RecordedUtc;
    }
}
