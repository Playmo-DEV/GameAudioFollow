using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Core;
using GameAudioFollow.GoXlr;

namespace GameAudioFollow.UI
{
    // Page « Mixer GoXLR » : les volumes de la page Mixer de GoXLR Utility (entrées, sorties, submix A / B
    // de la GoXLR Full) et la sourdine des canaux placés sur un potard. Chaque mouvement de curseur envoie
    // SetVolume / SetSubMixVolume à GoXLR Utility (seulement sur action de l'utilisateur) ; l'état relu
    // (potards physiques, interface de GoXLR Utility) remet les curseurs à jour.
    internal sealed partial class MainForm
    {
        private sealed class MixerRow
        {
            public string Channel;
            public string Label;
            public Label Name;
            public Slider A;
            public Label AValue;
            public Slider B;
            public Label BValue;
            public ToggleSwitch Link;
            public Button Mute;
            public DateTime EditedUntil; // curseur touché : l'état relu ne le fait pas sauter pendant ce temps
        }

        // Ordre et noms de la page Mixer de GoXLR Utility (goxlr-types, ChannelName).
        private static readonly string[] MixerInputs = { "Mic", "Chat", "Music", "Game", "Console", "LineIn", "System", "Sample" };
        private static readonly string[] MixerOutputs = { "Headphones", "MicMonitor", "LineOut" };

        private readonly List<MixerRow> mixerRows = new List<MixerRow>();
        private Label lblMixer, lblMixA, lblMixB, lblMixLink;
        private TableLayoutPanel mixerInputs, mixerOutputs;
        private DateTime mixerMessageUntil;
        private bool updatingMixer;

        private readonly object mixerLock = new object();
        private readonly Dictionary<string, string> mixerPending = new Dictionary<string, string>();
        private bool mixerSending;

        private static string MixerLabel(string channel)
        {
            switch (channel)
            {
                case "Mic": return "Micro";
                case "Chat": return "Chat";
                case "Music": return "Musique";
                case "Game": return "Jeu";
                case "Console": return "Console";
                case "LineIn": return "Line In";
                case "System": return "Système";
                case "Sample": return "Samples";
                case "Headphones": return "Casque";
                case "MicMonitor": return "Retour micro";
                case "LineOut": return "Line Out";
                default: return channel;
            }
        }

        private Control BuildMixerTab()
        {
            var page = new Panel();
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };

