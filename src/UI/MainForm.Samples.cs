using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Audio;
using GameAudioFollow.Core;
using GameAudioFollow.GoXlr;

namespace GameAudioFollow.UI
{
    // Sous-onglet « Samples » de la GoXLR : sons de chaque pad (banques A, B, C), mode de lecture, ordre,
    // ajout de sons de n'importe quel format (convertis en WAV 48 kHz pour la GoXLR), lecture et retrait.
    // Les fichiers de la bibliothèque (dossier samples de GoXLR Utility) ne sont jamais supprimés ni écrasés.
    internal sealed partial class MainForm
    {
        private static readonly string[] PadLabels = { "Haut gauche", "Haut droite", "Bas gauche", "Bas droite" };
        private static readonly string[] Functions = { "PlayNext", "PlayStop", "PlayFade", "StopOnRelease", "FadeOnRelease", "Loop" };
        private static readonly string[] FunctionLabels = { "Jouer (son suivant à chaque appui)", "Jouer / arrêter", "Jouer / arrêter en fondu", "Arrêt au relâchement", "Fondu au relâchement", "En boucle" };
        private static readonly string[] Orders = { "Sequential", "Random" };
        private static readonly string[] OrderLabels = { "Dans l'ordre", "Au hasard" };

        private Control samplesPage;
        private TabStrip stripBank, stripPad;
        private ComboBox cmbFunction, cmbOrder, cmbLibrary;
        private ListView lvSamples;
        private Label lblSamples, lblConvert;
        private ToggleSwitch chkNormalize;
        private Button btnAddFiles, btnAddLibrary, btnPlay, btnRemove, btnPlayNext, btnStop, btnConvert;
        private GoXlrDevice samplesDevice;
        private bool updatingSamples, bankChosen, converting;
        private string samplesListKey;

        private Control BuildSamplesTab()
        {
            var page = new Panel();
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };

