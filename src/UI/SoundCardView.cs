using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Windows.Forms;

namespace GameAudioFollow.UI
{
    // Façade dessinée d'une carte son, sur le modèle de la console GoXLR, adaptée au type d'appareil :
    //   - Interface : interface audio (Scarlett, M-Audio…) : molettes de gain à anneau lumineux (vumètre de
    //     l'entrée, comme le halo des Scarlett) et grosses molettes de volume des sorties.
    //   - Console : table à potards (RØDECaster, Voicemeeter, Sonar, cartes simples) : écran du canal, potard,
    //     barres LED (vumètre), sourdine, routage (bus Voicemeeter), ChatMix (Sonar), écran d'information.
    // La vue ne parle à aucun appareil : elle signale les gestes (LevelChanged, MuteClicked…) à la page.
    internal enum DeskStyle { Interface, Console }

    internal sealed class DeskToggle
    {
        public string Key, Label;
        public bool On;
    }

    internal sealed class DeskStrip
    {
        public string Key, Label, Sub, Note;
        public Color Color = Color.FromArgb(255, 0, 200, 255);
        public bool Input;
        public bool HasLevel, CanEdit;
        public float Level, Min, Max = 1f;
        public bool Decibels;
        public float[] Peaks = new float[0];
        public int Channels = 2;
        public bool HasMute, Muted, CanMute;
        public bool Headphones;
        public readonly List<DeskToggle> Toggles = new List<DeskToggle>();
    }

    internal sealed class DeskModel
    {
        public DeskStyle Style = DeskStyle.Console;
        public string Brand = "", Model = "";
        public Color Body = Color.FromArgb(255, 40, 41, 44), Accent = Color.FromArgb(255, 0, 200, 255);
        public string InputsCaption = "Entrées", OutputsCaption = "Sorties";
        public readonly List<DeskStrip> Strips = new List<DeskStrip>();
        public string[] Screen;      // lignes de l'écran d'information (RØDECaster…), null = pas d'écran
        public bool HasChatMix;
        public float ChatMix;        // -1 … 1
        public string Message;       // affiché par-dessus (non connecté…)
    }

    internal sealed class SoundCardView : Control
    {
        private enum HitKind { Fader, Knob, Mute, Toggle, ChatMix }

        private sealed class Hit
        {
            public RectangleF Rect;
            public HitKind Kind;
            public DeskStrip Strip;
            public string Toggle;
            public float Top, Bottom; // course d'un potard (logique)
        }

        private DeskModel model;
        private float logicalWidth = 1000f, logicalHeight = 540f;
        private float scale = 1f;
        private PointF origin;
        private readonly List<Hit> hits = new List<Hit>();
        private Hit drag, hover;
        private float dragStartY, dragStartValue;
        private readonly Dictionary<string, float> local = new Dictionary<string, float>();
        private readonly Dictionary<string, DateTime> localUntil = new Dictionary<string, DateTime>();
        private readonly Dictionary<string, float> shownPeak = new Dictionary<string, float>();
        private readonly ToolTip tip = new ToolTip { InitialDelay = 500 };
        private string tipShownFor;

        public event Action<DeskStrip, float> LevelChanged;
        public event Action<DeskStrip> MuteClicked;
        public event Action<DeskStrip, string> ToggleClicked;
        public event Action<float> ChatMixChanged;

        public SoundCardView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            AccessibleRole = AccessibleRole.Grouping;
        }

