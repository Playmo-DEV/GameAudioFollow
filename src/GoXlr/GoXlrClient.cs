using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace GameAudioFollow.GoXlr
{
    // Un potard physique (A à D) : canal affecté, volume de ce canal et sourdine.
    internal sealed class GoXlrFader
    {
        public string Name;       // A, B, C, D
        public string Channel;    // Game, Music, Chat, System...
        public int Volume;        // 0-255
        public string MuteState;  // Unmuted, MutedToX, MutedToAll
        public string MuteType;   // All, ToStream, ToVoiceChat, ToPhones, ToLineOut

        public bool IsMuted { get { return MuteState == "MutedToAll" || MuteState == "MutedToX"; } }
    }

    // État de la GoXLR tel que GoXLR Utility le publie : volume de chaque canal (0-255, piloté par les
    // potards physiques), sourdine des canaux placés sur un potard, profil, matrice de routage.
    internal sealed class GoXlrState
    {
        public static readonly string[] Channels = { "Game", "Music", "Chat", "System", "Console", "LineIn", "Sample" };

        public bool Connected;
        public string Error;
        public string Serial;
        public Dictionary<string, int> Volumes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> FaderOf = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> Muted = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public List<GoXlrFader> Faders = new List<GoXlrFader>();
        public string Profile;
        public List<string> Profiles = new List<string>();
        // Matrice de routage : Router[entrée][sortie] = actif (ex. Router["Music"]["LineOut"]).
        public Dictionary<string, Dictionary<string, bool>> Router =
            new Dictionary<string, Dictionary<string, bool>>(StringComparer.OrdinalIgnoreCase);
        // Submix (GoXLR Full) : volume du mix B de chaque entrée, lien A ↔ B, mix (A ou B) de chaque sortie.
        public bool SubmixEnabled;
        // Bouton FX (effets de voix) : null si GoXLR Utility ne le publie pas.
        public bool? FxEnabled;
        public Dictionary<string, int> SubVolumes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, bool> SubLinked = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> SubOutputs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public bool? Route(string input, string output)
        {
            Dictionary<string, bool> outputs;
            bool on;
            if (Router.TryGetValue(input, out outputs) && outputs.TryGetValue(output, out on))
                return on;
            return null;
        }

        // Clé d'affichage : change aussi quand le profil ou une route change.
        public string DisplayKey
        {
            get
            {
                if (!Connected)
                    return Key;
                return Key + "|" + Profile + "|" + string.Join(",", Profiles) + "|" +
                       string.Join(";", Router.OrderBy(r => r.Key).Select(r => r.Key + ":" +
                           string.Join(",", r.Value.OrderBy(o => o.Key).Select(o => o.Key + "=" + o.Value)))) + "|" +
                       string.Join(";", Faders.Select(f => f.Name + f.Channel + f.MuteState)) + "|" + SubmixEnabled + ":" +
                       string.Join(";", SubVolumes.OrderBy(v => v.Key).Select(v => v.Key + "=" + v.Value)) + ";" +
                       string.Join(";", SubLinked.OrderBy(v => v.Key).Select(v => v.Key + "=" + v.Value)) + ";" +
                       string.Join(";", SubOutputs.OrderBy(v => v.Key).Select(v => v.Key + "=" + v.Value));
            }
        }

        public bool IsMuted(string channel)
        {
            bool muted;
            return Muted.TryGetValue(channel, out muted) && muted;
        }

        // Clé de comparaison : change dès qu'un potard bouge ou qu'une sourdine change.
        public string Key
        {
            get
            {
                return Connected
                    ? string.Join(";", Volumes.OrderBy(v => v.Key).Select(v => v.Key + "=" + v.Value)) + "|" +
                      string.Join(";", Muted.OrderBy(m => m.Key).Select(m => m.Key + "=" + m.Value))
                    : "deconnecte:" + Error;
            }
        }

        public string Describe()
        {
            if (!Connected)
                return Error;
            var parts = new List<string>();
            foreach (string channel in Channels)
            {
                int volume;
                if (!Volumes.TryGetValue(channel, out volume))
                    continue;
                string fader;
                bool onFader = FaderOf.TryGetValue(channel, out fader);
                if (!onFader && channel != "System")
                    continue; // on n'affiche que les canaux utiles
                parts.Add(channel + (onFader ? " (potard " + fader + ")" : "") + " " + (volume * 100 / 255) + " %" +
                          (IsMuted(channel) ? " [muet]" : ""));
            }
            return "GoXLR " + Serial + " : " + string.Join(" · ", parts);
        }
    }

    // Client du canal nommé de GoXLR Utility ("@goxlr.socket", toujours présent sous Windows).
    // Trame : [longueur en entier 32 bits big-endian][message JSON]. Le pont des volumes n'envoie que
    // "GetStatus". Les commandes (route, profil, sourdine, volume) ne partent que sur une action explicite
    // de l'utilisateur (page GoXLR ou Stream Deck), via Send : voir GoXlrControl.
    internal sealed class GoXlrConnection : IDisposable
    {
        public const string PipeName = "@goxlr.socket";
        private static readonly byte[] GetStatusRequest = Encoding.UTF8.GetBytes("\"GetStatus\"");

        private NamedPipeClientStream pipe;

        public string LastRawJson { get; private set; }

        private void EnsureConnected()
        {
            if (pipe == null || !pipe.IsConnected)
            {
                Close();
                pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut);
                pipe.Connect(500);
            }
        }

        // Envoie une requête JSON déjà construite (voir GoXlrControl) et renvoie la réponse brute.
        // Lève une exception si GoXLR Utility est injoignable.
        public string Send(string requestJson)
        {
            try
            {
                EnsureConnected();
                WriteFrame(pipe, Encoding.UTF8.GetBytes(requestJson));
                return Encoding.UTF8.GetString(ReadFrame(pipe));
            }
            catch (Exception)
            {
                Close();
                throw;
            }
        }

        public GoXlrState Poll()
        {
            try
            {
                EnsureConnected();
                WriteFrame(pipe, GetStatusRequest);
                string json = Encoding.UTF8.GetString(ReadFrame(pipe));
                LastRawJson = json;
                return Parse(json);
            }
            catch (TimeoutException)
            {
                Close();
                return new GoXlrState { Error = OfficialAppRunning()
                    ? "GoXLR Utility introuvable : c'est l'application officielle GoXLR qui tourne, elle ne permet pas de lire les potards (installer GoXLR Utility)"
                    : "GoXLR Utility introuvable : est-il lancé ?" };
            }
            catch (Exception ex)
            {
                Close();
                return new GoXlrState { Error = "GoXLR Utility : " + ex.Message };
            }
        }

        // L'application officielle TC-Helicon ("GoXLR App.exe") n'expose pas l'état des potards.
        public static bool OfficialAppRunning()
        {
            System.Diagnostics.Process[] official = System.Diagnostics.Process.GetProcessesByName("GoXLR App");
            foreach (System.Diagnostics.Process p in official)
                p.Dispose();
            return official.Length > 0;
        }

        private static void WriteFrame(Stream stream, byte[] payload)
        {
            byte[] length = BitConverter.GetBytes((uint)payload.Length);
            if (BitConverter.IsLittleEndian)
                Array.Reverse(length);
            stream.Write(length, 0, 4);
            stream.Write(payload, 0, payload.Length);
            stream.Flush();
        }

        private static byte[] ReadFrame(Stream stream)
        {
            byte[] header = ReadExactly(stream, 4);
            if (BitConverter.IsLittleEndian)
                Array.Reverse(header);
            uint length = BitConverter.ToUInt32(header, 0);
            if (length > 64 * 1024 * 1024)
                throw new InvalidDataException("réponse trop grande (" + length + " octets)");
            return ReadExactly(stream, (int)length);
        }

        private static byte[] ReadExactly(Stream stream, int count)
        {
            var buffer = new byte[count];
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buffer, read, count - read);
                if (n <= 0)
                    throw new EndOfStreamException("GoXLR Utility a fermé la connexion");
                read += n;
            }
            return buffer;
        }

        // Réponse : {"Status": {"mixers": {"<numéro de série>": {"levels": {"volumes": {"Game": 0-255, ...}},
        //                                                       "fader_status": {"A": {"channel", "mute_type", "mute_state"}, ...}}}}}
        public static GoXlrState Parse(string json)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = int.MaxValue, RecursionLimit = 512 };
            var root = serializer.DeserializeObject(json) as Dictionary<string, object>;
            Dictionary<string, object> status = Child(root, "Status") ?? root;
            Dictionary<string, object> mixers = Child(status, "mixers");
            if (mixers == null || mixers.Count == 0)
            {
                string error = root != null && root.ContainsKey("Error") ? Convert.ToString(root["Error"]) : null;
                return new GoXlrState { Error = error != null ? "GoXLR Utility : " + error : "GoXLR Utility ne voit aucune GoXLR branchée" };
            }
            KeyValuePair<string, object> mixer = mixers.First();
            var device = mixer.Value as Dictionary<string, object>;
            var state = new GoXlrState { Connected = true, Serial = mixer.Key };

            Dictionary<string, object> volumes = Child(Child(device, "levels"), "volumes");
            if (volumes == null)
                return new GoXlrState { Error = "Réponse de GoXLR Utility inattendue (volumes absents) : envoyez le rapport de diagnostic" };
            foreach (KeyValuePair<string, object> v in volumes)
                state.Volumes[v.Key] = Math.Max(0, Math.Min(255, Convert.ToInt32(v.Value)));

            Dictionary<string, object> effects = Child(device, "effects");
            object fx;
            if (effects != null && effects.TryGetValue("is_enabled", out fx) && fx is bool)
                state.FxEnabled = (bool)fx;

            // levels.submix : null quand le submix est désactivé (ou absent sur la GoXLR Mini).
            Dictionary<string, object> submix = Child(Child(device, "levels"), "submix");
            if (submix != null)
            {
                state.SubmixEnabled = true;
                Dictionary<string, object> subInputs = Child(submix, "inputs");
                if (subInputs != null)
                    foreach (KeyValuePair<string, object> input in subInputs)
                    {
                        var entry = input.Value as Dictionary<string, object>;
                        if (entry == null)
                            continue;
                        object value;
                        if (entry.TryGetValue("volume", out value) && value != null)
                            state.SubVolumes[input.Key] = Math.Max(0, Math.Min(255, Convert.ToInt32(value)));
                        if (entry.TryGetValue("linked", out value) && value is bool)
                            state.SubLinked[input.Key] = (bool)value;
                    }
                Dictionary<string, object> subOutputs = Child(submix, "outputs");
                if (subOutputs != null)
                    foreach (KeyValuePair<string, object> output in subOutputs)
                        state.SubOutputs[output.Key] = Convert.ToString(output.Value);
            }

            Dictionary<string, object> faders = Child(device, "fader_status");
            if (faders != null)
            {
                foreach (KeyValuePair<string, object> f in faders)
                {
                    var fader = f.Value as Dictionary<string, object>;
                    if (fader == null || !fader.ContainsKey("channel"))
                        continue;
                    string channel = Convert.ToString(fader["channel"]);
                    string muteState = fader.ContainsKey("mute_state") ? Convert.ToString(fader["mute_state"]) : "Unmuted";
                    string muteType = fader.ContainsKey("mute_type") ? Convert.ToString(fader["mute_type"]) : "All";
                    state.FaderOf[channel] = f.Key;
                    int faderVolume;
                    state.Volumes.TryGetValue(channel, out faderVolume);
                    state.Faders.Add(new GoXlrFader { Name = f.Key, Channel = channel, Volume = faderVolume, MuteState = muteState, MuteType = muteType });
                    // Muet pour nous (sortie locale : casque, Line Out, enceintes) : "muet partout", ou "muet vers X"
                    // quand X est tout / le casque / la Line Out. "Muet vers le stream" ne coupe pas le son local.
                    state.Muted[channel] = muteState == "MutedToAll" ||
                                           (muteState == "MutedToX" && (muteType == "All" || muteType == "ToPhones" || muteType == "ToLineOut"));
                }
            }
            state.Faders.Sort((a, b) => string.CompareOrdinal(a.Name, b.Name));

            object profileName;
            if (device != null && device.TryGetValue("profile_name", out profileName) && profileName != null)
                state.Profile = Convert.ToString(profileName);
            // Liste des profils : Status.files.profiles (tableau JSON -> object[] avec JavaScriptSerializer).
            Dictionary<string, object> files = Child(status, "files");
            object profileList;
            var profiles = files != null && files.TryGetValue("profiles", out profileList)
                ? profileList as System.Collections.IEnumerable : null;
            if (profiles != null && !(profiles is string))
                state.Profiles = profiles.Cast<object>().Select(x => Convert.ToString(x)).Where(x => !string.IsNullOrEmpty(x))
                    .OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();

            Dictionary<string, object> router = Child(device, "router");
            if (router != null)
            {
                foreach (KeyValuePair<string, object> input in router)
                {
                    var outputs = input.Value as Dictionary<string, object>;
                    if (outputs == null)
                        continue;
                    var row = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
                    foreach (KeyValuePair<string, object> output in outputs)
                        if (output.Value is bool)
                            row[output.Key] = (bool)output.Value;
                    state.Router[input.Key] = row;
                }
            }
            return state;
        }

        private static Dictionary<string, object> Child(Dictionary<string, object> parent, string key)
        {
            object value;
            return parent != null && parent.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        private void Close()
        {
            if (pipe != null)
            {
                try { pipe.Dispose(); } catch (Exception) { }
                pipe = null;
            }
        }

        public void Dispose()
        {
            Close();
        }
    }
}
