using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using GameAudioFollow.Audio;
using GameAudioFollow.Core;
using GameAudioFollow.GoXlr;
using GameAudioFollow.Interop;

// Banc de test 0.7 : potards GoXLR -> volumes Windows, avec un FAUX GoXLR Utility (même canal nommé, même
// trame, même structure JSON que goxlr-utility/ipc). Sonar Chat joue la "sortie GoXLR", Sonar Media les
// "enceintes". Seul fakeapp.exe est concerné : toutes les autres sources sont sur "Aucun".
internal static class VolumeTest
{
    private static volatile int music = 128;
    private static volatile string musicMute = "Unmuted", musicMuteType = "All";
    private static volatile bool serverRunning = true;
    private static int failures;

    [MTAThread]
    private static int Main()
    {
        string dir = Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location);
        typeof(Storage).GetField("Directory", BindingFlags.Static | BindingFlags.Public).SetValue(null, Path.Combine(dir, "appdata"));
        if (File.Exists(Storage.VolumesPath)) File.Delete(Storage.VolumesPath);
        string fake = Path.Combine(dir, "fakeplayer.exe");
        IMMDeviceEnumerator e = AudioDevices.CreateEnumerator();
        List<AudioDeviceInfo> renders = AudioDevices.ListRender(e, DeviceState.Active);
        AudioDeviceInfo speakers = renders.First(d => d.Name.Contains("Sonar - Media"));
        AudioDeviceInfo goxlr = renders.First(d => d.Name.Contains("Sonar - Chat"));

        Check("0. Analyse robuste d'une réponse inattendue (pas de plantage)",
            !GoXlrConnection.Parse("{\"Status\":{\"mixers\":{}}}").Connected &&
            !GoXlrConnection.Parse("{\"Status\":{\"mixers\":{\"S1\":{\"levels\":{}}}}}").Connected);

        var server = new Thread(FakeUtility) { IsBackground = true };
        server.Start();
        Process proc = Process.Start(fake);
        string error;
        AudioPolicyConfig apps = AudioPolicyConfig.TryCreate(out error);
        Thread.Sleep(1500);

        var cfg = new AppConfig { Enabled = false, DetectSteam = false, DetectEpic = false, DetectGog = false };
        cfg.CustomFolders.Clear();
        foreach (SourceConfig s in cfg.Sources) { s.Follow = false; s.GoXlrChannel = SourceConfig.NoChannel; }
        cfg.OtherAppsChannel = SourceConfig.NoChannel;
        cfg.GoXlrOutputs = "*Sonar - Chat*";
        var test = new SourceConfig { Name = "Test", Kind = SourceConfig.KindApps, Match = new List<string> { fake },
                                      Manual = true, DeviceName = speakers.Name, GoXlrChannel = "Music" };
        cfg.Sources.Insert(0, test);

