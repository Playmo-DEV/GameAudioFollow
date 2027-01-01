using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using GameAudioFollow.Audio;
using GameAudioFollow.Interop;

// Essai réel et réversible de "Écouter ce périphérique" sur un périphérique d'entrée (pas un micro) :
// active l'écoute, vérifie la session svchost, change la sortie, puis remet tout comme avant.
internal static class ListenTest
{
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient { }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Prop(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, ref PropertyKey key, ref PropVariant pv);

    private static readonly Guid ListenFmt = new Guid("24dbb0fc-9311-4b3d-9cf0-18ff155639d4");
    private static IntPtr pc;
    private static Prop get, set;
    private static string capture;

    [MTAThread]
    private static void Main(string[] args)
    {
        var e = AudioDevices.CreateEnumerator();
        capture = FindCapture(e, args[0]);
        var renders = AudioDevices.ListRender(e, DeviceState.Active);
        string media = renders.First(d => d.Name.Contains(args[1])).Id;
        Console.WriteLine("Entrée : " + capture);

        object obj = new PolicyConfigClient();
        Guid iid = new Guid("F8679F50-850A-41CF-9C72-430F290290C8");
        Marshal.QueryInterface(Marshal.GetIUnknownForObject(obj), ref iid, out pc);
        IntPtr vt = Marshal.ReadIntPtr(pc);
        get = (Prop)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 11 * IntPtr.Size), typeof(Prop));
        set = (Prop)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 12 * IntPtr.Size), typeof(Prop));

        Show("Avant", e, renders);
        try
        {
            Console.WriteLine("Écrire ,1 = VRAI : hr=0x" + SetBool(1, true).ToString("X8"));
            Thread.Sleep(2500);
            Show("Après ,1 = VRAI", e, renders);

            Console.WriteLine("Écrire ,0 = Sonar Media : hr=0x" + SetString(0, media).ToString("X8"));
            SetBool(1, false); Thread.Sleep(800); SetBool(1, true);
            Thread.Sleep(2500);
            Show("Après ,0 = Media (écoute relancée)", e, renders);
        }
        finally
        {
            Console.WriteLine("Remise en état : ,1 = FAUX hr=0x" + SetBool(1, false).ToString("X8") +
                              " ; ,0 = vide hr=0x" + SetEmpty(0).ToString("X8"));
            Thread.Sleep(1500);
            Show("Après remise en état", e, renders);
        }
    }

    private static string FindCapture(IMMDeviceEnumerator e, string part)
    {
        IMMDeviceCollection col; e.EnumAudioEndpoints(EDataFlow.Capture, DeviceState.Active, out col);
        uint n; col.GetCount(out n);
        for (uint i = 0; i < n; i++)
        {
            IMMDevice d; col.Item(i, out d);
            string id; d.GetId(out id);
            IPropertyStore ps; d.OpenPropertyStore(0, out ps);
            var k = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
            PropVariant v; ps.GetValue(ref k, out v);
            if (v.VarType == 31 && Marshal.PtrToStringUni(v.Value).Contains(part)) return id;
        }
        throw new Exception("entrée introuvable");
    }

    private static int SetBool(int pid, bool value)
    {
        var key = new PropertyKey(ListenFmt, pid);
        var pv = new PropVariant { VarType = 11, Value = new IntPtr(value ? 0xFFFF : 0) };
        return set(pc, capture, 0, ref key, ref pv);
    }

    private static int SetString(int pid, string value)
    {
        var key = new PropertyKey(ListenFmt, pid);
        var pv = new PropVariant { VarType = 31, Value = Marshal.StringToCoTaskMemUni(value) };
        try { return set(pc, capture, 0, ref key, ref pv); }
        finally { Marshal.FreeCoTaskMem(pv.Value); }
    }

    private static int SetEmpty(int pid)
    {
        var key = new PropertyKey(ListenFmt, pid);
        var pv = new PropVariant();
        return set(pc, capture, 0, ref key, ref pv);
    }

    private static void Show(string title, IMMDeviceEnumerator e, System.Collections.Generic.List<AudioDeviceInfo> renders)
    {
        Console.WriteLine("--- " + title);
        for (int pid = 0; pid <= 1; pid++)
        {
            var key = new PropertyKey(ListenFmt, pid);
            var pv = new PropVariant();
            get(pc, capture, 0, ref key, ref pv);
            string val = pv.VarType == 31 ? Marshal.PtrToStringUni(pv.Value) : pv.VarType == 11 ? (((short)pv.Value.ToInt64()) != 0 ? "VRAI" : "FAUX") : "(vide, vt=" + pv.VarType + ")";
            Console.WriteLine("    ," + pid + " = " + val);
        }
        foreach (AudioDeviceInfo r in renders)
        {
            IMMDevice d; e.GetDevice(r.Id, out d);
            Guid iid = typeof(IAudioSessionManager2).GUID; object o;
            d.Activate(ref iid, 0x17, IntPtr.Zero, out o);
            IAudioSessionEnumerator se; ((IAudioSessionManager2)o).GetSessionEnumerator(out se);
            int n; se.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                IAudioSessionControl c; se.GetSession(i, out c);
                var c2 = (IAudioSessionControl2)c;
                uint pid; int hr = c2.GetProcessId(out pid);
                AudioSessionState st; c2.GetState(out st);
                IntPtr idp; c2.GetSessionIdentifier(out idp);
                string sid = Marshal.PtrToStringUni(idp);
                if (st != AudioSessionState.Active) continue;
                Console.WriteLine("    ACTIVE sur " + r.Name.Split('(')[0] + "| PID " + pid + " hr=0x" + hr.ToString("X8") + " système=" + (c2.IsSystemSoundsSession() == 0) +
                                  " " + (NativeMethods.TryGetProcessPath((int)pid) ?? "?") + " | " + sid);
            }
        }
    }
}
