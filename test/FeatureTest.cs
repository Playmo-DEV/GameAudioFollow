using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Audio;
using GameAudioFollow.Core;
using GameAudioFollow.Interop;
using GameAudioFollow.UI;

// Banc de test 0.5 : écoute Elgato (HD60 X ici) et commandes Stream Deck passées par le VRAI exe.
// Réglages redirigés vers test\appdata, suivi des jeux coupé ; tout est remis en état à la fin.
internal static class FeatureTest
{
    private static string exe, fake, media, chat, mediaId, chatId, captureId;
    private static MainForm form;
    private static int failures;

    [STAThread]
    private static int Main(string[] args)
    {
        string dir = Path.GetDirectoryName(Application.ExecutablePath);
        // Le vrai exe compilé par build.bat : bin\ à la racine du projet (on remonte depuis test\out).
        exe = null;
        for (string up = dir; up != null && exe == null; up = Path.GetDirectoryName(up))
            if (File.Exists(Path.Combine(up, @"bin\GameAudioFollow.exe")))
                exe = Path.Combine(up, @"bin\GameAudioFollow.exe");
        if (exe == null)
            throw new FileNotFoundException("Lancez d'abord build.bat (bin\\GameAudioFollow.exe introuvable).");
        fake = Path.Combine(dir, "fakeapp.exe");
        typeof(Storage).GetField("Directory", BindingFlags.Static | BindingFlags.Public).SetValue(null, Path.Combine(dir, "appdata"));

        var cfg = new AppConfig { Enabled = false, DetectSteam = false, DetectEpic = false, DetectGog = false };
        cfg.CustomFolders.Clear();
        SourceConfig music = cfg.Sources.First(s => s.Name == "Music");
        music.ToggleA = "*Sonar - Media*";
        music.ToggleB = "*Sonar - Chat*";
        cfg.Sources.First(s => s.Name == "Elgato 4K").CaptureMatch = new List<string> { "*HD60*" };
        Storage.Save(Storage.ConfigPath, cfg);
        Storage.Save(Storage.StatePath, new RoutingState());

        // On se fait passer pour l'application déjà lancée : le vrai exe transmettra ses commandes.
        bool created;
        using (new Mutex(true, @"Local\GameAudioFollow.SingleInstance", out created))
        {
            Application.EnableVisualStyles();
            form = new MainForm(false, new[] { Commands.Set, "Elgato 4K", "*Sonar - Media*" });
            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(-4000, -4000);
            var scenario = new Thread(Scenario) { IsBackground = true };
            scenario.SetApartmentState(ApartmentState.MTA);
            form.Shown += (s, e) => scenario.Start();
            Application.Run(form);
        }
        Console.WriteLine(failures == 0 ? "TOUS LES TESTS PASSENT" : failures + " ÉCHEC(S)");
        return failures;
    }