        public DeskModel Model
        {
            get { return model; }
            set
            {
                model = value;
                AccessibleName = model == null ? "Carte son" : (model.Brand + " " + model.Model).Trim();
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
                tip.Dispose();
            base.Dispose(disposing);
        }

        // ---------------- Valeurs ----------------

        private float LevelOf(DeskStrip s)
        {
            float v;
            string key = "lv:" + s.Key;
            if (local.TryGetValue(key, out v) && ((drag != null && drag.Strip == s && drag.Kind != HitKind.Toggle) || DateTime.UtcNow < localUntil[key]))
                return v;
            return s.Level;
        }

        private float ChatMixValue()
        {
            float v;
            if (local.TryGetValue("chatmix", out v) && ((drag != null && drag.Kind == HitKind.ChatMix) || DateTime.UtcNow < localUntil["chatmix"]))
                return v;
            return model.ChatMix;
        }

        private void SetLocal(string key, float value)
        {
            local[key] = value;
            localUntil[key] = DateTime.UtcNow.AddSeconds(1.2);
        }

        // Crête affichée : montée immédiate, descente progressive (lecture plus douce, comme un vrai vumètre).
        private float Meter(DeskStrip s, int channel)
        {
            float peak = channel < s.Peaks.Length ? s.Peaks[channel] : (s.Peaks.Length > 0 ? s.Peaks[0] : 0f);
            float db = peak <= 0.00001f ? -60f : (float)(20 * Math.Log10(peak));
            float f = Math.Max(0f, Math.Min(1f, (db + 60f) / 60f));
            string key = s.Key + "#" + channel;
            float old;
            if (shownPeak.TryGetValue(key, out old) && old > f)
                f = Math.Max(f, old - 0.035f);
            shownPeak[key] = f;
            return f;
        }

        private string ValueText(DeskStrip s, float v)
        {
            if (s.Decibels)
                return (v > 0 ? "+" : "") + v.ToString("0.0") + " dB";
            return (int)Math.Round((v - s.Min) / Math.Max(0.0001f, s.Max - s.Min) * 100) + " %";
        }

        private static float Fraction(DeskStrip s, float v)
        {
            return Math.Max(0f, Math.Min(1f, (v - s.Min) / Math.Max(0.0001f, s.Max - s.Min)));
        }

        // ---------------- Géométrie ----------------

        private List<DeskStrip> Inputs { get { return model.Strips.Where(s => s.Input).ToList(); } }
        private List<DeskStrip> Outputs { get { return model.Strips.Where(s => !s.Input).ToList(); } }

        private int ToggleRows
        {
            get { return model.Strips.Count == 0 ? 0 : model.Strips.Max(s => (s.Toggles.Count + 1) / 2); }
        }

        private void Measure()
        {
            if (model == null)
            {
                logicalWidth = 1000; logicalHeight = 420;
                return;
            }
            if (model.Style == DeskStyle.Interface)
            {
                int knobs = Inputs.Sum(s => Math.Max(1, s.Channels));
                logicalWidth = Math.Max(820f, 230f + knobs * 120f + Outputs.Count * 170f + 40f);
                logicalHeight = 330f;
            }
            else
            {
                int strips = model.Strips.Count;
                bool split = Inputs.Count > 0 && Outputs.Count > 0;
                logicalWidth = Math.Max(760f, 50f + strips * 104f + (split ? 30f : 0f) + (model.Screen != null ? 270f : 0f) + 20f);
                logicalHeight = 500f + ToggleRows * 30f + (model.HasChatMix ? 80f : 0f);
            }
        }

        private void UpdateScale()
        {
            Measure();
            scale = Math.Max(0.1f, Math.Min(Width / logicalWidth, Height / logicalHeight));
            origin = new PointF((Width - logicalWidth * scale) / 2f, (Height - logicalHeight * scale) / 2f);
        }

        private PointF ToLogical(Point p)
        {
            return new PointF((p.X - origin.X) / scale, (p.Y - origin.Y) / scale);
        }

        // ---------------- Dessin ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            UpdateScale();
            hits.Clear();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            GraphicsState state = g.Save();
            g.TranslateTransform(origin.X, origin.Y);
            g.ScaleTransform(scale, scale);
            if (model == null)
            {
                Text_(g, "Choisis une carte son", new RectangleF(0, 0, logicalWidth, logicalHeight), 14f, Color.FromArgb(200, 255, 255, 255), true);
                g.Restore(state);
                return;
            }
            PaintBody(g);
            if (model.Style == DeskStyle.Interface)
                PaintInterface(g);
            else
                PaintConsole(g);
            if (!string.IsNullOrEmpty(model.Message))
            {
                var r = new RectangleF(0, 0, logicalWidth, logicalHeight);
                using (GraphicsPath body = Chamfer(new RectangleF(4, 4, logicalWidth - 8, logicalHeight - 8), 28))
                using (var veil = new SolidBrush(Color.FromArgb(190, 18, 18, 20)))
                    g.FillPath(veil, body);
                Text_(g, model.Message, RectangleF.Inflate(r, -60, 0), 13f, Color.White, true);
            }
            g.Restore(state);
        }

