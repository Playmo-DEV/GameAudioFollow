using System; using System.Diagnostics; using System.IO; using System.Linq; using System.Threading; using GameAudioFollow.Audio; using GameAudioFollow.Interop;
class RouteProbe {
  [MTAThread] static void Main() {
    var p = Process.Start(Path.Combine(Path.GetDirectoryName(typeof(RouteProbe).Assembly.Location), "fakeplayer.exe"));
    Thread.Sleep(1500);
    var e = AudioDevices.CreateEnumerator();
    var devs = AudioDevices.ListRender(e, DeviceState.Active);
    string err; var apps = AudioPolicyConfig.TryCreate(out err);
    var media = devs.First(x => x.Name.Contains("Sonar - Media"));
    Show("avant", e, devs, p.Id);
    Console.WriteLine("route vers Media hr=0x" + apps.SetRenderEndpoint((uint)p.Id, media.Id).ToString("X8"));
    Thread.Sleep(2500); Show("après 2,5 s", e, devs, p.Id);
    p.Kill(); p.WaitForExit();
    var p2 = Process.Start(p.StartInfo.FileName);
    Thread.Sleep(2500);
    string persisted; apps.GetRenderEndpoint((uint)p2.Id, out persisted);
    Console.WriteLine("relancé : réglage mémorisé = " + (persisted == null ? "Par défaut" : devs.First(d => d.Id == persisted).Name.Split('(')[0]));
    Show("relancé", e, devs, p2.Id);
    apps.SetRenderEndpoint((uint)p2.Id, null);
    p2.Kill();
  }
  static void Show(string when, IMMDeviceEnumerator e, System.Collections.Generic.List<AudioDeviceInfo> devs, int pid) {
    AudioDevices.VisitRenderSessions(e, devs, (info, v) => {
      if (info.ProcessId != pid) return;
      float lv = -1; if (v != null) v.GetMasterVolume(out lv);
      Console.WriteLine("  " + when + " : " + devs.First(d => d.Id == info.DeviceId).Name.Split('(')[0] + " [" + info.State + "] vol=" + lv);
    });
  }
}
