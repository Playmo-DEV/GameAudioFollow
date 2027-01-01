using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using GameAudioFollow.Core;
using Microsoft.Win32;

namespace GameAudioFollow.Games
{
    internal enum GameSource { None, Manual, Rule, Steam, Epic, Gog, CustomFolder }

    internal struct Classification
    {
        public GameSource Source;
        public bool Excluded;

        public bool IsGame { get { return Source != GameSource.None && !Excluded; } }
    }

    internal sealed class LibraryRoot
    {
        public string Path;
        public GameSource Source;
    }

    // Un processus n'est JAMAIS considéré comme un jeu juste parce que c'est un .exe.
    // Ordre de priorité :
    //   1. chemin exact exclu manuellement      -> exclu
    //   2. chemin exact ajouté manuellement     -> jeu (Manual)
    //   3. motif de la liste d'exclusion        -> exclu
    //   4. motif / nom de la liste autorisée    -> jeu (Rule)
    //   5. exe situé dans une bibliothèque Steam / Epic / GOG / dossier perso -> jeu
    //   6. sinon                                -> pas un jeu
    internal sealed class GameDetector
    {
        private sealed class Pattern
        {
            public Regex Regex;
            public bool MatchFullPath;
        }

        private List<LibraryRoot> roots = new List<LibraryRoot>();
        private HashSet<string> exactAllow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> exactBlock = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private List<Pattern> allowPatterns = new List<Pattern>();
        private List<Pattern> blockPatterns = new List<Pattern>();

        public IList<LibraryRoot> Roots { get { return roots.AsReadOnly(); } }

        public void Reload(AppConfig config)
        {
            // Listes remplies avant d'être publiées : le pont des volumes classe aussi depuis son propre fil.
            var allow = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var block = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            allowPatterns = BuildPatterns(config.Allowlist, allow);
            blockPatterns = BuildPatterns(config.Blocklist, block);
            exactAllow = allow;
            exactBlock = block;
            roots = DiscoverRoots(config);
        }

        public Classification Classify(string exePath)
        {
            var result = new Classification();
            if (string.IsNullOrEmpty(exePath))
                return result;
            string fileName = Path.GetFileName(exePath);

            if (exactBlock.Contains(exePath))
            {
                result.Source = LibrarySource(exePath);
                result.Excluded = true;
                return result;
            }
            if (exactAllow.Contains(exePath))
            {
                result.Source = GameSource.Manual;
                return result;
            }
            bool allowedByRule = Matches(allowPatterns, exePath, fileName);
            if (Matches(blockPatterns, exePath, fileName))
            {
                result.Source = allowedByRule ? GameSource.Rule : LibrarySource(exePath);
                result.Excluded = true;
                return result;
            }
            result.Source = allowedByRule ? GameSource.Rule : LibrarySource(exePath);
            return result;
        }

        public static bool IsExactPathEntry(string entry)
        {
            return entry.IndexOf('\\') >= 0 && entry.IndexOfAny(new[] { '*', '?' }) < 0;
        }

        private GameSource LibrarySource(string exePath)
        {
            foreach (LibraryRoot root in roots)
            {
                if (exePath.StartsWith(root.Path, StringComparison.OrdinalIgnoreCase))
                    return root.Source;
            }
            return GameSource.None;
        }

        private static bool Matches(List<Pattern> patterns, string fullPath, string fileName)
        {
            foreach (Pattern pattern in patterns)
            {
                if (pattern.Regex.IsMatch(pattern.MatchFullPath ? fullPath : fileName))
                    return true;
            }
            return false;
        }

