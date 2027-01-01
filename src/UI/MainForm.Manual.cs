using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Forms;
using GameAudioFollow.Core;

namespace GameAudioFollow.UI
{
    // Carte « Contrôle manuel » de la page Sources audio : fonctionne avec n'importe quelles sorties
    // (casque, enceintes, écran HDMI, carte son…), sans GoXLR.
    //   - Tout le son vers une sortie : chaque source passe en Manuel sur cette sortie ; « Revenir au mode
    //     précédent » enlève le Manuel (chaque source reprend Automatique ou Non géré, comme avant).
    //   - Bascule : une source alterne entre deux sorties choisies (bouton ou touche Stream Deck --toggle).
    internal sealed partial class MainForm
    {
        private ComboBox cmbAllOutput, cmbToggleSource, cmbToggleA, cmbToggleB;
        private Button btnAllApply, btnAllRevert, btnToggleNow, btnToggleCopy;
        private Label lblManualState;
        private bool updatingManual;

        private Control BuildManualBar(Control page)
        {
            var card = Theme.Role(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                ColumnCount = 1,
                Padding = new Padding(Theme.Dp(12), Theme.Dp(10), Theme.Dp(12), Theme.Dp(8))
            }, ThemeRole.Card);

            card.Controls.Add(new Label
            {
                Text = "Contrôle manuel",
                AutoSize = true,
                Font = new Font(Theme.FontSemibold, 10f),
                Margin = new Padding(0, 0, 0, Theme.Dp(4))
            });

