using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GameAudioFollow.UI
{
    // Interrupteur (style GoXLR Utility) qui remplace une case à cocher : même API (Checked, CheckedChanged),
    // dessiné aux couleurs du thème, utilisable au clavier (Espace) comme une case à cocher.
    internal sealed class ToggleSwitch : CheckBox
    {
        private bool hover;

        public ToggleSwitch()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
        }

        private static int TrackWidth { get { return Theme.Dp(36); } }
        private static int TrackHeight { get { return Theme.Dp(20); } }
        private static int Gap { get { return Theme.Dp(8); } }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size text = string.IsNullOrEmpty(Text) ? Size.Empty : TextRenderer.MeasureText(Text, Font);
            int width = TrackWidth + (text.Width > 0 ? Gap + text.Width : 0) + Theme.Dp(2);
            return new Size(width, Math.Max(TrackHeight, text.Height) + Theme.Dp(4));
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            ThemePalette p = Theme.Current;
            Graphics g = e.Graphics;
            // Fond du parent redessiné ici (fond transparent : rien ne doit rester d'un dessin précédent).
            Theme.PaintBehind(this, g, true);
            g.SmoothingMode = SmoothingMode.AntiAlias;

            int y = (Height - TrackHeight) / 2;
            var track = new Rectangle(1, y, TrackWidth - 2, TrackHeight);
            Color trackColor = Checked ? (hover ? p.AccentHover : p.Accent) : (hover ? p.Muted : p.SwitchOff);
            if (!Enabled)
                trackColor = Color.FromArgb(110, trackColor);
            using (GraphicsPath path = Pill(track))
            using (var brush = new SolidBrush(trackColor))
                g.FillPath(brush, path);

            int knob = TrackHeight - Theme.Dp(6);
            int knobX = Checked ? track.Right - knob - Theme.Dp(3) : track.Left + Theme.Dp(3);
            using (var brush = new SolidBrush(Checked ? p.AccentText : Color.White))
                g.FillEllipse(brush, knobX, y + Theme.Dp(3), knob, knob);

            if (Focused && ShowFocusCues)
            {
                using (GraphicsPath path = Pill(Rectangle.Inflate(track, 2, 2)))
                using (var pen = new Pen(p.Accent))
                    g.DrawPath(pen, path);
            }

            g.SmoothingMode = SmoothingMode.Default;
            if (!string.IsNullOrEmpty(Text))
            {
                var textRect = new Rectangle(TrackWidth + Gap, 0, Math.Max(0, Width - TrackWidth - Gap), Height);
                TextRenderer.DrawText(g, Text, Font, textRect, Enabled ? ForeColor : p.Muted,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        private static GraphicsPath Pill(Rectangle r)
        {
            var path = new GraphicsPath();
            int d = r.Height;
            path.AddArc(r.Left, r.Top, d, d, 90, 180);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 180);
            path.CloseFigure();
            return path;
        }
    }

    // Bouton de la barre latérale : icône (police Segoe MDL2 Assets de Windows 10/11) + libellé,
    // barre d'accent à gauche quand la page est affichée.
    internal sealed class NavButton : Control
    {
        private static Font iconFont;
        private static bool iconFontChecked;
        private bool selected;
        private bool hover;

        public string Glyph;

        // Ordre modifiable : glisser l'onglet vers le haut / le bas (ou Alt+Haut / Alt+Bas au clavier).
        // Les boutons voisins sont ancrés en haut dans le même parent ; Reordered signale le nouvel ordre.
        public bool Reorderable;
        public event EventHandler Reordered;
        private Point downAt;
        private bool pressed, dragging, suppressClick;

        // Onglets du parent de haut en bas (ancrés en haut : le dernier de la collection est le plus haut).
        public static List<NavButton> InOrder(Control parent)
        {
            var list = new List<NavButton>();
            for (int i = parent.Controls.Count - 1; i >= 0; i--)
            {
                var nav = parent.Controls[i] as NavButton;
                if (nav != null)
                    list.Add(nav);
            }
            return list;
        }

        // Place l'onglet juste avant (au-dessus de) « other » ou juste après.
        private void MoveTo(NavButton other)
        {
            if (other == null || other == this || Parent == null)
                return;
            Parent.Controls.SetChildIndex(this, Parent.Controls.GetChildIndex(other));
        }

        private void Step(int direction)
        {
            List<NavButton> order = InOrder(Parent).FindAll(n => n.Visible);
            int at = order.IndexOf(this) + direction;
            if (at < 0 || at >= order.Count)
                return;
            MoveTo(order[at]);
            Focus();
            OnReordered();
        }

        private void OnReordered()
        {
            var handler = Reordered;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!Reorderable || !pressed || Parent == null)
                return;
            if (!dragging && Math.Abs(e.Y - downAt.Y) > Theme.Dp(6))
            {
                dragging = true;
                Cursor = Cursors.SizeNS;
                Capture = true;
            }
            if (!dragging)
                return;
            Point p = Parent.PointToClient(PointToScreen(e.Location));
            foreach (NavButton other in InOrder(Parent))
            {
                if (other == this || !other.Visible)
                    continue;
                // On échange quand le curseur dépasse le milieu du voisin.
                int middle = other.Top + other.Height / 2;
                if ((other.Top < Top && p.Y < middle) || (other.Top > Top && p.Y > middle))
                {
                    MoveTo(other);
                    Parent.PerformLayout();
                    break;
                }
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            pressed = false;
            if (dragging)
            {
                dragging = false;
                suppressClick = true;
                Capture = false;
                Cursor = Cursors.Hand;
                OnReordered();
            }
            base.OnMouseUp(e);
        }

        protected override void OnClick(EventArgs e)
        {
            if (suppressClick)
            {
                suppressClick = false; // fin d'un glissement : pas de navigation
                return;
            }
            base.OnClick(e);
        }

        public NavButton(string text, string glyph)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            Text = text;
            Glyph = glyph;
            Cursor = Cursors.Hand;
            Dock = DockStyle.Top;
            Height = Theme.Dp(40);
            TabStop = true;
            AccessibleRole = AccessibleRole.PageTab;
        }

        public bool Selected
        {
            get { return selected; }
            set
            {
                if (selected == value)
                    return;
                selected = value;
                Invalidate();
            }
        }

        private static Font IconFont
        {
            get
            {
                if (!iconFontChecked)
                {
                    iconFontChecked = true;
                    var font = new Font(Theme.IconFamily, 12f);
                    // Police absente : Windows en donne une autre, et les icônes deviendraient des carrés.
                    if (font.Name == Theme.IconFamily)
                        iconFont = font;
                    else
                        font.Dispose();
                }
                return iconFont;
            }
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            hover = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            if (e.Button == MouseButtons.Left)
            {
                pressed = true;
                downAt = e.Location;
                suppressClick = false;
            }
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Enter || key == Keys.Space || (Reorderable && (key == Keys.Up || key == Keys.Down)) || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (Reorderable && e.Alt && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down))
            {
                Step(e.KeyCode == Keys.Up ? -1 : 1);
                e.Handled = true;
            }
            else if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                OnClick(EventArgs.Empty);
                e.Handled = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnGotFocus(EventArgs e)
        {
            Invalidate();
            base.OnGotFocus(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            Invalidate();
            base.OnLostFocus(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Style du volet de navigation de Windows 11 : fond arrondi discret (survol / sélection) et
            // petite barre d'accent arrondie à gauche de l'élément sélectionné.
            ThemePalette p = Theme.Current;
            Graphics g = e.Graphics;
            // Fond (opaque, ou fond « verre » de la fenêtre) déjà peint par OnPaintBackground.
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var pill = new RectangleF(Theme.Dp(4), Theme.Dp(2), Width - Theme.Dp(8) - 1, Height - Theme.Dp(4) - 1);
            if (selected || hover)
            {
                Color fill = Theme.Overlay(p.Dark ? (selected ? 0.07 : 0.045) : (selected ? 0.05 : 0.035));
                using (GraphicsPath path = Theme.RoundRect(pill, Theme.Dp(Theme.ControlRadius)))
                using (var brush = new SolidBrush(fill))
                    g.FillPath(brush, path);
            }
            if (selected)
            {
                int barHeight = Theme.Dp(16);
                using (GraphicsPath path = Theme.RoundRect(new RectangleF(pill.Left, (Height - barHeight) / 2f, Theme.Dp(3), barHeight), Theme.Dp(2)))
                using (var brush = new SolidBrush(p.Accent))
                    g.FillPath(brush, path);
            }
            if (Focused && ShowFocusCues)
            {
                using (GraphicsPath path = Theme.RoundRect(pill, Theme.Dp(Theme.ControlRadius)))
                using (var pen = new Pen(p.Text, 1.5f))
                    g.DrawPath(pen, path);
            }
            g.SmoothingMode = SmoothingMode.Default;

            Color fore = p.Text;
            int textLeft = Theme.Dp(18);
            Font icons = IconFont;
            if (icons != null && !string.IsNullOrEmpty(Glyph))
            {
                TextRenderer.DrawText(g, Glyph, icons, new Rectangle(Theme.Dp(14), 0, Theme.Dp(24), Height),
                    fore, TextFormatFlags.VerticalCenter | TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
                textLeft = Theme.Dp(48);
            }
            TextRenderer.DrawText(g, Text, Font, new Rectangle(textLeft, 0, Math.Max(0, Width - textLeft - Theme.Dp(8)), Height), fore,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}
