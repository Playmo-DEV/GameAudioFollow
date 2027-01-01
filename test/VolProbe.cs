using System; using System.Diagnostics; using System.IO; using System.Linq; using System.Threading; using GameAudioFollow.Audio; using GameAudioFollow.Interop;
class VolProbe {
  [MTAThread] static void Main() {
    var p = Process.Start(Path.Combine(Path.GetDirectoryName(typeof(VolProbe).Assembly.Location), "fakeapp.exe"));
    Thread.Sleep(1500);
    var e = AudioDevices.CreateEnumerator();
    var devs = AudioDevices.ListRender(e, DeviceState.Active);
    AudioDevices.VisitRenderSessions(e, devs, (info, v) => {
      if (info.ProcessId != p.Id) return;
      float lv = -1; int hr = v == null ? -999 : v.GetMasterVolume(out lv);
      Console.WriteLine("session pid " + info.ProcessId + " sur " + devs.First(d => d.Id == info.DeviceId).Name.Split('(')[0] + " volume-iface=" + (v != null) + " hr=0x" + hr.ToString("X8") + " niveau=" + lv);
    });
    p.Kill();
  }
}