            // --- Tout le son vers une sortie ---
            var all = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0) };
            all.Controls.Add(new Label { Text = "Tout le son vers :", AutoSize = true, Margin = new Padding(0, Theme.Dp(8), 3, 3) });
            cmbAllOutput = OutputCombo(Theme.Dp(260));
            btnAllApply = Theme.Role(new Button { Text = "Envoyer", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) }, ThemeRole.Primary);
            btnAllApply.Click += (s, e) => SendEverythingTo(cmbAllOutput.SelectedItem as string);
            btnAllRevert = new Button { Text = "Revenir au mode précédent", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            btnAllRevert.Click += (s, e) => RevertManual();
            tips.SetToolTip(btnAllApply, "Toutes les sources (jeux, musique, Discord, navigateur, Windows…) passent en Manuel sur cette sortie.");
            tips.SetToolTip(btnAllRevert, "Enlève le mode Manuel de toutes les sources : chacune reprend Automatique ou Non géré.");
            all.Controls.AddRange(new Control[] { cmbAllOutput, btnAllApply, btnAllRevert });
            card.Controls.Add(all);

            // --- Bascule entre deux sorties ---
            var toggle = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, Theme.Dp(4), 0, 0) };
            toggle.Controls.Add(new Label { Text = "Bascule de", AutoSize = true, Margin = new Padding(0, Theme.Dp(8), 3, 3) });
            cmbToggleSource = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.Dp(130), Margin = new Padding(3, Theme.Dp(4), 3, 3) };
            cmbToggleSource.SelectedIndexChanged += (s, e) => { if (!updatingManual) UpdateManualBar(); };
            toggle.Controls.Add(cmbToggleSource);
            toggle.Controls.Add(new Label { Text = "entre", AutoSize = true, Margin = new Padding(3, Theme.Dp(8), 3, 3) });
            cmbToggleA = OutputCombo(Theme.Dp(220));
            toggle.Controls.Add(cmbToggleA);
            toggle.Controls.Add(new Label { Text = "⇄", AutoSize = true, Margin = new Padding(3, Theme.Dp(8), 3, 3) });
            cmbToggleB = OutputCombo(Theme.Dp(220));
            toggle.Controls.Add(cmbToggleB);
            cmbToggleA.SelectedIndexChanged += (s, e) => SaveToggle();
            cmbToggleB.SelectedIndexChanged += (s, e) => SaveToggle();
            btnToggleNow = Theme.Role(new Button { Text = "⇄  Basculer", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) }, ThemeRole.Primary);
            btnToggleNow.Click += (s, e) =>
            {
                SourceConfig source = ToggleSource();
                if (source != null)
                    ExecuteCommand(new[] { Commands.Toggle, source.Name });
            };
            btnToggleCopy = new Button { Text = "Commande Stream Deck", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            btnToggleCopy.Click += (s, e) =>
            {
                SourceConfig source = ToggleSource();
                if (source != null)
                    CopyCommand("--toggle \"" + source.Name + "\"");
            };
            toggle.Controls.Add(btnToggleNow);
            toggle.Controls.Add(btnToggleCopy);
            card.Controls.Add(toggle);

            var other = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, Theme.Dp(2), 0, 0) };
            lblManualState = Theme.Role(new Label { AutoSize = true, Margin = new Padding(0, Theme.Dp(8), Theme.Dp(12), 3) }, ThemeRole.Muted);
            var mixer = new Button { Text = "Mélangeur de volume Windows", AutoSize = true, Margin = new Padding(0, Theme.Dp(2), 3, 3) };
            mixer.Click += (s, e) => OpenWindowsMixer();
            tips.SetToolTip(mixer, "Paramètres Windows › Son › Mélangeur de volume (sortie des « Sons système » de Windows).");
            other.Controls.Add(mixer);
            other.Controls.Add(lblManualState);
            card.Controls.Add(other);
            WrapToWidth(page, lblManualState, Theme.Dp(300));
            return card;
        }

        private static ComboBox OutputCombo(int width)
        {
            return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = width, Margin = new Padding(3, Theme.Dp(4), 3, 3), DropDownWidth = Theme.Dp(360) };
        }

        private SourceConfig ToggleSource()
        {
            string name = cmbToggleSource.SelectedItem as string;
            return name == null ? null : config.Sources.FirstOrDefault(s => s.Name == name);
        }

        // Listes remplies à chaque état du moteur (sorties branchées / débranchées, sources ajoutées).
        private void UpdateManualBar()
        {
            if (cmbAllOutput == null)
                return;
            updatingManual = true;
            try
            {
                List<Audio.AudioDeviceInfo> outputs = ActiveOutputs();
                List<string> names = outputs.Select(d => d.Name).OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase).ToList();
                foreach (ComboBox combo in new[] { cmbAllOutput, cmbToggleA, cmbToggleB })
                    Fill(combo, names);
                if (cmbAllOutput.SelectedItem == null && lastSnapshot != null && names.Contains(lastSnapshot.DefaultDeviceName))
                    cmbAllOutput.SelectedItem = lastSnapshot.DefaultDeviceName;

                // Source de la bascule : celle choisie, sinon la première qui a une bascule, sinon Music.
                List<string> sources = config.Sources.Select(s => s.Name).ToList();
                string chosen = cmbToggleSource.SelectedItem as string;
                Fill(cmbToggleSource, sources);
                if (chosen == null || !sources.Contains(chosen))
                {
                    SourceConfig first = config.Sources.FirstOrDefault(s => s.HasToggle) ??
                                         config.Sources.FirstOrDefault(s => !s.IsGames) ?? config.Sources.FirstOrDefault();
                    if (first != null)
                        cmbToggleSource.SelectedItem = first.Name;
                }
                SourceConfig source = ToggleSource();
                Audio.AudioDeviceInfo a = source == null ? null : FindOutput(outputs, source.ToggleA);
                Audio.AudioDeviceInfo b = source == null ? null : FindOutput(outputs, source.ToggleB);
                cmbToggleA.SelectedItem = a == null ? null : a.Name;
                cmbToggleB.SelectedItem = b == null ? null : b.Name;
                bool ready = a != null && b != null && a.Id != b.Id;
                btnToggleNow.Enabled = btnToggleCopy.Enabled = ready;

                int manual = config.Sources.Count(s => s.Manual);
                btnAllApply.Enabled = names.Count > 0;
                btnAllRevert.Enabled = manual > 0;
                string toggleText = source == null ? "" :
                    !ready ? "Bascule de " + source.Name + " : choisis deux sorties différentes."
                           : "Bascule de " + source.Name + " : actuellement " + (source.Manual ? source.DeviceName : "automatique") + ".";
                lblManualState.Text = (manual == 0 ? "Aucune source en Manuel." : manual + " source(s) en Manuel.") + "  " + toggleText;
            }
            finally
            {
                updatingManual = false;
            }
        }

        private static void Fill(ComboBox combo, List<string> items)
        {
            if (combo.DroppedDown || combo.Items.Cast<string>().SequenceEqual(items))
                return;
            object selected = combo.SelectedItem;
            combo.Items.Clear();
            combo.Items.AddRange(items.Cast<object>().ToArray());
            if (selected != null && items.Contains((string)selected))
                combo.SelectedItem = selected;
        }

        // Sortie choisie dans une liste de bascule : nom exact (Glob : les parenthèses du nom sont littérales).
        private void SaveToggle()
        {
            if (updatingManual)
                return;
            SourceConfig source = ToggleSource();
            if (source == null)
                return;
            string a = cmbToggleA.SelectedItem as string, b = cmbToggleB.SelectedItem as string;
            if (a == source.ToggleA && b == source.ToggleB)
                return;
            if (a != null) source.ToggleA = a;
            if (b != null) source.ToggleB = b;
            Logger.Write("Bascule de « " + source.Name + " » : " + (source.ToggleA ?? "?") + " ⇄ " + (source.ToggleB ?? "?"));
            PushConfig();
            UpdateManualBar();
        }

        private void SendEverythingTo(string deviceName)
        {
            Audio.AudioDeviceInfo device = deviceName == null ? null : ActiveOutputs().FirstOrDefault(d => d.Name == deviceName);
            if (device == null)
                return;
            foreach (SourceConfig source in config.Sources)
            {
                source.Manual = true;
                source.DeviceName = device.Name;
                source.DeviceId = device.Id;
            }
            Logger.Write("Contrôle manuel : tout le son → " + device.Name);
            PushConfig();
            UpdateManualBar();
        }

        private void RevertManual()
        {
            foreach (SourceConfig source in config.Sources)
                source.Manual = false;
            Logger.Write("Contrôle manuel : mode Manuel retiré de toutes les sources");
            PushConfig();
            UpdateManualBar();
        }

        // Éléments propres à la GoXLR (pont des potards, colonne Potard, pages GoXLR / Mixer) : affichés
        // seulement si une GoXLR est branchée ou si GoXLR Utility répond.
        private void UpdateGoXlrVisibility()
        {
            if (bridgeBar == null)
                return;
            bool connected = lastGoXlr != null && lastGoXlr.Connected;
            Regex goxlr = null;
            try { goxlr = Glob.ToRegex(config.GoXlrOutputs ?? "*TC-HELICON*"); } catch (ArgumentException) { }
            bool present = connected || (goxlr != null && ActiveOutputs().Any(d => goxlr.IsMatch(d.Name)));
            if (lastSnapshot == null && !connected)
                return; // rien de connu encore : on ne cache rien
            bridgeBar.Visible = present;
            gridSources.Columns[ColSourceFader].Visible = present;
            for (int i = 0; i < pages.Count && i < navButtons.Count; i++)
            {
                if (pages[i] == goXlrHub)
                    navButtons[i].Visible = present;
            }
        }
    }
}
