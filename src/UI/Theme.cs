using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace GameAudioFollow.UI
{
    // Couleurs d'un thème. Inspiré de GoXLR Utility : fonds neutres, une couleur d'accent (sarcelle),
    // une couleur par canal GoXLR. Les contrastes texte/fond restent >= 4.5:1 dans les deux thèmes.
    internal sealed class ThemePalette
    {
        public bool Dark;
        public Color Window;        // fond de la zone de contenu
        public Color Sidebar;       // barre latérale et en-tête
        public Color Card;          // cartes, tableaux, listes
        public Color CardHeader;    // en-têtes de colonnes
        public Color Surface;       // champs de saisie, boutons secondaires
        public Color SurfaceHover;
        public Color Border;
        public Color Text;
        public Color Muted;         // texte secondaire
        public Color Accent;
        public Color AccentHover;
        public Color AccentText;    // texte posé sur l'accent
        public Color AccentSoft;    // sélection, élément de navigation actif
        public Color SwitchOff;     // interrupteur désactivé
        public Color Ok, Pending, Warning, Error;
        public Color Game, Music, Chat, SystemChannel;

        // Couleurs neutres de Windows 11 (fond « Mica », cartes, contrôles) ; l'accent est celui de Windows
        // (Paramètres > Personnalisation > Couleurs), relu à chaque changement de thème.
        public static readonly ThemePalette Light = new ThemePalette
        {
            Dark = false,
            Window = Color.FromArgb(243, 243, 243),
            Sidebar = Color.FromArgb(243, 243, 243),
            Card = Color.FromArgb(251, 251, 251),
            CardHeader = Color.FromArgb(246, 246, 246),
            Surface = Color.FromArgb(255, 255, 255),
            SurfaceHover = Color.FromArgb(234, 234, 234),
            Border = Color.FromArgb(222, 222, 222),
            Text = Color.FromArgb(27, 27, 27),
            Muted = Color.FromArgb(92, 92, 92),
            Accent = Color.FromArgb(0, 103, 192),
            AccentHover = Color.FromArgb(25, 117, 197),
            AccentText = Color.White,
            AccentSoft = Color.FromArgb(225, 233, 242),
            SwitchOff = Color.FromArgb(138, 138, 138),
            Ok = Color.FromArgb(15, 123, 15),
            Pending = Color.FromArgb(0, 95, 184),
            Warning = Color.FromArgb(157, 93, 0),
            Error = Color.FromArgb(196, 43, 28),
            Game = Color.FromArgb(196, 98, 0),
            Music = Color.FromArgb(150, 60, 180),
            Chat = Color.FromArgb(18, 130, 70),
            SystemChannel = Color.FromArgb(30, 100, 200)
        };

        public static readonly ThemePalette DarkPalette = new ThemePalette
        {
            Dark = true,
            Window = Color.FromArgb(32, 32, 32),
            Sidebar = Color.FromArgb(32, 32, 32),
            Card = Color.FromArgb(43, 43, 43),
            CardHeader = Color.FromArgb(48, 48, 48),
            Surface = Color.FromArgb(50, 50, 50),
            SurfaceHover = Color.FromArgb(58, 58, 58),
            Border = Color.FromArgb(60, 60, 60),
            Text = Color.FromArgb(255, 255, 255),
            Muted = Color.FromArgb(200, 200, 200),
            Accent = Color.FromArgb(76, 194, 255),
            AccentHover = Color.FromArgb(71, 177, 232),
            AccentText = Color.Black,
            AccentSoft = Color.FromArgb(44, 55, 64),
            SwitchOff = Color.FromArgb(160, 160, 160),
            Ok = Color.FromArgb(108, 203, 95),
            Pending = Color.FromArgb(96, 205, 255),
            Warning = Color.FromArgb(252, 225, 0),
            Error = Color.FromArgb(255, 153, 164),
            Game = Color.FromArgb(255, 170, 70),
            Music = Color.FromArgb(210, 140, 255),
            Chat = Color.FromArgb(100, 215, 150),
            SystemChannel = Color.FromArgb(110, 170, 255)
        };

        public ThemePalette Clone()
        {
            return (ThemePalette)MemberwiseClone();
        }

        // Couleur d'un canal GoXLR (colonne "Potard GoXLR").
        public Color ChannelColor(string channel)
        {
            switch (channel)
            {
                case "Game": return Game;
                case "Music": return Music;
                case "Chat": return Chat;
                case "System": return SystemChannel;
                case "Aucun": return Muted;
                default: return Accent;
            }
        }
    }

    // Rôle visuel d'un contrôle : décide des couleurs qu'il reçoit quand le thème change.
    internal enum ThemeRole
    {
        None,       // hérite des couleurs de son parent (ou style par défaut de son type)
        Muted,      // texte secondaire
        Accent,     // texte en couleur d'accent
        Title,      // titre de page
        Status,     // couleur décidée par le code (état) : jamais touchée par le thème
        Card,       // panneau carte (fond + bordure)
        Sidebar,    // barre latérale / en-tête
        Divider,    // trait de séparation
        Primary,    // bouton principal (accent)
        Window      // panneau au fond de la fenêtre
    }

    // Thème clair / sombre appliqué à toute l'interface. Tout se fait sur le thread de l'interface.
    internal static class Theme
    {
        private static readonly Dictionary<Control, ThemeRole> roles = new Dictionary<Control, ThemeRole>();
        private static readonly HashSet<Control> hooked = new HashSet<Control>();
        private static float dpiScale;

        public static ThemePalette Current = ThemePalette.Light;

        // Couleurs choisies par l'utilisateur (Paramètres > Couleurs), appliquées par-dessus le thème.
        // Clés : noms des champs de ThemePalette (Window, Accent…).
        public static readonly Dictionary<string, Color> Overrides = new Dictionary<string, Color>();

        public static void Use(bool dark)
        {
            Current = (dark ? ThemePalette.DarkPalette : ThemePalette.Light).Clone();
            ApplySystemAccent(Current);
            ApplyOverrides(Current);
            Glass.Reset();
        }

        private static void ApplyOverrides(ThemePalette p)
        {
            Color c;
            if (Overrides.TryGetValue("Window", out c)) { p.Window = c; if (!Overrides.ContainsKey("Sidebar")) p.Sidebar = c; }
            if (Overrides.TryGetValue("Sidebar", out c)) p.Sidebar = c;
            if (Overrides.TryGetValue("Card", out c)) { p.Card = c; p.CardHeader = Blend(c, p.Dark ? Color.White : Color.Black, 0.04); }
            if (Overrides.TryGetValue("Surface", out c)) { p.Surface = c; p.SurfaceHover = Blend(c, p.Dark ? Color.White : Color.Black, 0.08); }
            if (Overrides.TryGetValue("Border", out c)) p.Border = c;
            if (Overrides.TryGetValue("Text", out c)) p.Text = c;
            if (Overrides.TryGetValue("Muted", out c)) p.Muted = c;
            if (Overrides.TryGetValue("Accent", out c))
            {
                p.Accent = c;
                p.AccentHover = Blend(c, p.Dark ? Color.Black : Color.White, 0.12);
                p.AccentText = Contrast(c, Color.White) >= Contrast(c, Color.Black) ? Color.White : Color.Black;
                p.AccentSoft = Blend(c, p.Window, p.Dark ? 0.82 : 0.86);
            }
            if (Overrides.TryGetValue("Ok", out c)) p.Ok = c;
            if (Overrides.TryGetValue("Warning", out c)) p.Warning = c;
            if (Overrides.TryGetValue("Error", out c)) p.Error = c;
        }

        // Couleur d'un champ de la palette par son nom (pour l'écran de personnalisation).
        public static Color PaletteColor(ThemePalette p, string name)
        {
            System.Reflection.FieldInfo f = typeof(ThemePalette).GetField(name);
            return f == null ? Color.Empty : (Color)f.GetValue(p);
        }

        // Palette du thème sans les couleurs personnalisées (bouton « Par défaut »).
        public static ThemePalette Defaults(bool dark)
        {
            ThemePalette p = (dark ? ThemePalette.DarkPalette : ThemePalette.Light).Clone();
            ApplySystemAccent(p);
            return p;
        }

        public static bool IsCard(Control c)
        {
            return RoleOf(c) == ThemeRole.Card;
        }

        // Voile de survol / sélection qui marche sur tout fond (opaque ou transparent) : blanc en thème
        // sombre, noir en thème clair.
        public static Color Overlay(double amount)
        {
            int a = (int)Math.Round(255 * Math.Max(0, Math.Min(1, amount)));
            return Current.Dark ? Color.FromArgb(a, Color.White) : Color.FromArgb(a, Color.Black);
        }

        // Fond d'une carte (opaque, ou voile de verre dans la fenêtre transparente).
        public static Color CardFill(Control c)
        {
            return Glass.Covers(c) ? Glass.CardFill : Current.Card;
        }

        public static Color CardBorder(Control c)
        {
            return Glass.Covers(c) ? Glass.CardBorder : Current.Border;
        }

        // Ce qu'il y a derrière le contrôle. Fond du parent opaque : on le peint. Fond transparent : WinForms
        // l'a déjà peint avant (OnPaintBackground), sauf si le dessin standard du contrôle l'a recouvert
        // (bouton, case à cocher) : erase demande alors de redessiner le parent à cet endroit.
        public static void PaintBehind(Control c, Graphics g, bool erase)
        {
            Color back = c.Parent != null ? c.Parent.BackColor : Current.Window;
            if (back.A == 255)
            {
                using (var brush = new SolidBrush(back))
                    g.FillRectangle(brush, 0, 0, c.Width, c.Height);
                return;
            }
            if (!erase)
                return;
            try
            {
                ButtonRenderer.DrawParentBackground(g, c.ClientRectangle, c);
            }
            catch (Exception)
            {
                using (var brush = new SolidBrush(Glass.Approx(c.Parent)))
                    g.FillRectangle(brush, 0, 0, c.Width, c.Height);
            }
        }

        // ---------------- Windows 11 : polices, accent, coins arrondis ----------------

        // Police de Windows 11 (Segoe UI Variable), Segoe UI sur les systèmes qui ne l'ont pas.
        public static readonly string FontText = Family("Segoe UI Variable Text", "Segoe UI");
        public static readonly string FontSemibold = Family("Segoe UI Variable Text Semibold", "Segoe UI Semibold");
        public static readonly string FontDisplay = Family("Segoe UI Variable Display Semib", "Segoe UI Semibold");
        public static readonly string FontLight = Family("Segoe UI Variable Display Light", "Segoe UI Light");
        // Icônes : Segoe Fluent Icons (Windows 11), mêmes codes que Segoe MDL2 Assets (Windows 10).
        public static readonly string IconFamily = Family("Segoe Fluent Icons", "Segoe MDL2 Assets");

        public const int CornerRadius = 8;   // cartes (Windows 11 : 8 px)
        public const int ControlRadius = 4;  // boutons, champs (Windows 11 : 4 px)

        private static string Family(string wanted, string fallback)
        {
            try
            {
                using (var fonts = new System.Drawing.Text.InstalledFontCollection())
                    foreach (FontFamily f in fonts.Families)
                        if (string.Equals(f.Name, wanted, StringComparison.OrdinalIgnoreCase))
                            return f.Name;
            }
            catch (Exception)
            {
            }
            return fallback;
        }

        // Couleur d'accent choisie dans Windows (palette de 7 nuances). Thème clair : nuance foncée 1,
        // thème sombre : nuance claire 2, comme les applications Windows 11. Contraste du texte vérifié.
        private static void ApplySystemAccent(ThemePalette p)
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                {
                    var palette = key == null ? null : key.GetValue("AccentPalette") as byte[];
                    if (palette == null || palette.Length < 28)
                        return;
                    Func<int, Color> shade = i => Color.FromArgb(palette[i * 4], palette[i * 4 + 1], palette[i * 4 + 2]);
                    // 0 clair 3, 1 clair 2, 2 clair 1, 3 base, 4 foncé 1, 5 foncé 2, 6 foncé 3
                    Color accent = p.Dark ? shade(1) : shade(4);
                    if (!p.Dark && Contrast(accent, Color.White) < 4.5) accent = shade(5);
                    if (p.Dark && Contrast(accent, Color.Black) < 4.5) accent = shade(0);
                    p.Accent = accent;
                    p.AccentHover = Blend(accent, p.Dark ? Color.Black : Color.White, 0.12);
                    p.AccentText = Contrast(accent, Color.White) >= Contrast(accent, Color.Black) ? Color.White : Color.Black;
                    p.AccentSoft = Blend(accent, p.Window, p.Dark ? 0.82 : 0.86);
                }
            }
            catch (Exception)
            {
                // Couleurs par défaut (bleu Windows).
            }
        }

        public static Color Blend(Color a, Color b, double amountOfB)
        {
            double k = Math.Max(0, Math.Min(1, amountOfB));
            return Color.FromArgb((int)(a.R + (b.R - a.R) * k), (int)(a.G + (b.G - a.G) * k), (int)(a.B + (b.B - a.B) * k));
        }

        private static double Luminance(Color c)
        {
            Func<double, double> ch = v => { v /= 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); };
            return 0.2126 * ch(c.R) + 0.7152 * ch(c.G) + 0.0722 * ch(c.B);
        }

        public static double Contrast(Color a, Color b)
        {
            double la = Luminance(a), lb = Luminance(b);
            return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            var path = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 1)
            {
                path.AddRectangle(r);
                return path;
            }
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Fond arrondi : les coins hors de l'arrondi montrent le fond du parent, puis bordure lissée.
        public static void PaintRounded(Control c, Graphics g, Color fill, Color border, int radius)
        {
            var rect = new RectangleF(0.5f, 0.5f, c.Width - 1.5f, c.Height - 1.5f);
            PaintBehind(c, g, c is ButtonBase);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath path = RoundRect(rect, Dp(radius)))
            {
                using (var brush = new SolidBrush(fill))
                    g.FillPath(brush, path);
                if (border != Color.Empty)
                    using (var pen = new Pen(border))
                        g.DrawPath(pen, path);
            }
            g.SmoothingMode = SmoothingMode.Default;
        }

        // Cases à cocher (carré arrondi, coche blanche sur l'accent) et boutons radio (cercle à point
        // central) de Windows 11, dessinés par-dessus le rendu WinForms. Même comportement clavier.
        private static readonly HashSet<ButtonBase> fluentChecks = new HashSet<ButtonBase>();
        private static Font checkGlyphFont;

        private static void MakeFluentCheck(ButtonBase box)
        {
            if (!fluentChecks.Add(box))
                return;
            bool hover = false;
            box.Padding = new Padding(Dp(11),box.Padding.Top, box.Padding.Right, box.Padding.Bottom); // place pour la case plus grande
            box.MinimumSize = new Size(0, Dp(24));
            box.MouseEnter += (s, e) => { hover = true; box.Invalidate(); };
            box.MouseLeave += (s, e) => { hover = false; box.Invalidate(); };
            box.EnabledChanged += (s, e) => box.Invalidate();
            box.Disposed += (s, e) => fluentChecks.Remove(box);
            box.Paint += (s, e) =>
            {
                ThemePalette p = Current;
                Graphics g = e.Graphics;
                var check = box as CheckBox;
                bool on = check != null ? check.CheckState != CheckState.Unchecked : ((RadioButton)box).Checked;
                PaintBehind(box, g, true);
                int size = Dp(18);
                var r = new RectangleF(1, (box.Height - size) / 2f, size, size);
                Color accent = !box.Enabled ? p.SwitchOff : hover ? p.AccentHover : p.Accent;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (check != null)
                {
                    using (GraphicsPath path = RoundRect(r, Dp(ControlRadius)))
                    {
                        if (on)
                        {
                            using (var brush = new SolidBrush(accent))
                                g.FillPath(brush, path);
                        }
                        else
                        {
                            using (var brush = new SolidBrush(hover ? p.SurfaceHover : p.Surface))
                                g.FillPath(brush, path);
                            using (var pen = new Pen(box.Enabled ? p.SwitchOff : p.Border))
                                g.DrawPath(pen, path);
                        }
                    }
                    if (on)
                    {
                        if (checkGlyphFont == null)
                            checkGlyphFont = new Font(IconFamily, 8f);
                        TextRenderer.DrawText(g, check.CheckState == CheckState.Indeterminate ? "" : "", checkGlyphFont,
                            Rectangle.Round(r), p.AccentText, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                    }
                }
                else
                {
                    using (var brush = new SolidBrush(on ? accent : hover ? p.SurfaceHover : p.Surface))
                        g.FillEllipse(brush, r);
                    if (on)
                    {
                        float dot = size * 0.45f;
                        using (var brush = new SolidBrush(p.AccentText))
                            g.FillEllipse(brush, r.X + (size - dot) / 2f, r.Y + (size - dot) / 2f, dot, dot);
                    }
                    else
                    {
                        using (var pen = new Pen(box.Enabled ? p.SwitchOff : p.Border))
                            g.DrawEllipse(pen, r);
                    }
                }
                g.SmoothingMode = SmoothingMode.Default;
                if (box.Focused && box.ContainsFocus && Control.MouseButtons == MouseButtons.None && !hover)
                    using (var pen = new Pen(p.Text) { DashStyle = DashStyle.Dot })
                        g.DrawRectangle(pen, 0, 0, box.Width - 1, box.Height - 1);
                int textLeft = size + Dp(8);
                TextRenderer.DrawText(g, box.Text, box.Font, new Rectangle(textLeft, 0, Math.Max(0, box.Width - textLeft), box.Height),
                    box.Enabled ? (box.ForeColor.IsEmpty ? p.Text : box.ForeColor) : p.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
            };
        }

        // Boutons arrondis (style Windows 11) : dessin complet par-dessus celui de WinForms.
        private static readonly HashSet<Button> roundedButtons = new HashSet<Button>();

        private static void MakeRounded(Button button)
        {
            if (!roundedButtons.Add(button))
                return;
            bool hover = false, down = false, keyboard = false;
            button.MouseEnter += (s, e) => { hover = true; button.Invalidate(); };
            button.MouseLeave += (s, e) => { hover = false; down = false; button.Invalidate(); };
            button.MouseDown += (s, e) => { down = true; keyboard = false; button.Invalidate(); };
            // Contour de focus seulement après une touche (Tab arrive par KeyUp sur le nouveau contrôle).
            button.KeyUp += (s, e) => { if (!keyboard) { keyboard = true; button.Invalidate(); } };
            button.LostFocus += (s, e) => { keyboard = false; button.Invalidate(); };
            button.MouseUp += (s, e) => { down = false; button.Invalidate(); };
            button.EnabledChanged += (s, e) => button.Invalidate();
            button.Disposed += (s, e) => roundedButtons.Remove(button);
            button.Paint += (s, e) =>
            {
                ThemePalette p = Current;
                bool primary = RoleOf(button) == ThemeRole.Primary;
                Color fill, fore, border;
                if (primary && button.Enabled)
                {
                    fill = down ? Blend(p.Accent, p.Card, 0.2) : hover ? p.AccentHover : p.Accent;
                    fore = p.AccentText;
                    border = fill;
                }
                else if (primary)
                {
                    // Bouton d'accent désactivé : gris neutre, comme Windows 11.
                    fill = p.Dark ? Blend(p.Card, Color.White, 0.08) : Blend(p.Card, Color.Black, 0.1);
                    fore = p.Muted;
                    border = fill;
                }
                else
                {
                    fill = !button.Enabled ? p.Card : down ? p.SurfaceHover : hover ? Blend(p.Surface, p.SurfaceHover, 0.6) : p.Surface;
                    fore = button.Enabled ? p.Text : p.Muted;
                    border = p.Border;
                }
                PaintRounded(button, e.Graphics, fill, border, ControlRadius);
                var flags = TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis |
                            (button.TextAlign == ContentAlignment.MiddleLeft ? TextFormatFlags.Left : TextFormatFlags.HorizontalCenter);
                Rectangle textRect = Rectangle.Inflate(button.ClientRectangle, -Dp(8), 0);
                TextRenderer.DrawText(e.Graphics, button.Text, button.Font, textRect, fore, flags);
                if (button.Focused && keyboard)
                {
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath path = RoundRect(new RectangleF(1.5f, 1.5f, button.Width - 4f, button.Height - 4f), Dp(ControlRadius)))
                    using (var pen = new Pen(p.Text, 1.5f))
                        e.Graphics.DrawPath(pen, path);
                }
            };
        }

        // Taille en pixels à 96 ppp convertie pour l'écran (l'application est "DPI aware" système).
        public static int Dp(int pixels)
        {
            if (dpiScale <= 0)
            {
                try
                {
                    using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                        dpiScale = g.DpiX / 96f;
                }
                catch (Exception)
                {
                    dpiScale = 1f;
                }
            }
            return (int)Math.Round(pixels * dpiScale);
        }

        public static T Role<T>(T control, ThemeRole role) where T : Control
        {
            if (!roles.ContainsKey(control))
                control.Disposed += (s, e) => { roles.Remove(control); hooked.Remove(control); };
            roles[control] = role;
            if (role == ThemeRole.Card)
            {
                // Carte arrondie (8 px) à bordure fine, comme les cartes de Paramètres de Windows 11.
                control.Paint += (s, e) => PaintRounded(control, e.Graphics, CardFill(control), CardBorder(control), CornerRadius);
                control.Resize += (s, e) => control.Invalidate();
            }
            return control;
        }

        private static ThemeRole RoleOf(Control control)
        {
            ThemeRole role;
            return roles.TryGetValue(control, out role) ? role : ThemeRole.None;
        }

        // Applique le thème courant au contrôle et à tous ses enfants.
        public static void Apply(Control root)
        {
            if (root == null)
                return;
            root.SuspendLayout();
            try
            {
                ApplyTree(root);
            }
            finally
            {
                root.ResumeLayout(true);
            }
            root.Invalidate(true);
        }

        // GAF_PERF=1 : temps passé par type de contrôle dans Apply (sondes de fluidité).
        public static readonly Dictionary<string, double> PerfByType = Environment.GetEnvironmentVariable("GAF_PERF") == "1" ? new Dictionary<string, double>() : null;

        private static void ApplyTree(Control c)
        {
            if (PerfByType != null)
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                ApplyOne(c);
                string key = c.GetType().Name + (c.IsHandleCreated ? "" : " (sans handle)");
                double v;
                PerfByType.TryGetValue(key, out v);
                PerfByType[key] = v + sw.Elapsed.TotalMilliseconds;
            }
            else
                ApplyOne(c);
            // Les enfants internes de ces contrôles (zone d'édition, flèches) gardent leur style ;
            // seules les barres de défilement du tableau sont thémées.
            if (c is NumericUpDown || c is ComboBox)
                return;
            if (c is DataGridView)
            {
                foreach (Control child in c.Controls)
                    if (child is ScrollBar)
                        ThemeScrollbars(child);
                return;
            }
            if (c.Controls.Count == 0)
                return;
            // Chaque changement d'un enfant (style du bouton, marges…) relançait la mise en page de son
            // conteneur : une seule mise en page par conteneur, une fois tous ses enfants thémés.
            c.SuspendLayout();
            try
            {
                foreach (Control child in c.Controls)
                    ApplyTree(child);
            }
            finally
            {
                c.ResumeLayout(c.Visible && c.IsHandleCreated);
            }
        }

        private static void ApplyOne(Control c)
        {
            ThemePalette p = Current;
            ThemeRole role = RoleOf(c);
            bool glass = Glass.Covers(c);

            var form = c as Form;
            if (form != null)
            {
                // Fenêtre intégrée (GameAudioFollow dans la page Audio) : transparente dans le verre.
                if (!(glass && !form.TopLevel && TrySetBack(form, Color.Transparent)))
                    form.BackColor = p.Window;
                form.ForeColor = p.Text;
                if (form.TopLevel)
                    ApplyTitleBar(form);
                return;
            }

            switch (role)
            {
                case ThemeRole.Card: c.BackColor = glass ? Color.Transparent : p.Card; break;
                case ThemeRole.Sidebar: c.BackColor = glass ? Color.Transparent : p.Sidebar; break;
                case ThemeRole.Divider: c.BackColor = glass ? Glass.CardBorder : p.Border; break;
                case ThemeRole.Window: c.BackColor = glass ? Color.Transparent : p.Window; break;
            }
            if (glass)
                PrepareGlass(c);

            if (c is Label || c is LinkLabel)
            {
                if (role == ThemeRole.Muted) c.ForeColor = p.Muted;
                else if (role == ThemeRole.Accent) c.ForeColor = p.Accent;
                else if (role == ThemeRole.Title) c.ForeColor = p.Text;
                return;
            }

            var button = c as Button;
            if (button != null)
            {
                button.FlatStyle = FlatStyle.Flat;
                button.UseVisualStyleBackColor = false;
                button.Cursor = Cursors.Hand;
                bool primary = role == ThemeRole.Primary;
                button.BackColor = primary ? p.Accent : p.Surface;
                button.ForeColor = primary ? p.AccentText : p.Text;
                button.FlatAppearance.BorderColor = primary ? p.Accent : p.Border;
                button.FlatAppearance.MouseOverBackColor = primary ? p.AccentHover : p.SurfaceHover;
                button.FlatAppearance.MouseDownBackColor = primary ? p.AccentHover : p.Border;
                button.FlatAppearance.BorderSize = 0;
                // Le texte est dessiné avec Dp(8) de marge de chaque côté (MakeRounded) : la largeur
                // automatique doit en tenir compte, sinon le libellé finit en « … ».
                if (button.AutoSize && button.Padding.Left < Dp(6))
                    button.Padding = new Padding(Dp(6), button.Padding.Top, Dp(6), button.Padding.Bottom);
                MakeRounded(button);
                return;
            }

            var box = c as ButtonBase;
            if ((box is CheckBox && !(box is ToggleSwitch)) || box is RadioButton)
            {
                MakeFluentCheck(box);
                box.Invalidate();
                return;
            }

            if (c is ToggleSwitch || c is NavButton)
            {
                c.Invalidate();
                return;
            }

            var text = c as TextBoxBase;
            if (text != null)
            {
                text.BackColor = p.Surface;
                text.ForeColor = p.Text;
                // Champ sans bordure = posé dans un cadre arrondi dessiné par son parent : on le laisse ainsi.
                if (text.BorderStyle != BorderStyle.None)
                    text.BorderStyle = BorderStyle.FixedSingle;
                if (text.Multiline)
                    ThemeScrollbars(text);
                return;
            }

            var list = c as ListBox;
            if (list != null)
            {
                list.BackColor = p.Surface;
                list.ForeColor = p.Text;
                list.BorderStyle = BorderStyle.FixedSingle;
                ThemeScrollbars(list);
                return;
            }

            var combo = c as ComboBox;
            if (combo != null)
            {
                combo.FlatStyle = FlatStyle.Flat;
                combo.BackColor = p.Surface;
                combo.ForeColor = p.Text;
                return;
            }

            var number = c as NumericUpDown;
            if (number != null)
            {
                number.BackColor = p.Surface;
                number.ForeColor = p.Text;
                number.BorderStyle = BorderStyle.FixedSingle;
                return;
            }

            var listView = c as ListView;
            if (listView != null)
            {
                listView.BackColor = glass ? Glass.Approx(listView) : p.Card;
                listView.ForeColor = p.Text;
                listView.BorderStyle = BorderStyle.None;
                ThemeScrollbars(listView);
                return;
            }

            var grid = c as DataGridView;
            if (grid != null)
            {
                ApplyGrid(grid, p);
                return;
            }

            var split = c as SplitContainer;
            if (split != null)
            {
                // Le séparateur prend la couleur du fond ; les deux moitiés aussi.
                Color back = split.Parent != null ? split.Parent.BackColor : p.Window;
                if (back.A < 255 && !TrySetBack(split, back))
                    back = Glass.Approx(split);
                split.BackColor = back;
                split.Panel1.BackColor = back;
                split.Panel2.BackColor = back;
            }
        }

        private static bool TrySetBack(Control c, Color color)
        {
            try
            {
                c.BackColor = color;
                return true;
            }
            catch (ArgumentException)
            {
                return false; // le contrôle n'accepte pas un fond transparent
            }
        }

        // Fenêtre transparente : double tampon (pas de scintillement des libellés transparents) et
        // défilement qui redessine tout (le fond reste fixe pendant que le contenu défile).
        private static readonly HashSet<Control> glassHooked = new HashSet<Control>();

        private static void PrepareGlass(Control c)
        {
            if (!(c is Panel || c is Label || c is UserControl || c is Form || c is ButtonBase || c is PictureBox))
                return;
            if (!glassHooked.Add(c))
                return;
            Glass.Buffer(c);
            c.Disposed += (s, e) => glassHooked.Remove(c);
            var scroll = c as ScrollableControl;
            if (scroll != null)
            {
                scroll.Scroll += (s, e) => { if (Glass.Covers(scroll)) scroll.Invalidate(true); };
                scroll.MouseWheel += (s, e) => { if (Glass.Covers(scroll) && scroll.AutoScroll) scroll.Invalidate(true); };
            }
        }

        // ---------------- Tableaux et listes ----------------

        // Réglages de forme d'un tableau (une seule fois, à la création). Les couleurs viennent d'ApplyGrid.
        public static void StyleGrid(DataGridView grid)
        {
            grid.EnableHeadersVisualStyles = false;
            grid.BorderStyle = BorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = Dp(36);
            grid.RowTemplate.Height = Dp(38);
            grid.DefaultCellStyle.Padding = new Padding(Dp(6), 0, Dp(6), 0);
            grid.ColumnHeadersDefaultCellStyle.Padding = new Padding(Dp(6), 0, Dp(6), 0);
            grid.ColumnHeadersDefaultCellStyle.Font = new Font(FontSemibold, 9f);
            // Liste déroulante en cours d'édition : mêmes couleurs que le thème.
            grid.EditingControlShowing += (s, e) =>
            {
                var combo = e.Control as ComboBox;
                if (combo != null)
                {
                    combo.FlatStyle = FlatStyle.Flat;
                    combo.BackColor = Current.Surface;
                    combo.ForeColor = Current.Text;
                }
            };
        }

        private static void ApplyGrid(DataGridView grid, ThemePalette p)
        {
            // Un tableau ne sait pas être transparent : dans le verre, couleur unie proche du fond.
            bool glass = Glass.Covers(grid);
            Color back = glass ? Glass.Approx(grid) : p.Card;
            Color header = glass ? Blend(back, p.Text, 0.04) : p.CardHeader;
            grid.BackgroundColor = back;
            grid.GridColor = glass ? Blend(back, p.Text, 0.12) : p.Border;
            grid.DefaultCellStyle.BackColor = back;
            grid.DefaultCellStyle.ForeColor = p.Text;
            grid.DefaultCellStyle.SelectionBackColor = glass ? Blend(back, p.Accent, 0.18) : p.AccentSoft;
            grid.DefaultCellStyle.SelectionForeColor = p.Text;
            grid.ColumnHeadersDefaultCellStyle.BackColor = header;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = p.Muted;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = header;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = p.Muted;
            foreach (Control child in grid.Controls)
                if (child is ScrollBar)
                    ThemeScrollbars(child);
        }

        // En-têtes de colonnes dessinés aux couleurs du thème (le dessin Windows reste clair en mode sombre).
        public static void StyleListView(ListView listView)
        {
            listView.OwnerDraw = true;
            listView.DrawColumnHeader += (s, e) =>
            {
                ThemePalette p = Current;
                using (var back = new SolidBrush(p.CardHeader))
                    e.Graphics.FillRectangle(back, e.Bounds);
                Rectangle textBounds = new Rectangle(e.Bounds.X + Dp(6), e.Bounds.Y, Math.Max(0, e.Bounds.Width - Dp(10)), e.Bounds.Height);
                using (var font = new Font(listView.Font, FontStyle.Bold))
                    TextRenderer.DrawText(e.Graphics, e.Header.Text, font, textBounds, p.Muted,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                using (var pen = new Pen(p.Border))
                {
                    e.Graphics.DrawLine(pen, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
                    e.Graphics.DrawLine(pen, e.Bounds.Right - 1, e.Bounds.Top + Dp(6), e.Bounds.Right - 1, e.Bounds.Bottom - Dp(6));
                }
            };
            listView.DrawItem += (s, e) => e.DrawDefault = true;
            listView.DrawSubItem += (s, e) => e.DrawDefault = true;
        }

        // ---------------- Windows : barre de titre et barres de défilement ----------------

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hwnd, string subAppName, string subIdList);

        private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19; // Windows 10 1809 à 1909
        private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;     // Windows 10 2004 et plus, Windows 11
        private const int DWMWA_BORDER_COLOR = 34;                // Windows 11 seulement
        private const int DWMWA_CAPTION_COLOR = 35;               // Windows 11 seulement

        // Barre de titre sombre ou claire. Sans effet (et sans erreur) sur les versions qui ne le gèrent pas.
        public static void ApplyTitleBar(Form form)
        {
            if (!form.IsHandleCreated)
            {
                HookHandle(form, () => ApplyTitleBar(form));
                return;
            }
            try
            {
                int dark = Current.Dark ? 1 : 0;
                if (DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, 4) != 0)
                    DwmSetWindowAttribute(form.Handle, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, ref dark, 4);
                // Barre de titre de la couleur du fond : fenêtre d'un seul tenant, comme les applis Windows 11.
                if (form == Glass.Form)
                    Glass.ApplyBackdrop();
                // Fond natif (acrylique) : barre de titre par défaut, l'acrylique la traverse aussi.
                int caption = form == Glass.Form && Glass.Native ? unchecked((int)0xFFFFFFFF)
                    : ColorRef(form == Glass.Form && Glass.Active ? Glass.Caption : Current.Window);
                DwmSetWindowAttribute(form.Handle, DWMWA_CAPTION_COLOR, ref caption, 4);
                int border = unchecked((int)0xFFFFFFFF); // DWMWA_COLOR_DEFAULT : bordure de Windows (suit l'accent)
                DwmSetWindowAttribute(form.Handle, DWMWA_BORDER_COLOR, ref border, 4);
                int round = 2; // DWMWCP_ROUND : coins arrondis de Windows 11
                DwmSetWindowAttribute(form.Handle, 33, ref round, 4);
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        private static int ColorRef(Color color)
        {
            return color.R | (color.G << 8) | (color.B << 16);
        }

        // Barres de défilement sombres (thème "DarkMode_Explorer" de Windows 10 1809+), sinon thème Explorateur.
        private static void ThemeScrollbars(Control control)
        {
            if (!control.IsHandleCreated)
            {
                HookHandle(control, () => ThemeScrollbars(control));
                return;
            }
            try
            {
                SetWindowTheme(control.Handle, Current.Dark ? "DarkMode_Explorer" : "Explorer", null);
            }
            catch (DllNotFoundException)
            {
            }
            catch (EntryPointNotFoundException)
            {
            }
        }

        // Applique le réglage quand Windows crée la fenêtre du contrôle (une seule abonnement par contrôle).
        private static void HookHandle(Control control, Action action)
        {
            if (hooked.Contains(control))
                return;
            hooked.Add(control);
            EventHandler handler = null;
            handler = (s, e) =>
            {
                control.HandleCreated -= handler;
                hooked.Remove(control);
                action();
            };
            control.HandleCreated += handler;
        }
    }

    // Menus (clic droit, icône de notification) aux couleurs du thème.
    internal sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
    {
        public ThemedMenuRenderer() : base(new ThemedMenuColors())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Current.Text : Theme.Current.Muted;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Current.Text;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // Coche dessinée en couleur d'accent, lisible dans les deux thèmes.
            Rectangle r = new Rectangle(e.ImageRectangle.X - 2, e.ImageRectangle.Y - 2, e.ImageRectangle.Width + 4, e.ImageRectangle.Height + 4);
            using (var back = new SolidBrush(Theme.Current.AccentSoft))
                e.Graphics.FillRectangle(back, r);
            TextRenderer.DrawText(e.Graphics, "\u2713", e.Item.Font, r, Theme.Current.Accent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        }
    }

    internal sealed class ThemedMenuColors : ProfessionalColorTable
    {
        public ThemedMenuColors()
        {
            UseSystemColors = false;
        }

        private static ThemePalette P { get { return Theme.Current; } }

        public override Color ToolStripDropDownBackground { get { return P.Card; } }
        public override Color ImageMarginGradientBegin { get { return P.Card; } }
        public override Color ImageMarginGradientMiddle { get { return P.Card; } }
        public override Color ImageMarginGradientEnd { get { return P.Card; } }
        public override Color MenuBorder { get { return P.Border; } }
        public override Color MenuItemBorder { get { return P.AccentSoft; } }
        public override Color MenuItemSelected { get { return P.AccentSoft; } }
        public override Color MenuItemSelectedGradientBegin { get { return P.AccentSoft; } }
        public override Color MenuItemSelectedGradientEnd { get { return P.AccentSoft; } }
        public override Color MenuItemPressedGradientBegin { get { return P.AccentSoft; } }
        public override Color MenuItemPressedGradientMiddle { get { return P.AccentSoft; } }
        public override Color MenuItemPressedGradientEnd { get { return P.AccentSoft; } }
        public override Color SeparatorDark { get { return P.Border; } }
        public override Color SeparatorLight { get { return P.Card; } }
        public override Color CheckBackground { get { return P.AccentSoft; } }
        public override Color CheckSelectedBackground { get { return P.AccentSoft; } }
        public override Color CheckPressedBackground { get { return P.AccentSoft; } }
    }
}
