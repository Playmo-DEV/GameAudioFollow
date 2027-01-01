using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using GameAudioFollow.Audio;
using GameAudioFollow.Core;

namespace GameAudioFollow.UI
{
    // Page « Cartes son » : toutes les cartes son détectées (réelles et virtuelles), chacune avec une façade
    // dessinée adaptée à son modèle. Pilotage :
    //   - cartes réelles : volume et muet Windows des sorties, vumètres ; les entrées sont en lecture seule ;
    //   - Voicemeeter : API officielle (gain, muet, routage A1…B3) ;
    //   - SteelSeries Sonar : interface locale non officielle de GG (volumes, muet, ChatMix ; micro en lecture).
    // Rien n'est envoyé sans geste de l'utilisateur ; la sortie par défaut de Windows n'est jamais touchée.
    internal sealed partial class MainForm
    {
        private FlowLayoutPanel cardList, cardBar;
        private SoundCardView cardView;
        private Label lblCard, lblCardNote;
        private ToggleSwitch chkListen;
        private System.Windows.Forms.Timer cardTimer;
        private List<SoundCard> cards = new List<SoundCard>();
        private string cardsSignature, selectedCardKey;
        private DateTime nextDetect;
        private readonly List<EndpointHandle> cardHandles = new List<EndpointHandle>();
        private VoicemeeterRemote voicemeeter;
        private readonly Dictionary<string, string> vmLabels = new Dictionary<string, string>();
        private DateTime vmLabelsAt;

        private SonarClient sonar;
        private volatile SonarClient.State sonarState;
        private volatile bool sonarRunning;
        private readonly object sonarLock = new object();
        private readonly Dictionary<string, Action> sonarPending = new Dictionary<string, Action>();
        private bool sonarSending;

        private static readonly Color[] StripColors =
        {
            Color.FromArgb(255, 230, 40, 220), Color.FromArgb(255, 0, 220, 255), Color.FromArgb(255, 140, 255, 40),
            Color.FromArgb(255, 255, 150, 30), Color.FromArgb(255, 80, 120, 255), Color.FromArgb(255, 255, 70, 120),
            Color.FromArgb(255, 60, 230, 160), Color.FromArgb(255, 200, 160, 255)
        };

        private Control BuildCardsTab()
        {
            var page = new Panel();
            var body = new Panel { Dock = DockStyle.Fill };
            cardList = new FlowLayoutPanel
            {
                Dock = DockStyle.Left,
                Width = Theme.Dp(236),
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoScroll = true,
                Padding = new Padding(0, 0, Theme.Dp(8), 0)
            };
            var detail = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Theme.Dp(14), 0, 0, 0) };
            cardView = new SoundCardView { Dock = DockStyle.Fill, Font = new Font(Theme.FontText, 9f) };
            cardView.LevelChanged += OnCardLevel;
            cardView.MuteClicked += OnCardMute;
            cardView.ToggleClicked += OnCardToggle;
            cardView.ChatMixChanged += OnCardChatMix;

