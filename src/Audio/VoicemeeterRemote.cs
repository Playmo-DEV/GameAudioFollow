using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace GameAudioFollow.Audio
{
    // Voicemeeter (VB-Audio) via son API officielle « Voicemeeter Remote » (VoicemeeterRemote64.dll, installée
    // avec Voicemeeter). Voicemeeter reste le moteur audio : GameAudioFollow lit ses réglages et ne les change que sur
    // action de l'utilisateur (gain, muet, routage A1…B3).
    internal sealed class VoicemeeterRemote : IDisposable
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int NoArg();
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int IntArg(int value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetType_(out int type);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] private delegate int GetFloat(string name, out float value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] private delegate int SetFloat(string name, float value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall, CharSet = CharSet.Ansi)] private delegate int GetStringW(string name, [Out] char[] value);
        [UnmanagedFunctionPointer(CallingConvention.StdCall)] private delegate int GetLevel_(int type, int channel, out float value);

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr LoadLibrary(string path);
        [DllImport("kernel32", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

        private static IntPtr module;
        private static NoArg login, logout, isDirty;
        private static IntArg run;
        private static GetType_ getType;
        private static GetFloat getFloat;
        private static SetFloat setFloat;
        private static GetStringW getString;
        private static GetLevel_ getLevel;

        private bool loggedIn;

        // Dossier d'installation (clé de désinstallation de Voicemeeter), sinon null.
        public static string InstallDirectory()
        {
            foreach (string path in new[]
            {
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}",
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}"
            })
            {
                try
                {
                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(path))
                    {
                        string uninstall = key == null ? null : key.GetValue("UninstallString") as string;
                        if (string.IsNullOrEmpty(uninstall))
                            continue;
                        string dir = Path.GetDirectoryName(uninstall.Trim('"'));
                        if (File.Exists(Path.Combine(dir, "VoicemeeterRemote64.dll")))
                            return dir;
                    }
                }
                catch (Exception)
                {
                }
            }
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "VB", "Voicemeeter");
            return File.Exists(Path.Combine(fallback, "VoicemeeterRemote64.dll")) ? fallback : null;
        }

        public static bool Installed { get { return InstallDirectory() != null; } }

        private static bool Load()
        {
            if (module != IntPtr.Zero)
                return true;
            string dir = InstallDirectory();
            if (dir == null)
                return false;
            IntPtr m = LoadLibrary(Path.Combine(dir, "VoicemeeterRemote64.dll"));
            if (m == IntPtr.Zero)
                return false;
            login = Fn<NoArg>(m, "VBVMR_Login");
            logout = Fn<NoArg>(m, "VBVMR_Logout");
            isDirty = Fn<NoArg>(m, "VBVMR_IsParametersDirty");
            run = Fn<IntArg>(m, "VBVMR_RunVoicemeeter");
            getType = Fn<GetType_>(m, "VBVMR_GetVoicemeeterType");
            getFloat = Fn<GetFloat>(m, "VBVMR_GetParameterFloat");
            setFloat = Fn<SetFloat>(m, "VBVMR_SetParameterFloat");
            getString = Fn<GetStringW>(m, "VBVMR_GetParameterStringW");
            getLevel = Fn<GetLevel_>(m, "VBVMR_GetLevel");
            if (login == null || logout == null || getType == null || getFloat == null || setFloat == null)
                return false;
            module = m;
            return true;
        }

        private static T Fn<T>(IntPtr m, string name) where T : class
        {
            IntPtr p = GetProcAddress(m, name);
            return p == IntPtr.Zero ? null : Marshal.GetDelegateForFunctionPointer(p, typeof(T)) as T;
        }

        // null si tout va bien, sinon la raison.
        public string Connect()
        {
            if (loggedIn)
                return null;
            if (!Load())
                return "Voicemeeter n'est pas installé (VoicemeeterRemote64.dll introuvable).";
            int result = login();
            if (result < 0)
                return "Connexion à Voicemeeter refusée (code " + result + ").";
            loggedIn = true;
            return null;
        }

        // 1 = Voicemeeter, 2 = Banana, 3 = Potato ; 0 si Voicemeeter ne tourne pas.
        public int Kind
        {
            get
            {
                int type;
                return loggedIn && getType(out type) == 0 ? type : 0;
            }
        }

        public string KindName
        {
            get
            {
                switch (Kind)
                {
                    case 1: return "Voicemeeter";
                    case 2: return "Voicemeeter Banana";
                    case 3: return "Voicemeeter Potato";
                    default: return "Voicemeeter";
                }
            }
        }

        // Lancement sur action de l'utilisateur : la version la plus complète installée.
        public void Launch()
        {
            if (Connect() != null || run == null)
                return;
            string dir = InstallDirectory();
            int type = File.Exists(Path.Combine(dir, "voicemeeter8.exe")) || File.Exists(Path.Combine(dir, "voicemeeter8x64.exe")) ? 3
                     : File.Exists(Path.Combine(dir, "voicemeeterpro.exe")) || File.Exists(Path.Combine(dir, "voicemeeterpro_x64.exe")) ? 2 : 1;
            run(type);
        }

        public bool Dirty { get { return loggedIn && isDirty != null && isDirty() == 1; } }

        public float Get(string name)
        {
            float value;
            return loggedIn && getFloat(name, out value) == 0 ? value : 0f;
        }

        public void Set(string name, float value)
        {
            if (loggedIn)
                setFloat(name, value);
        }

        public string GetText(string name)
        {
            if (!loggedIn || getString == null)
                return "";
            var buffer = new char[512];
            if (getString(name, buffer) != 0)
                return "";
            int end = Array.IndexOf(buffer, '\0');
            return new string(buffer, 0, end < 0 ? buffer.Length : end).Trim();
        }

        // type : 1 = entrée après potard, 3 = sortie de bus. Valeur linéaire (1 = 0 dB).
        public float Level(int type, int channel)
        {
            float value;
            return loggedIn && getLevel != null && getLevel(type, channel, out value) == 0 ? value : 0f;
        }

        public void Dispose()
        {
            if (loggedIn)
            {
                loggedIn = false;
                try { logout(); } catch (Exception) { }
            }
        }

        // ---------------- Disposition selon la version ----------------

        public sealed class Layout
        {
            public int PhysicalStrips, VirtualStrips;
            public string[] Buses;           // noms des bus (A1, A2…, B1…)
            public int StripCount { get { return PhysicalStrips + VirtualStrips; } }

            // Premier canal de vumètre d'une bande (2 canaux par entrée physique, 8 par entrée virtuelle).
            public int StripChannel(int strip)
            {
                return strip < PhysicalStrips ? strip * 2 : PhysicalStrips * 2 + (strip - PhysicalStrips) * 8;
            }
        }

        public static Layout LayoutFor(int kind)
        {
            switch (kind)
            {
                case 3: return new Layout { PhysicalStrips = 5, VirtualStrips = 3, Buses = new[] { "A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3" } };
                case 2: return new Layout { PhysicalStrips = 3, VirtualStrips = 2, Buses = new[] { "A1", "A2", "A3", "B1", "B2" } };
                default: return new Layout { PhysicalStrips = 2, VirtualStrips = 1, Buses = new[] { "A1", "B1" } };
            }
        }

        public static string DefaultStripName(Layout layout, int strip)
        {
            if (strip < layout.PhysicalStrips)
                return "Entrée " + (strip + 1);
            int v = strip - layout.PhysicalStrips;
            return v == 0 ? "VAIO" : v == 1 ? "AUX" : "VAIO3";
        }
    }
}
