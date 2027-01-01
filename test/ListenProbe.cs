using System;
using System.Runtime.InteropServices;
using GameAudioFollow.Interop;

// Sonde en LECTURE SEULE : quelle signature de IPolicyConfig::GetPropertyValue fonctionne,
// et quelles propriétés "Écouter ce périphérique" ({24dbb0fc-...},n) existent sur un périphérique d'entrée.
internal static class ListenProbe
{
    [ComImport, Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9")]
    private class PolicyConfigClient { }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Get3(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string id, ref PropertyKey key, out PropVariant pv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Get4(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, ref PropertyKey key, out PropVariant pv);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    private delegate int Set4(IntPtr self, [MarshalAs(UnmanagedType.LPWStr)] string id, int fxStore, ref PropertyKey key, ref PropVariant pv);

    private static readonly Guid IidPolicyConfig = new Guid("F8679F50-850A-41CF-9C72-430F290290C8");
    private static readonly Guid ListenFmt = new Guid("24dbb0fc-9311-4b3d-9cf0-18ff155639d4");

    [MTAThread]
    private static void Main(string[] args)
    {
        var e = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
        IMMDeviceCollection col;
        e.EnumAudioEndpoints(EDataFlow.Capture, DeviceState.Active, out col);
        uint n; col.GetCount(out n);
        string id = null, name = null;
        for (uint i = 0; i < n; i++)
        {
            IMMDevice d; col.Item(i, out d);
            string did; d.GetId(out did);
            IPropertyStore ps; d.OpenPropertyStore(0, out ps);
            var k = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
            PropVariant v; ps.GetValue(ref k, out v);
            string nm = v.VarType == 31 ? Marshal.PtrToStringUni(v.Value) : "?";
            if (nm.IndexOf(args[0], StringComparison.OrdinalIgnoreCase) >= 0) { id = did; name = nm; }
        }
        Console.WriteLine("Périphérique d'entrée : " + name + "  " + id);
        if (id == null) return;

        object obj = new PolicyConfigClient();
        IntPtr unk = Marshal.GetIUnknownForObject(obj);
        IntPtr pc;
        Guid iid = IidPolicyConfig;
        Console.WriteLine("QI IPolicyConfig hr=0x" + Marshal.QueryInterface(unk, ref iid, out pc).ToString("X8"));
        IntPtr vt = Marshal.ReadIntPtr(pc);
        IntPtr getSlot = Marshal.ReadIntPtr(vt, 11 * IntPtr.Size);

        var fn = new PropertyKey(new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"), 14);
        var g3 = (Get3)Marshal.GetDelegateForFunctionPointer(getSlot, typeof(Get3));
        var g4 = (Get4)Marshal.GetDelegateForFunctionPointer(getSlot, typeof(Get4));
        PropVariant r;
        int hr = g3(pc, id, ref fn, out r);
        Console.WriteLine("Signature 3 arguments : hr=0x" + hr.ToString("X8") + " vt=" + r.VarType + " " + (r.VarType == 31 ? Marshal.PtrToStringUni(r.Value) : ""));
        hr = g4(pc, id, 0, ref fn, out r);
        Console.WriteLine("Signature 4 arguments : hr=0x" + hr.ToString("X8") + " vt=" + r.VarType + " " + (r.VarType == 31 ? Marshal.PtrToStringUni(r.Value) : ""));

        if (args.Length > 1 && args[1] == "--clear1")
        {
            var s4 = (Set4)Marshal.GetDelegateForFunctionPointer(Marshal.ReadIntPtr(vt, 12 * IntPtr.Size), typeof(Set4));
            var k1 = new PropertyKey(ListenFmt, 1); var empty = new PropVariant();
            Console.WriteLine("Remise à vide de ,1 : hr=0x" + s4(pc, id, 0, ref k1, ref empty).ToString("X8"));
        }
        for (int pid = 0; pid <= 5; pid++)
        {
            var key = new PropertyKey(ListenFmt, pid);
            PropVariant pv;
            int h = g4(pc, id, 0, ref key, out pv);
            string val = pv.VarType == 31 ? "\"" + Marshal.PtrToStringUni(pv.Value) + "\"" :
                         pv.VarType == 11 ? (((short)pv.Value.ToInt64()) != 0 ? "VRAI" : "FAUX") :
                         "0x" + pv.Value.ToInt64().ToString("X");
            Console.WriteLine("  {24dbb0fc...}," + pid + " hr=0x" + h.ToString("X8") + " vt=" + pv.VarType + " valeur=" + val);
        }
    }
}