            lblCard = Theme.Role(new Label { Dock = DockStyle.Top, AutoSize = true, Font = new Font(Theme.FontSemibold, 11f), Text = "Recherche des cartes son…" }, ThemeRole.Title);
            lblCardNote = Theme.Role(new Label { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, Theme.Dp(2), 0, Theme.Dp(4)) }, ThemeRole.Muted);
            WrapToWidth(detail, lblCardNote, Theme.Dp(20));
            cardBar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(0, 0, 0, Theme.Dp(6)) };
            chkListen = new ToggleSwitch { Text = "Vumètres des entrées", AutoSize = true, Margin = new Padding(0, Theme.Dp(6), Theme.Dp(14), 3) };
            chkListen.CheckedChanged += (s, e) =>
            {
                foreach (EndpointHandle h in cardHandles)
                    h.Listen(chkListen.Checked);
            };
            tips.SetToolTip(chkListen, "Ouvre les entrées de la carte comme un enregistrement (rien n'est enregistré) pour que Windows calcule leur niveau.\r\n" +
                                       "Windows affiche alors l'icône « micro utilisé ». Se coupe en quittant la page.");

            detail.Controls.Add(cardView);
            detail.Controls.Add(cardBar);
            detail.Controls.Add(lblCardNote);
            detail.Controls.Add(lblCard);
            body.Controls.Add(detail);
            body.Controls.Add(cardList);
            page.Controls.Add(body);
            PageHeader(page, "Cartes son",
                "Toutes tes cartes son, réelles et virtuelles, avec une façade adaptée à chaque modèle. " +
                "Rien n'est envoyé sans action de ta part, et la sortie par défaut de Windows n'est jamais modifiée.");

            cardTimer = new System.Windows.Forms.Timer { Interval = 50 };
            cardTimer.Tick += (s, e) => CardsTick();
            page.VisibleChanged += (s, e) => UpdateCardsActive(page);
            VisibleChanged += (s, e) => UpdateCardsActive(page);
            return page;
        }

        private void UpdateCardsActive(Control page)
        {
            bool active = page.Visible && Visible && !IsDisposed;
            if (active == cardTimer.Enabled)
                return;
            if (active)
            {
                nextDetect = DateTime.MinValue;
                cardsSignature = null;
                cardTimer.Start();
                CardsTick();
            }
            else
            {
                cardTimer.Stop();
                ReleaseCard(); // coupe aussi les vumètres des entrées
            }
        }

        // ---------------- Liste des cartes ----------------

        private void RefreshCardList()
        {
            List<SoundCard> found;
            try { found = SoundCards.Detect(); }
            catch (Exception ex)
            {
                Logger.Write("Cartes son : détection impossible : " + ex.Message);
                return;
            }
            // Voicemeeter / Sonar installés mais sans périphérique actif : affichés quand même.
            if (!found.Any(c => c.Family == CardFamily.Voicemeeter) && VoicemeeterRemote.Installed)
                found.Add(new SoundCard { Key = "voicemeeter", Name = "Voicemeeter", Family = CardFamily.Voicemeeter });
            if (!found.Any(c => c.Family == CardFamily.Sonar) && SonarClient.Installed)
                found.Add(new SoundCard { Key = "sonar", Name = "SteelSeries Sonar", Family = CardFamily.Sonar });

            string signature = string.Join(";", found.Select(c => c.Signature));
            cards = found;
            if (signature == cardsSignature)
                return;
            cardsSignature = signature;
            if (selectedCardKey == null || selectedCardKey != VirtualKey && !cards.Any(c => c.Key == selectedCardKey))
                selectedCardKey = cards.Count == 0 ? VirtualKey : cards[0].Key;

            cardList.SuspendLayout();
            foreach (Control c in cardList.Controls.Cast<Control>().ToList())
                c.Dispose();
            foreach (SoundCard card in cards)
            {
                SoundCard current = card;
                var button = new Button
                {
                    Text = card.Name + "\r\n" + Capability(card),
                    TextAlign = ContentAlignment.MiddleLeft,
                    Width = Theme.Dp(220),
                    Height = Theme.Dp(52),
                    Margin = new Padding(0, 0, 0, Theme.Dp(6)),
                    Tag = card.Key
                };
                button.Click += (s, e) => SelectCard(current.Key);
                tips.SetToolTip(button, card.FamilyLabel + " · " + card.Endpoints.Count + " entrée(s) / sortie(s) Windows");
                Theme.Role(button, card.Key == selectedCardKey ? ThemeRole.Primary : ThemeRole.None);
                cardList.Controls.Add(button);
                Theme.Apply(button);
            }
            var add = new Button
            {
                Text = "＋  Carte son virtuelle\r\nVoicemeeter, VB-CABLE, Sonar",
                TextAlign = ContentAlignment.MiddleLeft,
                Width = Theme.Dp(220),
                Height = Theme.Dp(52),
                Margin = new Padding(0, Theme.Dp(6), 0, Theme.Dp(6)),
                Tag = VirtualKey
            };
            add.Click += (s, e) => SelectCard(VirtualKey);
            tips.SetToolTip(add, "Liens officiels pour installer une carte son virtuelle gratuite");
            Theme.Role(add, selectedCardKey == VirtualKey ? ThemeRole.Primary : ThemeRole.None);
            cardList.Controls.Add(add);
            Theme.Apply(add);
            cardList.ResumeLayout();
            SelectCard(selectedCardKey);
        }

        private static string Capability(SoundCard card)
        {
            switch (card.Family)
            {
                case CardFamily.GoXlr: return "Contrôle complet (GoXLR Utility)";
                case CardFamily.Voicemeeter: return "Contrôle complet (API officielle)";
                case CardFamily.Sonar: return "Contrôle non officiel (GG)";
                default: return "Volume, muet, vumètres";
            }
        }

        private SoundCard SelectedCard { get { return cards.FirstOrDefault(c => c.Key == selectedCardKey); } }

        private void SelectCard(string key)
        {
            ReleaseCard();
            selectedCardKey = key;
            foreach (Button b in cardList.Controls.OfType<Button>())
            {
                Theme.Role(b, (string)b.Tag == key ? ThemeRole.Primary : ThemeRole.None);
                Theme.Apply(b);
                b.Invalidate();
            }
            SoundCard card = SelectedCard;
            cardBar.Controls.Clear();
            if (key == VirtualKey)
            {
                ShowVirtualOffer();
                return;
            }
            if (card == null)
            {
                lblCard.Text = "Aucune carte son active";
                lblCardNote.Text = "";
                cardView.Model = null;
                return;
            }
            lblCard.Text = card.Name + "  ·  " + card.FamilyLabel;
            lblCardNote.Text = Note(card);

            if (card.Family != CardFamily.Voicemeeter)
                foreach (SoundEndpoint endpoint in card.Endpoints)
                {
                    var handle = new EndpointHandle(endpoint);
                    if (chkListen.Checked)
                        handle.Listen(true);
                    cardHandles.Add(handle);
                }

            if (card.Family == CardFamily.GoXlr && goXlrHub != null)
                AddCardButton("Ouvrir la console GoXLR", true, () => ShowPage(pages.IndexOf(goXlrHub)));
            AppTakeover.KnownApp app = AppTakeover.AppFor(card.Family);
            if (app != null)
                AddCardButton(app.WebUrl != null ? "Ouvrir " + app.Name + " (navigateur)" : "Afficher l'app " + app.Name, false, () => ShowOriginalApp(app, card));
            if (card.Family == CardFamily.Voicemeeter)
                AddCardButton("Redémarrer le moteur audio", false, () =>
                {
                    if (voicemeeter == null) return;
                    Logger.Write("Voicemeeter : redémarrage du moteur audio demandé");
                    voicemeeter.Set("Command.Restart", 1f);
                });
            if (card.Family == CardFamily.Sonar)
                StartSonar();
            if (card.Family != CardFamily.Voicemeeter && card.Endpoints.Any(e => e.Capture))
                cardBar.Controls.Add(chkListen);
            AddCardButton("Son de Windows", false, () => OpenUri("ms-settings:sound"));
            if (card.Family != CardFamily.Voicemeeter && card.Family != CardFamily.Sonar)
                AddCardButton("Volume par application", false, () => OpenUri("ms-settings:apps-volume"));
            if (app != null && app.WebUrl == null)
                cardBar.Controls.Add(TakeoverSwitch());
            Theme.Apply(cardBar);
            CardsTick();
        }

        private ToggleSwitch takeoverSwitch;

        private ToggleSwitch TakeoverSwitch()
        {
            if (takeoverSwitch == null)
            {
                takeoverSwitch = new ToggleSwitch { Text = "GameAudioFollow prend le dessus", AutoSize = true, Margin = new Padding(Theme.Dp(6), Theme.Dp(6), Theme.Dp(14), 3) };
                takeoverSwitch.Checked = AppTakeover.Enabled;
                takeoverSwitch.CheckedChanged += (s, e) => AppTakeover.SetByUser(takeoverSwitch.Checked);
                tips.SetToolTip(takeoverSwitch, "Le logiciel d'origine continue de tourner en fond (pilote, moteur audio, icône près de l'horloge),\r\n" +
                                                "mais sa fenêtre est masquée de la barre des tâches : tout se règle ici.\r\n" +
                                                "« Afficher l'app » la ramène ; elle se masque de nouveau quand tu la réduis.");
            }
            takeoverSwitch.Checked = AppTakeover.Enabled;
            return takeoverSwitch;
        }

        private void ShowOriginalApp(AppTakeover.KnownApp app, SoundCard card)
        {
            if (AppTakeover.Show(app))
                return;
            if (card.Family == CardFamily.Voicemeeter)
            {
                if (voicemeeter == null) voicemeeter = new VoicemeeterRemote();
                Logger.Write("Cartes son : lancement de Voicemeeter");
                AppTakeover.MarkShown(app);
                voicemeeter.Launch();
                return;
            }
            MessageBox.Show(this, app.Name + " n'est pas lancé." + (app.WebUrl != null ? "" : " Démarre-le depuis le menu Démarrer : GameAudioFollow le gardera en fond."),
                            "Cartes son", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // ---------------- Cartes son virtuelles (liens officiels) ----------------

        private const string VirtualKey = "virtual";

        private void ShowVirtualOffer()
        {
            bool dedicated = cards.Any(c => c.Family != CardFamily.Generic && c.Family != CardFamily.Realtek && c.Family != CardFamily.Screens);
            lblCard.Text = "Ajouter une carte son virtuelle";
            lblCardNote.Text = (dedicated ? "" : "Aucune carte son dédiée détectée : une carte son virtuelle gratuite te donne une table de mixage complète (plusieurs sources, routage, effets), pilotable ici. ") +
                "Télécharge-la uniquement depuis le site officiel de l'éditeur (boutons ci-dessous) ; une fois installée, elle apparaît dans la liste à gauche.\r\n\r\n" +
                "• Voicemeeter (VB-Audio, gratuit, don conseillé) : table de mixage virtuelle, 3 versions (Voicemeeter, Banana, Potato). Pilotée entièrement depuis GameAudioFollow.\r\n" +
                "• VB-CABLE (VB-Audio, gratuit) : un simple câble audio virtuel (une sortie reliée à une entrée), pour envoyer le son d'une appli vers une autre.\r\n" +
                "• SteelSeries Sonar (dans SteelSeries GG, gratuit, compte SteelSeries) : canaux Jeu / Chat / Média / Aux, ChatMix, égaliseur. Volumes et ChatMix pilotés ici.";
            cardView.Model = null;
            AddCardButton("Voicemeeter · vb-audio.com", true, () => OpenUri("https://vb-audio.com/Voicemeeter/"));
            AddCardButton("VB-CABLE · vb-audio.com", false, () => OpenUri("https://vb-audio.com/Cable/"));
            AddCardButton("SteelSeries GG (Sonar) · steelseries.com", false, () => OpenUri("https://steelseries.com/gg"));
            Theme.Apply(cardBar);
        }

        private void AddCardButton(string text, bool primary, Action action)
        {
            var button = Theme.Role(new Button { Text = text, AutoSize = true, Margin = new Padding(0, Theme.Dp(2), Theme.Dp(8), 3) }, primary ? ThemeRole.Primary : ThemeRole.None);
            button.Click += (s, e) => action();
            cardBar.Controls.Add(button);
        }

        private static void OpenUri(string uri)
        {
            try { Process.Start(new ProcessStartInfo(uri) { UseShellExecute = true }); }
            catch (Exception ex) { Logger.Write("Ouverture impossible : " + uri + " : " + ex.Message); }
        }

        private static string Note(SoundCard card)
        {
            switch (card.Family)
            {
                case CardFamily.GoXlr:
                    return "Ici : volume Windows de chaque canal de la GoXLR. Tous ses réglages (potards, effets, samples) sont dans la console GoXLR.";
                case CardFamily.Voicemeeter:
                    return "Pilotée par l'API officielle de Voicemeeter : gain, muet, mono, solo et routage A1…B3 de chaque bande ; gain, muet, mono et égaliseur de chaque bus, suivis en temps réel. Voicemeeter reste le moteur audio (en fond).";
                case CardFamily.Sonar:
                    return "Interface locale de SteelSeries GG, non documentée par SteelSeries : peut cesser de fonctionner après une mise à jour de GG. Le micro est en lecture seule.";
                case CardFamily.Focusrite:
                    return "Les anneaux montrent le niveau des entrées, comme sur l'appareil. Le gain, le 48 V et Air se règlent sur la carte ou dans Focusrite Control : ils ne sont pas lisibles par une autre appli.";
                case CardFamily.Rode:
                    return "Canaux USB du RØDECaster. Les potards et réglages des pistes restent sur l'appareil : aucune interface publique ne permet de les lire.";
                default:
                    return "Volume et muet Windows des sorties, vumètres en direct. Les entrées sont en lecture seule.";
            }
        }

        private void ReleaseCard()
        {
            foreach (EndpointHandle h in cardHandles)
                h.Dispose();
            cardHandles.Clear();
            sonarRunning = false;
        }

        // ---------------- Mise à jour (50 ms, seulement page affichée) ----------------

        private void CardsTick()
        {
            if (DateTime.UtcNow >= nextDetect)
            {
                nextDetect = DateTime.UtcNow.AddSeconds(3);
                RefreshCardList();
            }
            SoundCard card = SelectedCard;
            if (card == null)
                return;
            try
            {
                if (card.Family == CardFamily.Voicemeeter)
                    cardView.Model = VoicemeeterModel();
                else if (card.Family == CardFamily.Sonar)
                    cardView.Model = SonarModel(card);
                else
                    cardView.Model = WindowsModel(card);
            }
            catch (Exception ex)
            {
                Logger.Write("Cartes son : " + ex.Message);
            }
        }

        private static readonly Regex HeadphoneName = new Regex("casque|headphone|phones|écouteur", RegexOptions.IgnoreCase);

        private DeskModel WindowsModel(SoundCard card)
        {
            var m = new DeskModel { Brand = BrandOf(card), Model = card.Name, Style = DeskStyle.Console };
            switch (card.Family)
            {
                case CardFamily.Focusrite:
                    m.Style = DeskStyle.Interface;
                    m.Body = Color.FromArgb(255, 176, 24, 36);
                    m.Accent = Color.FromArgb(255, 245, 245, 245);
                    break;
                case CardFamily.MAudio:
                    m.Style = DeskStyle.Interface;
                    m.Body = Color.FromArgb(255, 38, 40, 44);
                    m.Accent = Color.FromArgb(255, 0, 150, 255);
                    break;
                case CardFamily.Rode:
                    m.Body = Color.FromArgb(255, 26, 26, 28);
                    m.Accent = Color.FromArgb(255, 230, 45, 55);
                    break;
                case CardFamily.Logitech:
                    m.Style = DeskStyle.Interface; // enceintes : une molette de volume, comme l'appareil
                    m.Body = Color.FromArgb(255, 30, 31, 35);
                    m.Accent = Color.FromArgb(255, 0, 180, 255);
                    break;
                case CardFamily.Elgato:
                    m.Body = Color.FromArgb(255, 28, 31, 40);
                    m.Accent = Color.FromArgb(255, 70, 130, 255);
                    break;
                case CardFamily.Screens:
                    m.Body = Color.FromArgb(255, 38, 40, 46);
                    m.Accent = Color.FromArgb(255, 120, 160, 255);
                    break;
                default:
                    m.Body = Color.FromArgb(255, 44, 46, 50);
                    m.Accent = Color.FromArgb(255, 0, 200, 255);
                    break;
            }
            int i = 0;
            foreach (EndpointHandle h in cardHandles)
            {
                SoundEndpoint e = h.Endpoint;
                float level;
                bool muted;
                bool read = h.TryRead(out level, out muted);
                // Une entrée qui porte le nom d'une sortie de la même carte (GoXLR : « Sample » existe dans les deux
                // sens) : « (entrée) » ajouté, sinon on croit lire le vumètre de la sortie.
                string label = e.ShortName;
                if (e.Capture && card.Endpoints.Any(o => !o.Capture && string.Equals(o.ShortName, e.ShortName, StringComparison.OrdinalIgnoreCase)))
                    label = (card.Family == CardFamily.GoXlr && e.ShortName.Equals("Sample", StringComparison.OrdinalIgnoreCase) ? "Sampler" : e.ShortName) + " (entrée)";
                string routing = null;
                if (card.Family == CardFamily.GoXlr && e.Capture && !e.ShortName.StartsWith("Chat Mic", StringComparison.OrdinalIgnoreCase))
                    routing = e.ShortName.StartsWith("Sample", StringComparison.OrdinalIgnoreCase)
                        ? " · entrée d'enregistrement du Sampler : le GoXLR y envoie le micro tant que « Micro → Sampler » est actif dans son routage (normal)"
                        : " · mix envoyé au stream : contient le micro et les canaux routés vers « Stream » dans le GoXLR";
                var strip = new DeskStrip
                {
                    Key = e.Id,
                    Label = label,
                    Sub = e.SampleRate > 0 ? (e.SampleRate / 1000.0).ToString("0.#") + " kHz" : null,
                    Input = e.Capture,
                    HasLevel = read,
                    Level = level,
                    CanEdit = h.CanWrite,
                    Peaks = h.Peaks(),
                    Channels = Math.Max(1, Math.Min(8, e.Channels)),
                    HasMute = read,
                    Muted = muted,
                    CanMute = h.CanWrite,
                    Headphones = !e.Capture && HeadphoneName.IsMatch(e.ShortName),
                    Color = StripColors[i++ % StripColors.Length],
                    Note = e.Format + (e.Capture ? (e.IsMicrophone ? " · micro : jamais modifié par l'appli" : " · entrée : lecture seule") +
                                                   (h.Listening ? "" : " · vumètre : active « Vumètres des entrées »") + (routing ?? "") : "")
                };
                m.Strips.Add(strip);
            }
            if (card.Family == CardFamily.Rode)
            {
                SoundEndpoint first = card.Endpoints.FirstOrDefault();
                m.Screen = new[]
                {
                    card.Name,
                    card.Endpoints.Count(e => !e.Capture) + " sortie(s) · " + card.Endpoints.Count(e => e.Capture) + " entrée(s) USB",
                    first == null ? "" : first.Format,
                    "Pistes et potards : sur l'appareil"
                };
            }
            if (m.Strips.Count == 0)
                m.Message = "Aucune entrée ni sortie active sur cette carte.";
            return m;
        }

        private static string BrandOf(SoundCard card)
        {
            switch (card.Family)
            {
                case CardFamily.Focusrite: return "Focusrite";
                case CardFamily.MAudio: return "M-Audio";
                case CardFamily.Rode: return "RØDE";
                default: return card.FamilyLabel;
            }
        }

        // ---------------- Voicemeeter ----------------

        private DeskModel VoicemeeterModel()
        {
            if (voicemeeter == null)
                voicemeeter = new VoicemeeterRemote();
            string error = voicemeeter.Connect();
            int kind = error == null ? voicemeeter.Kind : 0;
            var m = new DeskModel
            {
                Brand = "VB-Audio",
                Model = voicemeeter.KindName,
                Body = Color.FromArgb(255, 34, 40, 52),
                Accent = Color.FromArgb(255, 80, 200, 255),
                InputsCaption = "Bandes d'entrée",
                OutputsCaption = "Bus de sortie"
            };
            VoicemeeterRemote.Layout layout = VoicemeeterRemote.LayoutFor(kind == 0 ? 2 : kind);
            if (kind != 0)
            {
                bool dirty = voicemeeter.Dirty; // rafraîchit les paramètres côté API
                if (dirty || DateTime.UtcNow >= vmLabelsAt)
                {
                    vmLabelsAt = DateTime.UtcNow.AddSeconds(2);
                    for (int i = 0; i < layout.StripCount; i++)
                        vmLabels["Strip[" + i + "]"] = voicemeeter.GetText("Strip[" + i + "].Label");
                    for (int j = 0; j < layout.Buses.Length; j++)
                        vmLabels["Bus[" + j + "]"] = voicemeeter.GetText("Bus[" + j + "].Label");
                }
                lblCard.Text = "Voicemeeter  ·  " + voicemeeter.KindName;
            }
            else
                m.Message = error ?? "Voicemeeter ne tourne pas. Clique « Lancer Voicemeeter ».";

            for (int i = 0; i < layout.StripCount; i++)
            {
                string key = "Strip[" + i + "]";
                string label;
                vmLabels.TryGetValue(key, out label);
                int ch = layout.StripChannel(i);
                var strip = new DeskStrip
                {
                    Key = key,
                    Label = string.IsNullOrEmpty(label) ? VoicemeeterRemote.DefaultStripName(layout, i) : label,
                    Sub = i < layout.PhysicalStrips ? "matérielle" : "virtuelle",
                    Input = true,
                    HasLevel = true,
                    CanEdit = kind != 0,
                    Min = -60f,
                    Max = 12f,
                    Decibels = true,
                    Level = kind == 0 ? 0f : voicemeeter.Get(key + ".Gain"),
                    Peaks = kind == 0 ? new float[0] : new[] { voicemeeter.Level(1, ch), voicemeeter.Level(1, ch + 1) },
                    HasMute = true,
                    CanMute = kind != 0,
                    Muted = kind != 0 && voicemeeter.Get(key + ".Mute") > 0.5f,
                    Color = i < layout.PhysicalStrips ? Color.FromArgb(255, 80, 200, 255) : Color.FromArgb(255, 140, 255, 80)
                };
                foreach (string bus in layout.Buses)
                    strip.Toggles.Add(new DeskToggle { Key = bus, Label = bus, On = kind != 0 && voicemeeter.Get(key + "." + bus) > 0.5f });
                // Comme dans Voicemeeter : mono et solo de chaque bande.
                strip.Toggles.Add(new DeskToggle { Key = "Mono", Label = "Mono", On = kind != 0 && voicemeeter.Get(key + ".Mono") > 0.5f });
                strip.Toggles.Add(new DeskToggle { Key = "Solo", Label = "Solo", On = kind != 0 && voicemeeter.Get(key + ".Solo") > 0.5f });
                m.Strips.Add(strip);
            }
            for (int j = 0; j < layout.Buses.Length; j++)
            {
                string key = "Bus[" + j + "]";
                string label;
                vmLabels.TryGetValue(key, out label);
                var busStrip = new DeskStrip
                {
                    Key = key,
                    Label = string.IsNullOrEmpty(label) ? layout.Buses[j] : label,
                    Sub = layout.Buses[j],
                    Input = false,
                    HasLevel = true,
                    CanEdit = kind != 0,
                    Min = -60f,
                    Max = 12f,
                    Decibels = true,
                    Level = kind == 0 ? 0f : voicemeeter.Get(key + ".Gain"),
                    Peaks = kind == 0 ? new float[0] : new[] { voicemeeter.Level(3, j * 8), voicemeeter.Level(3, j * 8 + 1) },
                    HasMute = true,
                    CanMute = kind != 0,
                    Muted = kind != 0 && voicemeeter.Get(key + ".Mute") > 0.5f,
                    Color = layout.Buses[j].StartsWith("A") ? Color.FromArgb(255, 255, 170, 40) : Color.FromArgb(255, 200, 120, 255)
                };
                // Mono et égaliseur du bus, comme dans Voicemeeter.
                busStrip.Toggles.Add(new DeskToggle { Key = "Mono", Label = "Mono", On = kind != 0 && voicemeeter.Get(key + ".Mono") > 0.5f });
                busStrip.Toggles.Add(new DeskToggle { Key = "EQ.on", Label = "EQ", On = kind != 0 && voicemeeter.Get(key + ".EQ.on") > 0.5f });
                m.Strips.Add(busStrip);
            }
            return m;
        }

        // ---------------- SteelSeries Sonar ----------------

        private void StartSonar()
        {
            if (sonar == null)
                sonar = new SonarClient();
            if (sonarRunning)
                return;
            sonarRunning = true;
            var thread = new Thread(() =>
            {
                while (sonarRunning)
                {
                    sonarState = sonar.Read();
                    Thread.Sleep(sonarState.Error == null ? 400 : 2000);
                }
            }) { IsBackground = true, Name = "GameAudioFollow.Sonar" };
            thread.Start();
        }

        private static readonly Dictionary<string, Color> SonarColors = new Dictionary<string, Color>
        {
            { "master", Color.FromArgb(255, 255, 120, 20) }, { "game", Color.FromArgb(255, 120, 230, 60) },
            { "chatRender", Color.FromArgb(255, 60, 170, 255) }, { "media", Color.FromArgb(255, 190, 110, 255) },
            { "aux", Color.FromArgb(255, 255, 210, 40) }, { "chatCapture", Color.FromArgb(255, 255, 90, 90) }
        };

        // Périphérique Windows correspondant à un canal Sonar (pour le vumètre).
        private EndpointHandle SonarEndpoint(string channel)
        {
            foreach (EndpointHandle h in cardHandles)
            {
                string n = h.Endpoint.Name;
                bool cap = h.Endpoint.Capture;
                if ((channel == "game" && !cap && (n.Contains("Gaming") || n.Contains("Game"))) ||
                    (channel == "chatRender" && !cap && n.Contains("Chat")) ||
                    (channel == "media" && !cap && n.Contains("Media")) ||
                    (channel == "aux" && !cap && n.Contains("Aux")) ||
                    (channel == "chatCapture" && cap))
                    return h;
            }
            return null;
        }

        private DeskModel SonarModel(SoundCard card)
        {
            SonarClient.State state = sonarState;
            var m = new DeskModel
            {
                Brand = "SteelSeries",
                Model = "Sonar",
                Body = Color.FromArgb(255, 24, 24, 27),
                Accent = Color.FromArgb(255, 255, 120, 20),
                InputsCaption = "Micro",
                OutputsCaption = "Canaux",
                Screen = new[] { "Sonar", state == null ? "Connexion…" : state.Error != null ? "Hors ligne" : "Mode " + (state.Mode == "classic" ? "classique" : "streamer"), "Interface non officielle de GG" }
            };
            bool ok = state != null && state.Error == null && state.Mode == "classic";
            if (state == null)
                m.Message = "Connexion à SteelSeries GG…";
            else if (state.Error != null)
                m.Message = state.Error;
            else if (state.Mode != "classic")
                m.Message = "Sonar est en mode Streamer : cette version test ne gère que le mode classique.";
            foreach (string channel in SonarClient.Channels)
            {
                EndpointHandle h = channel == "master" ? null : SonarEndpoint(channel);
                float volume;
                bool muted;
                bool mic = channel == "chatCapture";
                m.Strips.Add(new DeskStrip
                {
                    Key = channel,
                    Label = SonarClient.Label(channel),
                    Input = mic,
                    HasLevel = ok && state.Volume.TryGetValue(channel, out volume),
                    Level = ok && state.Volume.TryGetValue(channel, out volume) ? volume : 0f,
                    CanEdit = ok && !mic,
                    Peaks = h == null ? new float[0] : h.Peaks(),
                    HasMute = ok,
                    Muted = ok && state.Muted.TryGetValue(channel, out muted) && muted,
                    CanMute = ok && !mic,
                    Color = SonarColors[channel],
                    Note = mic ? "micro : jamais modifié par l'appli" : null
                });
            }
            m.HasChatMix = ok && state.HasChatMix;
            m.ChatMix = ok ? state.ChatMix : 0f;
            return m;
        }

        // Une seule requête à la fois vers Sonar ; seule la dernière valeur de chaque réglage part.
        private void QueueSonar(string key, Action action)
        {
            lock (sonarLock)
            {
                sonarPending[key] = action;
                if (sonarSending)
                    return;
                sonarSending = true;
            }
            ThreadPool.QueueUserWorkItem(_ =>
            {
                while (true)
                {
                    Action next;
                    lock (sonarLock)
                    {
                        if (sonarPending.Count == 0)
                        {
                            sonarSending = false;
                            return;
                        }
                        KeyValuePair<string, Action> first = sonarPending.First();
                        sonarPending.Remove(first.Key);
                        next = first.Value;
                    }
                    try { next(); }
                    catch (Exception ex)
                    {
                        string message = ex.Message;
                        InvokeSafe(() => Logger.Write("Sonar : réglage refusé : " + message));
                    }
                }
            });
        }

        // ---------------- Gestes de l'utilisateur ----------------

        private void OnCardLevel(DeskStrip strip, float value)
        {
            SoundCard card = SelectedCard;
            if (card == null || !strip.CanEdit)
                return;
            if (card.Family == CardFamily.Voicemeeter)
                voicemeeter.Set(strip.Key + ".Gain", value);
            else if (card.Family == CardFamily.Sonar)
                QueueSonar("v:" + strip.Key, () => sonar.SetVolume(strip.Key, value));
            else
            {
                EndpointHandle h = cardHandles.FirstOrDefault(x => x.Endpoint.Id == strip.Key);
                if (h != null)
                    h.SetLevel(value);
            }
        }

        private void OnCardMute(DeskStrip strip)
        {
            SoundCard card = SelectedCard;
            if (card == null || !strip.CanMute)
                return;
            bool mute = !strip.Muted;
            Logger.Write("Cartes son : " + card.Name + " · " + strip.Label + (mute ? " coupé" : " rétabli"));
            if (card.Family == CardFamily.Voicemeeter)
                voicemeeter.Set(strip.Key + ".Mute", mute ? 1f : 0f);
            else if (card.Family == CardFamily.Sonar)
                QueueSonar("m:" + strip.Key, () => sonar.SetMute(strip.Key, mute));
            else
            {
                EndpointHandle h = cardHandles.FirstOrDefault(x => x.Endpoint.Id == strip.Key);
                if (h != null)
                    h.SetMute(mute);
            }
            CardsTick();
        }

        private void OnCardToggle(DeskStrip strip, string bus)
        {
            SoundCard card = SelectedCard;
            if (card == null || card.Family != CardFamily.Voicemeeter)
                return;
            DeskToggle toggle = strip.Toggles.FirstOrDefault(t => t.Key == bus);
            if (toggle == null)
                return;
            Logger.Write("Voicemeeter : " + strip.Label + " → " + bus + (toggle.On ? " retiré" : " ajouté"));
            voicemeeter.Set(strip.Key + "." + bus, toggle.On ? 0f : 1f);
            CardsTick();
        }

        private void OnCardChatMix(float balance)
        {
            SoundCard card = SelectedCard;
            if (card != null && card.Family == CardFamily.Sonar)
                QueueSonar("chatmix", () => sonar.SetChatMix(balance));
        }
    }
}
