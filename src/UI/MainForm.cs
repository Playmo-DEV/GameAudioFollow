using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using GameAudioFollow.Core;
using GameAudioFollow.Games;
using Microsoft.Win32;

namespace GameAudioFollow.UI
{
    internal sealed partial class MainForm : Form
    {
        private readonly AppConfig config;
        private readonly RoutingEngine engine;
        private readonly Dictionary<int, ListViewItem> items = new Dictionary<int, ListViewItem>();
        private readonly List<string> pendingLog = new List<string>();

        private NotifyIcon tray;
        private ToolStripMenuItem trayToggle;
        private Icon iconOn, iconOff;
        private CheckBox chkEnabled;
        private Label lblDefault, lblTarget, lblPolicy;
        private Button btnTheme;
        private ToolTip tips;
        private readonly List<NavButton> navButtons = new List<NavButton>();
        private readonly List<Control> pages = new List<Control>();
        private ListView lvProcesses;
        private CheckBox chkOnlyGames;
        private CheckBox chkSteam, chkEpic, chkGog, chkStartup;
        private TextBox txtFolders, txtAllow, txtBlock, txtLog, txtRoutes;
        private ListBox lstRoots, lstOutputs;
        private Label lblRoutePreview;
        private string lastOutputsKey;
        private DataGridView gridSources;
        private bool updatingSources;
        private Font boldFont;
        private Label lblMode;
        private CommandChannel commands;
        private readonly List<string[]> pendingCommands = new List<string[]>();

        private const int ColSourceName = 0, ColSourceApps = 1, ColSourceMode = 2, ColSourceOutput = 3, ColSourceFader = 4, ColSourceState = 5;
        private static readonly string[] FaderChoices = { SourceConfig.NoChannel, "Game", "Music", "Chat", "System", "Console", "LineIn", "Sample" };
        private VolumeBridge bridge;
        private CheckBox chkBridge;
        private ComboBox cmbOtherChannel;
        private NumericUpDown numCurve;
        private Label lblBridge;
        private const string ModeAuto = "Automatique";
        private const string ModeIgnore = "Non géré";
        private const string ModeManual = "Manuel";
        private const string IgnoreText = "Non géré (jamais modifié)";
        private const string UnavailablePrefix = "(indisponible) ";

        private bool updating;
        private bool reallyExit;
        private bool startHidden;
        private bool balloonShown;
        private EngineSnapshot lastSnapshot;
        private string lastRootsKey;

        // Intégré à Centre PC : la fenêtre devient le contenu de la page Audio (pas de fenêtre propre,
        // pas d'icône de notification à elle, thème décidé par Centre PC, démarrage avec Windows = Centre PC).
        private readonly bool embedded;
        private readonly NotifyIcon hostTray;

        public event Action<bool> AutoFollowChanged;

        public MainForm(bool startHidden, string[] startupCommand = null)
            : this(startHidden, startupCommand, null)
        {
        }

        public static MainForm CreateEmbedded(NotifyIcon hostTray, string[] startupCommand)
        {
            return new MainForm(false, startupCommand, hostTray);
        }

        private MainForm(bool startHidden, string[] startupCommand, NotifyIcon hostTray)
        {
            this.startHidden = startHidden;
            this.hostTray = hostTray;
            embedded = hostTray != null;
            if (embedded)
                runValue = "CentrePC";
            config = Storage.Load<AppConfig>(Storage.ConfigPath) ?? new AppConfig();
            RoutingState state = Storage.Load<RoutingState>(Storage.StatePath) ?? new RoutingState();

            BuildUi();
            if (embedded)
            {
                TopLevel = false;
                SetStyle(ControlStyles.SupportsTransparentBackColor, true); // fond « verre » de Centre PC
                FormBorderStyle = FormBorderStyle.None;
                MinimumSize = Size.Empty;
                Dock = DockStyle.Fill;
            }
            LoadRulesIntoUi();
            Theme.Apply(this);

            Logger.Message += OnLog;
            engine = new RoutingEngine(Storage.Clone(config), state);
            engine.SnapshotReady += OnSnapshot;
            engine.Start();
            bridge = new VolumeBridge(BridgeSettings.From(config), () => engine.Map, engine.SourceOf);
            bridge.StatusChanged += OnBridgeStatus;
            bridge.GoXlrStateChanged += OnGoXlrState;
            // Le pont ne publie que les changements : ce qui part avant la création de la fenêtre (page Audio
            // ouverte plus tard dans Centre PC) serait perdu, on redemande donc l'état à ce moment-là.
            HandleCreated += (s, e) => { if (bridge != null) bridge.RefreshGoXlrState(); };
            bridge.Start();
            if (config.GoXlrAutoStart)
                StartGoXlrUtility(false);
            if (startupCommand != null)
                pendingCommands.Add(startupCommand);
            commands = CommandChannel.Listen(OnRemoteCommand);
            if (!embedded)
            {
                Audio.AppTakeover.Enabled = config.AudioTakeover;
                Audio.AppTakeover.EnabledChanged += OnTakeoverChanged;
            }
            Logger.Write("GameAudioFollow démarré. La sortie par défaut de Windows ne sera jamais modifiée.");
        }

        // ---------------- Construction de l'interface ----------------
        // Présentation inspirée de GoXLR Utility : en-tête (suivi, réappliquer, thème), barre latérale de
        // navigation, cartes d'état, puis la page choisie. Thème clair ou sombre, enregistré dans config.json.

        private void BuildUi()
        {
            if (!embedded)
            {
                Theme.Use(config.DarkTheme);
                ToolStripManager.Renderer = new ThemedMenuRenderer(); // menus clic droit et icône de notification
            }

            Text = "GameAudioFollow 0.8.0 bêta – routage audio des jeux et des sources";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font(Theme.FontText, 9f);
            ClientSize = new Size(Theme.Dp(1180), Theme.Dp(720));
            MinimumSize = new Size(Theme.Dp(900), Theme.Dp(560));
            iconOn = LoadAppIcon(SystemInformation.SmallIconSize, false);
            iconOff = LoadAppIcon(SystemInformation.SmallIconSize, true);
            Icon = LoadAppIcon(new Size(32, 32), false);
            tips = new ToolTip { AutoPopDelay = 15000, InitialDelay = 400 };

            // Contenu : cartes d'état en haut, puis la page affichée (une seule visible à la fois).
            var content = Theme.Role(new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(Theme.Dp(20), Theme.Dp(16), Theme.Dp(20), Theme.Dp(14))
            }, ThemeRole.Window);
            AddPage(content, BuildSourcesTab(), "Sources audio", "\uE767");
            goXlrPage = BuildGoXlrTab();
            mixerPage = BuildMixerTab();
            consolePage = BuildConsoleTab();
            samplesPage = BuildSamplesTab();
            goXlrHub = BuildGoXlrHub();
            AddPage(content, goXlrHub, "GoXLR", "\uE9E9");
            AddPage(content, BuildCardsTab(), "Cartes son", "\uE7F5");
            AddPage(content, BuildProcessesTab(), "Jeux et sessions", "\uE7FC");
            AddPage(content, BuildDestinationTab(), "Destination des jeux", "\uE8AB");
            AddPage(content, BuildRulesTab(), "Règles de détection", "\uE71C");
            AddPage(content, BuildLogTab(), "Journal", "\uE8A5");
            content.Controls.Add(BuildStatusCards());

            // Barre latérale : navigation entre les pages.
            var sidebar = Theme.Role(new Panel
            {
                Dock = DockStyle.Left,
                Width = Theme.Dp(220),
                Padding = new Padding(0, Theme.Dp(12), 0, Theme.Dp(12))
            }, ThemeRole.Sidebar);
            var sideNote = Theme.Role(new Label
            {
                Dock = DockStyle.Bottom,
                AutoSize = true,
                MaximumSize = new Size(Theme.Dp(200), 0),
                Padding = new Padding(Theme.Dp(16), Theme.Dp(8), Theme.Dp(8), 0),
                Text = "La sortie par défaut de Windows et les micros ne sont jamais modifiés."
            }, ThemeRole.Muted);
            sidebar.Controls.Add(sideNote);
            // Ordre enregistré (onglets déplacés par glisser-déposer) ; un nouvel onglet garde sa place par défaut.
            List<NavButton> shownOrder = navButtons.ToList();
            if (config.PageOrder != null && config.PageOrder.Count > 0)
            {
                shownOrder = config.PageOrder.Select(t => navButtons.FirstOrDefault(n => n.Text == t)).Where(n => n != null).Distinct().ToList();
                for (int i = 0; i < navButtons.Count; i++)
                    if (!shownOrder.Contains(navButtons[i]))
                        shownOrder.Insert(Math.Min(i, shownOrder.Count), navButtons[i]);
            }
            for (int i = shownOrder.Count - 1; i >= 0; i--)
                sidebar.Controls.Add(shownOrder[i]); // ancrés en haut : le dernier ajouté passe au-dessus
            foreach (NavButton nav in navButtons)
            {
                nav.Reorderable = true;
                tips.SetToolTip(nav, "Glisser pour déplacer l'onglet (ou Alt+Haut / Alt+Bas)");
                nav.Reordered += (s, e) =>
                {
                    config.PageOrder = NavButton.InOrder(sidebar).Select(n => n.Text).ToList();
                    try { Storage.Save(Storage.ConfigPath, config); }
                    catch (Exception ex) { Logger.Write("Sauvegarde de la configuration impossible : " + ex.Message); }
                };
            }

