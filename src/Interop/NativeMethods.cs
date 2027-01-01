using System;
using System.Runtime.InteropServices;
using System.Text;

namespace GameAudioFollow.Interop
{
    internal static class NativeMethods
    {
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const int RO_INIT_MULTITHREADED = 1;

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inheritHandle, int processId);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseHandle(IntPtr handle);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "QueryFullProcessImageNameW")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder exeName, ref uint size);

        [DllImport("combase.dll")]
        public static extern int RoInitialize(int initType);

        [DllImport("combase.dll")]
        public static extern int RoGetActivationFactory(IntPtr activatableClassId, [In] ref Guid iid, out IntPtr factory);

        [DllImport("combase.dll", CharSet = CharSet.Unicode)]
        public static extern int WindowsCreateString(string source, int length, out IntPtr hstring);

        [DllImport("combase.dll")]
        public static extern int WindowsDeleteString(IntPtr hstring);

        [DllImport("combase.dll")]
        public static extern IntPtr WindowsGetStringRawBuffer(IntPtr hstring, out uint length);

        [DllImport("ole32.dll")]
        public static extern int PropVariantClear(ref PropVariant value);

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool SetProcessDPIAware();

        // Chemin complet de l'exécutable. PROCESS_QUERY_LIMITED_INFORMATION fonctionne aussi
        // pour la plupart des processus élevés ou protégés (anti-triche), sans droits admin.
        public static string TryGetProcessPath(int pid)
        {
            if (pid <= 4)
                return null;
            IntPtr handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (handle == IntPtr.Zero)
                return null;
            try
            {
                var buffer = new StringBuilder(1024);
                uint size = (uint)buffer.Capacity;
                return QueryFullProcessImageName(handle, 0, buffer, ref size) ? buffer.ToString(0, (int)size) : null;
            }
            finally
            {
                CloseHandle(handle);
            }
        }

        public static string HStringToString(IntPtr hstring)
        {
            if (hstring == IntPtr.Zero)
                return string.Empty;
            uint length;
            IntPtr raw = WindowsGetStringRawBuffer(hstring, out length);
            return raw == IntPtr.Zero ? string.Empty : Marshal.PtrToStringUni(raw, (int)length);
        }
    }
}
