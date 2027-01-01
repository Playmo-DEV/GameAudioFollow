using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GameAudioFollow.UI
{
    // Onglets horizontaux (style Paramètres Windows) : texte, soulignement en couleur d'accent sous l'onglet
    // actif. Clavier : flèches gauche / droite, Origine / Fin. Annoncé comme une liste d'onglets.
    internal sealed class TabStrip : Control
    {
        private readonly List<string> tabs = new List<string>();
        private readonly List<Rectangle> bounds = new List<Rectangle>();
        private int selected;
        private int hover = -1;

        public event EventHandler SelectedIndexChanged;

        public TabStrip()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            Dock = DockStyle.Top;
            Height = Theme.Dp(40);
            TabStop = true;
            AccessibleRole = AccessibleRole.PageTabList;
            Cursor = Cursors.Hand;
        }

        public void AddTab(string text)
        {
            tabs.Add(text);
            Invalidate();
        }

        public int SelectedIndex
        {
            get { return selected; }
            set
            {
                if (value < 0 || value >= tabs.Count || value == selected)
                    return;
                selected = value;
                AccessibleName = tabs[selected];
                Invalidate();
                var handler = SelectedIndexChanged;
                if (handler != null)
                    handler(this, EventArgs.Empty);
            }
        }

        private void Measure(Graphics g)
        {
            bounds.Clear();
            int x = 0;
            foreach (string tab in tabs)
            {
                int width = TextRenderer.MeasureText(g, tab, BoldFont).Width + Theme.Dp(24);
                bounds.Add(new Rectangle(x, 0, width, Height));
                x += width + Theme.Dp(4);
            }
        }

        private Font boldFont;
        private Font BoldFont
        {
            get
            {
                if (boldFont == null || boldFont.Size != Font.Size)
                    boldFont = new Font(Font, FontStyle.Bold);
                return boldFont;
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            ThemePalette p = Theme.Current;
            Graphics g = e.Graphics;
            Measure(g);
            bool glass = Glass.Covers(this);
            using (var pen = new Pen(glass ? Glass.CardBorder : p.Border))
                g.DrawLine(pen, 0, Height - 1, Width, Height - 1);
            for (int i = 0; i < tabs.Count; i++)
            {
                Rectangle r = bounds[i];
                bool active = i == selected;
                if (i == hover && !active)
                {
                    using (var brush = new SolidBrush(glass ? Theme.Overlay(p.Dark ? 0.06 : 0.045) : p.SurfaceHover))
                        g.FillRectangle(brush, r.X, r.Y + Theme.Dp(4), r.Width, r.Height - Theme.Dp(8));
                }
                TextRenderer.DrawText(g, tabs[i], active ? BoldFont : Font, r, active ? p.Text : p.Muted,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                if (active)
                {
                    // Indicateur de Windows 11 : courte pastille arrondie centrée sous l'onglet.
                    int w = Theme.Dp(18);
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using (GraphicsPath pill = Theme.RoundRect(new RectangleF(r.X + (r.Width - w) / 2f, Height - Theme.Dp(4), w, Theme.Dp(3)), Theme.Dp(2)))
                    using (var brush = new SolidBrush(p.Accent))
                        g.FillPath(brush, pill);
                    g.SmoothingMode = SmoothingMode.Default;
                    if (Focused && ShowFocusCues)
                    {
                        using (var pen = new Pen(p.Accent) { DashStyle = DashStyle.Dot })
                            g.DrawRectangle(pen, r.X + 1, r.Y + Theme.Dp(4), r.Width - 3, r.Height - Theme.Dp(9));
                    }
                }
            }
        }

        private int HitTest(Point point)
        {
            for (int i = 0; i < bounds.Count; i++)
                if (bounds[i].Contains(point))
                    return i;
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int h = HitTest(e.Location);
            if (h != hover)
            {
                hover = h;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = -1;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            int h = HitTest(e.Location);
            if (h >= 0)
                SelectedIndex = h;
            base.OnMouseDown(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Home || key == Keys.End || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Left) SelectedIndex = Math.Max(0, selected - 1);
            else if (e.KeyCode == Keys.Right) SelectedIndex = Math.Min(tabs.Count - 1, selected + 1);
            else if (e.KeyCode == Keys.Home) SelectedIndex = 0;
            else if (e.KeyCode == Keys.End) SelectedIndex = tabs.Count - 1;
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
    }
}