        var engine = new RoutingEngine(Storage.Clone(cfg), new RoutingState());
        engine.Start();
        var bridge = new VolumeBridge(BridgeSettings.From(cfg), () => engine.Map);
        string status = null;
        bridge.StatusChanged += s => status = s;
        bridge.Start();
        try
        {
            // Le faux lecteur (ancienne API waveOut) ne déménage pas un flux ouvert : on le relance une fois routé.
            Expect("1a. Appli routée sur les « enceintes »", () => Output(apps, proc) == speakers.Id);
            proc = Relaunch(proc, fake);
            Expect("1. Potard Music à 50 % → volume Windows de l'appli sur les enceintes = (128/255)² ≈ 0,25",
                () => Near(Volume(e, speakers, proc.Id), Math.Pow(128 / 255.0, 2)));
            Console.WriteLine("      état affiché : " + status);

            music = 255;
            var seen = new List<float>();
            Expect("2. Potard Music à 100 % → volume 1,00, avec un lissage progressif",
                () => { seen.Add(Volume(e, speakers, proc.Id)); return Near(seen.Last(), 1.0); });
            Check("2b. Valeurs intermédiaires observées (pas de saut brutal) : " +
                  string.Join(" ", seen.Select(v => v.ToString("0.00")).Distinct()), seen.Distinct().Count() > 2);

            musicMute = "MutedToAll";
            Expect("3. Bouton mute du potard Music → appli coupée", () => Muted(e, speakers, proc.Id) == true);
            musicMute = "MutedToX"; musicMuteType = "ToStream";
            Expect("3b. « Muet vers le stream » seulement → le son local reste actif", () => Muted(e, speakers, proc.Id) == false);
            musicMute = "Unmuted";

            serverRunning = false;
            Thread.Sleep(3000);
            music = 51;
            Thread.Sleep(1500);
            Check("4. GoXLR Utility arrêté : volumes laissés tels quels (" + status + ")",
                Near(Volume(e, speakers, proc.Id), 1.0) && status != null && status.Contains("introuvable"));
            serverRunning = true;
            new Thread(FakeUtility) { IsBackground = true }.Start();
            Expect("4b. GoXLR Utility relancé : reconnexion automatique et volume repris (potard à 20 %)",
                () => Near(Volume(e, speakers, proc.Id), Math.Pow(51 / 255.0, 2)));

            cfg.VolumeBridge = false;
            bridge.Update(BridgeSettings.From(cfg));
            Expect("5. Pont désactivé → volume d'origine rendu (1,00) et plus rien de mémorisé",
                () => Near(Volume(e, speakers, proc.Id), 1.0) && Storage.Load<VolumeState>(Storage.VolumesPath).Originals.Count == 0);

            // L'appli passe sur la "GoXLR" : sa session GoXLR ne doit jamais être touchée par les potards.
            cfg.VolumeBridge = true;
            test.DeviceName = goxlr.Name; test.DeviceId = goxlr.Id;
            engine.UpdateConfig(Storage.Clone(cfg));
            bridge.Update(BridgeSettings.From(cfg));
            Expect("6a. Appli routée sur la sortie GoXLR", () => Output(apps, proc) == goxlr.Id);
            proc = Relaunch(proc, fake);
            Expect("6b. Session ouverte sur la sortie GoXLR", () => Volume(e, goxlr, proc.Id) >= 0);
            float onGoxlr = Volume(e, goxlr, proc.Id);
            music = 25;
            Thread.Sleep(2000);
            music = 230;
            Thread.Sleep(2000);
            Check("6. Potards bougés : session côté GoXLR jamais modifiée (reste " + onGoxlr.ToString("0.00") + ")",
                Near(Volume(e, goxlr, proc.Id), onGoxlr));
        }
        finally
        {
            bridge.Dispose();
            engine.Dispose();
            serverRunning = false;
            apps.SetRenderEndpoint((uint)proc.Id, null);
            proc.Kill();
        }        Console.WriteLine(failures == 0 ? "TOUS LES TESTS PASSENT" : failures + " ÉCHEC(S)");
        return failures;
    }

    private static Process Relaunch(Process old, string exe)
    {
        old.Kill();
        old.WaitForExit();
        Process fresh = Process.Start(exe);
        Thread.Sleep(2500);
        return fresh;
    }

    // ---- Faux GoXLR Utility : canal "@goxlr.socket", trame [longueur 32 bits big-endian][JSON] ----
    private static void FakeUtility()
    {
        while (serverRunning)
        {
            try
            {
                using (var pipe = new NamedPipeServerStream(GoXlrConnection.PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous))
                {
                    IAsyncResult wait = pipe.BeginWaitForConnection(null, null);
                    while (!wait.AsyncWaitHandle.WaitOne(200))
                        if (!serverRunning) return;
                    pipe.EndWaitForConnection(wait);
                    while (serverRunning && pipe.IsConnected)
                    {
                        byte[] request = Read(pipe);
                        if (request == null) break;
                        if (Encoding.UTF8.GetString(request) != "\"GetStatus\"") break; // on ne doit recevoir QUE GetStatus
                        byte[] reply = Encoding.UTF8.GetBytes(StatusJson());
                        byte[] len = BitConverter.GetBytes((uint)reply.Length);
                        Array.Reverse(len);
                        pipe.Write(len, 0, 4);
                        pipe.Write(reply, 0, reply.Length);
                        pipe.Flush();
                    }
                }
            }
            catch (Exception)
            {
            }
        }
    }

    private static byte[] Read(Stream s)
    {
        var head = new byte[4];
        if (s.Read(head, 0, 4) < 4) return null;
        Array.Reverse(head);
        var body = new byte[BitConverter.ToUInt32(head, 0)];
        int got = 0;
        while (got < body.Length) { int n = s.Read(body, got, body.Length - got); if (n <= 0) return null; got += n; }
        return body;
    }

    private static string StatusJson()
    {
        return "{\"Status\":{\"config\":{\"http_settings\":{\"enabled\":true,\"bind_address\":\"localhost\",\"cors_enabled\":false,\"port\":14564}}," +
               "\"mixers\":{\"S201200586CQK\":{" +
               "\"fader_status\":{" +
               "\"A\":{\"channel\":\"Mic\",\"mute_type\":\"All\",\"scribble\":null,\"mute_state\":\"Unmuted\"}," +
               "\"B\":{\"channel\":\"Music\",\"mute_type\":\"" + musicMuteType + "\",\"scribble\":null,\"mute_state\":\"" + musicMute + "\"}," +
               "\"C\":{\"channel\":\"Chat\",\"mute_type\":\"All\",\"scribble\":null,\"mute_state\":\"Unmuted\"}," +
               "\"D\":{\"channel\":\"Game\",\"mute_type\":\"All\",\"scribble\":null,\"mute_state\":\"Unmuted\"}}," +
               "\"levels\":{\"submix_supported\":true,\"output_monitor\":\"Headphones\",\"volumes\":{" +
               "\"Mic\":255,\"LineIn\":255,\"Console\":255,\"System\":191,\"Game\":200,\"Chat\":150,\"Sample\":200,\"Music\":" + music +
               ",\"Headphones\":200,\"MicMonitor\":0,\"LineOut\":255},\"submix\":null,\"bleep\":-20,\"deess\":0}}}," +
               "\"paths\":{},\"files\":{}}}";
    }

    // ---- Lecture des sessions ----
    private static float Volume(IMMDeviceEnumerator e, AudioDeviceInfo device, int pid)
    {
        float result = -1;
        AudioDevices.VisitRenderSessions(e, new[] { device }, (info, v) =>
        {
            float level;
            if (info.ProcessId == pid && v != null && v.GetMasterVolume(out level) >= 0) result = level;
        });
        return result;
    }

    private static bool? Muted(IMMDeviceEnumerator e, AudioDeviceInfo device, int pid)
    {
        bool? result = null;
        AudioDevices.VisitRenderSessions(e, new[] { device }, (info, v) =>
        {
            bool muted;
            if (info.ProcessId == pid && v != null && v.GetMute(out muted) >= 0) result = muted;
        });
        return result;
    }

    private static string Output(AudioPolicyConfig apps, Process p)
    {
        string id;
        apps.GetRenderEndpoint((uint)p.Id, out id);
        return id;
    }

    private static bool Near(double a, double b)
    {
        return Math.Abs(a - b) < 0.01;
    }

    private static void Check(string name, bool ok)
    {
        if (!ok) failures++;
        Console.WriteLine((ok ? "OK    " : "ÉCHEC ") + name);
    }

    private static void Expect(string name, Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(12);
        while (DateTime.UtcNow < deadline)
        {
            try { if (condition()) { Console.WriteLine("OK    " + name); return; } } catch (Exception) { }
            Thread.Sleep(30);
        }
        failures++;
        Console.WriteLine("ÉCHEC " + name);
    }
}
