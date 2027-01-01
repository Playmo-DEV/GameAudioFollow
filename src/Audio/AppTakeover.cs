using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using GameAudioFollow.Core;

namespace GameAudioFollow.Audio
{
    // GameAudioFollow « prend le dessus » sur les logiciels d'origine des cartes son : ils continuent de tourner
    // (pilote, moteur audio, icône près de l'horloge) mais leur fenêtre est masquée, donc absente de la barre
    // des tâches. « Afficher l'app » la remet à l'écran ; elle est re-masquée quand l'utilisateur la réduit.
    // À la fermeture de GameAudioFollow, toutes les fenêtres masquées sont rendues (réduites dans la barre des tâches).
    // Rien n'est fermé, désinstallé ni modifié dans ces logiciels.
    internal static class AppTakeover
    {
        internal sealed class KnownApp
        {
            public string Name;          // nom affiché
            public string[] Processes;   // sans « .exe »
            public string WebUrl;        // interface web (GoXLR Utility) : ouverte dans le navigateur
        }

        public static readonly KnownApp[] Apps =
        {
            new KnownApp { Name = "Voicemeeter", Processes = new[] { "voicemeeter", "voicemeeter_x64", "voicemeeterpro", "voicemeeterpro_x64", "voicemeeter8", "voicemeeter8x64" } },
            new KnownApp { Name = "SteelSeries GG", Processes = new[] { "SteelSeriesGGClient", "SteelSeriesGG" } },
            new KnownApp { Name = "GoXLR App", Processes = new[] { "GoXLR App" } },
            new KnownApp { Name = "GoXLR Utility", Processes = new[] { "goxlr-daemon", "goxlr-utility", "goxlr-utility-ui" }, WebUrl = "http://localhost:14564/" },
            new KnownApp { Name = "Focusrite Control", Processes = new[] { "Focusrite Control", "Focusrite Control 2" } },
            new KnownApp { Name = "RØDE Central / UNIFY", Processes = new[] { "RODE Central", "RODECaster App", "UNIFY", "RODE Connect" } },
            new KnownApp { Name = "Elgato Wave Link", Processes = new[] { "WaveLink" } }
        };

        private static readonly object Sync = new object();
        private static readonly HashSet<IntPtr> hidden = new HashSet<IntPtr>();
        private static readonly HashSet<string> shownByUser = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static Timer timer;
        private static volatile bool enabled;

        public static bool Enabled
        {
            get { return enabled; }
            set
            {
                enabled = value;
                if (!value)
                    RestoreAll(false);
                else
                    Start();
            }
        }

        // Le réglage a changé dans la page Cartes son (GameAudioFollow l'enregistre).
        public static event Action<bool> EnabledChanged;

        public static void SetByUser(bool value)
        {
            Enabled = value;
            var handler = EnabledChanged;
            if (handler != null)
                handler(value);
        }

        // Fenêtre de l'application à re-masquer plus tard : l'utilisateur vient de la lancer depuis GameAudioFollow.
        public static void MarkShown(KnownApp app)
        {
            lock (Sync)
                shownByUser.Add(app.Name);
        }

        public static void Start()
        {
            lock (Sync)
            {
                if (timer == null)
                    timer = new Timer(s => Tick(), null, 3000, 2000);
            }
        }

        // À la fermeture de GameAudioFollow : fenêtres rendues, réduites dans la barre des tâches.
        public static void Stop()
        {
            lock (Sync)
            {
                if (timer != null)
                    timer.Dispose();
                timer = null;
            }
            RestoreAll(true);
        }

        public static KnownApp AppFor(CardFamily family)
        {
            switch (family)
            {
                case CardFamily.Voicemeeter: return Apps[0];
                case CardFamily.Sonar: return Apps[1];
                case CardFamily.GoXlr: return Running(Apps[3]) || !Running(Apps[2]) ? Apps[3] : Apps[2];
                case CardFamily.Focusrite: return Apps[4];
                case CardFamily.Rode: return Apps[5];
                default: return null;
            }
        }