    private static void Scenario()
    {
        NativeMethods.RoInitialize(1);
        IMMDeviceEnumerator e = AudioDevices.CreateEnumerator();
        List<AudioDeviceInfo> renders = AudioDevices.ListRender(e, DeviceState.Active);
        AudioDeviceInfo m = renders.First(d => d.Name.Contains("Sonar - Media")), c = renders.First(d => d.Name.Contains("Sonar - Chat"));
        media = m.Name; mediaId = m.Id; chat = c.Name; chatId = c.Id;
        captureId = AudioDevices.ListCapture(e, DeviceState.Active).First(d => d.Name.Contains("HD60")).Id;
        string error;
        PolicyConfig listen = PolicyConfig.TryCreate(out error);
        AudioPolicyConfig apps = AudioPolicyConfig.TryCreate(out error);
        Process fakeProc = null;
        try
        {
            Expect("1. Commande au démarrage : Elgato 4K en Manuel sur Sonar Media",
                () => Source("Elgato 4K").Manual && Source("Elgato 4K").DeviceName == media);

            ListenControl.SetEnabled(listen, captureId, true);
            Expect("2. Écoute HD60 X redirigée vers Sonar Media", () => ListenControl.GetTarget(listen, captureId) == mediaId);
            Expect("2b. La session d'écoute (svchost) sort sur Sonar Media", () => ListenSessionDevice(e, renders) == mediaId);

            Run("--set \"Elgato 4K\" auto");
            Expect("3. --set auto : écoute remise sur la sortie par défaut (réglage d'origine)",
                () => !Source("Elgato 4K").Manual && ListenControl.GetTarget(listen, captureId) == null);

            fakeProc = Process.Start(fake);
            Thread.Sleep(1500);
            apps.SetRenderEndpoint((uint)fakeProc.Id, mediaId); // une appli sans source joue sur la sortie 1
            Thread.Sleep(3000);

            Run("--toggle Music");
            Expect("4. --toggle : Music → Sonar Chat, l'appli de la sortie 1 est embarquée",
                () => Source("Music").DeviceName == chat && Source("Music").Match.Contains(fake) && AppOutput(apps, fakeProc) == chatId);
            Run("--toggle Music");
            Expect("5. --toggle à nouveau : retour sur Sonar Media avec l'appli", () => Source("Music").DeviceName == media && AppOutput(apps, fakeProc) == mediaId);

            Thread.Sleep(2500);
            form.Invoke(new Action(() =>
            {
                using (var bmp = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(bmp, new Rectangle(0, 0, form.Width, form.Height));
                    bmp.Save(Path.Combine(Path.GetDirectoryName(fake), "ui-v05.png"));
                }
            }));
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("ERREUR " + ex);
        }
        finally
        {
            // Remise en état : écoute de la HD60 X vide comme à l'origine, faux processus remis par défaut.
            ListenControl.SetEnabled(listen, captureId, false);
            ListenControl.Retarget(listen, captureId, null);
            var empty = new PropVariant();
            listen.Set(captureId, new PropertyKey(new Guid("24dbb0fc-9311-4b3d-9cf0-18ff155639d4"), 1), ref empty);
            if (fakeProc != null)
            {
                apps.SetRenderEndpoint((uint)fakeProc.Id, null);
                fakeProc.Kill();
            }
            Console.WriteLine("Écoute HD60 X après remise en état : activée=" + ListenControl.IsEnabled(listen, captureId) +
                              ", sortie=" + (ListenControl.GetTarget(listen, captureId) ?? "par défaut"));
            form.Invoke(new Action(() =>
            {
                typeof(MainForm).GetField("reallyExit", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(form, true);
                form.Close();
            }));
        }
    }

    private static SourceConfig Source(string name)
    {
        return Storage.Load<AppConfig>(Storage.ConfigPath).Sources.First(s => s.Name == name);
    }

    private static string AppOutput(AudioPolicyConfig apps, Process p)
    {
        string id;
        apps.GetRenderEndpoint((uint)p.Id, out id);
        return id;
    }

    private static string ListenSessionDevice(IMMDeviceEnumerator e, List<AudioDeviceInfo> renders)
    {
        string guid = ListenControl.GuidOfEndpoint(captureId);
        SessionInfo s = AudioDevices.ListRenderSessions(e, renders).FirstOrDefault(x =>
            x.State == AudioSessionState.Active &&
            string.Equals(ListenControl.CaptureGuidFromSession(x.Identifier), guid, StringComparison.OrdinalIgnoreCase));
        return s == null ? null : s.DeviceId;
    }

    // Comme une touche Stream Deck : lance le vrai exe avec la commande.
    private static void Run(string arguments)
    {
        using (Process p = Process.Start(new ProcessStartInfo(exe, arguments) { UseShellExecute = false }))
        {
            p.WaitForExit(10000);
            Console.WriteLine("      GameAudioFollow.exe " + arguments + "  → code " + p.ExitCode);
        }
    }

    private static void Expect(string name, Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                if (condition())
                {
                    Console.WriteLine("OK    " + name);
                    return;
                }
            }
            catch (Exception)
            {
            }
            Thread.Sleep(500);
        }
        failures++;
        Console.WriteLine("ÉCHEC " + name);
    }
}
