using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Windows.Forms;
using GameAudioFollow.GoXlr;

namespace GameAudioFollow.UI
{
    // Console GoXLR dessinée à la main : disposition de l'appareil (potards, sourdines, effets, sampler,
    // bip, micro), couleurs lues dans le profil, état suivi en direct. Les clics et glissements émettent
    // une commande GoXLR Utility (SendCommand) ; rien n'est envoyé sans action de l'utilisateur.
    internal sealed class GoXlrConsoleView : Control
    {
        // Espace logique de dessin (mis à l'échelle pour remplir le contrôle, proportions gardées).
        private const float LogicalWidth = 1000f, LogicalHeight = 540f;
        private const float FaderTop = 130f, FaderBottom = 400f;

        private GoXlrDevice device;
        private float scale = 1f;
        private PointF origin;

        // Glissement d'un potard ou d'un encodeur : valeur locale affichée tant que GoXLR Utility ne l'a pas relue.
        private int dragFader = -1;
        private string dragEncoder;
        private int dragStartY, dragStartValue;
        private readonly Dictionary<string, int> local = new Dictionary<string, int>();
        private readonly Dictionary<string, DateTime> localUntil = new Dictionary<string, DateTime>();
        private string hover;
        private readonly Dictionary<string, Image> icons = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly ToolTip tip = new ToolTip { InitialDelay = 500 };
        private string tipShownFor;

        // (clé de regroupement, commande GoXLR Utility, arguments)
        public event Action<string, string, object[]> SendCommand;

