using System; using System.Runtime.InteropServices; using System.Threading;
// Faux lecteur : joue du SILENCE (inaudible) et rouvre son flux toutes les 3 s, pour suivre la sortie que
// Windows lui attribue (l'ancienne API waveOut ne déménage pas un flux déjà ouvert).
class FakePlayer {
  [StructLayout(LayoutKind.Sequential)] struct WFX { public ushort tag, ch; public uint rate, bps; public ushort align, bits, cb; }
  [StructLayout(LayoutKind.Sequential)] struct WAVEHDR { public IntPtr lpData; public uint dwBufferLength, dwBytesRecorded; public IntPtr dwUser; public uint dwFlags, dwLoops; public IntPtr lpNext, reserved; }
  [DllImport("winmm.dll")] static extern int waveOutOpen(out IntPtr h, int dev, ref WFX f, IntPtr cb, IntPtr inst, int flags);
  [DllImport("winmm.dll")] static extern int waveOutPrepareHeader(IntPtr h, IntPtr hdr, int size);
  [DllImport("winmm.dll")] static extern int waveOutUnprepareHeader(IntPtr h, IntPtr hdr, int size);
  [DllImport("winmm.dll")] static extern int waveOutWrite(IntPtr h, IntPtr hdr, int size);
  [DllImport("winmm.dll")] static extern int waveOutReset(IntPtr h);
  [DllImport("winmm.dll")] static extern int waveOutClose(IntPtr h);
  static void Main() {
    int bytes = 192000, size = Marshal.SizeOf(typeof(WAVEHDR));
    IntPtr data = Marshal.AllocHGlobal(bytes);
    for (int i = 0; i < bytes; i++) Marshal.WriteByte(data, i, 0);
    IntPtr ph = Marshal.AllocHGlobal(size);
    for (int round = 0; round < 60; round++) {
      var f = new WFX { tag = 1, ch = 2, rate = 48000, bits = 16, align = 4, bps = 192000 };
      IntPtr h; waveOutOpen(out h, -1, ref f, IntPtr.Zero, IntPtr.Zero, 0);
      Marshal.StructureToPtr(new WAVEHDR { lpData = data, dwBufferLength = (uint)bytes }, ph, false);
      waveOutPrepareHeader(h, ph, size);
      var hdr = (WAVEHDR)Marshal.PtrToStructure(ph, typeof(WAVEHDR));
      hdr.dwFlags |= 4 | 8; hdr.dwLoops = 0xFFFFFFFF;
      Marshal.StructureToPtr(hdr, ph, false);
      waveOutWrite(h, ph, size);
      Thread.Sleep(3000);
      waveOutReset(h); waveOutUnprepareHeader(h, ph, size); waveOutClose(h);
    }
  }
}
