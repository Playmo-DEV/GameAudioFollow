using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace GameAudioFollow.UI
{
    // Curseur de Windows 11 : piste arrondie remplie en couleur d'accent, pastille ronde à point central.
    // Souris (clic, glisser, molette) et clavier (flèches, Pg préc. / Pg suiv., Origine / Fin). Annoncé comme
    // un curseur avec sa valeur. ValueChanged pendant le glissement, ValueCommitted une fois relâché.
    internal sealed class Slider : Control
    {
        private int value, minimum, maximum = 100;
        private bool dragging, hover, keyboard;

        public int SmallChange = 5;
        public int LargeChange = 20;
        public string Unit = " %";

        public event EventHandler ValueChanged;
        public event EventHandler ValueCommitted;

        public Slider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            TabStop = true;
            Height = Theme.Dp(32);
            Width = Theme.Dp(240);
            Cursor = Cursors.Hand;
            AccessibleRole = AccessibleRole.Slider;
        }

        public int Minimum { get { return minimum; } set { minimum = value; Value = this.value; Invalidate(); } }
        public int Maximum { get { return maximum; } set { maximum = value; Value = this.value; Invalidate(); } }

        public int Value
        {
            get { return value; }
            set
            {
                int v = Math.Max(minimum, Math.Min(maximum, value));
                if (v == this.value)
                    return;
                this.value = v;
                Invalidate();
                AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
                var handler = ValueChanged;
                if (handler != null)
                    handler(this, EventArgs.Empty);
            }
        }

        private void Commit()
        {
            var handler = ValueCommitted;
            if (handler != null)
                handler(this, EventArgs.Empty);
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new SliderAccessible(this);
        }

        private sealed class SliderAccessible : ControlAccessibleObject
        {
            private readonly Slider slider;

            public SliderAccessible(Slider slider) : base(slider)
            {
                this.slider = slider;
            }

            public override string Value
            {
                get { return slider.value + slider.Unit; }
                set
                {
                    int v;
                    if (int.TryParse((value ?? "").Replace("%", "").Trim(), out v))
                    {
                        slider.Value = v;
                        slider.Commit();
                    }
                }
            }
        }

        private int Thumb { get { return Theme.Dp(20); } }

        private Rectangle Track
        {
            get
            {
                int pad = Thumb / 2 + 1;
                return new Rectangle(pad, Height / 2 - Theme.Dp(2), Math.Max(1, Width - pad * 2), Theme.Dp(4));
            }
        }

        private float ThumbX
        {
            get
            {
                Rectangle t = Track;
                return t.Left + t.Width * (value - minimum) / (float)Math.Max(1, maximum - minimum);
            }
        }

        private void SetFromX(int x)
        {
            Rectangle t = Track;
            double ratio = Math.Max(0, Math.Min(1, (x - t.Left) / (double)t.Width));
            Value = (int)Math.Round(minimum + ratio * (maximum - minimum));
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            // Fond déjà peint par OnPaintBackground (couleur du parent ou fond transparent).
            ThemePalette p = Theme.Current;
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle t = Track;
            float x = ThumbX;
            using (GraphicsPath rail = Theme.RoundRect(t, t.Height / 2f))
            using (var brush = new SolidBrush(Glass.Covers(this) ? Theme.Overlay(0.35) : p.SwitchOff))
                g.FillPath(brush, rail);
            Color accent = Enabled ? p.Accent : p.SwitchOff;
            if (x > t.Left)
                using (GraphicsPath done = Theme.RoundRect(new RectangleF(t.Left, t.Top, x - t.Left, t.Height), t.Height / 2f))
                using (var brush = new SolidBrush(accent))
                    g.FillPath(brush, done);
            // Pastille : disque clair bordé, point d'accent qui grossit au survol (Windows 11).
            float size = Thumb, cy = Height / 2f;
            var outer = new RectangleF(x - size / 2f, cy - size / 2f, size - 1, size - 1);
            using (var brush = new SolidBrush(p.Dark ? Color.FromArgb(69, 69, 69) : Color.White))
                g.FillEllipse(brush, outer);
            using (var pen = new Pen(p.Dark ? Color.FromArgb(80, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0)))
                g.DrawEllipse(pen, outer);
            float dot = size * (dragging ? 0.42f : hover ? 0.58f : 0.5f);
            using (var brush = new SolidBrush(accent))
                g.FillEllipse(brush, x - dot / 2f - 0.5f, cy - dot / 2f - 0.5f, dot, dot);
            if (Focused && keyboard)
                using (var pen = new Pen(p.Text, 1.5f))
                    g.DrawEllipse(pen, outer.X - 2, outer.Y - 2, outer.Width + 4, outer.Height + 4);
            g.SmoothingMode = SmoothingMode.Default;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            keyboard = false;
            if (e.Button == MouseButtons.Left)
            {
                dragging = true;
                SetFromX(e.X);
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (dragging)
                SetFromX(e.X);
            bool over = Math.Abs(e.X - ThumbX) <= Thumb / 2f + 2;
            if (over != hover)
            {
                hover = over;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging)
            {
                dragging = false;
                Invalidate();
                Commit();
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            hover = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (Focused)
            {
                Value += e.Delta > 0 ? SmallChange : -SmallChange;
                Commit();
            }
            base.OnMouseWheel(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || base.IsInputKey(keyData);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            int before = value;
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: Value -= SmallChange; break;
                case Keys.Right: case Keys.Up: Value += SmallChange; break;
                case Keys.PageDown: Value -= LargeChange; break;
                case Keys.PageUp: Value += LargeChange; break;
                case Keys.Home: Value = minimum; break;
                case Keys.End: Value = maximum; break;
                default: base.OnKeyDown(e); return;
            }
            e.Handled = true;
            if (value != before)
                Commit();
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (!keyboard)
            {
                keyboard = true;
                Invalidate();
            }
            base.OnKeyUp(e);
        }

        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { keyboard = false; Invalidate(); base.OnLostFocus(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
    }
}
