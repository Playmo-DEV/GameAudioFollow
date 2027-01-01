using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using GameAudioFollow.Audio;

namespace GameAudioFollow.Core
{
    internal static class Glob
    {
        // Motif simple, insensible à la casse : * = n'importe quelle suite, ? = un caractère.
        public static Regex ToRegex(string pattern)
        {
            string regex = "^" + Regex.Escape(pattern.Trim()).Replace(@"\*", ".*").Replace(@"\?", ".") + "$";
            return new Regex(regex, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        }
    }

    // Une ligne "motif de la sortie Windows => motif de la sortie des jeux".
    // Ex. : "*TC-HELICON* => Game (*TC-HELICON*)"
    //   Windows sur n'importe quelle sortie GoXLR (System, Chat...) -> jeux sur "Game (TC-HELICON GoXLR)".
    // Sans règle correspondante, les jeux vont sur la sortie Windows elle-même (ex. G560).
    internal sealed class DestinationRule
    {
        public const string Separator = "=>";

        public string Text;
        public Regex When;
        public Regex Target;

        public static List<DestinationRule> Parse(IEnumerable<string> lines)
        {
            var rules = new List<DestinationRule>();
            foreach (string raw in lines ?? Enumerable.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                int sep = raw.IndexOf(Separator, StringComparison.Ordinal);
                string when = sep < 0 ? "" : raw.Substring(0, sep).Trim();
                string target = sep < 0 ? "" : raw.Substring(sep + Separator.Length).Trim();
                if (when.Length == 0 || target.Length == 0)
                {
                    Logger.Write("Règle de destination ignorée (format attendu « sortie Windows => sortie des jeux ») : " + raw);
                    continue;
                }
                rules.Add(new DestinationRule { Text = when + " " + Separator + " " + target, When = Glob.ToRegex(when), Target = Glob.ToRegex(target) });
            }
            return rules;
        }
    }

    internal sealed class Destination
    {
        public string DeviceId;   // null = pas de destination (aucune sortie Windows active)
        public string Note;       // explication affichée / journalisée
        public bool Warning;      // règle trouvée mais sortie cible absente
    }

    internal static class DestinationResolver
    {
        // defaultId doit être une sortie ACTIVE (sinon passer null).
        public static Destination Resolve(List<DestinationRule> rules, string defaultId, List<AudioDeviceInfo> active)
        {
            if (defaultId == null)
                return new Destination { Note = "aucune sortie Windows active" };
            AudioDeviceInfo defaultDevice = active.FirstOrDefault(d => string.Equals(d.Id, defaultId, StringComparison.OrdinalIgnoreCase));
            string defaultName = defaultDevice != null ? defaultDevice.Name : "";
            foreach (DestinationRule rule in rules)
            {
                if (!rule.When.IsMatch(defaultName))
                    continue;
                AudioDeviceInfo match = active.FirstOrDefault(d => rule.Target.IsMatch(d.Name));
                if (match != null)
                    return new Destination { DeviceId = match.Id, Note = "règle « " + rule.Text + " »" };
                return new Destination
                {
                    DeviceId = defaultId,
                    Warning = true,
                    Note = "règle « " + rule.Text + " » : aucune sortie active ne correspond à la cible, jeux envoyés sur la sortie Windows"
                };
            }
            return new Destination { DeviceId = defaultId, Note = "aucune règle : les jeux suivent la sortie Windows" };
        }
    }
}
