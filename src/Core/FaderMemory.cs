using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.Serialization;
using GameAudioFollow.GoXlr;

namespace GameAudioFollow.Core
{
    // Position mémorisée d'un canal GoXLR (0-255).
    [DataContract]
    internal sealed class ChannelLevel
    {
        [DataMember] public string Channel;
        [DataMember] public int Volume;
    }

    // Positions des potards pour une sortie Windows (ex. « GoXLR » = casque, ou « G560 » = enceintes).
    [DataContract]
    internal sealed class FaderPreset
    {
        [DataMember] public string OutputKey;   // "goxlr" pour toutes les sorties de la GoXLR, sinon l'id Windows
        [DataMember] public string OutputName;  // affichage / journal
        [DataMember] public List<ChannelLevel> Levels = new List<ChannelLevel>();

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (Levels == null) Levels = new List<ChannelLevel>();
        }
    }

    [DataContract]
    internal sealed class FaderMemoryState
    {
        [DataMember] public List<FaderPreset> Presets = new List<FaderPreset>();

        [OnDeserialized]
        private void OnDeserialized(StreamingContext context)
        {
            if (Presets == null) Presets = new List<FaderPreset>();
            Presets.RemoveAll(p => p == null || string.IsNullOrEmpty(p.OutputKey));
        }
    }

    // Mémoire des potards par sortie Windows : tant qu'une sortie est la sortie par défaut, la position des
    // canaux placés sur les potards (A à D) est retenue pour elle. Quand la sortie par défaut change (stable
    // depuis StableDelay), les volumes retenus pour la nouvelle sortie sont renvoyés à GoXLR Utility (SetVolume ;
    // les potards motorisés de la GoXLR suivent). Logique pure : pas d'accès à Windows ni à GoXLR Utility ici,
    // l'appelant (VolumeBridge) fournit la sortie et l'état, et envoie les commandes renvoyées.
    internal sealed class FaderMemory
    {
        public const string GoXlrKey = "goxlr";
        public static readonly TimeSpan StableDelay = TimeSpan.FromMilliseconds(800);
        public static readonly TimeSpan PendingTimeout = TimeSpan.FromSeconds(3);
        private const int Tolerance = 1;

        private readonly FaderMemoryState state;
        private string currentKey;        // sortie dont on retient les potards
        private string candidateKey;      // nouvelle sortie vue, pas encore stable
        private DateTime candidateSince;
        private Dictionary<string, int> pending; // volumes envoyés, pas encore relus
        private DateTime pendingUntil;

        public bool Dirty { get; set; }
        public FaderMemoryState State { get { return state; } }

        public FaderMemory(FaderMemoryState state)
        {
            this.state = state ?? new FaderMemoryState();
        }

        public FaderPreset Find(string key)
        {
            return state.Presets.FirstOrDefault(p => string.Equals(p.OutputKey, key, StringComparison.OrdinalIgnoreCase));
        }

        // Observe la sortie par défaut et l'état de la GoXLR. Renvoie les volumes à envoyer (canal -> 0-255),
        // ou null s'il n'y a rien à faire. message : ligne de journal (ou null).
        public Dictionary<string, int> Observe(string outputKey, string outputName, GoXlrState gox, DateTime now, out string message)
        {
            message = null;
            if (gox == null || !gox.Connected || string.IsNullOrEmpty(outputKey))
                return null;

            if (currentKey == null)
            {
                // Démarrage : la position actuelle devient celle de cette sortie (rien n'est envoyé).
                currentKey = outputKey;
                candidateKey = null;
                Record(outputKey, outputName, gox);
                return null;
            }

            if (!string.Equals(outputKey, currentKey, StringComparison.OrdinalIgnoreCase))
            {
                // Sortie différente : on attend qu'elle soit stable (pas un simple à-coup de Windows), sans rien
                // retenir entre-temps.
                if (!string.Equals(outputKey, candidateKey, StringComparison.OrdinalIgnoreCase))
                {
                    candidateKey = outputKey;
                    candidateSince = now;
                    return null;
                }
                if (now - candidateSince < StableDelay)
                    return null;

                currentKey = outputKey;
                candidateKey = null;
                pending = null;
                FaderPreset preset = Find(outputKey);
                if (preset == null)
                {
                    Record(outputKey, outputName, gox);
                    message = "Potards : première fois sur « " + outputName + " », position actuelle retenue.";
                    return null;
                }
                var send = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (string channel in FaderChannels(gox))
                {
                    ChannelLevel saved = preset.Levels.FirstOrDefault(l => string.Equals(l.Channel, channel, StringComparison.OrdinalIgnoreCase));
                    int current;
                    if (saved != null && gox.Volumes.TryGetValue(channel, out current) && Math.Abs(current - saved.Volume) > Tolerance)
                        send[channel] = saved.Volume;
                }
                if (preset.OutputName != outputName && outputName != null)
                {
                    preset.OutputName = outputName;
                    Dirty = true;
                }
                if (send.Count == 0)
                    return null;
                pending = send;
                pendingUntil = now + PendingTimeout;
                message = "Potards remis comme sur « " + outputName + " » : " +
                          string.Join(", ", send.Select(kv => kv.Key + " " + (kv.Value * 100 / 255) + " %"));
                return send;
            }

            candidateKey = null;
            if (pending != null)
            {
                // Tant que la GoXLR n'a pas pris les volumes envoyés, on ne retient rien (sinon l'ancienne
                // position écraserait la mémoire de la nouvelle sortie).
                bool reached = pending.All(kv =>
                {
                    int v;
                    return gox.Volumes.TryGetValue(kv.Key, out v) && Math.Abs(v - kv.Value) <= Tolerance;
                });
                if (!reached && now < pendingUntil)
                    return null;
                pending = null;
            }
            Record(outputKey, outputName, gox);
            return null;
        }

        // Canaux placés sur un potard physique (A à D).
        private static IEnumerable<string> FaderChannels(GoXlrState gox)
        {
            return gox.Faders.Where(f => !string.IsNullOrEmpty(f.Channel)).Select(f => f.Channel).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        private void Record(string key, string name, GoXlrState gox)
        {
            FaderPreset preset = Find(key);
            if (preset == null)
            {
                preset = new FaderPreset { OutputKey = key, OutputName = name };
                state.Presets.Add(preset);
                Dirty = true;
            }
            foreach (string channel in FaderChannels(gox))
            {
                int volume;
                if (!gox.Volumes.TryGetValue(channel, out volume))
                    continue;
                ChannelLevel level = preset.Levels.FirstOrDefault(l => string.Equals(l.Channel, channel, StringComparison.OrdinalIgnoreCase));
                if (level == null)
                {
                    preset.Levels.Add(new ChannelLevel { Channel = channel, Volume = volume });
                    Dirty = true;
                }
                else if (level.Volume != volume)
                {
                    level.Volume = volume;
                    Dirty = true;
                }
            }
        }
    }
}
