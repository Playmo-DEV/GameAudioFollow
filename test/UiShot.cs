using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Core;
using GameAudioFollow.UI;

// Capture de chaque page (et de chaque sous-onglet GoXLR) dans test\out\shots, en thème clair et sombre.
// Lecture seule : réglages de test à part, suivi, pont des volumes, mémoire des potards et lancement de GoXLR
// Utility coupés, canal de commandes fermé aussitôt. Peut tourner pendant que l'application est ouverte.
// Code de sortie : 0 si aucune erreur d'interface, 1 sinon (détail dans shots\erreurs.txt).
internal static class UiShot
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    [STAThread]
    private static int Main()
    {
        string dir = Path.GetDirectoryName(Application.ExecutablePath);
        string shots = Path.Combine(dir, "shots");
        Directory.CreateDirectory(shots);
        string errors = Path.Combine(shots, "erreurs.txt");
        File.Delete(errors);
        typeof(Storage).GetField("Directory", BindingFlags.Static | BindingFlags.Public).SetValue(null, Path.Combine(dir, "appdata-ui"));
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (s, e) => File.AppendAllText(errors, e.Exception + "\r\n\r\n");
        GameAudioFollow.Interop.NativeMethods.SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        foreach (string theme in new[] { AppConfig.ThemeLight, AppConfig.ThemeDark })
        {
            var cfg = new AppConfig
            {
                Enabled = false, VolumeBridge = false, GoXlrFaderMemory = false, GoXlrFxAlwaysOn = false,
                GoXlrAutoStart = false, AudioTakeover = false, UiTheme = theme
            };
            foreach (SourceConfig source in cfg.Sources)
            {
                source.Follow = false;
                source.Manual = false;
            }
            Storage.Save(Storage.ConfigPath, cfg);
            Storage.Save(Storage.StatePath, new RoutingState());

            var form = new MainForm(false) { StartPosition = FormStartPosition.Manual, Location = new Point(-20000, -20000), ShowInTaskbar = false };
            FieldInfo commands = typeof(MainForm).GetField("commands", Private);
            ((CommandChannel)commands.GetValue(form)).Dispose();
            commands.SetValue(form, null);
            form.Show();
            Pump(4000);
            var navs = (List<NavButton>)typeof(MainForm).GetField("navButtons", Private).GetValue(form);
            var pages = (List<Control>)typeof(MainForm).GetField("pages", Private).GetValue(form);
            MethodInfo show = typeof(MainForm).GetMethod("ShowPage", Private);
            for (int i = 0; i < pages.Count; i++)
            {
                show.Invoke(form, new object[] { i });
                Pump(2000);
                string name = (i + 1) + "-" + navs[i].Text.Replace(' ', '-');
                TabStrip tabs = pages[i].Controls.OfType<TabStrip>().FirstOrDefault(); // sous-onglets de la page GoXLR
                if (tabs == null)
                {
                    Shot(form, Path.Combine(shots, name + "-" + theme + ".png"));
                    continue;
                }
                for (int t = 0; t < 10; t++)
                {
                    tabs.SelectedIndex = t;
                    if (tabs.SelectedIndex != t)
                        break;
                    Pump(2000);
                    Shot(form, Path.Combine(shots, name + "-" + (t + 1) + "-" + theme + ".png"));
                }
            }
            // Ouvrir les pages ne doit changer aucun réglage (ex. exclure les applications affichées).
            var after = (AppConfig)typeof(MainForm).GetField("config", Private).GetValue(form);
            if (!after.Blocklist.SequenceEqual(new AppConfig().Blocklist) || after.Allowlist.Count > 0)
                File.AppendAllText(errors, "Listes de jeux modifiées sans clic : " + string.Join(" | ", after.Blocklist.Except(new AppConfig().Blocklist).Concat(after.Allowlist)) + "\r\n");
            typeof(MainForm).GetField("reallyExit", Private).SetValue(form, true);
            form.Close();
            Pump(300);
        }
        bool failed = File.Exists(errors);
        Console.WriteLine(failed ? File.ReadAllText(errors) : "Captures sans erreur dans " + shots);
        return failed ? 1 : 0;
    }

    private static void Pump(int ms)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < ms)
        {
            Application.DoEvents();
            Thread.Sleep(15);
        }
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);

    private static void Shot(Form form, string path)
    {
        form.Refresh();
        Pump(200);
        using (var bmp = new Bitmap(form.Width, form.Height))
        {
            using (Graphics g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                PrintWindow(form.Handle, hdc, 0);
                g.ReleaseHdc(hdc);
            }
            bmp.Save(path);
        }
    }
}