        private static List<Pattern> BuildPatterns(IEnumerable<string> entries, HashSet<string> exact)
        {
            var patterns = new List<Pattern>();
            foreach (string raw in entries ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                string entry = raw.Trim().Replace('/', '\\');
                if (IsExactPathEntry(entry))
                {
                    exact.Add(entry);
                    continue;
                }
                string regex = "^" + Regex.Escape(entry).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
                patterns.Add(new Pattern
                {
                    Regex = new Regex(regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                    MatchFullPath = entry.IndexOf('\\') >= 0
                });
            }
            return patterns;
        }

        // ---------- Découverte des bibliothèques ----------

        private static List<LibraryRoot> DiscoverRoots(AppConfig config)
        {
            var found = new List<LibraryRoot>();
            if (config.DetectSteam)
                foreach (string path in FindSteamLibraries()) Add(found, path, GameSource.Steam);
            if (config.DetectEpic)
                foreach (string path in FindEpicInstalls()) Add(found, path, GameSource.Epic);
            if (config.DetectGog)
                foreach (string path in FindGogInstalls()) Add(found, path, GameSource.Gog);
            foreach (string path in config.CustomFolders ?? new List<string>())
                Add(found, path, GameSource.CustomFolder);
            return found;
        }

        private static void Add(List<LibraryRoot> list, string path, GameSource source)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            try
            {
                string full = Path.GetFullPath(path.Trim().Replace('/', '\\')).TrimEnd('\\') + "\\";
                // Un lecteur entier ("C:\") comme bibliothèque ferait de chaque exe un "jeu" : refusé.
                if (full.Length <= 3 || !Directory.Exists(full))
                    return;
                if (list.Any(r => string.Equals(r.Path, full, StringComparison.OrdinalIgnoreCase)))
                    return;
                list.Add(new LibraryRoot { Path = full, Source = source });
            }
            catch (Exception)
            {
                // Chemin invalide dans la config : ignoré.
            }
        }

        private static IEnumerable<string> FindSteamLibraries()
        {
            var results = new List<string>();
            string steamPath = ReadRegistry(Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath")
                               ?? ReadRegistry(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath");
            if (string.IsNullOrEmpty(steamPath))
                return results;
            steamPath = steamPath.Replace('/', '\\');
            var libraries = new List<string> { steamPath };
            foreach (string vdf in new[]
            {
                Path.Combine(steamPath, @"steamapps\libraryfolders.vdf"),
                Path.Combine(steamPath, @"config\libraryfolders.vdf")
            })
            {
                try
                {
                    if (!File.Exists(vdf))
                        continue;
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s*\"([^\"]+)\""))
                        libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
                }
                catch (Exception ex)
                {
                    Logger.Write("Lecture de " + vdf + " impossible : " + ex.Message);
                }
            }
            foreach (string library in libraries)
                results.Add(Path.Combine(library, @"steamapps\common"));
            return results;
        }

        private static IEnumerable<string> FindEpicInstalls()
        {
            var results = new List<string>();
            string manifests = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(manifests))
                return results;
            foreach (string item in Directory.GetFiles(manifests, "*.item"))
            {
                try
                {
                    Match m = Regex.Match(File.ReadAllText(item), "\"InstallLocation\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                    if (m.Success)
                        results.Add(Regex.Unescape(m.Groups[1].Value));
                }
                catch (Exception ex)
                {
                    Logger.Write("Manifeste Epic illisible " + item + " : " + ex.Message);
                }
            }
            return results;
        }

        private static IEnumerable<string> FindGogInstalls()
        {
            var results = new List<string>();
            try
            {
                using (RegistryKey games = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\GOG.com\Games"))
                {
                    if (games == null)
                        return results;
                    foreach (string name in games.GetSubKeyNames())
                    {
                        using (RegistryKey game = games.OpenSubKey(name))
                        {
                            string path = game == null ? null : game.GetValue("path") as string;
                            if (!string.IsNullOrEmpty(path))
                                results.Add(path);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Write("Lecture du registre GOG impossible : " + ex.Message);
            }
            return results;
        }

        private static string ReadRegistry(RegistryKey hive, string subKey, string valueName)
        {
            try
            {
                using (RegistryKey key = hive.OpenSubKey(subKey))
                    return key == null ? null : key.GetValue(valueName) as string;
            }
            catch (Exception)
            {
                return null;
            }
        }

        public static string SourceLabel(GameSource source)
        {
            switch (source)
            {
                case GameSource.Manual: return "Sélection manuelle";
                case GameSource.Rule: return "Liste autorisée";
                case GameSource.Steam: return "Bibliothèque Steam";
                case GameSource.Epic: return "Epic Games";
                case GameSource.Gog: return "GOG";
                case GameSource.CustomFolder: return "Dossier de jeux";
                default: return "—";
            }
        }
    }
}
