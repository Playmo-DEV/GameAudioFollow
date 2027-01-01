using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Core;
using GameAudioFollow.GoXlr;

namespace GameAudioFollow.UI
{
    // Page « GoXLR » : lancement de GoXLR Utility, état des potards, profil et matrice de routage.
    // Lecture continue de l'état (fourni par le pont des volumes) ; commandes envoyées seulement au clic.
    internal sealed partial class MainForm
    {
        private ToggleSwitch chkGoXlrAutoStart;
        private ToggleSwitch chkGoXlrFaderMemory;
        private TextBox txtGoXlrPath;
        private Label lblGoXlrUtility;
        private ComboBox cmbGoXlrProfile;
        private Label lblGoXlrProfile;
        private DataGridView gridFaders;
        private DataGridView gridRouter;
        private GoXlrState lastGoXlr;
        private bool goXlrCommandRunning;
        private DateTime goXlrMessageUntil; // un message de commande reste affiché quelques secondes

        private const int FaderColName = 0, FaderColChannel = 1, FaderColVolume = 2, FaderColMute = 3, FaderColAction = 4;

        private Control BuildGoXlrTab()
        {
            var page = new Panel();

            // --- GoXLR Utility : lancement automatique, chemin, ouverture ---
            var utility = Theme.Role(new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(Theme.Dp(12), Theme.Dp(10), Theme.Dp(12), Theme.Dp(8))
            }, ThemeRole.Card);
            chkGoXlrAutoStart = new ToggleSwitch
            {
                Text = "Lancer GoXLR Utility au démarrage s'il ne tourne pas",
                AutoSize = true,
                Checked = config.GoXlrAutoStart,
                Margin = new Padding(0, Theme.Dp(3), Theme.Dp(18), Theme.Dp(3))
            };
            chkGoXlrAutoStart.CheckedChanged += (s, e) =>
            {
                config.GoXlrAutoStart = chkGoXlrAutoStart.Checked;
                PushConfig();
            };
            tips.SetToolTip(chkGoXlrAutoStart, "Jamais si l'application officielle GoXLR tourne : les deux se disputeraient la GoXLR.");
            txtGoXlrPath = new TextBox { Width = Theme.Dp(320), Text = config.GoXlrUtilityPath ?? "", Margin = new Padding(3, Theme.Dp(4), 3, 3) };
            txtGoXlrPath.Leave += (s, e) => SaveGoXlrPath();
            tips.SetToolTip(txtGoXlrPath, "Chemin de goxlr-daemon.exe. Vide = recherche automatique (applications installées, Program Files).");
            var browse = new Button { Text = "Parcourir…", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), Theme.Dp(12), 3) };
            browse.Click += (s, e) => BrowseGoXlrDaemon();
            var start = new Button { Text = "Lancer maintenant", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            start.Click += (s, e) => StartGoXlrUtility(true);
            var open = new Button { Text = "Ouvrir GoXLR Utility", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            open.Click += (s, e) => RunInBackground(() => GoXlrControl.OpenUi(), error => { if (error != null) SetGoXlrMessage(error, true); });
            lblGoXlrUtility = Theme.Role(new Label
            {
                AutoSize = true,
                Margin = new Padding(0, Theme.Dp(6), 3, 0),
                Font = new Font(Font, FontStyle.Bold),
                Text = "GoXLR : connexion…"
            }, ThemeRole.Status);
            chkGoXlrFaderMemory = new ToggleSwitch
            {
                Text = "Mémoriser les potards par sortie (casque / enceintes)",
                AutoSize = true,
                Checked = config.GoXlrFaderMemory,
                Margin = new Padding(0, Theme.Dp(3), Theme.Dp(18), Theme.Dp(3))
            };
            chkGoXlrFaderMemory.CheckedChanged += (s, e) =>
            {
                config.GoXlrFaderMemory = chkGoXlrFaderMemory.Checked;
                Logger.Write("Mémoire des potards par sortie : " + (config.GoXlrFaderMemory ? "activée" : "désactivée"));
                PushConfig();
            };
            tips.SetToolTip(chkGoXlrFaderMemory,
                "La position des potards est retenue pour chaque sortie Windows par défaut (GoXLR = casque, G560 = enceintes…).\n" +
                "Quand tu changes de sortie, les potards reprennent la position qu'ils avaient sur cette sortie.");
            var chkFxAlwaysOn = new ToggleSwitch
            {
                Text = "Bouton FX toujours activé",
                AutoSize = true,
                Checked = config.GoXlrFxAlwaysOn,
                Margin = new Padding(0, Theme.Dp(3), Theme.Dp(18), Theme.Dp(3))
            };
            chkFxAlwaysOn.CheckedChanged += (s, e) =>
            {
                config.GoXlrFxAlwaysOn = chkFxAlwaysOn.Checked;
                Logger.Write("Bouton FX toujours activé : " + (config.GoXlrFxAlwaysOn ? "oui" : "non"));
                PushConfig();
            };
            tips.SetToolTip(chkFxAlwaysOn,
                "GameAudioFollow rallume le bouton FX (effets de voix) à chaque démarrage, quand la GoXLR est rebranchée\n" +
                "et quand tu changes de profil. Tu peux toujours l'éteindre à la main entre-temps.");
            utility.Controls.Add(chkGoXlrAutoStart);
            utility.Controls.Add(chkGoXlrFaderMemory);
            utility.Controls.Add(chkFxAlwaysOn);
            utility.SetFlowBreak(chkFxAlwaysOn, true);
            utility.Controls.Add(new Label { Text = "goxlr-daemon.exe :", AutoSize = true, Margin = new Padding(0, Theme.Dp(8), 3, 3) });
            utility.Controls.Add(txtGoXlrPath);
            utility.Controls.Add(browse);
            utility.Controls.Add(start);
            utility.Controls.Add(open);
            utility.SetFlowBreak(open, true);
            utility.Controls.Add(lblGoXlrUtility);

            // --- Profil ---
            var profile = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, Theme.Dp(10), 0, 0) };
            profile.Controls.Add(new Label { Text = "Profil :", AutoSize = true, Margin = new Padding(0, Theme.Dp(8), 3, 3), Font = new Font(Theme.FontSemibold, 9f) });
            cmbGoXlrProfile = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.Dp(240), Margin = new Padding(3, Theme.Dp(4), 3, 3) };
            var load = Theme.Role(new Button { Text = "Charger le profil", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) }, ThemeRole.Primary);
            load.Click += (s, e) =>
            {
                string name = cmbGoXlrProfile.SelectedItem as string;
                if (name != null)
                    SendGoXlr(new[] { Commands.GoXlrProfile, name }, false);
            };
            var copyProfile = new Button { Text = "Copier la commande Stream Deck", AutoSize = true, Margin = new Padding(3, Theme.Dp(2), 3, 3) };
            copyProfile.Click += (s, e) =>
            {
                string name = cmbGoXlrProfile.SelectedItem as string;
                if (name != null)
                    CopyCommand("--goxlr-profile \"" + name + "\"");
            };
            lblGoXlrProfile = Theme.Role(new Label { AutoSize = true, Margin = new Padding(Theme.Dp(12), Theme.Dp(8), 3, 3) }, ThemeRole.Muted);
            profile.Controls.AddRange(new Control[] { cmbGoXlrProfile, load, copyProfile, lblGoXlrProfile });

            // --- Potards ---
            gridFaders = NewGoXlrGrid();
            gridFaders.Columns.AddRange(
                new DataGridViewTextBoxColumn { HeaderText = "Potard", FillWeight = 10 },
                new DataGridViewTextBoxColumn { HeaderText = "Canal", FillWeight = 20 },
                new DataGridViewTextBoxColumn { HeaderText = "Volume", FillWeight = 15 },
                new DataGridViewTextBoxColumn { HeaderText = "Sourdine", FillWeight = 30 },
                new DataGridViewButtonColumn { HeaderText = "", FillWeight = 15, FlatStyle = FlatStyle.Flat });
            gridFaders.CellClick += (s, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex != FaderColAction)
                    return;
                var fader = gridFaders.Rows[e.RowIndex].Tag as GoXlrFader;
                if (fader != null)
                    SendGoXlr(new[] { Commands.GoXlrMute, fader.Name, fader.IsMuted ? "off" : "on" }, false);
            };
            gridFaders.CellMouseDown += (s, e) => SelectOnRightClick(gridFaders, e);
            var faderMenu = new ContextMenuStrip();
            faderMenu.Items.Add("Copier la commande Stream Deck (sourdine)", null, (s, e) =>
            {
                var fader = gridFaders.CurrentRow == null ? null : gridFaders.CurrentRow.Tag as GoXlrFader;
                if (fader != null)
                    CopyCommand("--goxlr-mute " + fader.Channel + " toggle");
            });
            gridFaders.ContextMenuStrip = faderMenu;
            var faderCard = CardAround(gridFaders);
            faderCard.Dock = DockStyle.Top;
            faderCard.Height = Theme.Dp(36 + 4 * 38 + 4);

            // --- Routage ---
            gridRouter = NewGoXlrGrid();
            gridRouter.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Entrée  →  sortie", FillWeight = 16 });
            foreach (string output in GoXlrControl.Outputs)
            {
                var column = new DataGridViewTextBoxColumn { HeaderText = GoXlrControl.OutputLabel(output), FillWeight = 12, Tag = output };
                column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
                gridRouter.Columns.Add(column);
            }
            gridRouter.CellClick += (s, e) =>
            {
                string input, output;
                if (RouteAt(e.RowIndex, e.ColumnIndex, out input, out output))
                    SendGoXlr(new[] { Commands.GoXlrRoute, input, output, "toggle" }, false);
            };
            gridRouter.CellMouseDown += (s, e) => SelectOnRightClick(gridRouter, e);
            var routerMenu = new ContextMenuStrip();
            routerMenu.Items.Add("Copier la commande Stream Deck (bascule de cette route)", null, (s, e) =>
            {
                string input, output;
                if (gridRouter.CurrentCell != null && RouteAt(gridRouter.CurrentCell.RowIndex, gridRouter.CurrentCell.ColumnIndex, out input, out output))
                    CopyCommand("--goxlr-route " + input + " " + output + " toggle");
            });
            gridRouter.ContextMenuStrip = routerMenu;
            foreach (string input in GoXlrControl.Inputs)
            {
                int index = gridRouter.Rows.Add();
                gridRouter.Rows[index].Cells[0].Value = input;
                gridRouter.Rows[index].Tag = input;
            }

            // La page défile : la grille de routage était écrasée en bas quand la fenêtre n'est pas agrandie.
            var routerCard = CardAround(gridRouter);
            routerCard.Dock = DockStyle.Top;
            routerCard.Height = Theme.Dp(36 + GoXlrControl.Inputs.Length * 38 + 4);
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            scroll.Controls.Add(routerCard);
            scroll.Controls.Add(Docked(Caption("Routage  (clic = activer / couper la route ; clic droit = commande Stream Deck)")));
            scroll.Controls.Add(faderCard);
            scroll.Controls.Add(Docked(Caption("Potards")));
            scroll.Controls.Add(profile);
            scroll.Controls.Add(utility);
            page.Controls.Add(scroll);
            SubHeader(page,
                "État lu dans GoXLR Utility. Les boutons de cette page envoient une commande à GoXLR Utility, comme son interface : " +
                "rien n'est envoyé sans clic (ou touche Stream Deck), sauf les volumes remis par la mémoire des potards au changement de sortie.");
            ShowGoXlrState(null);
            return page;
        }

        private DataGridView NewGoXlrGrid()
        {
            var grid = new DataGridView
            {
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                AllowUserToResizeColumns = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                ReadOnly = true,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            Theme.StyleGrid(grid);
            return grid;
        }

        private static void SelectOnRightClick(DataGridView grid, DataGridViewCellMouseEventArgs e)
        {
            if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
                grid.CurrentCell = grid.Rows[e.RowIndex].Cells[e.ColumnIndex];
        }

        private bool RouteAt(int row, int column, out string input, out string output)
        {
            input = output = null;
            if (row < 0 || column < 1 || lastGoXlr == null || !lastGoXlr.Connected)
                return false;
            input = gridRouter.Rows[row].Tag as string;
            output = gridRouter.Columns[column].Tag as string;
            // Case grisée : route qui n'existe pas sur la GoXLR (ex. micro vers Chat Mic).
            return input != null && output != null && lastGoXlr.Route(input, output).HasValue;
        }

        // ---------------- État ----------------

        private void OnGoXlrState(GoXlrState state)
        {
            if (!IsHandleCreated || IsDisposed)
                return;
            try
            {
                BeginInvoke(new Action(() => ShowGoXlrState(state)));
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void ShowGoXlrState(GoXlrState state)
        {
            lastGoXlr = state;
            ThemePalette p = Theme.Current;
            bool connected = state != null && state.Connected;
            if (!goXlrCommandRunning && DateTime.UtcNow >= goXlrMessageUntil)
            {
                lblGoXlrUtility.Text = state == null ? "GoXLR : connexion…"
                    : connected ? "GoXLR " + state.Serial + " connectée via GoXLR Utility" : state.Error;
                lblGoXlrUtility.ForeColor = connected ? p.Ok : p.Warning;
            }

            // Profils
            List<string> profiles = connected ? state.Profiles : new List<string>();
            string current = connected ? state.Profile : null;
            List<string> shown = cmbGoXlrProfile.Items.Cast<string>().ToList();
            if (!profiles.SequenceEqual(shown) && !cmbGoXlrProfile.DroppedDown)
            {
                object selected = cmbGoXlrProfile.SelectedItem;
                cmbGoXlrProfile.Items.Clear();
                cmbGoXlrProfile.Items.AddRange(profiles.Cast<object>().ToArray());
                if (selected != null && profiles.Contains((string)selected))
                    cmbGoXlrProfile.SelectedItem = selected;
                else if (current != null && profiles.Contains(current))
                    cmbGoXlrProfile.SelectedItem = current;
            }
            lblGoXlrProfile.Text = current == null ? "" : "Profil actuel : " + current;

            // Potards
            List<GoXlrFader> faders = connected ? state.Faders : new List<GoXlrFader>();
            if (gridFaders.Rows.Count != faders.Count)
            {
                gridFaders.Rows.Clear();
                if (faders.Count > 0)
                    gridFaders.Rows.Add(faders.Count);
            }
            for (int i = 0; i < faders.Count; i++)
            {
                GoXlrFader f = faders[i];
                DataGridViewRow row = gridFaders.Rows[i];
                row.Tag = f;
                row.Cells[FaderColName].Value = f.Name;
                row.Cells[FaderColChannel].Value = f.Channel;
                row.Cells[FaderColChannel].Style.ForeColor = ChannelColor(f.Channel, p);
                row.Cells[FaderColVolume].Value = (f.Volume * 100 / 255) + " %";
                row.Cells[FaderColMute].Value = MuteText(f);
                row.Cells[FaderColMute].Style.ForeColor = f.IsMuted ? p.Warning : p.Muted;
                row.Cells[FaderColAction].Value = f.IsMuted ? "Rétablir" : "Couper";
            }

            // Routage
            foreach (DataGridViewRow row in gridRouter.Rows)
            {
                string input = row.Tag as string;
                for (int c = 1; c < gridRouter.Columns.Count; c++)
                {
                    string output = gridRouter.Columns[c].Tag as string;
                    bool? on = connected ? state.Route(input, output) : null;
                    DataGridViewCell cell = row.Cells[c];
                    cell.Value = on == true ? "●" : on == false ? "○" : "";
                    cell.Style.ForeColor = on == true ? p.Accent : p.Muted;
                    cell.Style.Font = on == true ? RouterBoldFont(gridRouter) : null;
                }
            }

            ShowMixerState(state);
            UpdateGoXlrVisibility();
        }

        private Font routerBold;

        private Font RouterBoldFont(DataGridView grid)
        {
            if (routerBold == null)
                routerBold = new Font(grid.Font.FontFamily, grid.Font.Size + 2f, FontStyle.Bold);
            return routerBold;
        }

        private static string MuteText(GoXlrFader f)
        {
            switch (f.MuteState)
            {
                case "MutedToAll": return "Coupé partout";
                case "MutedToX":
                    switch (f.MuteType)
                    {
                        case "ToStream": return "Coupé vers le stream";
                        case "ToVoiceChat": return "Coupé vers le chat vocal";
                        case "ToPhones": return "Coupé vers le casque";
                        case "ToLineOut": return "Coupé vers la Line Out";
                        default: return "Coupé";
                    }
                default: return "Actif";
            }
        }

        private static Color ChannelColor(string channel, ThemePalette p)
        {
            switch (channel)
            {
                case "Game": return p.Game;
                case "Music": return p.Music;
                case "Chat": return p.Chat;
                case "System": return p.SystemChannel;
                default: return p.Text;
            }
        }

        // ---------------- Commandes ----------------

        // Envoie une commande GoXLR hors du thread de l'interface. notify = bulle Windows (Stream Deck).
        private void SendGoXlr(string[] command, bool notify)
        {
            Func<GoXlrState, KeyValuePair<string, string>> build;
            try
            {
                build = GoXlrControl.FromCommand(command);
            }
            catch (ArgumentException ex)
            {
                if (notify) Notify(ex.Message, true);
                else SetGoXlrMessage(ex.Message, true);
                return;
            }
            goXlrCommandRunning = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool ok;
                string message;
                try
                {
                    message = GoXlrControl.Execute(build, out ok);
                }
                catch (Exception ex)
                {
                    ok = false;
                    message = ex.Message;
                }
                if (bridge != null)
                    bridge.RefreshGoXlrState();
                InvokeSafe(() =>
                {
                    goXlrCommandRunning = false;
                    if (notify)
                        Notify(message, !ok);
                    else
                    {
                        Logger.Write("GoXLR : " + message);
                        SetGoXlrMessage(message, !ok);
                    }
                });
            });
        }

        // Commande GoXLR reçue du Stream Deck (thread du canal de commandes) : exécutée tout de suite.
        private string ExecuteGoXlrRemote(string[] command)
        {
            bool ok;
            string message;
            try
            {
                message = GoXlrControl.Execute(GoXlrControl.FromCommand(command), out ok);
            }
            catch (ArgumentException ex)
            {
                ok = false;
                message = ex.Message;
            }
            if (bridge != null)
                bridge.RefreshGoXlrState();
            InvokeSafe(() => Notify(message, !ok));
            return message;
        }

        private void SetGoXlrMessage(string message, bool warning)
        {
            goXlrMessageUntil = DateTime.UtcNow.AddSeconds(5);
            lblGoXlrUtility.Text = message;
            lblGoXlrUtility.ForeColor = warning ? Theme.Current.Warning : Theme.Current.Ok;
        }

        private void InvokeSafe(Action action)
        {
            if (IsDisposed || !IsHandleCreated)
                return;
            try
            {
                BeginInvoke(action);
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void RunInBackground(Func<string> work, Action<string> done)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                string result;
                try
                {
                    result = work();
                }
                catch (Exception ex)
                {
                    result = ex.Message;
                }
                InvokeSafe(() => done(result));
            });
        }

        // ---------------- GoXLR Utility ----------------

        private void StartGoXlrUtility(bool fromButton)
        {
            string path = config.GoXlrUtilityPath;
            // Journal écrit tout de suite : au démarrage la fenêtre intégrée n'a pas encore de handle et la suite
            // (InvokeSafe) peut ne jamais s'exécuter.
            RunInBackground(() =>
            {
                string result = GoXlrControl.StartIfNeeded(path, !fromButton);
                if (result != null)
                    Logger.Write(result);
                return result;
            }, message =>
            {
                if (message != null)
                {
                    SetGoXlrMessage(message, !message.StartsWith("GoXLR Utility lancé") && !message.StartsWith("GoXLR Utility démarre déjà"));
                }
                else if (fromButton)
                    SetGoXlrMessage("GoXLR Utility tourne déjà.", false);
            });
        }

        private void SaveGoXlrPath()
        {
            string path = txtGoXlrPath.Text.Trim();
            if (path == (config.GoXlrUtilityPath ?? ""))
                return;
            config.GoXlrUtilityPath = path;
            PushConfig();
        }

        private void BrowseGoXlrDaemon()
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "Choisir goxlr-daemon.exe",
                Filter = "GoXLR Utility (goxlr-daemon.exe)|goxlr-daemon.exe|Programmes (*.exe)|*.exe",
                CheckFileExists = true
            })
            {
                string found = GoXlrControl.FindDaemon(config.GoXlrUtilityPath);
                if (found != null)
                    dialog.InitialDirectory = Path.GetDirectoryName(found);
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                txtGoXlrPath.Text = dialog.FileName;
                SaveGoXlrPath();
            }
        }
    }
}