            Controls.Add(content);
            Controls.Add(Theme.Role(new Panel { Dock = DockStyle.Left, Width = 1 }, ThemeRole.Divider));
            Controls.Add(sidebar);
            Controls.Add(Theme.Role(new Panel { Dock = DockStyle.Top, Height = 1 }, ThemeRole.Divider));
            Controls.Add(BuildHeader());
            ShowPage(0);

            if (embedded)
            {
                tray = hostTray; // menu et icône gérés par Centre PC
                return;
            }
            var menu = new ContextMenuStrip();
            menu.Items.Add("Ouvrir", null, (s, e) => ShowWindow());
            trayToggle = new ToolStripMenuItem("Suivi automatique", null, (s, e) => SetEnabled(!config.Enabled)) { Checked = config.Enabled };
            menu.Items.Add(trayToggle);
            menu.Items.Add("Réappliquer maintenant", null, (s, e) => engine.ForceApply());
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Quitter", null, (s, e) => ExitApplication());
            tray = new NotifyIcon { Icon = config.Enabled ? iconOn : iconOff, Text = "GameAudioFollow", Visible = true, ContextMenuStrip = menu };
            tray.DoubleClick += (s, e) => ShowWindow();
        }

        // En-tête : logo et nom à gauche ; suivi automatique, réapplication et thème à droite.
        private Control BuildHeader()
        {
            var header = Theme.Role(new Panel
            {
                Dock = DockStyle.Top,
                Height = Theme.Dp(64),
                Padding = new Padding(Theme.Dp(16), 0, Theme.Dp(16), 0)
            }, ThemeRole.Sidebar);

            var brand = new TableLayoutPanel { Dock = DockStyle.Left, AutoSize = true, ColumnCount = 2, RowCount = 2 };
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            brand.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            var logo = new PictureBox
            {
                Size = new Size(Theme.Dp(32), Theme.Dp(32)),
                SizeMode = PictureBoxSizeMode.Zoom,
                Image = Icon.ToBitmap(),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 0, Theme.Dp(12), 0)
            };
            brand.Controls.Add(logo, 0, 0);
            brand.SetRowSpan(logo, 2);
            brand.Controls.Add(Theme.Role(new Label
            {
                Text = "GameAudioFollow",
                AutoSize = true,
                Font = new Font(Theme.FontSemibold, 13f),
                Anchor = AnchorStyles.Left | AnchorStyles.Bottom,
                Margin = new Padding(0)
            }, ThemeRole.Title), 1, 0);
            brand.Controls.Add(Theme.Role(new Label
            {
                Text = "0.8.0 bêta  ·  le son de chaque source suit la sortie Windows",
                AutoSize = true,
                Anchor = AnchorStyles.Left | AnchorStyles.Top,
                Margin = new Padding(Theme.Dp(1), 0, 0, 0)
            }, ThemeRole.Muted), 1, 1);

            var actions = new FlowLayoutPanel
            {
                Dock = DockStyle.Right,
                AutoSize = true,
                WrapContents = false,
                Padding = new Padding(0, Theme.Dp(15), 0, 0)
            };
            chkEnabled = new ToggleSwitch
            {
                Text = "Suivi automatique",
                AutoSize = true,
                Checked = config.Enabled,
                Font = new Font(Font, FontStyle.Bold),
                Margin = new Padding(0, Theme.Dp(4), Theme.Dp(14), 0)
            };
            chkEnabled.CheckedChanged += (s, e) => { if (!updating) SetEnabled(chkEnabled.Checked); };
            tips.SetToolTip(chkEnabled, "Activé : les sources en mode Automatique suivent la sortie de Windows.\r\n" +
                                        "Désactivé : les réglages d'origine sont rétablis. Les sources en Manuel restent appliquées.");
            var btnApply = new Button { Text = "\u21BB  Réappliquer", AutoSize = true, Margin = new Padding(0, 0, Theme.Dp(8), 0) };
            btnApply.Click += (s, e) => engine.ForceApply();
            tips.SetToolTip(btnApply, "Oublie les échecs mémorisés et relance tout de suite une passe complète.");
            btnTheme = new Button { AutoSize = true, Margin = new Padding(0) };
            btnTheme.Click += (s, e) => ToggleTheme();
            UpdateThemeButton();
            actions.Controls.AddRange(new Control[] { chkEnabled, btnApply, btnTheme });