        public GoXlrConsoleView()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor | ControlStyles.Selectable, true);
            BackColor = Color.Transparent;
            AccessibleName = "Console GoXLR";
            AccessibleRole = AccessibleRole.Grouping;
        }

        public GoXlrDevice Device
        {
            get { return device; }
            set
            {
                device = value;
                Invalidate();
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (Image image in icons.Values)
                    if (image != null)
                        image.Dispose();
                icons.Clear();
                tip.Dispose();
            }
            base.Dispose(disposing);
        }

        // ---------------- Géométrie (coordonnées logiques) ----------------

        private static float ChannelX(int i) { return 95f + i * 100f; }
        private static RectangleF ScribbleRect(int i) { return new RectangleF(ChannelX(i) - 44, 38, 88, 62); }
        private static RectangleF TrackHit(int i) { return new RectangleF(ChannelX(i) - 40, FaderTop - 18, 80, FaderBottom - FaderTop + 36); }
        private static RectangleF MuteRect(int i) { return new RectangleF(ChannelX(i) - 40, 430, 80, 44); }
        private static RectangleF PresetRect(int n) { return new RectangleF(470, 42 + n * 40, 62, 30); }
        private static PointF EncoderCenter(int i) { return new PointF(i % 2 == 0 ? 625 : 765, i < 2 ? 80 : 202); }
        private const float EncoderRadius = 33f;
        private static RectangleF EffectRect(int n) { return new RectangleF(850, 40 + n * 52, 120, n == 3 ? 62 : 42); }
        private static RectangleF BankRect(int n) { return new RectangleF(470, 340 + n * 50, 52, 38); }
        private static RectangleF PadRect(int n) { return new RectangleF(548 + (n % 2) * 132, 330 + (n / 2) * 88, 120, 78); }
        private static RectangleF ClearRect() { return new RectangleF(640, 391, 76, 44); }
        private static RectangleF BleepRect() { return new RectangleF(850, 330, 120, 52); }
        private static RectangleF CoughRect() { return new RectangleF(850, 394, 120, 102); }

        private static readonly string[] EffectNames = { "Megaphone", "Robot", "Hardtune", "FX" };
        private static readonly string[] EffectButtons = { "EffectMegaphone", "EffectRobot", "EffectHardTune", "EffectFx" };
        private static readonly string[] EffectLabels = { "Mégaphone", "Robot", "Hardtune", "FX" };

        private void UpdateScale()
        {
            scale = Math.Max(0.1f, Math.Min(Width / LogicalWidth, Height / LogicalHeight));
            origin = new PointF((Width - LogicalWidth * scale) / 2f, (Height - LogicalHeight * scale) / 2f);
        }

        private PointF ToLogical(Point p)
        {
            return new PointF((p.X - origin.X) / scale, (p.Y - origin.Y) / scale);
        }

        // ---------------- Valeurs affichées ----------------

        private int FaderValue(int i)
        {
            int v;
            string key = "fader" + i;
            if (dragFader == i && local.TryGetValue(key, out v))
                return v;
            if (local.TryGetValue(key, out v) && DateTime.UtcNow < localUntil[key])
                return v;
            return device.Faders[i].Volume;
        }

        private int EncoderValue(string name)
        {
            int v;
            string key = "enc" + name;
            if ((dragEncoder == name || DateTime.UtcNow < (localUntil.ContainsKey(key) ? localUntil[key] : DateTime.MinValue)) && local.TryGetValue(key, out v))
                return v;
            return device.EncoderValues.TryGetValue(name, out v) ? v : 0;
        }

        private void SetLocal(string key, int value)
        {
            local[key] = value;
            localUntil[key] = DateTime.UtcNow.AddSeconds(1.2);
        }

        // ---------------- Dessin ----------------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            UpdateScale();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            GraphicsState state = g.Save();
            g.TranslateTransform(origin.X, origin.Y);
            g.ScaleTransform(scale, scale);

            PaintBody(g);
            if (device == null || !device.Connected)
            {
                using (var font = new Font(Font.FontFamily, 14f, FontStyle.Bold))
                using (var brush = new SolidBrush(Color.FromArgb(200, 255, 255, 255)))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(device == null ? "Connexion à GoXLR Utility…" : device.Error ?? "GoXLR introuvable", font, brush,
                        new RectangleF(0, 0, LogicalWidth, LogicalHeight), format);
                g.Restore(state);
                return;
            }
            for (int i = 0; i < device.Faders.Count && i < 4; i++)
                PaintChannel(g, i);
            PaintEffects(g);
            PaintSampler(g);
            PaintMic(g);
            g.Restore(state);
        }

        private void PaintBody(Graphics g)
        {
            // Carrosserie : plaque sombre aux coins coupés, sections délimitées par de fines lignes.
            using (GraphicsPath body = Chamfer(new RectangleF(4, 4, LogicalWidth - 8, LogicalHeight - 8), 34))
            {
                using (var brush = new LinearGradientBrush(new RectangleF(0, 0, LogicalWidth, LogicalHeight),
                           Color.FromArgb(255, 48, 49, 52), Color.FromArgb(255, 30, 31, 34), LinearGradientMode.Vertical))
                    g.FillPath(brush, body);
                using (var pen = new Pen(Color.FromArgb(255, 70, 72, 76), 2f))
                    g.DrawPath(pen, body);
            }
            using (var pen = new Pen(Color.FromArgb(255, 66, 68, 72), 1.5f))
            {
                g.DrawLine(pen, 445, 30, 445, 505);
                g.DrawLine(pen, 445, 312, 975, 312);
                g.DrawLine(pen, 830, 312, 830, 505);
                g.DrawLine(pen, 830, 30, 830, 300);
            }
            Caption(g, "Mixer", new RectangleF(30, 500, 410, 22));
            Caption(g, "Effets", new RectangleF(450, 288, 375, 22));
            Caption(g, "Sampler", new RectangleF(450, 500, 375, 22));
        }

        private void Caption(Graphics g, string text, RectangleF rect)
        {
            using (var font = new Font(Font.FontFamily, 9f))
            using (var brush = new SolidBrush(Color.FromArgb(255, 140, 142, 148)))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, font, brush, rect, format);
        }

        private void PaintChannel(Graphics g, int i)
        {
            GoXlrDeviceFader f = device.Faders[i];
            float cx = ChannelX(i);

            // Écran (scribble) : image du potard, numéro et nom.
            RectangleF s = ScribbleRect(i);
            Color screen = f.ScribbleColour;
            using (GraphicsPath path = Theme.RoundRect(s, 4))
            using (var brush = new SolidBrush(f.ScribbleInverted ? Color.FromArgb(255, 245, 245, 245) : Color.FromArgb(255, 12, 12, 14)))
                g.FillPath(brush, path);
            using (GraphicsPath path = Theme.RoundRect(s, 4))
            using (var pen = new Pen(screen, 2f))
                g.DrawPath(pen, path);
            Color ink = f.ScribbleInverted ? Color.FromArgb(255, 10, 10, 10) : Color.FromArgb(255, 240, 240, 240);
            Image icon = Icon(f.ScribbleFile);
            if (icon != null)
                g.DrawImage(icon, new RectangleF(cx - 18, s.Top + 5, 36, 36));
            using (var font = new Font(Font.FontFamily, 8.5f, FontStyle.Bold))
            using (var brush = new SolidBrush(ink))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
            {
                g.DrawString(f.ScribbleText ?? f.Channel ?? "", font, brush, new RectangleF(s.Left + 2, s.Bottom - 19, s.Width - 4, 17), format);
                if (!string.IsNullOrEmpty(f.ScribbleNumber))
                    g.DrawString(f.ScribbleNumber, font, brush, new PointF(s.Left + 4, s.Top + 3));
            }

            // Bandes lumineuses de part et d'autre du potard.
            int value = FaderValue(i);
            float knobY = FaderBottom - value / 255f * (FaderBottom - FaderTop);
            const int segments = 15;
            float segH = (FaderBottom - FaderTop) / segments;
            for (int k = 0; k < segments; k++)
            {
                float top = FaderBottom - (k + 1) * segH + 2;
                float mid = top + segH / 2f;
                bool below = mid >= knobY;
                Color c;
                if (f.Style == "GradientMeter" || f.Style == "Gradient")
                {
                    Color grad = Theme.Blend(f.ColourOne, f.ColourTwo, k / (double)(segments - 1));
                    c = below ? grad : GoXlrButtonLight.Dim(grad);
                }
                else
                    c = below ? f.ColourOne : f.ColourTwo;
                using (var brush = new SolidBrush(c))
                {
                    g.FillRectangle(brush, cx - 36, top, 14, segH - 5);
                    g.FillRectangle(brush, cx + 22, top, 14, segH - 5);
                }
            }

            // Rail et bouton du potard.
            using (GraphicsPath rail = Theme.RoundRect(new RectangleF(cx - 4, FaderTop - 6, 8, FaderBottom - FaderTop + 12), 4))
            using (var brush = new SolidBrush(Color.FromArgb(255, 12, 12, 13)))
                g.FillPath(brush, rail);
            var cap = new RectangleF(cx - 17, knobY - 24, 34, 48);
            using (GraphicsPath path = Theme.RoundRect(cap, 4))
            {
                using (var brush = new LinearGradientBrush(cap, Color.FromArgb(255, 190, 192, 196), Color.FromArgb(255, 105, 107, 112), LinearGradientMode.Vertical))
                    g.FillPath(brush, path);
                using (var pen = new Pen(hover == "fader" + i || dragFader == i ? Color.White : Color.FromArgb(255, 60, 60, 64), 1.5f))
                    g.DrawPath(pen, path);
            }
            using (var pen = new Pen(Color.FromArgb(255, 70, 72, 76), 1.5f))
                g.DrawLine(pen, cx - 12, knobY, cx + 12, knobY);
            if (dragFader == i || hover == "fader" + i)
                Value(g, (int)Math.Round(value * 100 / 255.0) + " %", new RectangleF(cx - 40, FaderTop - 30, 80, 16));

            // Bouton de sourdine.
            bool muted = f.Muted;
            PaintButton(g, MuteRect(i), f.MuteLight.Shown(muted), "", true, f.MutePressed, "mute" + i, 13f);
        }

        private void Value(Graphics g, string text, RectangleF rect)
        {
            using (var font = new Font(Font.FontFamily, 8.5f, FontStyle.Bold))
            using (var brush = new SolidBrush(Color.White))
            using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(text, font, brush, rect, format);
        }

        // Bouton lumineux : contour et texte de la couleur de la LED, fond teinté quand il est allumé.
        private void PaintButton(Graphics g, RectangleF r, Color led, string text, bool glyph, bool pressed, string id, float size)
        {
            if (pressed)
                r.Inflate(-2, -2);
            using (GraphicsPath path = Theme.RoundRect(r, 4))
            {
                using (var brush = new SolidBrush(Color.FromArgb(255, 20, 20, 22)))
                    g.FillPath(brush, path);
                using (var glow = new SolidBrush(Color.FromArgb(pressed ? 90 : hover == id ? 60 : 38, led)))
                    g.FillPath(glow, path);
                using (var pen = new Pen(led, 2f))
                    g.DrawPath(pen, path);
            }
            Font font = null;
            try
            {
                font = glyph ? new Font(Theme.IconFamily, size) : new Font(Font.FontFamily, size, FontStyle.Bold);
                using (var brush = new SolidBrush(led))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(text, font, brush, r, format);
            }
            finally
            {
                if (font != null)
                    font.Dispose();
            }
        }

        private void PaintEffects(Graphics g)
        {
            // Préréglages 1 à 6.
            for (int n = 0; n < 6; n++)
            {
                string button = "EffectSelect" + (n + 1);
                bool active = device.ActivePreset == "Preset" + (n + 1);
                PaintButton(g, PresetRect(n), device.Light(button).Shown(active), (n + 1).ToString(), false, device.IsDown(button), "preset" + n, 10f);
            }
            // Encodeurs.
            for (int i = 0; i < GoXlrDevice.Encoders.Length; i++)
                PaintEncoder(g, i);
            // Mégaphone, Robot, Hardtune, FX.
            bool[] on = { device.MegaphoneEnabled, device.RobotEnabled, device.HardTuneEnabled, device.FxEnabled };
            for (int n = 0; n < 4; n++)
                PaintButton(g, EffectRect(n), device.Light(EffectButtons[n]).Shown(on[n]), EffectLabels[n], false, device.IsDown(EffectButtons[n]), "effect" + n, 9f);
        }

        private static readonly string[] EncoderLabels = { "Réverb", "Pitch", "Écho", "Gender" };

        private void PaintEncoder(Graphics g, int i)
        {
            string name = GoXlrDevice.Encoders[i];
            PointF c = EncoderCenter(i);
            int min, max;
            device.EncoderRange(name, out min, out max);
            int value = Math.Max(min, Math.Min(max, EncoderValue(name)));
            Color[] colours;
            if (!device.EncoderColours.TryGetValue(name, out colours))
                colours = new[] { device.Accent, device.Accent, device.Accent };
            const int dots = 15;
            double ratio = (value - min) / (double)Math.Max(1, max - min);
            for (int k = 0; k < dots; k++)
            {
                double t = k / (double)(dots - 1);
                double angle = (135 + t * 270) * Math.PI / 180;
                float x = c.X + (float)Math.Cos(angle) * (EncoderRadius + 10), y = c.Y + (float)Math.Sin(angle) * (EncoderRadius + 10);
                // Plage signée (pitch, gender) : allumé du centre jusqu'à la valeur ; sinon depuis le début.
                double from = min < 0 ? 0.5 : 0;
                bool lit = t >= Math.Min(from, ratio) - 1e-6 && t <= Math.Max(from, ratio) + 1e-6;
                Color dot = lit ? colours[0] : Color.FromArgb(255, 55, 56, 60);
                using (var pen = new Pen(dot, 4f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                {
                    float dx = (float)Math.Cos(angle) * 5, dy = (float)Math.Sin(angle) * 5;
                    g.DrawLine(pen, x - dx, y - dy, x + dx, y + dy);
                }
            }
            var knob = new RectangleF(c.X - EncoderRadius, c.Y - EncoderRadius, EncoderRadius * 2, EncoderRadius * 2);
            using (var brush = new LinearGradientBrush(knob, Color.FromArgb(255, 58, 60, 64), Color.FromArgb(255, 22, 23, 25), LinearGradientMode.ForwardDiagonal))
                g.FillEllipse(brush, knob);
            using (var pen = new Pen(hover == "enc" + i || dragEncoder == name ? Color.White : Color.FromArgb(255, 80, 82, 86), 2f))
                g.DrawEllipse(pen, knob);
            double pointer = (135 + ratio * 270) * Math.PI / 180;
            using (var pen = new Pen(colours[1], 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                g.DrawLine(pen, c.X + (float)Math.Cos(pointer) * 12, c.Y + (float)Math.Sin(pointer) * 12,
                                c.X + (float)Math.Cos(pointer) * (EncoderRadius - 6), c.Y + (float)Math.Sin(pointer) * (EncoderRadius - 6));
            string label = EncoderLabels[i] + (hover == "enc" + i || dragEncoder == name ? "  " + value : "");
            using (var font = new Font(Font.FontFamily, 9f))
            using (var brush = new SolidBrush(Color.FromArgb(255, 170, 172, 178)))
            using (var format = new StringFormat { Alignment = StringAlignment.Center })
                g.DrawString(label, font, brush, new RectangleF(c.X - 70, c.Y + EncoderRadius + 14, 140, 18), format);
        }

        private void PaintSampler(Graphics g)
        {
            for (int n = 0; n < 3; n++)
            {
                string bank = GoXlrDevice.Banks[n];
                string button = "SamplerSelect" + bank;
                PaintButton(g, BankRect(n), device.Light(button).Shown(device.ActiveBank == bank), bank, false, device.IsDown(button), "bank" + n, 11f);
            }
            for (int n = 0; n < 4; n++)
            {
                GoXlrPad pad = device.Pad(device.ActiveBank, GoXlrDevice.PadNames[n]);
                RectangleF r = PadRect(n);
                if (pad.Pressed)
                    r.Inflate(-2, -2);
                Color led = pad.Recording ? Color.FromArgb(255, 255, 40, 40) : pad.Playing ? Color.White : pad.HasSamples ? device.Accent : Color.FromArgb(255, 60, 62, 66);
                using (GraphicsPath path = Theme.RoundRect(r, 6))
                {
                    using (var brush = new SolidBrush(Color.FromArgb(255, 14, 14, 16)))
                        g.FillPath(brush, path);
                    if (pad.Playing || pad.Recording || hover == "pad" + n)
                        using (var glow = new SolidBrush(Color.FromArgb(50, led)))
                            g.FillPath(glow, path);
                    using (var pen = new Pen(led, pad.HasSamples ? 2f : 1f))
                        g.DrawPath(pen, path);
                }
            }
            using (GraphicsPath path = Theme.RoundRect(ClearRect(), 4))
            {
                Color led = device.ClearActive || device.IsDown("SamplerClear") ? Color.White : device.Accent;
                using (var brush = new SolidBrush(Color.FromArgb(255, 20, 20, 22)))
                    g.FillPath(brush, path);
                using (var pen = new Pen(led, 2f))
                    g.DrawPath(pen, path);
                using (var font = new Font(Font.FontFamily, 9f))
                using (var text = new SolidBrush(led))
                using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString("Clear", font, text, ClearRect(), format);
            }
        }

        private void PaintMic(Graphics g)
        {
            PaintButton(g, BleepRect(), device.Light("Bleep").Shown(device.IsDown("Bleep")), "!@#$*", false, device.IsDown("Bleep"), "bleep", 11f);
            PaintButton(g, CoughRect(), device.Light("Cough").Shown(device.MicMuted), "", true, device.IsDown("Cough"), "cough", 22f);
            if (device.MicMuted)
                using (var font = new Font(Font.FontFamily, 8.5f, FontStyle.Bold))
                using (var brush = new SolidBrush(device.Light("Cough").On))
                using (var format = new StringFormat { Alignment = StringAlignment.Center })
                    g.DrawString("Micro coupé", font, brush, new RectangleF(CoughRect().Left, CoughRect().Bottom - 22, CoughRect().Width, 18), format);
        }

        private static GraphicsPath Chamfer(RectangleF r, float cut)
        {
            var path = new GraphicsPath();
            path.AddPolygon(new[]
            {
                new PointF(r.Left + cut, r.Top), new PointF(r.Right - cut, r.Top), new PointF(r.Right, r.Top + cut),
                new PointF(r.Right, r.Bottom - cut), new PointF(r.Right - cut, r.Bottom), new PointF(r.Left + cut, r.Bottom),
                new PointF(r.Left, r.Bottom - cut), new PointF(r.Left, r.Top + cut)
            });
            return path;
        }

        // Image du potard (dossier icons de GoXLR Utility), réduite une fois pour toutes.
        private Image Icon(string file)
        {
            if (string.IsNullOrEmpty(file) || device == null || string.IsNullOrEmpty(device.IconsDirectory))
                return null;
            Image cached;
            if (icons.TryGetValue(file, out cached))
                return cached;
            Image result = null;
            try
            {
                string path = Path.Combine(device.IconsDirectory, file);
                if (File.Exists(path))
                    using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    using (Image source = Image.FromStream(stream, false, false))
                    {
                        var small = new Bitmap(72, 72);
                        using (Graphics g = Graphics.FromImage(small))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            float k = Math.Min(72f / source.Width, 72f / source.Height);
                            g.DrawImage(source, (72 - source.Width * k) / 2f, (72 - source.Height * k) / 2f, source.Width * k, source.Height * k);
                        }
                        result = small;
                    }
            }
            catch (Exception)
            {
                result = null; // image illisible : seulement le texte
            }
            icons[file] = result;
            return result;
        }

        // ---------------- Souris ----------------

        private string HitTest(PointF p)
        {
            if (device == null || !device.Connected)
                return null;
            for (int i = 0; i < 4; i++)
            {
                if (MuteRect(i).Contains(p)) return "mute" + i;
                if (TrackHit(i).Contains(p)) return "fader" + i;
            }
            for (int n = 0; n < 6; n++)
                if (PresetRect(n).Contains(p)) return "preset" + n;
            for (int i = 0; i < 4; i++)
            {
                PointF c = EncoderCenter(i);
                float dx = p.X - c.X, dy = p.Y - c.Y;
                if (dx * dx + dy * dy <= (EncoderRadius + 14) * (EncoderRadius + 14)) return "enc" + i;
            }
            for (int n = 0; n < 4; n++)
                if (EffectRect(n).Contains(p)) return "effect" + n;
            for (int n = 0; n < 3; n++)
                if (BankRect(n).Contains(p)) return "bank" + n;
            if (ClearRect().Contains(p)) return "clear";
            for (int n = 0; n < 4; n++)
                if (PadRect(n).Contains(p)) return "pad" + n;
            if (BleepRect().Contains(p)) return "bleep";
            if (CoughRect().Contains(p)) return "cough";
            return null;
        }

        private string TipFor(string id)
        {
            if (id == null)
                return null;
            if (id.StartsWith("fader")) { GoXlrDeviceFader f = device.Faders[id[5] - '0']; return "Potard " + f.Name + " : " + f.Channel + " — glisser ou molette"; }
            if (id.StartsWith("mute")) { GoXlrDeviceFader f = device.Faders[id[4] - '0']; return (f.Muted ? "Rétablir " : "Couper ") + f.Channel; }
            if (id.StartsWith("preset"))
            {
                string name;
                device.PresetNames.TryGetValue("Preset" + (id[6] - '0' + 1), out name);
                return "Préréglage d'effets " + (id[6] - '0' + 1) + (name != null ? " : " + name : "");
            }
            if (id.StartsWith("enc")) return EncoderLabels[id[3] - '0'] + " — glisser vers le haut / le bas ou molette";
            if (id.StartsWith("effect")) return EffectLabels[id[6] - '0'] + " : activer / désactiver";
            if (id.StartsWith("bank")) return "Banque de sons " + GoXlrDevice.Banks[id[4] - '0'];
            if (id.StartsWith("pad")) return device.Pad(device.ActiveBank, GoXlrDevice.PadNames[id[3] - '0']).HasSamples ? "Jouer le son suivant" : "Aucun son sur ce pad (à ajouter dans GoXLR Utility)";
            if (id == "clear") return "Bouton Clear : sur la GoXLR uniquement";
            if (id == "bleep") return "Bip de censure : bouton physique (s'allume quand il est appuyé)";
            if (id == "cough") return device.MicMuted ? "Rétablir le micro" : "Couper le micro";
            return null;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            PointF p = ToLogical(e.Location);
            if (dragFader >= 0)
            {
                int v = (int)Math.Round((FaderBottom - p.Y) / (FaderBottom - FaderTop) * 255);
                SetFader(dragFader, Math.Max(0, Math.Min(255, v)));
                return;
            }
            if (dragEncoder != null)
            {
                int min, max;
                device.EncoderRange(dragEncoder, out min, out max);
                int v = dragStartValue + (int)Math.Round((dragStartY - e.Y) / (scale * 140f) * (max - min));
                SetEncoder(dragEncoder, Math.Max(min, Math.Min(max, v)));
                return;
            }
            string hit = HitTest(p);
            bool clickable = hit != null && hit != "clear" && hit != "bleep";
            Cursor = clickable ? Cursors.Hand : Cursors.Default;
            if (hit != hover)
            {
                hover = hit;
                Invalidate();
            }
            if (hit != tipShownFor)
            {
                tipShownFor = hit;
                tip.SetToolTip(this, TipFor(hit));
            }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = null;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            Focus();
            if (e.Button != MouseButtons.Left)
                return;
            string hit = HitTest(ToLogical(e.Location));
            if (hit == null)
                return;
            if (hit.StartsWith("fader"))
            {
                dragFader = hit[5] - '0';
                Capture = true;
                OnMouseMove(e);
            }
            else if (hit.StartsWith("enc"))
            {
                dragEncoder = GoXlrDevice.Encoders[hit[3] - '0'];
                dragStartY = e.Y;
                dragStartValue = EncoderValue(dragEncoder);
                Capture = true;
            }
            else
                Press(hit);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (dragFader >= 0)
                SetLocal("fader" + dragFader, local["fader" + dragFader]);
            if (dragEncoder != null && local.ContainsKey("enc" + dragEncoder))
                SetLocal("enc" + dragEncoder, local["enc" + dragEncoder]);
            dragFader = -1;
            dragEncoder = null;
            Capture = false;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            string hit = HitTest(ToLogical(e.Location));
            int step = e.Delta > 0 ? 1 : -1;
            if (hit != null && hit.StartsWith("fader"))
            {
                int i = hit[5] - '0';
                SetFader(i, Math.Max(0, Math.Min(255, FaderValue(i) + step * 8)));
            }
            else if (hit != null && hit.StartsWith("enc"))
            {
                string name = GoXlrDevice.Encoders[hit[3] - '0'];
                int min, max;
                device.EncoderRange(name, out min, out max);
                SetEncoder(name, Math.Max(min, Math.Min(max, EncoderValue(name) + step * Math.Max(1, (max - min) / 50))));
            }
        }

        private void SetFader(int i, int value)
        {
            if (value == FaderValue(i) && local.ContainsKey("fader" + i))
                return;
            SetLocal("fader" + i, value);
            GoXlrDeviceFader f = device.Faders[i];
            Invalidate();
            if (f.Channel != null)
                Send("fader" + i, "SetVolume", f.Channel, value);
        }

        private void SetEncoder(string name, int value)
        {
            if (local.ContainsKey("enc" + name) && local["enc" + name] == value)
                return;
            SetLocal("enc" + name, value);
            Invalidate();
            string command = name == "Reverb" ? "SetReverbAmount" : name == "Echo" ? "SetEchoAmount" : name == "Pitch" ? "SetPitchAmount" : "SetGenderAmount";
            Send("enc" + name, command, value);
        }

        private void Press(string hit)
        {
            if (hit.StartsWith("mute"))
            {
                GoXlrDeviceFader f = device.Faders[hit[4] - '0'];
                Send(hit, "SetFaderMuteState", f.Name, f.Muted ? "Unmuted" : f.MuteType == "All" ? "MutedToAll" : "MutedToX");
            }
            else if (hit.StartsWith("preset"))
                Send("preset", "SetActiveEffectPreset", "Preset" + (hit[6] - '0' + 1));
            else if (hit.StartsWith("effect"))
            {
                int n = hit[6] - '0';
                bool[] on = { device.MegaphoneEnabled, device.RobotEnabled, device.HardTuneEnabled, device.FxEnabled };
                string[] commands = { "SetMegaphoneEnabled", "SetRobotEnabled", "SetHardTuneEnabled", "SetFXEnabled" };
                Send(hit, commands[n], !on[n]);
            }
            else if (hit.StartsWith("bank"))
                Send("bank", "SetActiveSamplerBank", GoXlrDevice.Banks[hit[4] - '0']);
            else if (hit.StartsWith("pad"))
            {
                string pad = GoXlrDevice.PadNames[hit[3] - '0'];
                if (device.Pad(device.ActiveBank, pad).HasSamples)
                    Send(hit, "PlayNextSample", device.ActiveBank, pad);
            }
            else if (hit == "cough")
                Send("cough", "SetCoughMuteState", device.MicMuted ? "Unmuted" : device.CoughMuteType == "All" ? "MutedToAll" : "MutedToX");
        }

        private void Send(string key, string command, params object[] args)
        {
            var handler = SendCommand;
            if (handler != null)
                handler(key, command, args);
        }
    }
}