        public static bool Running(KnownApp app)
        {
            return app.Processes.Any(n => { Process[] p = Process.GetProcessesByName(n); bool any = p.Length > 0; foreach (Process x in p) x.Dispose(); return any; });
        }

        // Montre la fenêtre de l'application d'origine (ou son interface web). Faux si elle ne tourne pas.
        public static bool Show(KnownApp app)
        {
            if (app.WebUrl != null)
            {
                try { Process.Start(new ProcessStartInfo(app.WebUrl) { UseShellExecute = true }); return true; }
                catch (Exception) { return false; }
            }
            List<IntPtr> windows = WindowsOf(app, true);
            lock (Sync)
                shownByUser.Add(app.Name);
            foreach (IntPtr h in windows)
            {
                lock (Sync)
                    hidden.Remove(h);
                ShowWindow(h, IsIconic(h) ? SW_RESTORE : SW_SHOW);
                SetForegroundWindow(h);
            }
            return windows.Count > 0;
        }

        private static void Tick()
        {
            if (!enabled)
                return;
            try
            {
                foreach (KnownApp app in Apps)
                {
                    if (app.WebUrl != null)
                        continue; // GoXLR Utility : pas de fenêtre, interface web
                    List<IntPtr> windows = WindowsOf(app, false);
                    lock (Sync)
                    {
                        if (shownByUser.Contains(app.Name))
                        {
                            // Affichée par l'utilisateur : re-masquée seulement quand il la réduit ou la ferme.
                            if (windows.Count > 0 && windows.Any(h => !IsIconic(h)))
                                continue;
                            shownByUser.Remove(app.Name);
                        }
                    }
                    foreach (IntPtr h in windows)
                    {
                        ShowWindow(h, SW_HIDE);
                        lock (Sync)
                            hidden.Add(h);
                    }
                }
            }
            catch (Exception ex)
            {
                Logger.Write("Prise de main des applis audio : " + ex.Message);
            }
        }

        private static void RestoreAll(bool minimized)
        {
            List<IntPtr> list;
            lock (Sync)
            {
                list = hidden.ToList();
                hidden.Clear();
                shownByUser.Clear();
            }
            foreach (IntPtr h in list)
                if (IsWindow(h))
                    ShowWindow(h, minimized ? SW_SHOWMINNOACTIVE : SW_SHOWNA);
        }

        // Fenêtres principales (avec titre, sans propriétaire) des processus de l'application.
        // includeHidden : aussi celles que GameAudioFollow a masquées.
        private static List<IntPtr> WindowsOf(KnownApp app, bool includeHidden)
        {
            var ids = new HashSet<int>();
            foreach (string name in app.Processes)
                foreach (Process p in Process.GetProcessesByName(name))
                {
                    ids.Add(p.Id);
                    p.Dispose();
                }
            var result = new List<IntPtr>();
            if (ids.Count == 0)
                return result;
            HashSet<IntPtr> ours;
            lock (Sync)
                ours = new HashSet<IntPtr>(hidden);
            EnumWindows((h, l) =>
            {
                uint pid;
                GetWindowThreadProcessId(h, out pid);
                if (!ids.Contains((int)pid))
                    return true;
                bool visible = IsWindowVisible(h);
                if (!visible && !(includeHidden && ours.Contains(h)))
                    return true;
                if (GetWindow(h, GW_OWNER) != IntPtr.Zero || GetWindowTextLength(h) == 0)
                    return true;
                long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
                if ((ex & WS_EX_TOOLWINDOW) != 0)
                    return true; // fenêtres outils / bulles : pas dans la barre des tâches
                result.Add(h);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private const int SW_HIDE = 0, SW_SHOWMINNOACTIVE = 7, SW_SHOWNA = 8, SW_RESTORE = 9, SW_SHOW = 5;
        private const int GW_OWNER = 4, GWL_EXSTYLE = -20;
        private const long WS_EX_TOOLWINDOW = 0x80;

        private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    }
}
