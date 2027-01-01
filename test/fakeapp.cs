using System; using System.Runtime.InteropServices;
class Fake {
  [StructLayout(LayoutKind.Sequential)] struct WFX { public ushort tag, ch; public uint rate, bps; public ushort align, bits, cb; }
  [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int dev, ref WFX f, IntPtr cb, IntPtr inst, int flags);
  static void Main() { var f = new WFX{tag=1,ch=2,rate=48000,bits=16,align=4,bps=192000}; IntPtr h; waveOutOpen(out h, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0); System.Threading.Thread.Sleep(120000); }
}
