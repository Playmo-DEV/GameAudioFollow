using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace GameAudioFollow.UI
{
    // Transparence « verre dépoli » de la fenêtre principale, à la manière de Mica (Windows 11) : le fond
    // d'écran de Windows, très flouté et teinté aux couleurs du thème, est peint derrière l'interface à
    // l'endroit exact où se trouve la fenêtre. Les panneaux et libellés deviennent transparents (mécanisme
    // standard de WinForms), les cartes sont un voile semi-transparent. Le fond d'écran est seulement lu.
    // Lisibilité : la part de fond d'écran visible est réduite automatiquement si le contraste du texte
    // descendait sous 4,5:1 (ou sous celui du thème opaque) sur la zone la plus claire / la plus sombre.
    internal static class Glass
    {
        private const int Reduce = 16;      // fond d'écran gardé à 1/16 de la taille de l'écran (flou + mémoire)
        private const double MaxShow = 0.62; // part maximale du fond d'écran visible (curseur à 100 %)

        private static Form form;
        private static int level;
        private static double show = -1;
        private static string showKey;
        private static Bitmap tiny;
        private static Rectangle tinyScreen;
        private static Color wallLight, wallDark, wallAverage;
        // Fond de tout l'écran (flouté, teinté) à demi-résolution : la fenêtre en peint la partie qui se trouve
        // derrière elle, à chaque déplacement (le fond reste immobile quand la fenêtre bouge, comme Mica).
        private const int Half = 2;
        private static Bitmap cache;
        private static string cacheKey;
        private static Timer settle;

        public static Form Form { get { return form; } }

        // 0 = désactivé (fond opaque), 100 = transparence maximale.
        public static int Level
        {
            get { return level; }
            set
            {
                int v = Math.Max(0, Math.Min(100, value));
                if (v == level)
                    return;
                level = v;
                Reset();
            }
        }

        public static bool Active { get { return form != null && level > 0 && !form.IsDisposed; } }

        // ---------------- Fond natif de Windows 11 (acrylique) ----------------
        // Thème sombre sous Windows 11 22H2+ : c'est Windows (DWM) qui floute ce qui est derrière la fenêtre,
        // exactement comme les applications de Windows. Rien n'est redessiné quand la fenêtre bouge : fluide.
        // La zone cliente est « ouverte » (DwmExtendFrameIntoClientArea) et peinte en transparent + voile du
        // thème (alpha selon le curseur). Thème clair : le texte noir de GDI deviendrait transparent, on garde
        // alors le fond d'écran flouté peint par l'application.
        private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
        // Mica (fenêtre principale des applis Windows 11) : fond d'écran flouté et teinté par Windows, sombre,
        // donc les contrôles natifs (listes, zones de texte) restent lisibles. L'acrylique (3) laisse voir
        // les fenêtres derrière mais rend ces contrôles illisibles sur les zones claires.
        private const int DWMSBT_NONE = 1, DWMSBT_MAINWINDOW = 2;
        private static bool? backdropSupported;
        private static bool backdropOn;

        [StructLayout(LayoutKind.Sequential)]
        private struct Margins { public int Left, Right, Top, Bottom; }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref Margins margins);

        private static bool BackdropSupported
        {
            get
            {
                if (!backdropSupported.HasValue)
                {
                    int build = 0;
                    try
                    {
                        using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                            int.TryParse(key == null ? null : key.GetValue("CurrentBuildNumber") as string, out build);
                    }
                    catch (Exception)
                    {
                    }
                    backdropSupported = build >= 22621;
                }
                return backdropSupported.Value;
            }
        }

        public static bool Native { get { return Active && Theme.Current.Dark && BackdropSupported; } }

        // Applique (ou retire) le fond natif selon le thème et le niveau. Appelé avec la barre de titre.
        public static void ApplyBackdrop()
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated)
                return;
            bool on = Native;
            if (on == backdropOn && on)
                return;
            try
            {
                int type = on ? DWMSBT_MAINWINDOW : DWMSBT_NONE;
                if (on || backdropOn)
                    DwmSetWindowAttribute(form.Handle, DWMWA_SYSTEMBACKDROP_TYPE, ref type, 4);
                int extend = on ? -1 : 0;
                var margins = new Margins { Left = extend, Right = extend, Top = extend, Bottom = extend };
                DwmExtendFrameIntoClientArea(form.Handle, ref margins);
                backdropOn = on;
            }
            catch (Exception)
            {
                backdropOn = false; // dwmapi absent : fond peint par l'application
            }
        }

        // Opacité du voile du thème posé sur l'acrylique (curseur 100 % → voile léger).
        // Courbe : Mica est déjà teinté par Windows, le voile du thème diminue vite (60 % → alpha ≈ 41).
        private static int NativeTint { get { double rest = 1 - level / 100.0; return (int)Math.Round(255 * rest * rest); } }

        // Le contrôle est-il dans la fenêtre transparente ? (sa chaîne de parents doit être complète)
        public static bool Covers(Control c)
        {
            if (!Active || c == null)
                return false;
            if (c == form)
                return true;
            for (Control p = c.Parent; p != null; p = p.Parent)
                if (p == form)
                    return true;
            return false;
        }

        // Fenêtre principale : suit ses déplacements (le fond est recalculé quand elle s'immobilise).
        public static void Attach(Form main)
        {
            form = main;
            // Barre de titre (couleur unie) recalculée quand la fenêtre s'immobilise.
            settle = new Timer { Interval = 150 };
            settle.Tick += (s, e) =>
            {
                settle.Stop();
                if (Active && form.Visible && form.WindowState != FormWindowState.Minimized)
                    Theme.ApplyTitleBar(form);
            };
            // Déplacement : tout est redessiné aussitôt, le fond suit en direct.
            EventHandler moved = (s, e) =>
            {
                if (!Active || !form.IsHandleCreated || backdropOn)
                    return; // fond natif : Windows suit la fenêtre tout seul
                form.Invalidate(true);
                form.Update();
                settle.Stop();
                settle.Start();
            };
            main.LocationChanged += moved;
            main.Disposed += (s, e) => { settle.Dispose(); DropCache(); };
        }

        // Thème, accent ou niveau changé : recalcul complet (le fond d'écran reste en mémoire).
        public static void Reset()
        {
            show = -1;
            DropCache();
            ApplyBackdrop(); // thème ou niveau changé : fond natif mis ou retiré avant le recoloriage
        }

        // Fond d'écran ou résolution changés.
        public static void ReloadWallpaper()
        {
            if (tiny != null)
                tiny.Dispose();
            tiny = null;
            Reset();
            Repaint();
        }

        // Fenêtre cachée : le fond calculé est libéré (refait au prochain affichage).
        public static void Release()
        {
            DropCache();
        }

        private static void DropCache()
        {
            if (cache != null)
                cache.Dispose();
            cache = null;
        }

        private static void Repaint()
        {
            if (!Active || !form.IsHandleCreated)
                return;
            Theme.ApplyTitleBar(form);
            form.Invalidate(true);
        }

        // ---------------- Couleurs du verre ----------------

        // Voile des cartes : blanc très léger en thème sombre, blanc laiteux en thème clair.
        public static Color CardFill { get { return Theme.Current.Dark ? Color.FromArgb(20, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255); } }
        public static Color CardHover { get { return Theme.Current.Dark ? Color.FromArgb(34, 255, 255, 255) : Color.FromArgb(200, 255, 255, 255); } }
        public static Color CardBorder { get { return Theme.Current.Dark ? Color.FromArgb(30, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0); } }

        // Couleur unie qui ressemble au fond à cet endroit (tableaux et listes, qui ne savent pas être transparents).
        public static Color Approx(Control c)
        {
            ThemePalette p = Theme.Current;
            if (backdropOn)
            {
                // Fond natif : une couleur GDI opaque s'ajoute à l'acrylique (elle l'éclaircit) ; couleur sombre
                // pour obtenir à peu près le voile du thème.
                Color baseColor = Theme.Blend(Color.Black, p.Window, 0.45);
                for (Control x = c; x != null; x = x.Parent)
                    if (Theme.IsCard(x))
                        return Theme.Blend(Color.Black, p.Card, 0.6);
                return baseColor;
            }
            EnsureShow();
            Color back = Theme.Blend(p.Window, wallAverage, show);
            for (Control x = c; x != null; x = x.Parent)
                if (Theme.IsCard(x))
                    return Over(back, CardFill);
            return back;
        }

        private static Color Over(Color under, Color overlay)
        {
            return Theme.Blend(under, Color.FromArgb(overlay.R, overlay.G, overlay.B), overlay.A / 255.0);
        }

        // Barre de titre : couleur moyenne du fond juste sous elle (la barre de titre de Windows est unie).
        public static Color Caption
        {
            get
            {
                EnsureCache();
                if (cache == null || !form.IsHandleCreated)
                    return Theme.Current.Window;
                Point o = form.PointToScreen(Point.Empty);
                int y = Clamp((o.Y - tinyScreen.Y) / Half, cache.Height);
                int r = 0, g = 0, b = 0, n = 0;
                int width = Math.Max(1, form.ClientSize.Width / Half);
                for (int i = 0; i <= 24; i++, n++)
                {
                    Color c = cache.GetPixel(Clamp((o.X - tinyScreen.X) / Half + width * i / 24, cache.Width), y);
                    r += c.R; g += c.G; b += c.B;
                }
                return Color.FromArgb(r / n, g / n, b / n);
            }
        }

        private static int Clamp(int v, int size)
        {
            return Math.Max(0, Math.Min(size - 1, v));
        }

        // ---------------- Dessin ----------------

        // Partie du fond qui se trouve derrière la zone « clip » de la fenêtre, à sa position actuelle.
        public static void PaintForm(Graphics g, Rectangle clip)
        {
            if (backdropOn)
            {
                // Pixels transparents (l'acrylique de Windows apparaît) puis voile du thème.
                GraphicsState saved = g.Save();
                g.CompositingMode = CompositingMode.SourceCopy;
                using (var clear = new SolidBrush(Color.FromArgb(0, 0, 0, 0)))
                    g.FillRectangle(clear, clip);
                g.CompositingMode = CompositingMode.SourceOver;
                using (var tint = new SolidBrush(Color.FromArgb(NativeTint, Theme.Current.Window)))
                    g.FillRectangle(tint, clip);
                g.Restore(saved);
                return;
            }
            EnsureCache();
            if (cache == null || !form.IsHandleCreated)
            {
                using (var brush = new SolidBrush(Theme.Current.Window))
                    g.FillRectangle(brush, clip);
                return;
            }
            Point o = form.PointToScreen(Point.Empty);
            var src = new RectangleF((clip.X + o.X - tinyScreen.X) / (float)Half, (clip.Y + o.Y - tinyScreen.Y) / (float)Half,
                                     clip.Width / (float)Half, clip.Height / (float)Half);
            GraphicsState state = g.Save();
            g.CompositingMode = CompositingMode.SourceCopy;
            g.InterpolationMode = InterpolationMode.Bilinear;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            using (var attrs = new ImageAttributes())
            {
                attrs.SetWrapMode(WrapMode.TileFlipXY); // fenêtre en partie hors de l'écran : bords en miroir
                g.DrawImage(cache, clip, src.X, src.Y, src.Width, src.Height, GraphicsUnit.Pixel, attrs);
            }
            g.Restore(state);
        }

        private static void EnsureCache()
        {
            if (!Active || !form.IsHandleCreated)
                return;
            EnsureTiny(); // écran où se trouve la fenêtre (fond d'écran rechargé si sa taille change)
            EnsureShow();
            string key = Theme.Current.Dark + "|" + Theme.Current.Window.ToArgb() + "|" + show + "|" + tinyScreen.Size;
            if (cache != null && cacheKey == key)
                return;
            DropCache();
            try
            {
                Build();
                cacheKey = key;
            }
            catch (Exception)
            {
                DropCache(); // mémoire insuffisante, etc. : fond uni
            }
        }

        private static void Build()
        {
            int w = Math.Max(1, (tinyScreen.Width + Half - 1) / Half), h = Math.Max(1, (tinyScreen.Height + Half - 1) / Half);
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                if (tiny != null)
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    using (var attrs = new ImageAttributes())
                    {
                        attrs.SetWrapMode(WrapMode.TileFlipXY);
                        g.DrawImage(tiny, new Rectangle(0, 0, w, h), 0, 0, tinyScreen.Width / (float)Reduce, tinyScreen.Height / (float)Reduce, GraphicsUnit.Pixel, attrs);
                    }
                }
                else
                {
                    g.Clear(wallAverage);
                }
                using (var tint = new SolidBrush(Color.FromArgb((int)Math.Round(255 * (1 - show)), Theme.Current.Window)))
                    g.FillRectangle(tint, 0, 0, w, h);
            }
            cache = bmp;
        }

        // ---------------- Lisibilité ----------------

        private static void EnsureShow()
        {
            ThemePalette p = Theme.Current;
            if (show >= 0 && showKey == p.Dark + "|" + p.Accent.ToArgb() + "|" + level)
                return;
            EnsureTiny();
            double wanted = MaxShow * level / 100.0;
            if (Readable(p, wanted))
                show = wanted;
            else
            {
                double lo = 0, hi = wanted;
                for (int i = 0; i < 16; i++)
                {
                    double mid = (lo + hi) / 2;
                    if (Readable(p, mid)) lo = mid; else hi = mid;
                }
                show = lo;
            }
            showKey = p.Dark + "|" + p.Accent.ToArgb() + "|" + level;
        }

        private static bool Readable(ThemePalette p, double s)
        {
            Color[] texts = { p.Text, p.Muted, p.Accent, p.Ok, p.Warning, p.Error, p.Pending };
            foreach (Color wall in new[] { wallLight, wallDark })
            {
                Color window = Theme.Blend(p.Window, wall, s);
                Color card = Over(window, CardFill);
                foreach (Color fg in texts)
                {
                    double opaque = Math.Min(Theme.Contrast(fg, p.Window), Theme.Contrast(fg, p.Card));
                    double needed = Math.Min(4.5, opaque - 0.05);
                    if (Theme.Contrast(fg, window) < needed || Theme.Contrast(fg, card) < needed)
                        return false;
                }
            }
            return true;
        }

        // ---------------- Fond d'écran ----------------

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern bool SystemParametersInfo(int action, int param, StringBuilder value, int winIni);

        private const int SPI_GETDESKWALLPAPER = 0x0073;

        private static void EnsureTiny()
        {
            Rectangle screen = form != null && form.IsHandleCreated ? Screen.FromHandle(form.Handle).Bounds : Screen.PrimaryScreen.Bounds;
            if (tiny != null && screen.Size == tinyScreen.Size)
            {
                tinyScreen = screen;
                return;
            }
            if (tiny != null)
                tiny.Dispose();
            tiny = null;
            tinyScreen = screen;
            Color solid = DesktopColor();
            wallLight = wallDark = wallAverage = solid;
            try
            {
                string path = WallpaperPath();
                if (path == null)
                    return;
                var small = new Bitmap(Math.Max(1, (screen.Width + Reduce - 1) / Reduce), Math.Max(1, (screen.Height + Reduce - 1) / Reduce), PixelFormat.Format32bppArgb);
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (Image image = Image.FromStream(stream, false, false))
                using (Graphics g = Graphics.FromImage(small))
                {
                    // Style « Remplir » de Windows : l'image couvre l'écran, centrée, rognée.
                    g.Clear(solid);
                    double scale = Math.Max(small.Width / (double)image.Width, small.Height / (double)image.Height);
                    float w = (float)(image.Width * scale), h = (float)(image.Height * scale);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    g.DrawImage(image, (small.Width - w) / 2f, (small.Height - h) / 2f, w, h);
                }
                Blur(small);
                tiny = small;
            }
            catch (Exception)
            {
                if (tiny != null)
                    tiny.Dispose();
                tiny = null; // fond d'écran illisible : couleur unie du bureau
            }
            finally
            {
                GC.Collect(); // l'image d'origine (plusieurs dizaines de Mo) est rendue tout de suite
            }
        }

        private static string WallpaperPath()
        {
            var text = new StringBuilder(520);
            if (SystemParametersInfo(SPI_GETDESKWALLPAPER, text.Capacity, text, 0))
            {
                string path = text.ToString();
                if (path.Length > 0 && File.Exists(path))
                    return path;
            }
            // Diaporama, Windows à la une : copie que Windows garde du fond actuel.
            string transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            return File.Exists(transcoded) ? transcoded : null;
        }

        private static Color DesktopColor()
        {
            try
            {
                using (Microsoft.Win32.RegistryKey key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Colors"))
                {
                    string[] parts = ((key == null ? null : key.GetValue("Background") as string) ?? "").Split(' ');
                    if (parts.Length == 3)
                        return Color.FromArgb(int.Parse(parts[0]), int.Parse(parts[1]), int.Parse(parts[2]));
                }
            }
            catch (Exception)
            {
            }
            return Color.FromArgb(0, 90, 158);
        }

        // Flou (3 passes de moyenne glissante horizontale puis verticale, proche d'un flou gaussien) et
        // relevé des zones la plus claire / la plus sombre (contrôle de lisibilité) et de la couleur moyenne.
        private static void Blur(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
            var rect = new Rectangle(0, 0, w, h);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            var px = new int[w * h];
            Marshal.Copy(data.Scan0, px, 0, px.Length);
            var tmp = new int[px.Length];
            for (int pass = 0; pass < 3; pass++)
            {
                BoxPass(px, tmp, w, h, 2, true);
                BoxPass(tmp, px, w, h, 2, false);
            }
            Marshal.Copy(px, 0, data.Scan0, px.Length);
            bmp.UnlockBits(data);

            double lightest = double.MinValue, darkest = double.MaxValue;
            long sr = 0, sg = 0, sb = 0;
            foreach (int v in px)
            {
                Color c = Color.FromArgb(v);
                sr += c.R; sg += c.G; sb += c.B;
                double l = 0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B;
                if (l > lightest) { lightest = l; wallLight = c; }
                if (l < darkest) { darkest = l; wallDark = c; }
            }
            wallAverage = Color.FromArgb((int)(sr / px.Length), (int)(sg / px.Length), (int)(sb / px.Length));
            wallLight = Color.FromArgb(wallLight.R, wallLight.G, wallLight.B);
            wallDark = Color.FromArgb(wallDark.R, wallDark.G, wallDark.B);
        }

        private static void BoxPass(int[] src, int[] dst, int w, int h, int radius, bool horizontal)
        {
            int lines = horizontal ? h : w, length = horizontal ? w : h;
            int span = radius * 2 + 1;
            for (int line = 0; line < lines; line++)
            {
                int r = 0, g = 0, b = 0;
                Func<int, int> at = i =>
                {
                    i = Math.Max(0, Math.Min(length - 1, i));
                    return horizontal ? src[line * w + i] : src[i * w + line];
                };
                for (int i = -radius; i <= radius; i++)
                {
                    int v = at(i);
                    r += (v >> 16) & 255; g += (v >> 8) & 255; b += v & 255;
                }
                for (int i = 0; i < length; i++)
                {
                    int index = horizontal ? line * w + i : i * w + line;
                    dst[index] = unchecked((int)0xFF000000) | ((r / span) << 16) | ((g / span) << 8) | (b / span);
                    int add = at(i + radius + 1), sub = at(i - radius);
                    r += ((add >> 16) & 255) - ((sub >> 16) & 255);
                    g += ((add >> 8) & 255) - ((sub >> 8) & 255);
                    b += (add & 255) - (sub & 255);
                }
            }
        }

        // ---------------- Aides pour Theme ----------------

        // Double tampon (évite le scintillement des libellés transparents) : propriété protégée de Control.
        private static readonly PropertyInfo doubleBuffered = typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);

        public static void Buffer(Control c)
        {
            try
            {
                doubleBuffered.SetValue(c, true, null);
            }
            catch (Exception)
            {
            }
        }
    }
}