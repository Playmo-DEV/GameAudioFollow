using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Installation de GameAudioFollow")]
[assembly: AssemblyProduct("GameAudioFollow")]
[assembly: AssemblyVersion("0.8.0.0")]
[assembly: AssemblyFileVersion("0.8.0.0")]
[assembly: AssemblyInformationalVersion("0.8.0-beta")]

// Installateur de GameAudioFollow, pour l'utilisateur courant et sans droits administrateur.
//   GameAudioFollow-Setup.exe             -> assistant d'installation / mise à jour
//   Desinstaller.exe /uninstall           -> désinstallation (lancée depuis "Applications installées")
// L'exécutable de l'application est embarqué comme ressource "payload.exe".
namespace GameAudioFollowSetup
{
    internal static class Product
    {
        public const string Name = "GameAudioFollow";
        public const string DisplayVersion = "0.8.0 bêta";
        public const string RegistryVersion = "0.8.0-beta";
        public const string Publisher = "GameAudioFollow";
        public const string ExeName = "GameAudioFollow.exe";
        public const string UninstallerName = "Desinstaller.exe";
        public const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameAudioFollow";

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\GameAudioFollow"); }
        }

        public static string AppExe { get { return Path.Combine(InstallDir, ExeName); } }

        public static string StartMenuShortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), Name + ".lnk"); }
        }

        public static string DesktopShortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Name + ".lnk"); }
        }

        public static string SettingsDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Name); }
        }

        public static Icon LoadIcon(int size)
        {
            using (Stream s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico"))
                return s == null ? (Icon)SystemIcons.Application.Clone() : new Icon(s, size, size);
        }

        // Ferme GameAudioFollow s'il tourne (nécessaire pour remplacer ou supprimer l'exe).
        public static bool CloseRunningApp(IWin32Window owner, string reason, bool silent)
        {
            Process[] running = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(ExeName));
            if (running.Length == 0)
                return true;
            if (!silent && MessageBox.Show(owner,
                    "GameAudioFollow est en cours d'exécution. Il va être fermé " + reason + ".\n\nContinuer ?",
                    Name, MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK)
                return false;
            foreach (Process p in running)
            {
                try
                {
                    p.Kill();
                    p.WaitForExit(5000);
                }
                catch (Exception)
                {
                    // Déjà fermé entre-temps.
                }
                finally
                {
                    p.Dispose();
                }
            }
            return true;
        }
    }

    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            bool silent = args.Any(a => string.Equals(a, "/silent", StringComparison.OrdinalIgnoreCase));
            if (args.Any(a => string.Equals(a, "/uninstall", StringComparison.OrdinalIgnoreCase)))
                return Uninstaller.Run(silent);
            if (silent)
            {
                // Installation sans fenêtre : raccourci Bureau + lancement avec Windows, sans ouvrir l'appli.
                try
                {
                    Product.CloseRunningApp(null, "", true);
                    Installer.Install(true, true);
                    return 0;
                }
                catch (Exception)
                {
                    return 1;
                }
            }
            Application.Run(new SetupForm());
            return 0;
        }
    }

    internal sealed class SetupForm : Form
    {
        private readonly CheckBox chkDesktop;
        private readonly CheckBox chkStartup;
        private readonly CheckBox chkLaunch;
        private readonly Button btnInstall;
        private readonly Label lblStatus;

        public SetupForm()
        {
            bool upgrade = File.Exists(Product.AppExe);
            Text = "Installation de " + Product.Name + " " + Product.DisplayVersion;
            Icon = Product.LoadIcon(32);
            Font = new Font("Segoe UI", 9f);
            AutoScaleMode = AutoScaleMode.Dpi;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(520, 330);

            var logo = new PictureBox { Location = new Point(20, 20), Size = new Size(64, 64), SizeMode = PictureBoxSizeMode.Zoom };
            using (Icon big = Product.LoadIcon(64))
                logo.Image = big.ToBitmap();
            var title = new Label
            {
                Text = Product.Name + " " + Product.DisplayVersion,
                Font = new Font("Segoe UI", 15f, FontStyle.Bold),
                Location = new Point(100, 20),
                AutoSize = true
            };
            var subtitle = new Label
            {
                Text = "Choisis la sortie de chaque source audio (jeux, musique, Discord…)\n" +
                       "et laisse les jeux suivre automatiquement la sortie de Windows.",
                Location = new Point(102, 56),
                AutoSize = true,
                ForeColor = SystemColors.GrayText
            };
            var folder = new Label
            {
                Text = (upgrade ? "Mise à jour de l'installation existante dans :\n" : "Dossier d'installation :\n") + Product.InstallDir,
                Location = new Point(20, 106),
                Size = new Size(480, 36)
            };
            chkDesktop = new CheckBox { Text = "Créer un raccourci sur le Bureau", Checked = true, Location = new Point(22, 152), AutoSize = true };
            chkStartup = new CheckBox { Text = "Lancer GameAudioFollow avec Windows (réduit dans la zone de notification)", Checked = true, Location = new Point(22, 178), AutoSize = true };
            chkLaunch = new CheckBox { Text = "Ouvrir GameAudioFollow à la fin de l'installation", Checked = true, Location = new Point(22, 204), AutoSize = true };
            var note = new Label
            {
                Text = "Aucun droit administrateur nécessaire. La sortie par défaut de Windows,\n" +
                       "le micro et les autres applications ne sont jamais modifiés.",
                Location = new Point(20, 238),
                AutoSize = true,
                ForeColor = SystemColors.GrayText
            };
            lblStatus = new Label { Location = new Point(20, 292), Size = new Size(280, 24) };
            btnInstall = new Button { Text = upgrade ? "Mettre à jour" : "Installer", Location = new Point(316, 286), Size = new Size(96, 30) };
            var btnCancel = new Button { Text = "Annuler", Location = new Point(420, 286), Size = new Size(84, 30), DialogResult = DialogResult.Cancel };
            btnInstall.Click += (s, e) => Install();
            AcceptButton = btnInstall;
            CancelButton = btnCancel;

            Controls.AddRange(new Control[] { logo, title, subtitle, folder, chkDesktop, chkStartup, chkLaunch, note, lblStatus, btnInstall, btnCancel });
        }

        private void Install()
        {
            if (!Product.CloseRunningApp(this, "pour être mis à jour", false))
                return;
            btnInstall.Enabled = false;
            Cursor = Cursors.WaitCursor;
            try
            {
                Installer.Install(chkDesktop.Checked, chkStartup.Checked, Status);
                Status("Installation terminée.");
                if (chkLaunch.Checked)
                    Process.Start(Product.AppExe);
                MessageBox.Show(this,
                    Product.Name + " " + Product.DisplayVersion + " est installé.\n\n" +
                    "• Menu Démarrer : " + Product.Name + "\n" +
                    "• L'icône apparaît près de l'horloge quand l'application tourne.\n" +
                    "• Désinstallation : Paramètres > Applications > Applications installées.",
                    Product.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);
                Close();
            }
            catch (Exception ex)
            {
                Status("Échec de l'installation.");
                MessageBox.Show(this, "L'installation a échoué :\n\n" + ex.Message, Product.Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
                btnInstall.Enabled = true;
            }
            finally
            {
                Cursor = Cursors.Default;
            }
        }

        private void Status(string text)
        {
            lblStatus.Text = text;
            lblStatus.Refresh();
        }
    }

    internal static class Installer
    {
        public static void Install(bool desktopShortcut, bool startWithWindows)
        {
            Install(desktopShortcut, startWithWindows, s => { });
        }

        public static void Install(bool desktopShortcut, bool startWithWindows, Action<string> status)
        {
            status("Copie des fichiers…");
            Directory.CreateDirectory(Product.InstallDir);
            using (Stream payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("payload.exe"))
            using (FileStream target = File.Create(Product.AppExe))
                payload.CopyTo(target);
            string uninstaller = Path.Combine(Product.InstallDir, Product.UninstallerName);
            if (!string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(uninstaller), StringComparison.OrdinalIgnoreCase))
                File.Copy(Application.ExecutablePath, uninstaller, true);

            status("Création des raccourcis…");
            Shortcuts.Create(Product.StartMenuShortcut, Product.AppExe, "");
            if (desktopShortcut)
                Shortcuts.Create(Product.DesktopShortcut, Product.AppExe, "");
            else if (File.Exists(Product.DesktopShortcut))
                File.Delete(Product.DesktopShortcut);

            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(Product.RunKey))
            {
                if (startWithWindows)
                    run.SetValue(Product.Name, "\"" + Product.AppExe + "\" --minimized");
                else
                    run.DeleteValue(Product.Name, false);
            }

            status("Enregistrement dans « Applications installées »…");
            long sizeKb = (new FileInfo(Product.AppExe).Length + new FileInfo(uninstaller).Length) / 1024;
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Product.UninstallKey))
            {
                key.SetValue("DisplayName", Product.Name);
                key.SetValue("DisplayVersion", Product.RegistryVersion);
                key.SetValue("Publisher", Product.Publisher);
                key.SetValue("DisplayIcon", Product.AppExe + ",0");
                key.SetValue("InstallLocation", Product.InstallDir);
                key.SetValue("UninstallString", "\"" + uninstaller + "\" /uninstall");
                key.SetValue("QuietUninstallString", "\"" + uninstaller + "\" /uninstall /silent");
                key.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                key.SetValue("EstimatedSize", (int)sizeKb, RegistryValueKind.DWord);
                key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
        }
    }

    internal static class Uninstaller
    {
        // silent : aucune question, les réglages de l'utilisateur sont conservés.
        public static int Run(bool silent)
        {
            if (!silent && MessageBox.Show("Désinstaller " + Product.Name + " ?", Product.Name,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return 1;
            if (!Product.CloseRunningApp(null, "pour être désinstallé", silent))
                return 1;

            // Rétablit le réglage d'origine des jeux ouverts avant de supprimer l'application.
            int notRestored = 0;
            if (File.Exists(Product.AppExe))
            {
                try
                {
                    using (Process restore = Process.Start(new ProcessStartInfo(Product.AppExe, "--restore") { UseShellExecute = false }))
                    {
                        if (restore.WaitForExit(20000))
                            notRestored = restore.ExitCode;
                        else
                            restore.Kill();
                    }
                }
                catch (Exception)
                {
                    // Pas bloquant : on désinstalle quand même.
                }
            }

            TryDelete(Product.StartMenuShortcut);
            TryDelete(Product.DesktopShortcut);
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(Product.RunKey, true))
            {
                if (run != null)
                    run.DeleteValue(Product.Name, false);
            }
            Registry.CurrentUser.DeleteSubKeyTree(Product.UninstallKey, false);
            TryDelete(Product.AppExe);

            bool removeSettings = !silent && Directory.Exists(Product.SettingsDir) && MessageBox.Show(
                "Supprimer aussi les réglages et le journal de " + Product.Name + " ?\n(" + Product.SettingsDir + ")",
                Product.Name, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            if (removeSettings)
            {
                try { Directory.Delete(Product.SettingsDir, true); } catch (Exception) { }
            }

            string message = Product.Name + " a été désinstallé.";
            if (notRestored > 0)
                message += "\n\n" + notRestored + " jeu(x) non ouvert(s) gardent la dernière sortie audio choisie par l'application. " +
                           "Pour la remettre sur « Par défaut » : Paramètres > Système > Son > Mélangeur de volume.";
            if (!silent)
                MessageBox.Show(message, Product.Name, MessageBoxButtons.OK, MessageBoxIcon.Information);

            // Le désinstalleur ne peut pas se supprimer lui-même pendant qu'il tourne :
            // une commande différée efface le dossier une fois ce processus terminé.
            Process.Start(new ProcessStartInfo("cmd.exe",
                "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + Product.InstallDir + "\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                WorkingDirectory = Path.GetTempPath(), // pas le dossier à supprimer
                WindowStyle = ProcessWindowStyle.Hidden
            });
            return 0;
        }

        private static void TryDelete(string path)
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch (Exception)
            {
                // Fichier déjà absent ou verrouillé : sans conséquence.
            }
        }
    }

    // Raccourcis .lnk via l'objet COM WScript.Shell (présent sur toutes les versions de Windows).
    internal static class Shortcuts
    {
        public static void Create(string shortcutPath, string target, string arguments)
        {
            Type shellType = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(shellType);
            object link = shellType.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { shortcutPath });
            Type linkType = link.GetType();
            linkType.InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
            linkType.InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { arguments });
            linkType.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, link, new object[] { Path.GetDirectoryName(target) });
            linkType.InvokeMember("IconLocation", BindingFlags.SetProperty, null, link, new object[] { target + ",0" });
            linkType.InvokeMember("Description", BindingFlags.SetProperty, null, link, new object[] { "Le son des jeux suit la sortie audio de Windows" });
            linkType.InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
        }
    }
}
