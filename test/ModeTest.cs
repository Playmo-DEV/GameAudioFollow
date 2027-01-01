using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using GameAudioFollow.Audio;
using GameAudioFollow.Core;
using GameAudioFollow.Interop;

// Banc de test 0.6 : la sortie Windows comme déclencheur global, simulé par les règles (on ne change jamais
// la sortie Windows). "Discord-test" = fakeapp.exe, "Elgato 4K" = écoute de la HD60 X. Toutes les autres
// sources sont en Non géré : aucune vraie application n'est touchée.
internal static class ModeTest
{
    private static EngineSnapshot last;
    private static readonly AutoResetEvent snapshot = new AutoResetEvent(false);
    private static int failures;

    [MTAThread]
    private static int Main()
    {
        string dir = Path.GetDirectoryName(System.Reflection.Assembly.GetExecutingAssembly().Location);
        typeof(Storage).GetField("Directory", BindingFlags.Static | BindingFlags.Public).SetValue(null, Path.Combine(dir, "appdata"));
        string fake = Path.Combine(dir, "fakeapp.exe");
        NativeMethods.RoInitialize(1);
        IMMDeviceEnumerator e = AudioDevices.CreateEnumerator();
        List<AudioDeviceInfo> renders = AudioDevices.ListRender(e, DeviceState.Active);
        string gaming = renders.First(d => d.Name.Contains("Sonar - Gaming")).Id;
        string media = renders.First(d => d.Name.Contains("Sonar - Media")).Id;
        string chat = renders.First(d => d.Name.Contains("Sonar - Chat")).Id;
        string capture = AudioDevices.ListCapture(e, DeviceState.Active).First(d => d.Name.Contains("HD60")).Id;
        string defaultsBefore = Defaults(e);
        string error;
        PolicyConfig listen = PolicyConfig.TryCreate(out error);
        AudioPolicyConfig apps = AudioPolicyConfig.TryCreate(out error);

        Process proc = Process.Start(fake);
        Thread.Sleep(1500);
        apps.SetRenderEndpoint((uint)proc.Id, null);
        string micBefore; apps.GetEndpoint((uint)proc.Id, EDataFlow.Capture, out micBefore);
        ListenControl.SetEnabled(listen, capture, true); // l'Elgato est écoutée (comme chez l'utilisateur)

        var cfg = new AppConfig { Enabled = true, DetectSteam = false, DetectEpic = false, DetectGog = false };
        cfg.CustomFolders.Clear();
        foreach (SourceConfig s in cfg.Sources)
            s.Follow = false;
        SourceConfig elgato = cfg.Sources.First(s => s.Name == "Elgato 4K");
        elgato.CaptureMatch = new List<string> { "*HD60*" };
        elgato.Follow = true;
        var discord = new SourceConfig { Name = "Discord-test", Kind = SourceConfig.KindApps, Match = new List<string> { fake }, Follow = true };
        cfg.Sources.Insert(0, discord);
        SetMode(cfg, true);

        var engine = new RoutingEngine(Storage.Clone(cfg), new RoutingState());
        engine.SnapshotReady += s => { last = s; snapshot.Set(); };
        engine.Start();
        try
        {
            Expect("1. Mode GoXLR : Discord → Chat, Elgato → Media (un seul changement de mode)",
                () => Out(apps, proc) == chat && ListenControl.GetTarget(listen, capture) == media);
            Console.WriteLine("      " + last.ModeSummary);

            SetMode(cfg, false); engine.UpdateConfig(Storage.Clone(cfg));
            Expect("2. Mode enceintes (aucune règle) : Discord et Elgato suivent la sortie Windows",
                () => Out(apps, proc) == gaming && ListenControl.GetTarget(listen, capture) == gaming);
            Console.WriteLine("      " + last.ModeSummary);

            SetMode(cfg, true); engine.UpdateConfig(Storage.Clone(cfg));
            Expect("3. Retour en mode GoXLR : routages d'origine du mode retrouvés",
                () => Out(apps, proc) == chat && ListenControl.GetTarget(listen, capture) == media);

            cfg.Sources[0].Manual = true; cfg.Sources[0].DeviceName = renders.First(d => d.Id == media).Name;
            SetMode(cfg, false); engine.UpdateConfig(Storage.Clone(cfg));
            Expect("4. Manuel prioritaire : Discord reste sur Media malgré le changement de mode",
                () => Out(apps, proc) == media && ListenControl.GetTarget(listen, capture) == gaming);

            cfg.Sources[0].Manual = false; cfg.Sources[0].Follow = false; elgato.Follow = false;
            engine.UpdateConfig(Storage.Clone(cfg));
            Expect("5. Non géré : réglages d'origine rétablis (Discord par défaut, écoute par défaut)",
                () => Out(apps, proc) == null && ListenControl.GetTarget(listen, capture) == null);

            string micAfter; apps.GetEndpoint((uint)proc.Id, EDataFlow.Capture, out micAfter);
            Check("6. Micro de l'application jamais modifié (" + (micBefore ?? "par défaut") + ")", micAfter == micBefore);
            Check("7. Sorties et entrées par défaut de Windows inchangées", Defaults(e) == defaultsBefore);
        }
        finally
        {
            engine.Dispose();
            ListenControl.SetEnabled(listen, capture, false);
            ListenControl.Retarget(listen, capture, null);
            var empty = new PropVariant();
            listen.Set(capture, new PropertyKey(new Guid("24dbb0fc-9311-4b3d-9cf0-18ff155639d4"), 1), ref empty);
            apps.SetRenderEndpoint((uint)proc.Id, null);
            proc.Kill();
        }
        Console.WriteLine(failures == 0 ? "TOUS LES TESTS PASSENT" : failures + " ÉCHEC(S)");
        return failures;
    }

    // Mode "GoXLR" simulé : la sortie Windows actuelle (Sonar Gaming) déclenche les règles.
    private static void SetMode(AppConfig cfg, bool goxlr)
    {
        string when = goxlr ? "*Sonar - Gaming*" : "*Inexistant*";
        cfg.Sources.First(s => s.Name == "Discord-test").AutoRules = new List<string> { when + " => *Sonar - Chat*" };
        cfg.Sources.First(s => s.Name == "Elgato 4K").AutoRules = new List<string> { when + " => *Sonar - Media*" };
    }

    private static string Defaults(IMMDeviceEnumerator e)
    {
        var parts = new List<string>();
        foreach (EDataFlow flow in new[] { EDataFlow.Render, EDataFlow.Capture })
            foreach (ERole role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
            {
                IMMDevice d;
                string id = null;
                if (e.GetDefaultAudioEndpoint(flow, role, out d) >= 0 && d != null)
                    d.GetId(out id);
                parts.Add(flow + "/" + role + "=" + id);
            }
        return string.Join(";", parts);
    }

    private static string Out(AudioPolicyConfig apps, Process p)
    {
        string id;
        apps.GetRenderEndpoint((uint)p.Id, out id);
        return id;
    }

    private static void Check(string name, bool ok)
    {
        if (!ok) failures++;
        Console.WriteLine((ok ? "OK    " : "ÉCHEC ") + name);
    }

    private static void Expect(string name, Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            snapshot.WaitOne(1000);
            try
            {
                if (last != null && condition())
                {
                    Console.WriteLine("OK    " + name);
                    return;
                }
            }
            catch (Exception)
            {
            }
        }
        failures++;
        Console.WriteLine("ÉCHEC " + name + (last != null ? "   [" + last.ModeSummary + "]" : ""));
    }
}
