using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace GameAudioFollow.Audio
{
    // SteelSeries Sonar (SteelSeries GG) via l'interface web locale de GG. Interface NON OFFICIELLE (non
    // documentée par SteelSeries) : elle peut changer à une mise à jour de GG. Uniquement sur 127.0.0.1 ;
    // le certificat auto-signé de GG n'est accepté que pour cette adresse locale.
    internal sealed class SonarClient
    {
        public static readonly string[] Channels = { "master", "game", "chatRender", "media", "aux", "chatCapture" };

        public sealed class State
        {
            public string Mode;                     // "classic" ou "stream"
            public readonly Dictionary<string, float> Volume = new Dictionary<string, float>();
            public readonly Dictionary<string, bool> Muted = new Dictionary<string, bool>();
            public bool HasChatMix;
            public float ChatMix;                   // -1 (jeu) … 1 (chat)
            public string Error;
        }

        private string webServer;

        public static string Label(string channel)
        {
            switch (channel)
            {
                case "master": return "Principal";
                case "game": return "Jeu";
                case "chatRender": return "Chat";
                case "media": return "Média";
                case "aux": return "Aux";
                case "chatCapture": return "Micro";
                default: return channel;
            }
        }

        public static string CorePropsPath
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SteelSeries", "GG", "coreProps.json"); }
        }

        public static bool Installed { get { return File.Exists(CorePropsPath); } }

        private static bool IsLocal(Uri uri)
        {
            return uri != null && (uri.Host == "127.0.0.1" || uri.Host == "localhost" || uri.Host == "[::1]");
        }

        private static string Request(string method, string url)
        {
            var uri = new Uri(url);
            if (!IsLocal(uri))
                throw new InvalidOperationException("Adresse Sonar non locale refusée : " + uri.Host);
            var request = (HttpWebRequest)WebRequest.Create(uri);
            request.Method = method;
            request.Timeout = 1500;
            request.ReadWriteTimeout = 1500;
            request.Proxy = null;
            request.ServerCertificateValidationCallback = (s, cert, chain, errors) => IsLocal(((HttpWebRequest)s).RequestUri);
            if (method == "PUT")
                request.ContentLength = 0;
            using (var response = (HttpWebResponse)request.GetResponse())
            using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                return reader.ReadToEnd();
        }

        private static object Parse(string json)
        {
            return new JavaScriptSerializer().DeserializeObject(json);
        }

        private static object Path_(object node, params string[] keys)
        {
            foreach (string key in keys)
            {
                var d = node as Dictionary<string, object>;
                if (d == null || !d.TryGetValue(key, out node))
                    return null;
            }
            return node;
        }

        // Adresse du serveur Sonar : coreProps.json → ggEncryptedAddress → /subApps → sonar.metadata.webServerAddress.
        private string WebServer()
        {
            if (webServer != null)
                return webServer;
            if (!Installed)
                throw new InvalidOperationException("SteelSeries GG n'est pas installé.");
            object props = Parse(File.ReadAllText(CorePropsPath));
            string gg = Path_(props, "ggEncryptedAddress") as string;
            if (string.IsNullOrEmpty(gg))
                throw new InvalidOperationException("Adresse de SteelSeries GG introuvable (GG est-il lancé ?).");
            object apps = Parse(Request("GET", "https://" + gg + "/subApps"));
            object sonar = Path_(apps, "subApps", "sonar");
            if (sonar == null)
                throw new InvalidOperationException("Sonar n'est pas présent dans SteelSeries GG.");
            object running = Path_(sonar, "isRunning");
            if (running is bool && !(bool)running)
                throw new InvalidOperationException("Sonar est désactivé dans SteelSeries GG.");
            string address = Path_(sonar, "metadata", "webServerAddress") as string;
            if (string.IsNullOrEmpty(address))
                throw new InvalidOperationException("Sonar n'a pas encore démarré.");
            webServer = address.TrimEnd('/');
            return webServer;
        }

        private static float ToFloat(object value)
        {
            try { return value == null ? 0f : Convert.ToSingle(value, CultureInfo.InvariantCulture); }
            catch (Exception) { return 0f; }
        }

        public State Read()
        {
            var state = new State();
            try
            {
                string server = WebServer();
                state.Mode = (Parse(Request("GET", server + "/mode/")) as string) ?? "classic";
                if (state.Mode != "classic")
                    return state;
                object volumes = Parse(Request("GET", server + "/volumeSettings/classic"));
                foreach (string channel in Channels)
                {
                    object node = channel == "master" ? Path_(volumes, "masters", "classic") : Path_(volumes, "devices", channel, "classic");
                    if (node == null)
                        continue;
                    state.Volume[channel] = ToFloat(Path_(node, "volume"));
                    object muted = Path_(node, "muted");
                    state.Muted[channel] = muted is bool && (bool)muted;
                }
                try
                {
                    object mix = Parse(Request("GET", server + "/chatMix"));
                    string mixState = Path_(mix, "state") as string;
                    state.HasChatMix = mixState == null || mixState == "enabled";
                    state.ChatMix = ToFloat(Path_(mix, "balance"));
                }
                catch (Exception)
                {
                    state.HasChatMix = false;
                }
            }
            catch (Exception ex)
            {
                webServer = null; // Sonar a pu redémarrer sur un autre port
                state.Error = ex.Message;
            }
            return state;
        }

        // Réglages sur action de l'utilisateur. Le micro (chatCapture) n'est jamais modifié.
        public void SetVolume(string channel, float volume)
        {
            if (channel == "chatCapture")
                return;
            Request("PUT", WebServer() + "/volumeSettings/classic/" + channel + "/Volume/" +
                           Math.Max(0f, Math.Min(1f, volume)).ToString("0.###", CultureInfo.InvariantCulture));
        }

        public void SetMute(string channel, bool mute)
        {
            if (channel == "chatCapture")
                return;
            Request("PUT", WebServer() + "/volumeSettings/classic/" + channel + "/Mute/" + (mute ? "true" : "false"));
        }

        public void SetChatMix(float balance)
        {
            Request("PUT", WebServer() + "/chatMix?balance=" + Math.Max(-1f, Math.Min(1f, balance)).ToString("0.##", CultureInfo.InvariantCulture));
        }
    }
}