            header.Controls.Add(actions);
            if (embedded)
            {
                // Le thème et le titre sont ceux de Centre PC : seuls le suivi et la réapplication restent.
                btnTheme.Visible = false;
                header.Height = Theme.Dp(52);
                header.Controls.Add(Theme.Role(new Label
                {
                    Text = "Routage audio par source : chaque jeu ou application suit la sortie Windows.",
                    AutoSize = true,
                    Dock = DockStyle.Left,
                    Padding = new Padding(0, Theme.Dp(18), 0, 0)
                }, ThemeRole.Muted));
                return header;
            }
            header.Controls.Add(brand);
            return header;
        }

        // Trois cartes d'état, visibles sur toutes les pages.
        private Control BuildStatusCards()
        {
            var row = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = Theme.Dp(82),
                ColumnCount = 3,
                RowCount = 1,
                Padding = new Padding(0, 0, 0, Theme.Dp(14))
            };
            for (int i = 0; i < 3; i++)
                row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / 3));
            row.RowStyles.Add(new RowStyle(SizeType.Absolute, Theme.Dp(68)));
            lblDefault = AddCard(row, 0, "SORTIE WINDOWS  (OBSERVÉE, JAMAIS MODIFIÉE)");
            lblTarget = AddCard(row, 1, "JEUX ENVOYÉS VERS");
            lblPolicy = AddCard(row, 2, "API DE ROUTAGE PAR APPLICATION");
            return row;
        }

        private Label AddCard(TableLayoutPanel row, int column, string caption)
        {
            var card = Theme.Role(new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(column == 0 ? 0 : Theme.Dp(6), 0, column == 2 ? 0 : Theme.Dp(6), 0),
                Padding = new Padding(Theme.Dp(14), Theme.Dp(10), Theme.Dp(14), Theme.Dp(8))
            }, ThemeRole.Card);
            var value = Theme.Role(new Label
            {
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                Font = new Font(Theme.FontSemibold, 10.5f),
                Text = "…"
            }, ThemeRole.Status);
            card.Controls.Add(value);
            card.Controls.Add(Theme.Role(new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Font = new Font(Theme.FontText, 7.5f, FontStyle.Bold),
                Text = caption
            }, ThemeRole.Muted));
            row.Controls.Add(card, column, 0);
            return value;
        }

        private void AddPage(Panel content, Control page, string title, string glyph)
        {
            page.Dock = DockStyle.Fill;
            page.Visible = false;
            content.Controls.Add(page);
            pages.Add(page);
            int index = navButtons.Count;
            var nav = new NavButton(title, glyph);
            nav.Click += (s, e) => ShowPage(index);
            navButtons.Add(nav);
        }

        private void ShowPage(int index)
        {
            for (int i = 0; i < pages.Count; i++)
            {
                pages[i].Visible = i == index;
                navButtons[i].Selected = i == index;
            }
        }

        // Titre et description d'une page. Ajouté en dernier : passe au-dessus des autres blocs ancrés en haut.
        private static void PageHeader(Control page, string title, string description)
        {
            var box = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, Padding = new Padding(0, 0, 0, Theme.Dp(10)) };
            box.Controls.Add(Theme.Role(new Label
            {
                Text = title,
                AutoSize = true,
                Font = new Font(Theme.FontSemibold, 15f),
                Margin = new Padding(0)
            }, ThemeRole.Title));
            if (description != null)
            {
                Label text = Theme.Role(new Label
                {
                    Text = description,
                    AutoSize = true,
                    Margin = new Padding(0, Theme.Dp(2), 0, 0)
                }, ThemeRole.Muted);
                box.Controls.Add(text);
                WrapToWidth(page, text, 0);
            }
            page.Controls.Add(box);
        }

        // Texte long : retour à la ligne à la largeur de la page (quelle que soit la taille de la fenêtre).
        private static void WrapToWidth(Control page, Label label, int reserved)
        {
            page.Resize += (s, e) =>
            {
                int width = Math.Max(Theme.Dp(200), page.ClientSize.Width - reserved);
                if (label.MaximumSize.Width != width)
                    label.MaximumSize = new Size(width, 0);
            };
        }

        // Carte (fond + bordure) autour d'un tableau ou d'une liste.
        private static Panel CardAround(Control inner)
        {
            var card = Theme.Role(new Panel { Dock = DockStyle.Fill, Padding = new Padding(1) }, ThemeRole.Card);
            inner.Dock = DockStyle.Fill;
            card.Controls.Add(inner);
            return card;
        }

        private static Control Spacer(int height)
        {
            return new Panel { Dock = DockStyle.Top, Height = Theme.Dp(height) };
        }

        private Control BuildSourcesTab()
        {
            var page = new Panel();
            var help = Theme.Role(new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, Theme.Dp(8), 0, 0),
                Text = "Sortie audio : choisis n'importe quelle sortie pour une source (elle passe en Manuel), ou « Automatique ».  " +
                       "Automatique : la source suit la sortie Windows, selon ses règles s'il y en a (clic droit > Modifier la source).  " +
                       "Non géré : jamais modifiée.  Manuel : sortie fixe, prioritaire sur toutes les règles.\r\n" +
                       "Clic droit sur une ligne : modifier la source, ajouter une application, commandes Stream Deck."
            }, ThemeRole.Muted);

            gridSources = new DataGridView
            {
                AllowUserToAddRows = false,
                AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false,
                RowHeadersVisible = false,
                MultiSelect = false,
                SelectionMode = DataGridViewSelectionMode.CellSelect,
                EditMode = DataGridViewEditMode.EditOnEnter,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill
            };
            Theme.StyleGrid(gridSources);
            var mode = new DataGridViewComboBoxColumn
            {
                HeaderText = "Mode",
                FillWeight = 11,
                FlatStyle = FlatStyle.Flat,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton
            };
            mode.Items.AddRange(ModeAuto, ModeIgnore, ModeManual);
            var output = new DataGridViewComboBoxColumn
            {
                HeaderText = "Sortie audio",
                FillWeight = 27,
                FlatStyle = FlatStyle.Flat,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton
            };
            gridSources.Columns.AddRange(
                new DataGridViewTextBoxColumn { HeaderText = "Source", ReadOnly = true, FillWeight = 13 },
                new DataGridViewTextBoxColumn { HeaderText = "Applications détectées", ReadOnly = true, FillWeight = 22 },
                mode,
                output,
                FaderColumn(),
                new DataGridViewTextBoxColumn { HeaderText = "État", ReadOnly = true, FillWeight = 24 });
            foreach (DataGridViewColumn column in gridSources.Columns)
                column.SortMode = DataGridViewColumnSortMode.NotSortable;

            // Une liste déroulante ne valide sa valeur qu'en quittant la cellule : on valide dès le choix.
            gridSources.CurrentCellDirtyStateChanged += (s, e) =>
            {
                if (gridSources.IsCurrentCellDirty)
                    gridSources.CommitEdit(DataGridViewDataErrorContexts.Commit);
            };
            gridSources.CellValueChanged += OnSourceCellChanged;
            gridSources.DataError += (s, e) => e.ThrowException = false;
            gridSources.CellMouseDown += (s, e) =>
            {
                if (e.Button == MouseButtons.Right && e.RowIndex >= 0 && e.ColumnIndex >= 0)
                    gridSources.CurrentCell = gridSources.Rows[e.RowIndex].Cells[ColSourceName];
            };
            var menu = new ContextMenuStrip();
            menu.Opening += (s, e) => BuildSourceMenu(menu, e);
            gridSources.ContextMenuStrip = menu;

            // Résumé du mode : ce que la sortie Windows actuelle impose à chaque source.
            lblMode = Theme.Role(new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, 0, 0, Theme.Dp(10)),
                Font = new Font(Theme.FontSemibold, 10f),
                Text = "Mode : …"
            }, ThemeRole.Accent);

            // La page défile : le tableau garde toujours la hauteur de ses lignes (il était écrasé à zéro
            // sous les blocs du haut quand la fenêtre est petite).
            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            sourcesCard = CardAround(gridSources);
            sourcesCard.Dock = DockStyle.Top;
            gridSources.ScrollBars = ScrollBars.Horizontal;
            gridSources.RowsAdded += (s, e) => FitSourcesGrid();
            gridSources.RowsRemoved += (s, e) => FitSourcesGrid();
            FitSourcesGrid();
            bridgeBar = BuildBridgeBar();

            WrapToWidth(page, help, Theme.Dp(24));
            scroll.Controls.Add(help);
            scroll.Controls.Add(sourcesCard);
            scroll.Controls.Add(Spacer(10));
            scroll.Controls.Add(BuildManualBar(page));
            scroll.Controls.Add(Spacer(10));
            scroll.Controls.Add(bridgeBar);
            scroll.Controls.Add(lblMode);
            page.Controls.Add(scroll);
            PageHeader(page, "Sources audio", "Choisis où va le son de chaque source : jeux, musique, Discord, navigateur, son de Windows… " +
                                              "Tout se règle à la main, sur n'importe quelle sortie, ou suit automatiquement la sortie Windows.");
            return page;
        }

        private Panel sourcesCard;
        private Control bridgeBar, goXlrPage, mixerPage, goXlrHub; // consolePage : MainForm.Console.cs

        private void FitSourcesGrid()
        {
            int rows = gridSources.Rows.Cast<DataGridViewRow>().Sum(r => r.Height);
            sourcesCard.Height = gridSources.ColumnHeadersHeight + Math.Max(rows, gridSources.RowTemplate.Height * 3) +
                                 SystemInformation.HorizontalScrollBarHeight + Theme.Dp(4);
        }

        private static DataGridViewComboBoxColumn FaderColumn()
        {
            var column = new DataGridViewComboBoxColumn
            {
                HeaderText = "Potard GoXLR",
                ToolTipText = "Quand la source joue hors de la GoXLR (enceintes), ce potard règle son volume.",
                FillWeight = 9,
                FlatStyle = FlatStyle.Flat,
                DisplayStyle = DataGridViewComboBoxDisplayStyle.DropDownButton
            };
            column.Items.AddRange(FaderChoices);
            return column;
        }

        // Potards GoXLR -> volume Windows des applications qui jouent hors de la GoXLR.
        private Control BuildBridgeBar()
        {
            var bar = Theme.Role(new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                WrapContents = true,
                Padding = new Padding(Theme.Dp(12), Theme.Dp(10), Theme.Dp(12), Theme.Dp(8))
            }, ThemeRole.Card);
            chkBridge = new ToggleSwitch
            {
                Text = "Potards GoXLR → volume des applis qui jouent hors de la GoXLR (enceintes)",
                AutoSize = true,
                Checked = config.VolumeBridge,
                Margin = new Padding(0, Theme.Dp(3), Theme.Dp(18), Theme.Dp(3))
            };
            chkBridge.CheckedChanged += (s, e) =>
            {
                config.VolumeBridge = chkBridge.Checked;
                Logger.Write("Potards GoXLR → volumes : " + (config.VolumeBridge ? "activé" : "désactivé (volumes d'origine rétablis)"));
                PushConfig();
            };
            cmbOtherChannel = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = Theme.Dp(100), Margin = new Padding(3, Theme.Dp(4), 3, 3) };
            cmbOtherChannel.Items.AddRange(FaderChoices);
            cmbOtherChannel.SelectedItem = FaderChoices.Contains(config.OtherAppsChannel) ? config.OtherAppsChannel : "System";
            cmbOtherChannel.SelectedIndexChanged += (s, e) =>
            {
                config.OtherAppsChannel = (string)cmbOtherChannel.SelectedItem;
                PushConfig();
            };
            numCurve = new NumericUpDown
            {
                Minimum = 1,
                Maximum = 4,
                DecimalPlaces = 1,
                Increment = 0.5m,
                Width = Theme.Dp(56),
                Margin = new Padding(3, Theme.Dp(4), 3, 3),
                Value = (decimal)Math.Max(1, Math.Min(4, config.VolumeCurve))
            };
            numCurve.ValueChanged += (s, e) =>
            {
                config.VolumeCurve = (double)numCurve.Value;
                PushConfig();
            };
            tips.SetToolTip(numCurve, "Volume des enceintes = (potard / 255) ^ courbe. 1 = linéaire ; essaie 1,5 ou 3 si le ressenti diffère du casque.");
            lblBridge = Theme.Role(new Label
            {
                AutoSize = true,
                Margin = new Padding(0, Theme.Dp(6), 3, 0),
                Font = new Font(Font, FontStyle.Bold),
                Text = "GoXLR : connexion…"
            }, ThemeRole.Status);
            bar.Controls.Add(chkBridge);
            bar.Controls.Add(new Label { Text = "Applis sans source :", AutoSize = true, Margin = new Padding(3, Theme.Dp(8), 3, 3) });
            bar.Controls.Add(cmbOtherChannel);
            bar.Controls.Add(new Label { Text = "Courbe :", AutoSize = true, Margin = new Padding(Theme.Dp(14), Theme.Dp(8), 3, 3) });
            bar.Controls.Add(numCurve);
            bar.SetFlowBreak(numCurve, true);
            bar.Controls.Add(lblBridge);
            return bar;
        }

        private void OnBridgeStatus(string status)
        {
            if (!IsHandleCreated || IsDisposed)
                return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    lblBridge.Text = status;
                    lblBridge.ForeColor = BridgeColor(status);
                }));
            }
            catch (InvalidOperationException)
            {
            }
        }

        // Vert seulement quand la GoXLR est lue ("GoXLR <numéro> : ..."), orange pour "GoXLR Utility introuvable", etc.
        private static Color BridgeColor(string status)
        {
            bool connected = status != null && status.StartsWith("GoXLR ") && !status.StartsWith("GoXLR Utility");
            return connected ? Theme.Current.Ok : Theme.Current.Warning;
        }

        private Control BuildProcessesTab()
        {
            var page = new Panel();
            var header = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            chkOnlyGames = new ToggleSwitch { Text = "Afficher uniquement les jeux détectés", AutoSize = true, Margin = new Padding(0, 0, Theme.Dp(16), 0) };
            chkOnlyGames.CheckedChanged += (s, e) => { if (lastSnapshot != null) RefreshList(lastSnapshot); };
            header.Controls.Add(chkOnlyGames);
            header.Controls.Add(Theme.Role(new Label
            {
                AutoSize = true,
                Margin = new Padding(0, Theme.Dp(4), 3, 0),
                Text = "Case cochée = jeu concerné. Décocher exclut ce jeu ; cocher une autre application l'ajoute manuellement."
            }, ThemeRole.Muted));

            lvProcesses = new ListView
            {
                View = View.Details,
                CheckBoxes = true,
                FullRowSelect = true,
                HideSelection = false
            };
            Theme.StyleListView(lvProcesses);
            lvProcesses.Columns.Add("Processus", Theme.Dp(190));
            lvProcesses.Columns.Add("PID", Theme.Dp(60));
            lvProcesses.Columns.Add("Détection", Theme.Dp(130));
            lvProcesses.Columns.Add("Source audio", Theme.Dp(130));
            lvProcesses.Columns.Add("Sessions audio (périphérique réel)", Theme.Dp(230));
            lvProcesses.Columns.Add("Sortie de l'app (réglage Windows)", Theme.Dp(200));
            lvProcesses.Columns.Add("État", Theme.Dp(330));
            lvProcesses.Columns.Add("Chemin", Theme.Dp(400));
            lvProcesses.ItemChecked += OnItemChecked;

            var menu = new ContextMenuStrip();
            menu.Items.Add("Considérer comme un jeu", null, (s, e) => WithSelectedPath(MarkAsGame));
            menu.Items.Add("Exclure (ne jamais modifier)", null, (s, e) => WithSelectedPath(Exclude));
            menu.Items.Add("Revenir à la détection automatique", null, (s, e) => WithSelectedPath(ResetManual));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Ouvrir l'emplacement du fichier", null, (s, e) => WithSelectedPath(p => Process.Start("explorer.exe", "/select,\"" + p + "\"")));
            menu.Items.Add("Copier le chemin", null, (s, e) => WithSelectedPath(Clipboard.SetText));
            lvProcesses.ContextMenuStrip = menu;

            page.Controls.Add(CardAround(lvProcesses));
            page.Controls.Add(Spacer(10));
            page.Controls.Add(header);
            PageHeader(page, "Jeux et sessions audio", "Toutes les applications qui jouent du son (et les jeux détectés), avec la sortie réellement utilisée.");
            return page;
        }

        private Control BuildDestinationTab()
        {
            var page = new Panel();
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 5 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var help = Theme.Role(new Label
            {
                AutoSize = true,
                MaximumSize = new Size(Theme.Dp(1000), 0),
                Text = "Une règle par ligne :  sortie Windows => sortie des jeux   (motifs * et ?, majuscules indifférentes).\r\n" +
                       "La première règle qui correspond gagne. Sans règle correspondante, les jeux suivent la sortie Windows telle quelle " +
                       "(ex. Haut-parleurs G560 → jeux sur les G560).\r\n" +
                       "Exemple GoXLR :   *TC-HELICON* => Game (*TC-HELICON*)   (Windows sur System, Chat… de la GoXLR → jeux sur Game)."
            }, ThemeRole.Muted);
            grid.Controls.Add(help, 0, 0);
            grid.SetColumnSpan(help, 2);

            lblRoutePreview = Theme.Role(new Label { AutoSize = true, Margin = new Padding(3, Theme.Dp(10), 3, Theme.Dp(8)), Font = new Font(Font, FontStyle.Bold) }, ThemeRole.Status);
            grid.Controls.Add(lblRoutePreview, 0, 1);
            grid.SetColumnSpan(lblRoutePreview, 2);

            grid.Controls.Add(Caption("Règles de destination"), 0, 2);
            grid.Controls.Add(Caption("Sorties actives sur ce PC (double-clic = insérer le nom exact)"), 1, 2);
            txtRoutes = MultiLine();
            grid.Controls.Add(txtRoutes, 0, 3);
            lstOutputs = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            lstOutputs.DoubleClick += (s, e) =>
            {
                if (lstOutputs.SelectedItem != null)
                    txtRoutes.SelectedText = lstOutputs.SelectedItem.ToString();
            };
            grid.Controls.Add(lstOutputs, 1, 3);

            var save = Theme.Role(new Button { Text = "Enregistrer les règles", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, Theme.Dp(10), 3, 3) }, ThemeRole.Primary);
            save.Click += (s, e) => SaveRulesFromUi();
            grid.Controls.Add(save, 0, 4);

            page.Controls.Add(grid);
            PageHeader(page, "Destination des jeux", "La sortie Windows par défaut n'est jamais modifiée : elle sert seulement à choisir où envoyer les jeux.");
            return page;
        }

        private Control BuildRulesTab()
        {
            var page = new Panel();
            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 4 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var sources = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true };
            chkSteam = new ToggleSwitch { Text = "Bibliothèques Steam", AutoSize = true, Margin = new Padding(0, 3, Theme.Dp(20), 3) };
            chkEpic = new ToggleSwitch { Text = "Jeux Epic Games", AutoSize = true, Margin = new Padding(0, 3, Theme.Dp(20), 3) };
            chkGog = new ToggleSwitch { Text = "Jeux GOG", AutoSize = true, Margin = new Padding(0, 3, Theme.Dp(20), 3) };
            chkStartup = new ToggleSwitch { Text = "Lancer avec Windows (réduit)", AutoSize = true, Margin = new Padding(Theme.Dp(16), 3, 3, 3) };
            sources.Controls.AddRange(new Control[] { chkSteam, chkEpic, chkGog, chkStartup });
            grid.Controls.Add(sources, 0, 0);
            grid.SetColumnSpan(sources, 3);

            grid.Controls.Add(Caption("Dossiers de jeux personnalisés (un par ligne)"), 0, 1);
            grid.Controls.Add(Caption("Liste autorisée : nom d'exe, motif (*) ou chemin"), 1, 1);
            grid.Controls.Add(Caption("Liste d'exclusion : nom d'exe, motif (*) ou chemin"), 2, 1);

            txtFolders = MultiLine();
            txtAllow = MultiLine();
            txtBlock = MultiLine();
            var left = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal };
            left.Panel1.Controls.Add(txtFolders);
            lstRoots = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
            left.Panel2.Controls.Add(lstRoots);
            left.Panel2.Controls.Add(Theme.Role(new Label
            {
                Text = "Bibliothèques détectées actuellement :",
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, Theme.Dp(4), 0, Theme.Dp(4))
            }, ThemeRole.Muted));
            grid.Controls.Add(left, 0, 2);
            grid.Controls.Add(txtAllow, 1, 2);
            grid.Controls.Add(txtBlock, 2, 2);

            var save = Theme.Role(new Button { Text = "Enregistrer les règles", AutoSize = true, Anchor = AnchorStyles.Right, Margin = new Padding(3, Theme.Dp(10), 3, 3) }, ThemeRole.Primary);
            save.Click += (s, e) => SaveRulesFromUi();
            grid.Controls.Add(save, 2, 3);

            page.Controls.Add(grid);
            PageHeader(page, "Règles de détection", "Comment un programme est reconnu comme un jeu : bibliothèques Steam, Epic et GOG, dossiers et listes.");
            return page;
        }

        private Control BuildLogTab()
        {
            var page = new Panel();
            txtLog = new TextBox
            {
                Dock = DockStyle.Fill,
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Font = new Font("Consolas", 9f)
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true };
            var diag = new Button { Text = "Créer un rapport de diagnostic (sur le Bureau)", AutoSize = true, Margin = new Padding(0, 0, Theme.Dp(8), 0) };
            diag.Click += (s, e) => CreateDiagnosticReport();
            var folder = new Button { Text = "Ouvrir le dossier du journal", AutoSize = true, Margin = new Padding(0) };
            folder.Click += (s, e) =>
            {
                Directory.CreateDirectory(Storage.Directory);
                Process.Start("explorer.exe", "\"" + Storage.Directory + "\"");
            };
            buttons.Controls.Add(diag);
            buttons.Controls.Add(folder);
            page.Controls.Add(txtLog);
            page.Controls.Add(Spacer(10));
            page.Controls.Add(buttons);
            PageHeader(page, "Journal", "Tout ce que l'application change est écrit ici (et dans log.txt).");
            return page;
        }

        private static Label Caption(string text)
        {
            return new Label { Text = text, AutoSize = true, Margin = new Padding(3, Theme.Dp(10), 3, Theme.Dp(4)), Font = new Font(Theme.FontSemibold, 9f) };
        }

        private static TextBox MultiLine()
        {
            return new TextBox { Dock = DockStyle.Fill, Multiline = true, ScrollBars = ScrollBars.Vertical, AcceptsReturn = true, Font = new Font("Consolas", 9f) };
        }

        // ---------------- Thème clair / sombre ----------------

        private void ToggleTheme()
        {
            config.UiTheme = config.DarkTheme ? AppConfig.ThemeLight : AppConfig.ThemeDark;
            Theme.Use(config.DarkTheme);
            Theme.Apply(this);
            UpdateThemeButton();
            if (lastSnapshot != null)
                ApplySnapshot(lastSnapshot); // couleurs d'état (sources, sessions, cartes)
            lblBridge.ForeColor = BridgeColor(lblBridge.Text);
            ShowGoXlrState(lastGoXlr);
            Logger.Write("Thème de l'interface : " + config.UiTheme);
            try
            {
                Storage.Save(Storage.ConfigPath, config);
            }
            catch (Exception ex)
            {
                Logger.Write("Sauvegarde de la configuration impossible : " + ex.Message);
            }
        }

        private void UpdateThemeButton()
        {
            btnTheme.Text = config.DarkTheme ? "\u2600  Thème clair" : "\u263E  Thème sombre";
            tips.SetToolTip(btnTheme, "Basculer entre le thème clair et le thème sombre (choix enregistré).");
        }

        private static void OpenWindowsMixer()
        {
            try
            {
                Process.Start("ms-settings:apps-volume");
            }
            catch (Exception ex)
            {
                Logger.Write("Ouverture du mélangeur de volume impossible : " + ex.Message);
            }
        }

        // Logo embarqué dans l'exe (res\app.ico). La version grisée signale "suivi désactivé".
        private static Icon LoadAppIcon(Size size, bool grayed)
        {
            using (Stream stream = typeof(MainForm).Assembly.GetManifestResourceStream("GameAudioFollow.app.ico"))
            {
                if (stream == null)
                    return (Icon)SystemIcons.Application.Clone();
                using (var icon = new Icon(stream, size))
                {
                    if (!grayed)
                        return (Icon)icon.Clone();
                    using (Bitmap source = icon.ToBitmap())
                    using (var result = new Bitmap(source.Width, source.Height))
                    using (Graphics g = Graphics.FromImage(result))
                    using (var attributes = new ImageAttributes())
                    {
                        attributes.SetColorMatrix(new ColorMatrix(new[]
                        {
                            new[] { 0.30f, 0.30f, 0.30f, 0f, 0f },
                            new[] { 0.59f, 0.59f, 0.59f, 0f, 0f },
                            new[] { 0.11f, 0.11f, 0.11f, 0f, 0f },
                            new[] { 0f, 0f, 0f, 0.75f, 0f },
                            new[] { 0f, 0f, 0f, 0f, 1f }
                        }));
                        g.DrawImage(source, new Rectangle(0, 0, source.Width, source.Height),
                            0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
                        return Icon.FromHandle(result.GetHicon());
                    }
                }
            }
        }

        private static void CreateDiagnosticReport()
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
                "GameAudioFollow-diagnostic.txt");
            // Même chemin que --diag : lecture seule, sur un thread MTA.
            var thread = new System.Threading.Thread(() => Diagnostics.Run(path));
            thread.SetApartmentState(System.Threading.ApartmentState.MTA);
            thread.Start();
            thread.Join();
            Logger.Write("Rapport de diagnostic créé : " + path);
            Process.Start("notepad.exe", "\"" + path + "\"");
        }

        // ---------------- Mise à jour depuis le moteur ----------------

        private void OnSnapshot(EngineSnapshot snapshot)
        {
            if (!IsHandleCreated || IsDisposed)
                return;
            try
            {
                BeginInvoke(new Action(() => ApplySnapshot(snapshot)));
            }
            catch (InvalidOperationException)
            {
            }
        }

        private void OnLog(string line)
        {
            lock (pendingLog)
            {
                if (!IsHandleCreated)
                {
                    pendingLog.Add(line); // affiché dès que la fenêtre existe
                    return;
                }
            }
            if (IsDisposed)
                return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (txtLog.TextLength > 200000)
                        txtLog.Text = txtLog.Text.Substring(100000);
                    txtLog.AppendText(line + Environment.NewLine);
                }));
            }
            catch (InvalidOperationException)
            {
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            lock (pendingLog)
            {
                foreach (string line in pendingLog)
                    txtLog.AppendText(line + Environment.NewLine);
                pendingLog.Clear();
            }
        }

        private void ApplySnapshot(EngineSnapshot s)
        {
            lastSnapshot = s;
            RunPendingCommands();
            UpdateManualBar();
            UpdateGoXlrVisibility();
            lblMode.MaximumSize = new Size(Math.Max(400, gridSources.Width - 16), 0);
            lblMode.Text = "Mode actuel :  " + s.ModeSummary;
            ThemePalette palette = Theme.Current;
            SetCard(lblDefault, s.DefaultDeviceName, palette.Text, "Sortie par défaut choisie dans Windows (Stream Deck, panneau Son…). " +
                                                                    "Elle sert seulement de signal : l'application ne la modifie jamais.");
            SetCard(lblTarget, s.TargetDeviceName, s.TargetWarning ? palette.Warning : palette.Text, s.TargetNote);
            lblRoutePreview.Text = "Actuellement : Windows = " + s.DefaultDeviceName + "  →  jeux = " + s.TargetDeviceName +
                                   "\r\n(" + s.TargetNote + ")";
            lblRoutePreview.ForeColor = s.TargetWarning ? palette.Warning : palette.Text;
            string outputsKey = string.Join("|", s.Devices.Where(d => d.State == Interop.DeviceState.Active).Select(d => d.Name));
            if (outputsKey != lastOutputsKey)
            {
                lastOutputsKey = outputsKey;
                lstOutputs.Items.Clear();
                foreach (var d in s.Devices.Where(d => d.State == Interop.DeviceState.Active).OrderBy(d => d.Name))
                    lstOutputs.Items.Add(d.Name);
            }
            if (s.PolicyAvailable)
            {
                SetCard(lblPolicy, "Disponible  ·  " + s.PolicyInfo, palette.Ok,
                        "API de routage par application : " + s.PolicyInfo +
                        (s.RememberedOriginals > 0 ? "\r\nRéglages d'origine mémorisés : " + s.RememberedOriginals : ""));
            }
            else
            {
                SetCard(lblPolicy, "INDISPONIBLE : " + s.PolicyInfo, palette.Error,
                        "Une mise à jour de Windows a peut-être changé cette fonction interne : l'application ne modifie plus rien.");
            }

            string trayText = (embedded ? "Centre PC · audio : " : "GameAudioFollow – ") + (s.Enabled ? s.DefaultDeviceName : "désactivé");
            tray.Text = trayText.Length > 63 ? trayText.Substring(0, 63) : trayText;

            RefreshList(s);
            RefreshSources(s);

            string rootsKey = string.Join("|", s.Roots.Select(r => r.Path));
            if (rootsKey != lastRootsKey)
            {
                lastRootsKey = rootsKey;
                lstRoots.Items.Clear();
                foreach (LibraryRoot root in s.Roots)
                    lstRoots.Items.Add(GameDetector.SourceLabel(root.Source) + " : " + root.Path);
            }
        }

        // Valeur d'une carte d'état ; le texte complet reste lisible dans l'info-bulle si la carte est étroite.
        private void SetCard(Label label, string text, Color color, string tooltip)
        {
            if (label.Text != text)
                label.Text = text;
            if (label.ForeColor != color)
                label.ForeColor = color;
            string tip = string.IsNullOrEmpty(tooltip) ? text : text + "\r\n" + tooltip;
            if (tips.GetToolTip(label) != tip)
                tips.SetToolTip(label, tip);
        }

        private void RefreshList(EngineSnapshot s)
        {
            updating = true;
            lvProcesses.BeginUpdate();
            try
            {
                var seen = new HashSet<int>();
                foreach (ProcessRow row in s.Rows)
                {
                    if (chkOnlyGames.Checked && row.Source == GameSource.None)
                        continue;
                    seen.Add(row.Pid);
                    ListViewItem item;
                    if (!items.TryGetValue(row.Pid, out item))
                    {
                        item = new ListViewItem(new string[8]);
                        items[row.Pid] = item;
                        lvProcesses.Items.Add(item);
                    }
                    item.Tag = row;
                    SetText(item, 0, row.Name);
                    SetText(item, 1, row.Pid < 0 ? "—" : row.Pid.ToString());
                    SetText(item, 2, row.Excluded ? "Exclu" : GameDetector.SourceLabel(row.Source));
                    SetText(item, 3, row.SourceName == null ? "—" : row.SourceName + (row.ManualSource ? " (manuel)" : ""));
                    SetText(item, 4, row.Sessions);
                    SetText(item, 5, row.AppOutput);
                    SetText(item, 6, row.Status);
                    SetText(item, 7, row.Path ?? (row.SystemSounds ? "(session partagée de Windows)" : "(chemin inaccessible)"));
                    if (item.Checked != row.IsGame)
                        item.Checked = row.IsGame;
                    Color color = ColorFor(row.Level);
                    if (item.ForeColor != color)
                        item.ForeColor = color;
                }
                foreach (int pid in items.Keys.Where(p => !seen.Contains(p)).ToList())
                {
                    lvProcesses.Items.Remove(items[pid]);
                    items.Remove(pid);
                }
            }
            finally
            {
                lvProcesses.EndUpdate();
                updating = false;
            }
        }

        private static void SetText(ListViewItem item, int column, string text)
        {
            if (item.SubItems[column].Text != text)
                item.SubItems[column].Text = text;
        }

        private static Color ColorFor(RowLevel level)
        {
            ThemePalette p = Theme.Current;
            switch (level)
            {
                case RowLevel.Ok: return p.Ok;
                case RowLevel.Pending: return p.Pending;
                case RowLevel.Warning: return p.Warning;
                case RowLevel.Error: return p.Error;
                default: return p.Text;
            }
        }

        // ---------------- Actions utilisateur ----------------

        private void OnItemChecked(object sender, ItemCheckedEventArgs e)
        {
            if (updating)
                return;
            var row = e.Item.Tag as ProcessRow;
            if (row == null || row.Path == null)
                return;
            // Windows envoie aussi cet événement pour chaque ligne au premier affichage de la liste, sans aucun
            // clic : si la case dit déjà ce que dit la détection, l'utilisateur n'a rien changé.
            if (e.Item.Checked == row.IsGame)
                return;
            if (e.Item.Checked)
                MarkAsGame(row.Path);
            else
                Exclude(row.Path);
        }

        private void WithSelectedPath(Action<string> action)
        {
            if (lvProcesses.SelectedItems.Count == 0)
                return;
            var row = lvProcesses.SelectedItems[0].Tag as ProcessRow;
            if (row != null && row.Path != null)
                action(row.Path);
        }

        private void MarkAsGame(string path)
        {
            RemoveEntry(config.Blocklist, path);
            if (!config.Allowlist.Contains(path, StringComparer.OrdinalIgnoreCase))
                config.Allowlist.Add(path);
            Logger.Write("Ajouté manuellement aux jeux : " + path);
            PushConfig();
        }

        private void Exclude(string path)
        {
            RemoveEntry(config.Allowlist, path);
            if (!config.Blocklist.Contains(path, StringComparer.OrdinalIgnoreCase))
                config.Blocklist.Add(path);
            Logger.Write("Exclu : " + path + " (son réglage d'origine sera rétabli s'il avait été modifié)");
            PushConfig();
        }

        private void ResetManual(string path)
        {
            RemoveEntry(config.Allowlist, path);
            RemoveEntry(config.Blocklist, path);
            PushConfig();
        }

        private static void RemoveEntry(List<string> list, string path)
        {
            list.RemoveAll(e => string.Equals(e.Trim(), path, StringComparison.OrdinalIgnoreCase));
        }

        private void SetEnabled(bool enabled)
        {
            config.Enabled = enabled;
            updating = true;
            chkEnabled.Checked = enabled;
            updating = false;
            if (trayToggle != null)
                trayToggle.Checked = enabled;
            if (!embedded)
                tray.Icon = enabled ? iconOn : iconOff;
            if (AutoFollowChanged != null)
                AutoFollowChanged(enabled);
            Logger.Write(enabled
                ? "Suivi automatique activé."
                : "Suivi automatique désactivé : les réglages d'origine des jeux en cours sont rétablis.");
            PushConfig();
        }

        private void LoadRulesIntoUi()
        {
            chkSteam.Checked = config.DetectSteam;
            chkEpic.Checked = config.DetectEpic;
            chkGog.Checked = config.DetectGog;
            chkStartup.Checked = IsStartupEnabled();
            txtFolders.Lines = config.CustomFolders.ToArray();
            txtAllow.Lines = config.Allowlist.ToArray();
            txtBlock.Lines = config.Blocklist.ToArray();
            txtRoutes.Lines = config.DestinationRules.ToArray();
        }

        private void SaveRulesFromUi()
        {
            config.DetectSteam = chkSteam.Checked;
            config.DetectEpic = chkEpic.Checked;
            config.DetectGog = chkGog.Checked;
            config.CustomFolders = Lines(txtFolders);
            config.Allowlist = Lines(txtAllow);
            config.Blocklist = Lines(txtBlock);
            config.DestinationRules = Lines(txtRoutes);
            SetStartup(chkStartup.Checked);
            Logger.Write("Règles de détection enregistrées.");
            PushConfig();
        }

        private static List<string> Lines(TextBox box)
        {
            return box.Lines.Select(l => l.Trim()).Where(l => l.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }

        // ---------------- Onglet "Sources audio" ----------------

        private void RefreshSources(EngineSnapshot s)
        {
            if (s.Sources == null)
                return;
            List<string> outputs = s.Devices.Where(d => d.State == Interop.DeviceState.Active)
                .Select(d => d.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            List<string> keys = s.Sources.Select(x => x.Key).ToList();
            List<string> shown = gridSources.Rows.Cast<DataGridViewRow>()
                .Select(r => r.Tag is SourceRow ? ((SourceRow)r.Tag).Key : null).ToList();
            bool sameLayout = keys.SequenceEqual(shown);
            if (!sameLayout && gridSources.IsCurrentCellInEditMode)
                return; // on attend que l'utilisateur ait fini son choix
            updatingSources = true;
            try
            {
                if (!sameLayout)
                {
                    // Nouvelle source, application ouverte ou fermée : on reconstruit les lignes.
                    gridSources.Rows.Clear();
                    if (keys.Count > 0)
                        gridSources.Rows.Add(keys.Count);
                }
                for (int index = 0; index < s.Sources.Count; index++)
                {
                    SourceRow sr = s.Sources[index];
                    DataGridViewRow row = gridSources.Rows[index];
                    row.Tag = sr;

                    bool appOnly = sr.Key.StartsWith(SourceRow.AppKeyPrefix, StringComparison.Ordinal);
                    SetCell(row.Cells[ColSourceName], sr.Name);
                    SetCell(row.Cells[ColSourceApps], sr.Apps);
                    SetCell(row.Cells[ColSourceState], sr.Status);
                    row.Cells[ColSourceState].Style.ForeColor = ColorFor(sr.Level);
                    if (boldFont == null)
                        boldFont = new Font(gridSources.Font, FontStyle.Bold);
                    row.Cells[ColSourceName].Style.Font = appOnly ? null : boldFont;
                    SetCell(row.Cells[ColSourceMode], sr.Manual ? ModeManual : sr.Follow ? ModeAuto : ModeIgnore);
                    string fader = FaderChoices.Contains(sr.GoXlrChannel) ? sr.GoXlrChannel : SourceConfig.NoChannel;
                    SetCell(row.Cells[ColSourceFader], fader);
                    row.Cells[ColSourceFader].Style.ForeColor = Theme.Current.ChannelColor(fader); // couleur du canal GoXLR

                    // Choix possibles : Automatique (avec la sortie que les règles donnent maintenant), Non géré, puis
                    // toutes les sorties actives du PC. Une sortie choisie mais débranchée reste affichée (et
                    // conservée) avec la mention "indisponible".
                    var choices = new List<string> { sr.AutoText, IgnoreText };
                    choices.AddRange(outputs);
                    string value = sr.Follow ? sr.AutoText : IgnoreText;
                    if (sr.Manual)
                    {
                        string chosen = outputs.FirstOrDefault(o => string.Equals(o, sr.DeviceName, StringComparison.OrdinalIgnoreCase)) ?? sr.DeviceName;
                        value = sr.DeviceAvailable ? chosen : UnavailablePrefix + chosen;
                        if (!choices.Contains(value))
                            choices.Add(value);
                    }
                    var outputCell = (DataGridViewComboBoxCell)row.Cells[ColSourceOutput];
                    if (!IsEditing(outputCell))
                    {
                        string key = string.Join("\n", choices);
                        if (!(outputCell.Tag is string) || (string)outputCell.Tag != key)
                        {
                            outputCell.Items.Clear();
                            outputCell.Items.AddRange(choices.ToArray());
                            outputCell.Tag = key;
                        }
                        SetCell(outputCell, value);
                    }
                }
            }
            finally
            {
                updatingSources = false;
            }
        }

        private bool IsEditing(DataGridViewCell cell)
        {
            return gridSources.IsCurrentCellInEditMode && gridSources.CurrentCell == cell;
        }

        private void SetCell(DataGridViewCell cell, string value)
        {
            if (IsEditing(cell))
                return; // ne jamais écraser ce que l'utilisateur est en train de choisir
            if (!string.Equals(Convert.ToString(cell.Value), value, StringComparison.Ordinal))
                cell.Value = value;
        }

        private void OnSourceCellChanged(object sender, DataGridViewCellEventArgs e)
        {
            if (updatingSources || e.RowIndex < 0)
                return;
            DataGridViewRow row = gridSources.Rows[e.RowIndex];
            var sr = row.Tag as SourceRow;
            if (sr == null)
                return;
            string value = Convert.ToString(row.Cells[e.ColumnIndex].Value);
            string currentMode = sr.Manual ? ModeManual : sr.Follow ? ModeAuto : ModeIgnore;
            if (e.ColumnIndex == ColSourceMode)
            {
                if (value == currentMode)
                    return;
                ApplySourceMode(sr, value, value == ModeManual ? (sr.DeviceName ?? DefaultOutputName()) : null);
            }
            else if (e.ColumnIndex == ColSourceFader)
            {
                SourceConfig source = FindOrCreateSource(sr);
                if (source.GoXlrChannel == value)
                    return;
                source.GoXlrChannel = value;
                Logger.Write("Source « " + source.Name + " » : potard GoXLR = " + value);
                PushConfig();
            }
            else if (e.ColumnIndex == ColSourceOutput)
            {
                if (value == sr.AutoText)
                {
                    if (currentMode != ModeAuto)
                        ApplySourceMode(sr, ModeAuto, null);
                }
                else if (value == IgnoreText)
                {
                    if (currentMode != ModeIgnore)
                        ApplySourceMode(sr, ModeIgnore, null);
                }
                else if (!value.StartsWith(UnavailablePrefix, StringComparison.Ordinal) &&
                         !(sr.Manual && string.Equals(value, sr.DeviceName, StringComparison.OrdinalIgnoreCase)))
                {
                    ApplySourceMode(sr, ModeManual, value); // choisir une sortie passe la source en Manuel
                }
            }
        }

        // Sortie proposée quand on passe une source en Manuel sans avoir choisi de sortie.
        private string DefaultOutputName()
        {
            if (lastSnapshot == null)
                return null;
            var active = lastSnapshot.Devices.Where(d => d.State == Interop.DeviceState.Active).ToList();
            var current = active.FirstOrDefault(d => d.Name == lastSnapshot.DefaultDeviceName) ?? active.FirstOrDefault();
            return current == null ? null : current.Name;
        }

        private void ApplySourceMode(SourceRow sr, string mode, string deviceName)
        {
            SetSourceMode(FindOrCreateSource(sr), mode, deviceName);
        }

        // Automatique : suit la sortie Windows ; Non géré : jamais modifié ; Manuel : sortie fixe (prioritaire).
        private void SetSourceMode(SourceConfig source, string mode, string deviceName)
        {
            source.Manual = mode == ModeManual && deviceName != null;
            if (mode == ModeAuto)
                source.Follow = true;
            else if (mode == ModeIgnore)
                source.Follow = false;
            if (source.Manual)
            {
                source.DeviceName = deviceName;
                var device = ActiveOutputs().FirstOrDefault(d => string.Equals(d.Name, deviceName, StringComparison.OrdinalIgnoreCase));
                if (device != null)
                    source.DeviceId = device.Id;
            }
            Logger.Write("Source « " + source.Name + " » : " + (source.Manual ? "manuel → " + source.DeviceName
                : source.Follow ? "automatique (suit la sortie Windows)" : "non géré"));
            PushConfig();
        }

        private List<Audio.AudioDeviceInfo> ActiveOutputs()
        {
            return lastSnapshot == null
                ? new List<Audio.AudioDeviceInfo>()
                : lastSnapshot.Devices.Where(d => d.State == Interop.DeviceState.Active).ToList();
        }

        // Sortie active désignée par son nom exact, sinon par un motif (* et ?).
        private static Audio.AudioDeviceInfo FindOutput(List<Audio.AudioDeviceInfo> outputs, string nameOrPattern)
        {
            if (string.IsNullOrWhiteSpace(nameOrPattern))
                return null;
            return outputs.FirstOrDefault(d => string.Equals(d.Name, nameOrPattern.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? outputs.FirstOrDefault(d => Glob.ToRegex(nameOrPattern).IsMatch(d.Name));
        }

        // ---------------- Commandes (Stream Deck) ----------------

        // Appelé par le canal de commandes, sur un thread d'arrière-plan.
        private string OnRemoteCommand(string[] command)
        {
            if (IsDisposed)
                return "Fermeture en cours";
            if (Commands.IsGoXlr(command))
                return ExecuteGoXlrRemote(command); // ne dépend pas du moteur : tout de suite
            if (!IsHandleCreated)
            {
                lock (pendingCommands)
                    pendingCommands.Add(command);
                return "Commande en attente du démarrage";
            }
            try
            {
                return (string)Invoke(new Func<string>(() => ExecuteCommand(command)));
            }
            catch (Exception ex)
            {
                return "Erreur : " + ex.Message;
            }
        }

        private void RunPendingCommands()
        {
            List<string[]> todo;
            lock (pendingCommands)
            {
                todo = pendingCommands.ToList();
                pendingCommands.Clear();
            }
            foreach (string[] command in todo)
                ExecuteCommand(command);
        }

        private string ExecuteCommand(string[] command)
        {
            if (Commands.IsGoXlr(command))
            {
                SendGoXlr(command, true);
                return "Commande envoyée à GoXLR Utility";
            }
            if (lastSnapshot == null)
            {
                // Pas encore de liste des sorties : la commande sera appliquée au premier état du moteur.
                lock (pendingCommands)
                    pendingCommands.Add(command);
                return "Commande en attente du démarrage";
            }
            if (command.Length < 2)
                return Notify("Commande incomplète", true);
            SourceConfig source = config.Sources.FirstOrDefault(s => string.Equals(s.Name, command[1], StringComparison.OrdinalIgnoreCase));
            if (source == null)
                return Notify("Source inconnue : « " + command[1] + " »", true);
            List<Audio.AudioDeviceInfo> outputs = ActiveOutputs();

            if (command[0] == Commands.Set && command.Length >= 3)
            {
                if (string.Equals(command[2], "auto", StringComparison.OrdinalIgnoreCase))
                {
                    SetSourceMode(source, ModeAuto, null);
                    return Notify(source.Name + " → automatique (suit la sortie Windows)", false);
                }
                if (string.Equals(command[2], "off", StringComparison.OrdinalIgnoreCase))
                {
                    SetSourceMode(source, ModeIgnore, null);
                    return Notify(source.Name + " → non géré", false);
                }
                Audio.AudioDeviceInfo device = FindOutput(outputs, command[2]);
                if (device == null)
                    return Notify("Sortie introuvable ou débranchée : « " + command[2] + " »", true);
                SetSourceMode(source, ModeManual, device.Name);
                return Notify(source.Name + " → " + device.Name, false);
            }

            if (command[0] == Commands.Toggle)
            {
                if (!source.HasToggle)
                    return Notify("La source « " + source.Name + " » n'a pas de bascule (clic droit > Modifier la source)", true);
                Audio.AudioDeviceInfo a = FindOutput(outputs, source.ToggleA);
                Audio.AudioDeviceInfo b = FindOutput(outputs, source.ToggleB);
                // Position actuelle : la sortie choisie si la source est en Manuel ; sinon, si des applications
                // (de la source ou sans source) jouent déjà sur la sortie 1, on considère qu'on y est.
                bool onA = a != null && (source.Manual
                    ? string.Equals(source.DeviceId, a.Id, StringComparison.OrdinalIgnoreCase) ||
                      string.Equals(source.DeviceName, a.Name, StringComparison.OrdinalIgnoreCase)
                    : lastSnapshot.Rows.Any(r => (r.SourceName == null || r.SourceName == source.Name) &&
                                                 string.Equals(r.AppOutput, a.Name, StringComparison.OrdinalIgnoreCase)));
                Audio.AudioDeviceInfo next = onA ? b : a;
                if (next == null)
                    return Notify("Sortie de bascule introuvable ou débranchée : « " + (onA ? source.ToggleB : source.ToggleA) + " »", true);
                if (onA)
                    AbsorbAppsOn(source, a);
                SetSourceMode(source, ModeManual, next.Name);
                return Notify(source.Name + " → " + next.Name, false);
            }
            return Notify("Commande inconnue : " + command[0], true);
        }

        // En quittant une sortie (ex. canal Music de la GoXLR), les applications sans source qui y jouaient
        // rejoignent la source : tout ce qui passait par ce canal suit la bascule, puis revient avec elle.
        private void AbsorbAppsOn(SourceConfig source, Audio.AudioDeviceInfo leaving)
        {
            foreach (ProcessRow row in lastSnapshot.Rows.Where(r => r.SourceName == null && r.Path != null &&
                         string.Equals(r.AppOutput, leaving.Name, StringComparison.OrdinalIgnoreCase)))
            {
                if (!source.Match.Contains(row.Path, StringComparer.OrdinalIgnoreCase))
                {
                    source.Match.Add(row.Path);
                    Logger.Write("« " + row.Name + " » jouait sur " + leaving.Name + " : ajouté à la source « " + source.Name + " ».");
                }
            }
        }

        private string Notify(string message, bool warning)
        {
            Logger.Write("Commande : " + message);
            tray.ShowBalloonTip(2500, embedded ? "Centre PC · audio" : "GameAudioFollow", message, warning ? ToolTipIcon.Warning : ToolTipIcon.Info);
            return message;
        }

        private void CopyCommand(string arguments)
        {
            string text = "\"" + Application.ExecutablePath + "\" " + arguments;
            Clipboard.SetText(text);
            MessageBox.Show(this,
                "Commande copiée :\n\n" + text + "\n\n" +
                "Dans le logiciel Stream Deck : glisse l'action « Système > Ouvrir » sur une touche, puis colle cette " +
                "commande dans le champ « Application/Fichier ».",
                "Stream Deck", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Une application sans source obtient sa propre source (prioritaire sur les groupes) dès qu'on la règle.
        private SourceConfig FindOrCreateSource(SourceRow sr)
        {
            if (!sr.Key.StartsWith(SourceRow.AppKeyPrefix, StringComparison.Ordinal))
                return config.Sources.First(s => s.Name == sr.Key);
            string baseName = Path.GetFileNameWithoutExtension(sr.Path);
            string name = baseName;
            for (int i = 2; config.Sources.Any(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase)); i++)
                name = baseName + " (" + i + ")";
            var created = new SourceConfig
            {
                Name = name,
                Kind = SourceConfig.KindApps,
                Match = new List<string> { sr.Path },
                Custom = true
            };
            config.Sources.Insert(0, created);
            return created;
        }

        private void BuildSourceMenu(ContextMenuStrip menu, System.ComponentModel.CancelEventArgs e)
        {
            menu.Items.Clear();
            DataGridViewRow row = gridSources.CurrentRow;
            var sr = row == null ? null : row.Tag as SourceRow;
            if (sr == null)
            {
                e.Cancel = true;
                return;
            }
            if (sr.Key.StartsWith(SourceRow.AppKeyPrefix, StringComparison.Ordinal))
            {
                var add = new ToolStripMenuItem("Ajouter « " + sr.Name + " » à la source");
                foreach (SourceConfig target in config.Sources.Where(s => !s.IsGames && !s.Custom))
                {
                    SourceConfig captured = target;
                    add.DropDownItems.Add(target.Name, null, (s2, e2) =>
                    {
                        captured.Match.Add(sr.Path);
                        Logger.Write("« " + sr.Name + " » ajouté à la source « " + captured.Name + " ».");
                        PushConfig();
                    });
                }
                menu.Items.Add(add);
            }
            else
            {
                if (sr.IsGames)
                    menu.Items.Add("Les jeux sont détectés automatiquement (onglet « Règles de détection »)").Enabled = false;
                menu.Items.Add("Modifier la source « " + sr.Name + " » (applications, entrées, bascule)…", null, (s2, e2) => EditSource(sr.Key));
                if (sr.IsSystem)
                {
                    menu.Items.Add("Ouvrir le mélangeur de volume de Windows (sortie des « Sons système »)", null, (s2, e2) => OpenWindowsMixer());
                }
                if (sr.IsCustom)
                {
                    menu.Items.Add("Supprimer cette source (l'application redevient automatique)", null, (s2, e2) =>
                    {
                        config.Sources.RemoveAll(s => s.Name == sr.Key);
                        Logger.Write("Source « " + sr.Name + " » supprimée.");
                        PushConfig();
                    });
                }
            }

            // "Écouter ce périphérique" des entrées de la source (cartes d'acquisition, jamais un micro).
            foreach (ListenInfo listen in sr.Listens)
            {
                ListenInfo captured = listen;
                menu.Items.Add((listen.Enabled ? "Désactiver" : "Activer") + " « Écouter ce périphérique » pour " + listen.Name, null,
                    (s2, e2) => engine.SetListenEnabled(captured.CaptureId, !captured.Enabled));
            }

            if (!sr.Key.StartsWith(SourceRow.AppKeyPrefix, StringComparison.Ordinal))
            {
                var streamDeck = new ToolStripMenuItem("Copier une commande pour le Stream Deck");
                if (sr.HasToggle)
                    streamDeck.DropDownItems.Add("Basculer entre les deux sorties", null, (s2, e2) => CopyCommand("--toggle \"" + sr.Name + "\""));
                foreach (Audio.AudioDeviceInfo output in ActiveOutputs().OrderBy(d => d.Name))
                {
                    string name = output.Name;
                    streamDeck.DropDownItems.Add("Mettre sur " + name, null, (s2, e2) => CopyCommand("--set \"" + sr.Name + "\" \"" + name + "\""));
                }
                streamDeck.DropDownItems.Add("Remettre en automatique", null, (s2, e2) => CopyCommand("--set \"" + sr.Name + "\" auto"));
                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(streamDeck);
            }
        }

        private void EditSource(string sourceName)
        {
            SourceConfig source = config.Sources.FirstOrDefault(s => s.Name == sourceName);
            if (source == null)
                return;
            string inputs = lastSnapshot == null ? "" : string.Join(", ", AvailableCaptureNames());
            string outputs = string.Join(", ", ActiveOutputs().Select(d => d.Name).OrderBy(n => n));
            using (var dialog = new Form())
            {
                dialog.Text = "Source « " + source.Name + " »";
                dialog.Font = Font;
                dialog.Icon = Icon;
                dialog.StartPosition = FormStartPosition.CenterParent;
                dialog.ClientSize = new Size(Theme.Dp(680), Theme.Dp(source.IsSystem ? 740 : 680));
                dialog.MinimizeBox = false;
                dialog.ShowInTaskbar = false;

                var grid = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, Padding = new Padding(Theme.Dp(14)) };
                TextBox apps = MultiLine(), captures = MultiLine(), rules = MultiLine();
                apps.Lines = source.Match.ToArray();
                // Les jeux utilisent les règles de destination globales (aussi dans l'onglet "Destination des jeux").
                rules.Lines = (source.IsGames ? config.DestinationRules : source.AutoRules ?? new List<string>()).ToArray();
                captures.Lines = (source.CaptureMatch ?? new List<string>()).ToArray();
                var toggleA = new TextBox { Dock = DockStyle.Fill, Text = source.ToggleA ?? "" };
                var toggleB = new TextBox { Dock = DockStyle.Fill, Text = source.ToggleB ?? "" };

                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.RowStyles.Add(new RowStyle(SizeType.Percent, 35));
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.RowStyles.Add(new RowStyle(SizeType.Percent, 25));
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                if (source.IsSystem)
                {
                    grid.RowStyles.Insert(0, new RowStyle(SizeType.AutoSize));
                    grid.Controls.Add(Theme.Role(new Label
                    {
                        AutoSize = true,
                        Margin = new Padding(3, 3, 3, Theme.Dp(6)),
                        Text = "Source Système : le son de Windows. Les applications ci-dessous (explorateur, paramètres, notifications…) " +
                               "sont routées comme les autres. Les « Sons système » de Windows (bips, alertes) forment une session partagée " +
                               "que Windows ne permet pas de déplacer seule : l'application indique sur quelle sortie ils jouent. " +
                               "Pour les fixer à la main : Paramètres Windows › Son › Mélangeur de volume › Sons système."
                    }, ThemeRole.Muted));
                }
                grid.Controls.Add(Caption("Applications (une par ligne) : nom d'exe (Spotify.exe), motif (*Capture*.exe) ou chemin complet"));
                grid.Controls.Add(apps);
                grid.Controls.Add(Caption("Entrées écoutées (« Écouter ce périphérique », motifs sur le nom ; les micros sont toujours ignorés).\r\n" +
                                          "Entrées présentes : " + (inputs.Length == 0 ? "aucune" : inputs)));
                grid.Controls.Add(captures);
                grid.Controls.Add(Caption("Règles du mode Automatique, une par ligne : sortie Windows => sortie de la source (motifs * et ?).\r\n" +
                                          "La première qui correspond s'applique ; sinon la source va sur la sortie Windows elle-même.\r\n" +
                                          "Exemple : *TC-HELICON* => Chat (*TC-HELICON*)"));
                grid.Controls.Add(rules);
                grid.Controls.Add(Caption("Bascule Stream Deck (--toggle) : sortie 1 et sortie 2 (nom exact ou motif). Sorties présentes : " + outputs));
                grid.Controls.Add(toggleA);
                grid.Controls.Add(toggleB);
                var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, Theme.Dp(8), 0, 0) };
                var cancel = new Button { Text = "Annuler", DialogResult = DialogResult.Cancel, AutoSize = true };
                var ok = Theme.Role(new Button { Text = "Enregistrer", DialogResult = DialogResult.OK, AutoSize = true }, ThemeRole.Primary);
                buttons.Controls.Add(cancel);
                buttons.Controls.Add(ok);
                grid.Controls.Add(buttons);
                foreach (Control c in grid.Controls)
                    if (c is Label)
                        ((Label)c).MaximumSize = new Size(Theme.Dp(640), 0);
                dialog.Controls.Add(grid);
                dialog.CancelButton = cancel;
                Theme.Apply(dialog);
                if (dialog.ShowDialog(this) != DialogResult.OK)
                    return;
                if (!source.IsGames)
                    source.Match = Lines(apps);
                source.CaptureMatch = Lines(captures);
                if (source.IsGames)
                    config.DestinationRules = Lines(rules);
                else
                    source.AutoRules = Lines(rules);
                source.ToggleA = toggleA.Text.Trim().Length == 0 ? null : toggleA.Text.Trim();
                source.ToggleB = toggleB.Text.Trim().Length == 0 ? null : toggleB.Text.Trim();
            }
            Logger.Write("Source « " + source.Name + " » modifiée.");
            PushConfig();
        }

        private IEnumerable<string> AvailableCaptureNames()
        {
            return lastSnapshot.Captures == null
                ? Enumerable.Empty<string>()
                : lastSnapshot.Captures.Where(c => !c.IsMicrophone).Select(c => c.Name).OrderBy(n => n);
        }

        private void PushConfig()
        {
            try
            {
                Storage.Save(Storage.ConfigPath, config);
            }
            catch (Exception ex)
            {
                Logger.Write("Sauvegarde de la configuration impossible : " + ex.Message);
            }
            LoadRulesIntoUi();
            engine.UpdateConfig(Storage.Clone(config));
            if (bridge != null)
                bridge.Update(BridgeSettings.From(config));
        }

        // ---------------- Démarrage avec Windows ----------------

        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private static string runValue = "GameAudioFollow";

        private static bool IsStartupEnabled()
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
                return key != null && key.GetValue(runValue) != null;
        }

        private static void SetStartup(bool enabled)
        {
            if (enabled == IsStartupEnabled())
                return;
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled)
                    key.SetValue(runValue, "\"" + Application.ExecutablePath + "\" --minimized");
                else
                    key.DeleteValue(runValue, false);
            }
        }

        // ---------------- Fenêtre / zone de notification ----------------

        protected override void SetVisibleCore(bool value)
        {
            if (startHidden)
            {
                startHidden = false;
                if (!IsHandleCreated)
                    CreateHandle();
                value = false;
            }
            base.SetVisibleCore(value);
        }

        private void ShowWindow()
        {
            Show();
            if (WindowState == FormWindowState.Minimized)
                WindowState = FormWindowState.Normal;
            Activate();
        }

        // ---------------- API pour Centre PC (mode intégré) ----------------

        public bool AutoFollow { get { return config.Enabled; } }

        public void SetAutoFollow(bool enabled)
        {
            if (enabled != config.Enabled)
                SetEnabled(enabled);
        }

        public void Reapply()
        {
            engine.ForceApply();
        }

        // Après un changement de thème de Centre PC (Theme.Apply déjà fait par l'hôte) : couleurs d'état.
        public void RefreshThemeColors()
        {
            if (lastSnapshot != null)
                ApplySnapshot(lastSnapshot);
            lblBridge.ForeColor = BridgeColor(lblBridge.Text);
            ShowGoXlrState(lastGoXlr);
        }

        // Arrêt du moteur, du pont des volumes et du canal de commandes (fermeture de Centre PC).
        public void Shutdown()
        {
            Logger.Message -= OnLog;
            if (bridge != null)
                bridge.Dispose();
            bridge = null;
            if (commands != null)
                commands.Dispose();
            commands = null;
            engine.Dispose();
        }

        // Interrupteur « GameAudioFollow prend le dessus » (page Cartes son).
        private void OnTakeoverChanged(bool enabled)
        {
            config.AudioTakeover = enabled;
            PushConfig();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!embedded && !reallyExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                if (!balloonShown)
                {
                    balloonShown = true;
                    tray.ShowBalloonTip(3000, "GameAudioFollow", "Toujours actif dans la zone de notification. Clic droit sur l'icône pour quitter.", ToolTipIcon.Info);
                }
                return;
            }
            base.OnFormClosing(e);
        }

        private void ExitApplication()
        {
            reallyExit = true;
            Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            if (embedded)
            {
                base.OnFormClosed(e);
                return;
            }
            Logger.Message -= OnLog;
            Audio.AppTakeover.EnabledChanged -= OnTakeoverChanged;
            Audio.AppTakeover.Stop(); // fenêtres masquées des logiciels d'origine rendues
            tray.Visible = false;
            tray.Dispose();
            if (bridge != null)
                bridge.Dispose();
            if (commands != null)
                commands.Dispose();
            engine.Dispose();
            base.OnFormClosed(e);
        }
    }
}