            lblMixer = Theme.Role(new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, 0, 0, Theme.Dp(6)),
                Font = new Font(Font, FontStyle.Bold),
                Text = "GoXLR : connexion…"
            }, ThemeRole.Status);

            mixerInputs = NewMixerTable(true);
            foreach (string channel in MixerInputs)
                AddMixerRow(mixerInputs, channel, true);
            mixerOutputs = NewMixerTable(false);
            foreach (string channel in MixerOutputs)
                AddMixerRow(mixerOutputs, channel, false);

            var help = Theme.Role(new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, Theme.Dp(10), 0, 0),
                Text = "Glisser un curseur (ou flèches du clavier, molette quand il a le focus) règle le volume dans GoXLR Utility, comme sa page Mixer. " +
                       "Les potards physiques et GoXLR Utility restent maîtres : leurs changements s'affichent ici. " +
                       "« Lié » : le mix B suit le mix A dans la même proportion."
            }, ThemeRole.Muted);
            WrapToWidth(page, help, Theme.Dp(30));

            scroll.Controls.Add(help);
            scroll.Controls.Add(mixerOutputs);
            scroll.Controls.Add(Docked(Caption("Sorties")));
            scroll.Controls.Add(mixerInputs);
            scroll.Controls.Add(Docked(Caption("Entrées")));
            scroll.Controls.Add(lblMixer);
            page.Controls.Add(scroll);
            SubHeader(page,
                "Volumes des canaux de la GoXLR, réglés directement dans GoXLR Utility. Rien n'est envoyé sans action de ta part.");
            ShowMixerState(null);
            return page;
        }

        private static Control Docked(Control c)
        {
            c.Dock = DockStyle.Top;
            return c;
        }

        // Colonnes : canal | mix A | % | mix B | % | lié | sourdine.
        private TableLayoutPanel NewMixerTable(bool inputs)
        {
            var table = Theme.Role(new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                ColumnCount = 7,
                RowCount = 1,
                Padding = new Padding(Theme.Dp(12), Theme.Dp(8), Theme.Dp(12), Theme.Dp(8))
            }, ThemeRole.Card);
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.Dp(132)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.Dp(42)));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, inputs ? 50 : 0));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, inputs ? Theme.Dp(42) : 0));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Theme.Dp(82)));

            // Hauteur fixe (lignes absolues) : un TableLayoutPanel en AutoSize écrase les colonnes en pourcentage.
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.Dp(26)));
            table.Height = table.Padding.Vertical + Theme.Dp(26);
            table.Controls.Add(HeaderLabel("Canal"), 0, 0);
            if (inputs)
            {
                lblMixA = HeaderLabel("Mix A");
                lblMixB = HeaderLabel("Mix B");
                lblMixLink = HeaderLabel("Lié");
                table.Controls.Add(lblMixA, 1, 0);
                table.SetColumnSpan(lblMixA, 2);
                table.Controls.Add(lblMixB, 3, 0);
                table.SetColumnSpan(lblMixB, 2);
                table.Controls.Add(lblMixLink, 5, 0);
            }
            else
            {
                Label volume = HeaderLabel("Volume");
                table.Controls.Add(volume, 1, 0);
                table.SetColumnSpan(volume, 2);
            }
            return table;
        }

        private static Label HeaderLabel(string text)
        {
            return Theme.Role(new Label
            {
                Text = text,
                AutoSize = true,
                AutoEllipsis = true,
                Margin = new Padding(3, 0, 3, Theme.Dp(4))
            }, ThemeRole.Muted);
        }

        private void AddMixerRow(TableLayoutPanel table, string channel, bool input)
        {
            int index = table.RowCount;
            table.RowCount = index + 1;
            table.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.Dp(38)));
            table.Height += Theme.Dp(38);
            var row = new MixerRow { Channel = channel, Label = MixerLabel(channel) };
            row.Name = new Label
            {
                Text = row.Label,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(3, Theme.Dp(4), 3, Theme.Dp(4)),
                Font = new Font(Theme.FontSemibold, 9f)
            };
            row.A = NewMixerSlider(row.Label + " (mix A)");
            row.AValue = ValueLabel();
            table.Controls.Add(row.Name, 0, index);
            table.Controls.Add(row.A, 1, index);
            table.Controls.Add(row.AValue, 2, index);
            row.A.ValueChanged += (s, e) =>
            {
                if (updatingMixer || !MixerConnected())
                    return;
                row.EditedUntil = DateTime.UtcNow.AddSeconds(1.5);
                row.AValue.Text = row.A.Value + " %";
                QueueMixer("v:" + channel, GoXlrControl.SetVolumeJson(lastGoXlr.Serial, channel, To255(row.A.Value)));
            };
            row.A.ValueCommitted += (s, e) => { if (!updatingMixer) Logger.Write("Mixer GoXLR : " + channel + " = " + row.A.Value + " %"); };

            if (input)
            {
                row.B = NewMixerSlider(row.Label + " (mix B)");
                row.BValue = ValueLabel();
                row.Link = new ToggleSwitch { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(Theme.Dp(6), Theme.Dp(4), 3, Theme.Dp(4)) };
                tips.SetToolTip(row.Link, "Lié : le volume du mix B suit celui du mix A (GoXLR Utility garde la proportion).");
                table.Controls.Add(row.B, 3, index);
                table.Controls.Add(row.BValue, 4, index);
                table.Controls.Add(row.Link, 5, index);
                row.B.ValueChanged += (s, e) =>
                {
                    if (updatingMixer || !MixerConnected())
                        return;
                    row.EditedUntil = DateTime.UtcNow.AddSeconds(1.5);
                    row.BValue.Text = row.B.Value + " %";
                    QueueMixer("b:" + channel, GoXlrControl.SetSubMixVolumeJson(lastGoXlr.Serial, channel, To255(row.B.Value)));
                };
                row.B.ValueCommitted += (s, e) => { if (!updatingMixer) Logger.Write("Mixer GoXLR : " + channel + " (mix B) = " + row.B.Value + " %"); };
                row.Link.CheckedChanged += (s, e) =>
                {
                    if (updatingMixer || !MixerConnected())
                        return;
                    row.EditedUntil = DateTime.UtcNow.AddSeconds(1.5);
                    Logger.Write("Mixer GoXLR : " + channel + " lien A/B " + (row.Link.Checked ? "activé" : "désactivé"));
                    QueueMixer("l:" + channel, GoXlrControl.SetSubMixLinkedJson(lastGoXlr.Serial, channel, row.Link.Checked));
                };
            }

            row.Mute = new Button { AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(Theme.Dp(6), Theme.Dp(2), 3, Theme.Dp(2)), Visible = false };
            row.Mute.Click += (s, e) =>
            {
                GoXlrFader fader = FaderFor(channel);
                if (fader != null)
                    SendGoXlr(new[] { Commands.GoXlrMute, fader.Name, fader.IsMuted ? "off" : "on" }, false);
            };
            table.Controls.Add(row.Mute, 6, index);
            mixerRows.Add(row);
        }

        private Slider NewMixerSlider(string name)
        {
            return new Slider
            {
                Minimum = 0,
                Maximum = 100,
                SmallChange = 1,
                LargeChange = 10,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(3, Theme.Dp(2), 3, Theme.Dp(2)),
                AccessibleName = name
            };
        }

        private static Label ValueLabel()
        {
            return Theme.Role(new Label
            {
                AutoSize = false,
                Width = Theme.Dp(40),
                Height = Theme.Dp(20),
                Anchor = AnchorStyles.Left,
                TextAlign = ContentAlignment.MiddleRight,
                Margin = new Padding(0)
            }, ThemeRole.Muted);
        }

        private static int To255(int percent)
        {
            return (int)Math.Round(percent * 255 / 100.0);
        }

        private static int ToPercent(int volume255)
        {
            return (int)Math.Round(volume255 * 100 / 255.0);
        }

        private bool MixerConnected()
        {
            return lastGoXlr != null && lastGoXlr.Connected && !string.IsNullOrEmpty(lastGoXlr.Serial);
        }

        private GoXlrFader FaderFor(string channel)
        {
            return lastGoXlr == null ? null
                : lastGoXlr.Faders.FirstOrDefault(f => string.Equals(f.Channel, channel, StringComparison.OrdinalIgnoreCase));
        }

        // ---------------- État ----------------

        private void ShowMixerState(GoXlrState state)
        {
            if (lblMixer == null)
                return;
            ThemePalette p = Theme.Current;
            bool connected = state != null && state.Connected;
            if (DateTime.UtcNow >= mixerMessageUntil)
            {
                lblMixer.Text = state == null ? "GoXLR : connexion…"
                    : connected ? "GoXLR " + state.Serial + " · profil " + state.Profile + " · réglages appliqués en direct dans GoXLR Utility"
                    : state.Error;
                lblMixer.ForeColor = connected ? p.Ok : p.Warning;
            }
            mixerInputs.Enabled = mixerOutputs.Enabled = connected;
            bool submix = connected && state.SubmixEnabled;
            if (lblMixA != null)
            {
                lblMixA.Text = submix ? "Mix A  →  " + MixOutputs(state, "A") : "Volume";
                lblMixB.Text = submix ? "Mix B  →  " + MixOutputs(state, "B") : "";
                lblMixB.Visible = lblMixLink.Visible = submix;
            }

            updatingMixer = true;
            try
            {
                DateTime now = DateTime.UtcNow;
                foreach (MixerRow row in mixerRows)
                {
                    int volume;
                    bool has = connected && state.Volumes.TryGetValue(row.Channel, out volume);
                    bool editing = now < row.EditedUntil || row.A.Capture || (row.B != null && row.B.Capture);
                    if (has && !editing)
                    {
                        state.Volumes.TryGetValue(row.Channel, out volume);
                        row.A.Value = ToPercent(volume);
                    }
                    row.AValue.Text = has ? row.A.Value + " %" : "–";

                    if (row.B != null)
                    {
                        int sub;
                        bool hasSub = submix && state.SubVolumes.TryGetValue(row.Channel, out sub);
                        row.B.Visible = row.BValue.Visible = row.Link.Visible = hasSub;
                        if (hasSub && !editing)
                        {
                            state.SubVolumes.TryGetValue(row.Channel, out sub);
                            row.B.Value = ToPercent(sub);
                            bool linked;
                            row.Link.Checked = state.SubLinked.TryGetValue(row.Channel, out linked) && linked;
                        }
                        row.BValue.Text = hasSub ? row.B.Value + " %" : "";
                    }

                    GoXlrFader fader = connected ? FaderFor(row.Channel) : null;
                    row.Name.Text = fader == null ? row.Label : row.Label + " · " + fader.Name;
                    tips.SetToolTip(row.Name, fader == null ? row.Label : row.Label + " : sur le potard " + fader.Name + " de la GoXLR");
                    row.Name.ForeColor = ChannelColor(row.Channel, p);
                    row.Mute.Visible = fader != null;
                    if (fader != null)
                    {
                        row.Mute.Text = fader.IsMuted ? "Rétablir" : "Couper";
                        row.Mute.ForeColor = fader.IsMuted ? p.Warning : p.Text;
                        tips.SetToolTip(row.Mute, MuteText(fader) + " — clic : " + (fader.IsMuted ? "rétablir" : "couper") + " le potard " + fader.Name);
                    }
                }
            }
            finally
            {
                updatingMixer = false;
            }
        }

        private static string MixOutputs(GoXlrState state, string mix)
        {
            string[] outputs = state.SubOutputs.Where(o => o.Value == mix).Select(o => GoXlrControl.OutputLabel(o.Key)).ToArray();
            return outputs.Length == 0 ? "aucune sortie" : string.Join(", ", outputs);
        }

        private void SetMixerMessage(string message, bool warning)
        {
            mixerMessageUntil = DateTime.UtcNow.AddSeconds(5);
            lblMixer.Text = message;
            lblMixer.ForeColor = warning ? Theme.Current.Warning : Theme.Current.Ok;
        }

        // ---------------- Envoi ----------------

        // Pendant un glissement, seule la dernière valeur de chaque curseur part (les intermédiaires
        // sont remplacées) ; une seule connexion à GoXLR Utility à la fois.
        private void QueueMixer(string key, string json)
        {
            lock (mixerLock)
            {
                mixerPending[key] = json;
                if (mixerSending)
                    return;
                mixerSending = true;
            }
            ThreadPool.QueueUserWorkItem(_ => MixerWorker());
        }

        private void MixerWorker()
        {
            string error = null;
            try
            {
                using (var connection = new GoXlrConnection())
                {
                    while (true)
                    {
                        KeyValuePair<string, string> next;
                        lock (mixerLock)
                        {
                            if (mixerPending.Count == 0)
                            {
                                mixerSending = false;
                                break;
                            }
                            next = mixerPending.First();
                            mixerPending.Remove(next.Key);
                        }
                        try
                        {
                            string refused = GoXlrControl.ErrorOf(connection.Send(next.Value));
                            if (refused != null)
                                error = "GoXLR Utility a refusé le réglage : " + refused;
                        }
                        catch (Exception ex)
                        {
                            error = "GoXLR Utility injoignable : " + ex.Message;
                        }
                    }
                }
            }
            finally
            {
                lock (mixerLock)
                {
                    if (mixerSending && mixerPending.Count == 0)
                        mixerSending = false;
                }
            }
            if (bridge != null)
                bridge.RefreshGoXlrState();
            if (error != null)
            {
                string message = error;
                InvokeSafe(() =>
                {
                    Logger.Write("GoXLR : " + message);
                    SetMixerMessage(message, true);
                });
            }
        }
    }
}
