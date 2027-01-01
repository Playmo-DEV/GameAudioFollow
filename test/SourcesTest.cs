using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Core;

// Banc de test des sources audio. Les réglages de l'application sont redirigés vers test\appdata,
// les règles automatiques des jeux restent coupées : seul le faux processus fakeapp.exe est routé.
internal static class SourcesTest
{
    private static EngineSnapshot last;
    private static readonly AutoResetEvent snapshot = new AutoResetEvent(false);
    private static int failures;

    [STAThread]
    private static int Main(string[] args)
    {
        string dir = Path.GetDirectoryName(Application.ExecutablePath);
        typeof(Storage).GetField("Directory", BindingFlags.Static | BindingFlags.Public)
            .SetValue(null, Path.Combine(dir, "appdata"));
        string fake = Path.Combine(dir, "fakeapp.exe");
        string media = args[0], gaming = args[1];

        Process proc = Process.Start(fake);
        ResetToDefault(proc); // part d'un état propre, quel que soit le test précédent
        try
        {
            var cfg = new AppConfig { Enabled = false, DetectSteam = false, DetectEpic = false, DetectGog = false };
            cfg.CustomFolders.Clear();
            cfg.DestinationRules.Clear();
            cfg.Sources.Insert(0, new SourceConfig
            {
                Name = "Test", Kind = SourceConfig.KindApps, Custom = true,
                Match = new List<string> { fake }, Manual = true, DeviceName = media
            });
            var engine = new RoutingEngine(Storage.Clone(cfg), new RoutingState());
            engine.SnapshotReady += s => { last = s; snapshot.Set(); };
            engine.Start();

            Expect("1. Manuel → " + media, () => Row(proc).AppOutput == media && Row(proc).ManualSource);

            cfg.Allowlist.Add(fake);   // devient aussi un "jeu"
            cfg.Enabled = true;        // règles actives : jeux → sortie Windows (Gaming)
            engine.UpdateConfig(Storage.Clone(cfg));
            Expect("2. Manuel prioritaire sur les règles (reste sur " + media + ")", () => Row(proc).AppOutput == media);

            cfg.Enabled = false;
            engine.UpdateConfig(Storage.Clone(cfg));
            Expect("3. Manuel conservé avec le suivi désactivé", () => Row(proc).AppOutput == media);

            cfg.Sources[0].DeviceName = "Casque inexistant";
            cfg.Sources[0].DeviceId = null;
            engine.UpdateConfig(Storage.Clone(cfg));
            Expect("4. Sortie indisponible : rien n'est modifié, avertissement",
                () => Row(proc).AppOutput == media && Row(proc).Status.StartsWith("Sortie choisie indisponible"));

            cfg.Sources[0].Manual = false;
            cfg.Sources[0].Follow = true;   // mode Automatique de la source : suit la sortie Windows
            cfg.Enabled = true;
            engine.UpdateConfig(Storage.Clone(cfg));
            Expect("5a. Automatique → suit la sortie Windows (" + gaming + ")", () => Row(proc).AppOutput == gaming);

            cfg.Allowlist.Clear();
            cfg.Sources[0].Follow = false;  // Non géré
            engine.UpdateConfig(Storage.Clone(cfg));
            Expect("5b. Non géré → réglage d'origine rétabli (Par défaut)", () => Row(proc).AppOutput == "Par défaut");

            SourceRow sr = last.Sources.First(x => x.Key == "Test");
            Console.WriteLine("    ligne source : " + sr.Name + " | " + sr.Apps + " | " + sr.AutoText + " | " + sr.Status);
            Console.WriteLine("    sources affichées : " + string.Join(" ; ", last.Sources.Select(x => x.Name + " [" + x.Apps + "]")));
            engine.Dispose();
        }
        finally
        {
            proc.Kill();
        }
        Console.WriteLine(failures == 0 ? "TOUS LES TESTS PASSENT" : failures + " ÉCHEC(S)");
        return failures;
    }

    // Remet la sortie mémorisée par Windows pour fakeapp.exe sur "Par défaut".
    internal static void ResetToDefault(Process p)
    {
        Thread.Sleep(1000); // le temps que le faux processus ouvre l'audio
        var t = new Thread(() =>
        {
            GameAudioFollow.Interop.NativeMethods.RoInitialize(1);
            string error;
            using (var policy = GameAudioFollow.Interop.AudioPolicyConfig.TryCreate(out error))
                policy.SetRenderEndpoint((uint)p.Id, null);
        });
        t.SetApartmentState(ApartmentState.MTA);
        t.Start();
        t.Join();
    }

    private static ProcessRow Row(Process p)
    {
        return last == null ? null : last.Rows.FirstOrDefault(r => r.Pid == p.Id);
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
            catch (NullReferenceException)
            {
                // ligne pas encore présente
            }
        }
        failures++;
        ProcessRow r = null;
        try { r = last.Rows.FirstOrDefault(x => x.Path != null && x.Path.EndsWith("fakeapp.exe")); } catch { }
        Console.WriteLine("ÉCHEC " + name + (r == null ? " (pas de ligne)" : " → sortie=" + r.AppOutput + " état=" + r.Status));
    }
}