            lblSamples = Theme.Role(new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, Theme.Dp(6)), Font = new Font(Font, FontStyle.Bold), Text = "GoXLR : connexion…" }, ThemeRole.Status);

            // --- Choix du pad ---
            var choose = Theme.Role(new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(Theme.Dp(12), Theme.Dp(8), Theme.Dp(12), Theme.Dp(8)) }, ThemeRole.Card);
            stripBank = new TabStrip { Dock = DockStyle.None, Width = Theme.Dp(300), Margin = new Padding(0) };
            foreach (string bank in GoXlrDevice.Banks)
                stripBank.AddTab("Banque " + bank);
            stripPad = new TabStrip { Dock = DockStyle.None, Width = Theme.Dp(520), Margin = new Padding(0) };
            foreach (string label in PadLabels)
                stripPad.AddTab(label);
            stripBank.SelectedIndexChanged += (s, e) => { bankChosen = true; ShowSamples(samplesDevice); };
            stripPad.SelectedIndexChanged += (s, e) => ShowSamples(samplesDevice);
            choose.Controls.Add(stripBank);
            choose.Controls.Add(stripPad);

            var mode = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, Theme.Dp(6), 0, 0) };
            mode.Controls.Add(new Label { Text = "Appui sur le pad :", AutoSize = true, Margin = new Padding(0, Theme.Dp(8), 3, 3) });
            cmbFunction = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.Dp(250), Margin = new Padding(3, Theme.Dp(4), Theme.Dp(12), 3) };
            cmbFunction.Items.AddRange(FunctionLabels);
            cmbFunction.SelectedIndexChanged += (s, e) =>
            {
                if (!updatingSamples && cmbFunction.SelectedIndex >= 0)
                    PadCommand("SetSamplerFunction", Functions[cmbFunction.SelectedIndex]);
            };
            mode.Controls.Add(cmbFunction);
            mode.Controls.Add(new Label { Text = "Ordre :", AutoSize = true, Margin = new Padding(0, Theme.Dp(8), 3, 3) });
            cmbOrder = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.Dp(130), Margin = new Padding(3, Theme.Dp(4), Theme.Dp(12), 3) };
            cmbOrder.Items.AddRange(OrderLabels);
            cmbOrder.SelectedIndexChanged += (s, e) =>
            {
                if (!updatingSamples && cmbOrder.SelectedIndex >= 0)
                    PadCommand("SetSamplerOrder", Orders[cmbOrder.SelectedIndex]);
            };
            mode.Controls.Add(cmbOrder);
            btnPlayNext = Theme.Role(new Button { Text = "▶  Jouer le pad", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) }, ThemeRole.Primary);
            btnPlayNext.Click += (s, e) => PadCommand("PlayNextSample");
            btnStop = new Button { Text = "■  Arrêter", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            btnStop.Click += (s, e) => PadCommand("StopSamplePlayback");
            mode.Controls.Add(btnPlayNext);
            mode.Controls.Add(btnStop);
            choose.Controls.Add(mode);

            // --- Sons du pad ---
            lvSamples = new ListView { View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = false, HeaderStyle = ColumnHeaderStyle.Nonclickable, Height = Theme.Dp(180), Dock = DockStyle.Top };
            lvSamples.Columns.Add("#", Theme.Dp(40));
            lvSamples.Columns.Add("Son", Theme.Dp(380));
            lvSamples.Columns.Add("Durée", Theme.Dp(80));
            lvSamples.SelectedIndexChanged += (s, e) => UpdateSampleButtons();
            lvSamples.DoubleClick += (s, e) => PlaySelected();
            var listCard = CardAround(lvSamples);
            listCard.Dock = DockStyle.Top;
            listCard.Height = Theme.Dp(182);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, Theme.Dp(6), 0, 0) };
            btnPlay = new Button { Text = "▶  Écouter ce son", AutoSize = true, Margin = new Padding(0, Theme.Dp(2), 3, 3) };
            btnPlay.Click += (s, e) => PlaySelected();
            btnRemove = new Button { Text = "Retirer du pad", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), Theme.Dp(16), 3) };
            btnRemove.Click += (s, e) => RemoveSelected();
            tips.SetToolTip(btnRemove, "Le son est retiré du pad seulement : le fichier reste dans la bibliothèque.");
            btnAddFiles = Theme.Role(new Button { Text = "Ajouter des sons (tout format)…", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), Theme.Dp(16), 3) }, ThemeRole.Primary);
            btnAddFiles.Click += (s, e) => AddFiles(true);
            tips.SetToolTip(btnAddFiles, "MP3, M4A, WMA, FLAC, WAV, son d'une vidéo… convertis en WAV 48 kHz pour la GoXLR puis ajoutés à ce pad.");
            cmbLibrary = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.Dp(240), Margin = new Padding(3, Theme.Dp(4), 3, 3), DropDownWidth = Theme.Dp(360) };
            btnAddLibrary = new Button { Text = "Ajouter au pad", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            btnAddLibrary.Click += (s, e) =>
            {
                string name = cmbLibrary.SelectedItem as string;
                if (name != null)
                    PadCommand("AddSample", name);
            };
            actions.Controls.AddRange(new Control[] { btnPlay, btnRemove, btnAddFiles, new Label { Text = "Bibliothèque :", AutoSize = true, Margin = new Padding(3, Theme.Dp(8), 3, 3) }, cmbLibrary, btnAddLibrary });

            // --- Convertisseur ---
            var convert = Theme.Role(new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(Theme.Dp(12), Theme.Dp(10), Theme.Dp(12), Theme.Dp(8)) }, ThemeRole.Card);
            convert.Controls.Add(new Label { Text = "Convertisseur de sons pour la GoXLR", AutoSize = true, Font = new Font(Theme.FontSemibold, 10f), Margin = new Padding(0, 0, 0, Theme.Dp(2)) });
            var convertHelp = Theme.Role(new Label
            {
                AutoSize = true,
                Text = "Transforme n'importe quel son ou vidéo (MP3, M4A/AAC, WMA, FLAC, WAV, MP4…) en WAV 48 kHz 16 bits stéréo, le format de la GoXLR, " +
                       "et le range dans la bibliothèque de GoXLR Utility. Le fichier d'origine n'est pas modifié."
            }, ThemeRole.Muted);
            WrapToWidth(page, convertHelp, Theme.Dp(60));
            convert.Controls.Add(convertHelp);
            var convertRow = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Margin = new Padding(0, Theme.Dp(6), 0, 0) };
            chkNormalize = new ToggleSwitch { Text = "Volume égalisé (crête à -1 dB)", AutoSize = true, Checked = true, Margin = new Padding(0, Theme.Dp(5), Theme.Dp(16), 3) };
            tips.SetToolTip(chkNormalize, "Tous les sons sortent au même niveau maximal : pas de son trop faible ou qui sature.");
            btnConvert = new Button { Text = "Convertir des fichiers…", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            btnConvert.Click += (s, e) => AddFiles(false);
            var openFolder = new Button { Text = "Ouvrir la bibliothèque", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            openFolder.Click += (s, e) =>
            {
                string dir = samplesDevice == null ? null : samplesDevice.SamplesDirectory;
                if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                    Process.Start("explorer.exe", "\"" + dir + "\"");
            };
            convertRow.Controls.AddRange(new Control[] { chkNormalize, btnConvert, openFolder });
            convert.Controls.Add(convertRow);
            lblConvert = Theme.Role(new Label { AutoSize = true, Margin = new Padding(0, Theme.Dp(4), 0, 0) }, ThemeRole.Muted);
            WrapToWidth(page, lblConvert, Theme.Dp(60));
            convert.Controls.Add(lblConvert);

            scroll.Controls.Add(convert);
            scroll.Controls.Add(Spacer(12));
            scroll.Controls.Add(actions);
            scroll.Controls.Add(listCard);
            scroll.Controls.Add(Docked(Caption("Sons du pad (double-clic : écouter sur la GoXLR)")));
            scroll.Controls.Add(choose);
            scroll.Controls.Add(lblSamples);
            page.Controls.Add(scroll);
            SubHeader(page, "Les sons des pads du sampler, comme dans GoXLR Utility. Ajoute des sons de n'importe quel format : ils sont convertis pour la GoXLR.");
            page.VisibleChanged += (s, e) => UpdateConsolePolling();
            ShowSamples(null);
            return page;
        }

        private string SelectedBank { get { return GoXlrDevice.Banks[Math.Max(0, stripBank.SelectedIndex)]; } }
        private string SelectedPad { get { return GoXlrDevice.PadNames[Math.Max(0, stripPad.SelectedIndex)]; } }

        private void PadCommand(string command, params object[] extra)
        {
            var args = new List<object> { SelectedBank, SelectedPad };
            args.AddRange(extra);
            SendDeviceCommand("samples:" + command + ":" + SelectedBank + SelectedPad, command, args.ToArray());
        }

        private void ShowSamples(GoXlrDevice device)
        {
            if (lblSamples == null)
                return;
            samplesDevice = device;
            bool connected = device != null && device.Connected;
            lblSamples.Text = device == null ? "GoXLR : connexion…"
                : !connected ? device.Error
                : device.SamplerError != null ? "GoXLR Utility : " + device.SamplerError
                : device.SamplerBusy ? "GoXLR Utility prépare le son…"
                : "GoXLR " + device.Serial + " · banque active sur l'appareil : " + device.ActiveBank;
            lblSamples.ForeColor = connected && device.SamplerError == null ? Theme.Current.Ok : Theme.Current.Warning;
            updatingSamples = true;
            try
            {
                if (connected && !bankChosen)
                    stripBank.SelectedIndex = Array.IndexOf(GoXlrDevice.Banks, device.ActiveBank);
                GoXlrPad pad = connected ? device.Pad(SelectedBank, SelectedPad) : new GoXlrPad();
                cmbFunction.SelectedIndex = Math.Max(0, Array.IndexOf(Functions, pad.Function));
                cmbOrder.SelectedIndex = Math.Max(0, Array.IndexOf(Orders, pad.Order));

                string key = SelectedBank + SelectedPad + "|" + string.Join("|", pad.Samples) + "|" + pad.Playing;
                if (key != samplesListKey)
                {
                    samplesListKey = key;
                    int selected = lvSamples.SelectedIndices.Count > 0 ? lvSamples.SelectedIndices[0] : -1;
                    lvSamples.BeginUpdate();
                    lvSamples.Items.Clear();
                    for (int i = 0; i < pad.Samples.Count; i++)
                    {
                        string name = pad.Samples[i];
                        string duration = "";
                        try
                        {
                            string file = device == null || device.SamplesDirectory == null ? null : Path.Combine(device.SamplesDirectory, name);
                            if (file != null && File.Exists(file) && name.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
                                duration = SoundConverter.Duration(file).ToString(@"m\:ss");
                        }
                        catch (Exception)
                        {
                        }
                        lvSamples.Items.Add(new ListViewItem(new[] { (i + 1).ToString(), name, duration }));
                    }
                    if (selected >= 0 && selected < lvSamples.Items.Count)
                        lvSamples.Items[selected].Selected = true;
                    lvSamples.EndUpdate();
                }

                List<string> library = connected ? device.Library : new List<string>();
                if (!cmbLibrary.DroppedDown && !cmbLibrary.Items.Cast<string>().SequenceEqual(library))
                {
                    object chosen = cmbLibrary.SelectedItem;
                    cmbLibrary.Items.Clear();
                    cmbLibrary.Items.AddRange(library.Cast<object>().ToArray());
                    if (chosen != null && library.Contains((string)chosen))
                        cmbLibrary.SelectedItem = chosen;
                    else if (library.Count > 0)
                        cmbLibrary.SelectedIndex = 0;
                }
                foreach (Control c in new Control[] { cmbFunction, cmbOrder, btnPlayNext, btnStop, btnAddFiles, btnAddLibrary, cmbLibrary })
                    c.Enabled = connected && !converting;
                btnPlayNext.Enabled = btnPlayNext.Enabled && pad.HasSamples;
                btnAddLibrary.Enabled = btnAddLibrary.Enabled && library.Count > 0;
                btnConvert.Enabled = connected && !converting;
                UpdateSampleButtons();
            }
            finally
            {
                updatingSamples = false;
            }
        }

        private void UpdateSampleButtons()
        {
            bool any = lvSamples.SelectedIndices.Count > 0 && samplesDevice != null && samplesDevice.Connected;
            btnPlay.Enabled = btnRemove.Enabled = any;
        }

        private void PlaySelected()
        {
            if (lvSamples.SelectedIndices.Count > 0)
                PadCommand("PlaySampleByIndex", lvSamples.SelectedIndices[0]);
        }

        private void RemoveSelected()
        {
            if (lvSamples.SelectedIndices.Count == 0)
                return;
            int index = lvSamples.SelectedIndices[0];
            Logger.Write("Samples GoXLR : « " + lvSamples.Items[index].SubItems[1].Text + " » retiré du pad " + SelectedBank + " " + SelectedPad);
            PadCommand("RemoveSampleByIndex", index);
        }

        // Conversion (et ajout au pad choisi si toPad) hors du thread de l'interface.
        private void AddFiles(bool toPad)
        {
            GoXlrDevice device = samplesDevice;
            if (device == null || !device.Connected || string.IsNullOrEmpty(device.SamplesDirectory))
                return;
            string[] files;
            using (var dialog = new OpenFileDialog
            {
                Title = toPad ? "Sons à ajouter au pad " + PadLabels[stripPad.SelectedIndex].ToLowerInvariant() + " (banque " + SelectedBank + ")" : "Sons à convertir pour la GoXLR",
                Filter = SoundConverter.FileFilter,
                Multiselect = true
            })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                files = dialog.FileNames;
            }
            string bank = SelectedBank, pad = SelectedPad, dir = device.SamplesDirectory, serial = device.Serial;
            bool normalize = chkNormalize.Checked;
            converting = true;
            ShowSamples(samplesDevice);
            lblConvert.Text = "Conversion de " + files.Length + " fichier(s)…";
            ThreadPool.QueueUserWorkItem(_ =>
            {
                var done = new List<string>();
                var errors = new List<string>();
                foreach (string file in files)
                {
                    try
                    {
                        string name = SoundConverter.Convert(file, dir, normalize);
                        done.Add(name);
                        Logger.Write("Samples GoXLR : « " + Path.GetFileName(file) + " » converti en " + name);
                    }
                    catch (Exception ex)
                    {
                        errors.Add(Path.GetFileName(file) + " : " + ex.Message);
                        Logger.Write("Samples GoXLR : conversion impossible de " + file + " (" + ex.Message + ")");
                    }
                }
                if (toPad && done.Count > 0)
                {
                    // GoXLR Utility indexe la bibliothèque en arrière-plan : on lui laisse un instant.
                    Thread.Sleep(800);
                    foreach (string name in done)
                        QueueMixer("samples:add:" + name, GoXlrControl.CommandJson(serial, "AddSample", bank, pad, name));
                }
                InvokeSafe(() =>
                {
                    converting = false;
                    lblConvert.Text = (done.Count > 0 ? done.Count + " son(s) converti(s)" + (toPad ? " et ajouté(s) au pad" : " dans la bibliothèque") + " : " + string.Join(", ", done) : "") +
                                      (errors.Count > 0 ? (done.Count > 0 ? "\r\n" : "") + "Échec : " + string.Join(" ; ", errors) : "");
                    lblConvert.ForeColor = errors.Count > 0 ? Theme.Current.Warning : Theme.Current.Ok;
                    ShowSamples(samplesDevice);
                });
            });
        }
    }
}