        private void PaintBody(Graphics g)
        {
            var rect = new RectangleF(4, 4, logicalWidth - 8, logicalHeight - 8);
            using (GraphicsPath body = model.Style == DeskStyle.Interface ? Theme.RoundRect(rect, 22) : Chamfer(rect, 30))
            {
                using (var brush = new LinearGradientBrush(rect, Theme.Blend(model.Body, Color.White, 0.10), Theme.Blend(model.Body, Color.Black, 0.25), LinearGradientMode.Vertical))
                    g.FillPath(brush, body);
                using (var pen = new Pen(Theme.Blend(model.Body, Color.White, 0.22), 2f))
                    g.DrawPath(pen, body);
            }
        }

        // ---- Interface audio : façade avant ----

        private void PaintInterface(Graphics g)
        {
            // Plaque de marque à gauche (texte seulement, pas de logo).
            Text_(g, model.Brand, new RectangleF(30, 40, 180, 30), 15f, Color.White, false, FontStyle.Bold);
            Text_(g, model.Model, new RectangleF(30, 72, 180, 60), 10f, Color.FromArgb(220, 255, 255, 255), false);
            using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1.5f))
                g.DrawLine(pen, 215, 30, 215, logicalHeight - 30);

            float x = 240;
            foreach (DeskStrip s in Inputs)
            {
                int channels = Math.Max(1, s.Channels);
                for (int c = 0; c < channels; c++)
                {
                    var center = new PointF(x + 55, 120);
                    PaintHaloKnob(g, s, c, center);
                    // Prise combo (XLR / jack) sous la molette.
                    var jack = new RectangleF(center.X - 26, 200, 52, 52);
                    using (var brush = new SolidBrush(Color.FromArgb(255, 22, 22, 24)))
                        g.FillEllipse(brush, jack);
                    using (var pen = new Pen(Color.FromArgb(255, 170, 172, 176), 3f))
                        g.DrawEllipse(pen, jack);
                    using (var brush = new SolidBrush(Color.FromArgb(255, 60, 60, 64)))
                        g.FillEllipse(brush, RectangleF.Inflate(jack, -17, -17));
                    string name = channels == 1 ? s.Label : (s.Label + " · " + (c + 1));
                    Text_(g, name, new RectangleF(x, 262, 110, 34), 8.5f, Color.White, true);
                    hits.Add(new Hit { Rect = new RectangleF(center.X - 50, 60, 100, 200), Kind = HitKind.Knob, Strip = s });
                    x += 120;
                }
            }
            if (Inputs.Count > 0)
            {
                using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1.5f))
                    g.DrawLine(pen, x + 5, 30, x + 5, logicalHeight - 30);
                x += 25;
            }
            foreach (DeskStrip s in Outputs)
            {
                var center = new PointF(x + 75, 125);
                PaintVolumeKnob(g, s, center, 52);
                var mute = new RectangleF(center.X - 42, 212, 84, 34);
                PaintLedButton(g, mute, s.Muted ? Color.FromArgb(255, 255, 70, 70) : Color.FromArgb(255, 90, 200, 120),
                               s.Muted ? "" : "", true, s.CanMute, "mute:" + s.Key, 13f);
                if (s.CanMute)
                    hits.Add(new Hit { Rect = mute, Kind = HitKind.Mute, Strip = s });
                if (s.Headphones)
                    Text_(g, "", new RectangleF(x, 290, 150, 22), 11f, Color.FromArgb(220, 255, 255, 255), true, FontStyle.Regular, true);
                Text_(g, s.Label, new RectangleF(x, 262, 150, 30), 9f, Color.White, true);
                if (s.CanEdit)
                    hits.Add(new Hit { Rect = new RectangleF(center.X - 60, 60, 120, 140), Kind = HitKind.Knob, Strip = s });
                x += 170;
            }
        }

        // Molette de gain : le réglage de gain reste sur l'appareil (non lisible) ; l'anneau montre le niveau
        // de l'entrée (vert, orange au-delà de -12 dB, rouge près de 0 dB), comme le halo des Scarlett.
        private void PaintHaloKnob(Graphics g, DeskStrip s, int channel, PointF c)
        {
            float level = Meter(s, channel);
            Color halo = level > 0.95f ? Color.FromArgb(255, 255, 60, 60) : level > 0.8f ? Color.FromArgb(255, 255, 170, 40) : Color.FromArgb(255, 60, 230, 110);
            var ring = new RectangleF(c.X - 44, c.Y - 44, 88, 88);
            using (var pen = new Pen(Color.FromArgb(255, 30, 30, 32), 9f))
                g.DrawArc(pen, ring, 135, 270);
            if (level > 0.01f)
                using (var pen = new Pen(halo, 9f))
                    g.DrawArc(pen, ring, 135, 270 * level);
            PaintKnobCap(g, c, 34, -1f, hover != null && hover.Strip == s);
            if (hover != null && hover.Strip == s && level > 0)
                Text_(g, (level * 60 - 60).ToString("0") + " dB", new RectangleF(c.X - 50, c.Y - 70, 100, 18), 8.5f, Color.White, true, FontStyle.Bold);
        }

        private void PaintVolumeKnob(Graphics g, DeskStrip s, PointF c, float r)
        {
            float v = Fraction(s, LevelOf(s));
            var ring = new RectangleF(c.X - r - 12, c.Y - r - 12, (r + 12) * 2, (r + 12) * 2);
            using (var pen = new Pen(Color.FromArgb(255, 30, 30, 32), 7f))
                g.DrawArc(pen, ring, 135, 270);
            using (var pen = new Pen(s.Muted ? Color.FromArgb(255, 120, 120, 120) : model.Accent, 7f))
                if (v > 0.005f) g.DrawArc(pen, ring, 135, 270 * v);
            // Vumètre de la sortie : arc fin à l'intérieur.
            float m = Math.Max(Meter(s, 0), Meter(s, 1));
            var inner = RectangleF.Inflate(ring, -11, -11);
            if (m > 0.01f)
                using (var pen = new Pen(Color.FromArgb(200, 60, 230, 110), 3f))
                    g.DrawArc(pen, inner, 135, 270 * m);
            PaintKnobCap(g, c, r - 8, v, hover != null && hover.Strip == s && hover.Kind == HitKind.Knob);
            Text_(g, ValueText(s, LevelOf(s)), new RectangleF(c.X - 50, c.Y + r + 8, 100, 18), 8.5f, Color.White, true, FontStyle.Bold);
        }

        // Bouton rond métallisé ; fraction < 0 = sans repère de position (gain non lisible).
        private void PaintKnobCap(Graphics g, PointF c, float r, float fraction, bool hot)
        {
            var cap = new RectangleF(c.X - r, c.Y - r, r * 2, r * 2);
            using (var brush = new LinearGradientBrush(cap, Color.FromArgb(255, 90, 92, 96), Color.FromArgb(255, 28, 29, 31), 60f))
                g.FillEllipse(brush, cap);
            using (var pen = new Pen(hot ? Color.White : Color.FromArgb(255, 110, 112, 116), 1.5f))
                g.DrawEllipse(pen, cap);
            if (fraction >= 0)
            {
                double a = (135 + 270 * fraction) * Math.PI / 180;
                using (var pen = new Pen(Color.White, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    g.DrawLine(pen, c.X + (float)Math.Cos(a) * r * 0.35f, c.Y + (float)Math.Sin(a) * r * 0.35f,
                                    c.X + (float)Math.Cos(a) * r * 0.85f, c.Y + (float)Math.Sin(a) * r * 0.85f);
            }
        }

        // ---- Console à potards ----

        private const float ScribbleTop = 36, FaderTop = 156, FaderBottom = 400, MuteTop = 420;

        private void PaintConsole(Graphics g)
        {
            List<DeskStrip> inputs = Inputs, outputs = Outputs;
            float x = 30;
            if (inputs.Count > 0)
            {
                float start = x;
                foreach (DeskStrip s in inputs) { PaintStrip(g, s, x); x += 104; }
                Caption(g, model.InputsCaption, new RectangleF(start, logicalHeight - 30, x - start, 20));
            }
            if (inputs.Count > 0 && outputs.Count > 0)
            {
                using (var pen = new Pen(Color.FromArgb(70, 255, 255, 255), 1.5f))
                    g.DrawLine(pen, x + 12, 30, x + 12, logicalHeight - (model.HasChatMix ? 115 : 40));
                x += 30;
            }
            if (outputs.Count > 0)
            {
                float start = x;
                foreach (DeskStrip s in outputs) { PaintStrip(g, s, x); x += 104; }
                Caption(g, model.OutputsCaption, new RectangleF(start, logicalHeight - 30, x - start, 20));
            }
            if (model.Screen != null)
                PaintScreen(g, new RectangleF(x + 20, 40, 240, 180));
            if (model.HasChatMix)
                PaintChatMix(g, new RectangleF(60, logicalHeight - 100, Math.Min(620, logicalWidth - 120), 46));
        }

        private void PaintStrip(Graphics g, DeskStrip s, float left)
        {
            float cx = left + 50;
            // Écran du canal.
            var scribble = new RectangleF(cx - 44, ScribbleTop, 88, 70);
            using (GraphicsPath path = Theme.RoundRect(scribble, 4))
            {
                using (var brush = new SolidBrush(Color.FromArgb(255, 12, 12, 14)))
                    g.FillPath(brush, path);
                using (var pen = new Pen(s.Color, 2f))
                    g.DrawPath(pen, path);
            }
            Text_(g, s.Input ? "" : (s.Headphones ? "" : ""), new RectangleF(cx - 20, scribble.Top + 4, 40, 26), 13f, s.Color, true, FontStyle.Regular, true);
            Text_(g, s.Label, new RectangleF(scribble.Left + 2, scribble.Top + 30, scribble.Width - 4, 18), 8.5f, Color.White, true, FontStyle.Bold);
            if (!string.IsNullOrEmpty(s.Sub))
                Text_(g, s.Sub, new RectangleF(scribble.Left + 2, scribble.Top + 48, scribble.Width - 4, 18), 7f, Color.FromArgb(200, 255, 255, 255), true);

            // Barres LED : vumètre (canal gauche / droit).
            const int segments = 18;
            float segH = (FaderBottom - FaderTop) / segments;
            float left_ = Meter(s, 0), right = Meter(s, s.Peaks.Length > 1 ? 1 : 0);
            for (int k = 0; k < segments; k++)
            {
                float top = FaderBottom - (k + 1) * segH + 2;
                float f = (k + 0.5f) / segments;
                Color lit = k >= segments - 2 ? Color.FromArgb(255, 255, 60, 60) : k >= segments - 5 ? Color.FromArgb(255, 255, 180, 40) : s.Color;
                using (var on = new SolidBrush(lit))
                using (var off = new SolidBrush(Color.FromArgb(255, 34, 35, 38)))
                {
                    g.FillRectangle(left_ >= f ? on : off, cx - 36, top, 13, segH - 4);
                    g.FillRectangle(right >= f ? on : off, cx + 23, top, 13, segH - 4);
                }
            }

            // Rail et potard (volume). Une entrée en lecture seule a un potard grisé.
            using (GraphicsPath rail = Theme.RoundRect(new RectangleF(cx - 4, FaderTop - 6, 8, FaderBottom - FaderTop + 12), 4))
            using (var brush = new SolidBrush(Color.FromArgb(255, 12, 12, 13)))
                g.FillPath(brush, rail);
            if (s.HasLevel)
            {
                float v = LevelOf(s);
                float y = FaderBottom - Fraction(s, v) * (FaderBottom - FaderTop);
                var cap = new RectangleF(cx - 17, y - 22, 34, 44);
                bool hot = (hover != null && hover.Strip == s && hover.Kind == HitKind.Fader) || (drag != null && drag.Strip == s && drag.Kind == HitKind.Fader);
                using (GraphicsPath path = Theme.RoundRect(cap, 4))
                {
                    Color a = s.CanEdit ? Color.FromArgb(255, 190, 192, 196) : Color.FromArgb(255, 110, 112, 116);
                    Color b = s.CanEdit ? Color.FromArgb(255, 105, 107, 112) : Color.FromArgb(255, 70, 72, 76);
                    using (var brush = new LinearGradientBrush(cap, a, b, LinearGradientMode.Vertical))
                        g.FillPath(brush, path);
                    using (var pen = new Pen(hot && s.CanEdit ? Color.White : Color.FromArgb(255, 60, 60, 64), 1.5f))
                        g.DrawPath(pen, path);
                }
                using (var pen = new Pen(Color.FromArgb(255, 60, 62, 66), 1.5f))
                    g.DrawLine(pen, cx - 12, y, cx + 12, y);
                Text_(g, ValueText(s, v), new RectangleF(cx - 48, ScribbleTop + 74, 96, 16), 8f, Color.FromArgb(230, 255, 255, 255), true, FontStyle.Bold);
                if (s.CanEdit)
                    hits.Add(new Hit { Rect = new RectangleF(cx - 40, FaderTop - 18, 80, FaderBottom - FaderTop + 36), Kind = HitKind.Fader, Strip = s, Top = FaderTop, Bottom = FaderBottom });
            }

            // Sourdine.
            if (s.HasMute)
            {
                var mute = new RectangleF(cx - 40, MuteTop, 80, 40);
                PaintLedButton(g, mute, s.Muted ? Color.FromArgb(255, 255, 60, 60) : Color.FromArgb(255, 60, 200, 110),
                               s.Muted ? "" : (s.Input ? "" : ""), true, s.CanMute, "mute:" + s.Key, 12f);
                if (s.CanMute)
                    hits.Add(new Hit { Rect = mute, Kind = HitKind.Mute, Strip = s });
            }

            // Routage (bus Voicemeeter…) : deux boutons par ligne.
            for (int t = 0; t < s.Toggles.Count; t++)
            {
                DeskToggle toggle = s.Toggles[t];
                var r = new RectangleF(cx - 42 + (t % 2) * 44, MuteTop + 52 + (t / 2) * 30, 40, 24);
                PaintLedButton(g, r, toggle.On ? model.Accent : Color.FromArgb(255, 95, 97, 102), toggle.Label, false, true, "tg:" + s.Key + ":" + toggle.Key, 8f);
                hits.Add(new Hit { Rect = r, Kind = HitKind.Toggle, Strip = s, Toggle = toggle.Key });
            }
        }

        private void PaintScreen(Graphics g, RectangleF r)
        {
            using (GraphicsPath path = Theme.RoundRect(r, 8))
            {
                using (var brush = new SolidBrush(Color.FromArgb(255, 8, 9, 11)))
                    g.FillPath(brush, path);
                using (var pen = new Pen(Color.FromArgb(255, 80, 82, 86), 2f))
                    g.DrawPath(pen, path);
            }
            float y = r.Top + 14;
            for (int i = 0; i < model.Screen.Length; i++)
            {
                Text_(g, model.Screen[i], new RectangleF(r.Left + 14, y, r.Width - 28, 22), i == 0 ? 11f : 8.5f,
                      i == 0 ? model.Accent : Color.FromArgb(230, 255, 255, 255), false, i == 0 ? FontStyle.Bold : FontStyle.Regular);
                y += i == 0 ? 30 : 22;
            }
        }

        private void PaintChatMix(Graphics g, RectangleF r)
        {
            Text_(g, "Jeu", new RectangleF(r.Left - 50, r.Top + 10, 46, 24), 9f, Color.White, true, FontStyle.Bold);
            Text_(g, "Chat", new RectangleF(r.Right + 4, r.Top + 10, 46, 24), 9f, Color.White, true, FontStyle.Bold);
            var track = new RectangleF(r.Left, r.Top + 19, r.Width, 8);
            using (GraphicsPath path = Theme.RoundRect(track, 4))
            using (var brush = new SolidBrush(Color.FromArgb(255, 14, 14, 16)))
                g.FillPath(brush, path);
            float v = ChatMixValue();
            float x = r.Left + (v + 1f) / 2f * r.Width;
            using (var pen = new Pen(model.Accent, 8f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, r.Left + r.Width / 2f, track.Top + 4, x, track.Top + 4);
            var cap = new RectangleF(x - 16, r.Top + 7, 32, 32);
            using (var brush = new LinearGradientBrush(cap, Color.FromArgb(255, 200, 202, 206), Color.FromArgb(255, 110, 112, 116), LinearGradientMode.Vertical))
                g.FillEllipse(brush, cap);
            Text_(g, "ChatMix " + (v < -0.02f ? "jeu " + (int)Math.Round(-v * 100) + " %" : v > 0.02f ? "chat " + (int)Math.Round(v * 100) + " %" : "équilibré"),
                  new RectangleF(r.Left, r.Bottom, r.Width, 18), 8.5f, Color.FromArgb(220, 255, 255, 255), true);
            hits.Add(new Hit { Rect = new RectangleF(r.Left - 10, r.Top, r.Width + 20, r.Height), Kind = HitKind.ChatMix });
        }

        // ---------------- Outils de dessin ----------------

        private void PaintLedButton(Graphics g, RectangleF r, Color led, string text, bool glyph, bool enabled, string id, float size)
        {
            if (!enabled)
                led = Color.FromArgb(160, led);
            bool hot = enabled && hover != null && HitId(hover) == id;
            using (GraphicsPath path = Theme.RoundRect(r, 4))
            {
                using (var brush = new SolidBrush(Color.FromArgb(255, 20, 20, 22)))
                    g.FillPath(brush, path);
                using (var glow = new SolidBrush(Color.FromArgb(hot ? 70 : 38, led)))
                    g.FillPath(glow, path);
                using (var pen = new Pen(led, 2f))
                    g.DrawPath(pen, path);
            }
            Text_(g, text, r, size, led, true, glyph ? FontStyle.Regular : FontStyle.Bold, glyph);
        }

        private static string HitId(Hit h)
        {
            switch (h.Kind)
            {
                case HitKind.Mute: return "mute:" + h.Strip.Key;
                case HitKind.Toggle: return "tg:" + h.Strip.Key + ":" + h.Toggle;
                default: return h.Kind + ":" + (h.Strip == null ? "" : h.Strip.Key);
            }
        }

        private void Caption(Graphics g, string text, RectangleF r)
        {
            Text_(g, text, r, 9f, Color.FromArgb(255, 150, 152, 158), true);
        }

        private void Text_(Graphics g, string text, RectangleF r, float size, Color color, bool center,
                           FontStyle style = FontStyle.Regular, bool icon = false)
        {
            using (var font = icon ? new Font(Theme.IconFamily, size) : new Font(Font.FontFamily, size, style))
            using (var brush = new SolidBrush(color))
            using (var format = new StringFormat
            {
                Alignment = center ? StringAlignment.Center : StringAlignment.Near,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter
            })
                g.DrawString(text ?? "", font, brush, r, format);
        }

        private static GraphicsPath Chamfer(RectangleF r, float c)
        {
            var path = new GraphicsPath();
            path.AddPolygon(new[]
            {
                new PointF(r.Left + c, r.Top), new PointF(r.Right - c, r.Top), new PointF(r.Right, r.Top + c),
                new PointF(r.Right, r.Bottom - c), new PointF(r.Right - c, r.Bottom), new PointF(r.Left + c, r.Bottom),
                new PointF(r.Left, r.Bottom - c), new PointF(r.Left, r.Top + c)
            });
            return path;
        }

        // ---------------- Souris ----------------

        private Hit HitAt(Point p)
        {
            PointF l = ToLogical(p);
            for (int i = hits.Count - 1; i >= 0; i--)
                if (hits[i].Rect.Contains(l))
                    return hits[i];
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            Focus();
            Hit h = HitAt(e.Location);
            if (h == null || e.Button != MouseButtons.Left)
                return;
            switch (h.Kind)
            {
                case HitKind.Mute:
                    if (MuteClicked != null) MuteClicked(h.Strip);
                    break;
                case HitKind.Toggle:
                    if (ToggleClicked != null) ToggleClicked(h.Strip, h.Toggle);
                    break;
                case HitKind.Fader:
                    drag = h;
                    DragFader(e.Location);
                    break;
                case HitKind.Knob:
                    if (!h.Strip.CanEdit)
                        break;
                    drag = h;
                    dragStartY = ToLogical(e.Location).Y;
                    dragStartValue = LevelOf(h.Strip);
                    break;
                case HitKind.ChatMix:
                    drag = h;
                    DragChatMix(e.Location);
                    break;
            }
            Capture = drag != null;
            Invalidate();
        }

        private void DragFader(Point p)
        {
            DeskStrip s = drag.Strip;
            float y = ToLogical(p).Y;
            float f = Math.Max(0f, Math.Min(1f, (drag.Bottom - y) / (drag.Bottom - drag.Top)));
            Emit(s, s.Min + f * (s.Max - s.Min));
        }

        private void DragChatMix(Point p)
        {
            float x = ToLogical(p).X;
            float v = Math.Max(-1f, Math.Min(1f, (x - drag.Rect.Left - 10) / (drag.Rect.Width - 20) * 2f - 1f));
            if (Math.Abs(v) < 0.04f) v = 0f; // cran central
            SetLocal("chatmix", v);
            if (ChatMixChanged != null) ChatMixChanged(v);
            Invalidate();
        }

        private void Emit(DeskStrip s, float value)
        {
            value = Math.Max(s.Min, Math.Min(s.Max, value));
            if (s.Decibels)
                value = (float)Math.Round(value * 2) / 2f; // pas de 0,5 dB
            SetLocal("lv:" + s.Key, value);
            if (LevelChanged != null) LevelChanged(s, value);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (drag != null)
            {
                if (drag.Kind == HitKind.Fader) DragFader(e.Location);
                else if (drag.Kind == HitKind.ChatMix) DragChatMix(e.Location);
                else if (drag.Kind == HitKind.Knob)
                {
                    float dy = dragStartY - ToLogical(e.Location).Y;
                    DeskStrip s = drag.Strip;
                    Emit(s, dragStartValue + dy / 200f * (s.Max - s.Min));
                }
                return;
            }
            Hit h = HitAt(e.Location);
            if ((h == null ? null : HitId(h)) != (hover == null ? null : HitId(hover)))
            {
                hover = h;
                Cursor = h != null ? Cursors.Hand : Cursors.Default;
                Invalidate();
            }
            string tipText = h == null ? null : TipFor(h);
            if (tipText != tipShownFor)
            {
                tipShownFor = tipText;
                tip.SetToolTip(this, tipText ?? "");
            }
        }

        private string TipFor(Hit h)
        {
            DeskStrip s = h.Strip;
            switch (h.Kind)
            {
                case HitKind.Mute: return (s.Muted ? "Rétablir " : "Couper ") + s.Label;
                case HitKind.Toggle: return "Envoyer " + s.Label + " vers " + h.Toggle;
                case HitKind.ChatMix: return "ChatMix : équilibre entre le jeu et le chat";
                default:
                    return s.Label + (s.Note != null ? " — " + s.Note : "") + (s.CanEdit ? " (glisser ou molette)" : "");
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            if (hover != null)
            {
                hover = null;
                Invalidate();
            }
            base.OnMouseLeave(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            drag = null;
            Capture = false;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            Hit h = HitAt(e.Location);
            if (h == null)
                return;
            int steps = e.Delta / 120;
            if ((h.Kind == HitKind.Fader || h.Kind == HitKind.Knob) && h.Strip.CanEdit)
            {
                DeskStrip s = h.Strip;
                float step = s.Decibels ? 1f : (s.Max - s.Min) / 50f;
                Emit(s, LevelOf(s) + steps * step);
            }
            else if (h.Kind == HitKind.ChatMix)
            {
                float v = Math.Max(-1f, Math.Min(1f, ChatMixValue() + steps * 0.05f));
                SetLocal("chatmix", v);
                if (ChatMixChanged != null) ChatMixChanged(v);
                Invalidate();
            }
        }
    }
}
