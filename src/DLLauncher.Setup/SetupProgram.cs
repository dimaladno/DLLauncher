using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DLLauncher.Setup
{
    internal static class SetupProgram
    {
        [STAThread]
        private static void Main(string[] args)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args.Length > 0 && string.Equals(args[0], "--uninstall", StringComparison.OrdinalIgnoreCase))
            {
                RunUninstall();
                return;
            }

            Application.Run(new SetupForm());
        }

        private static void RunUninstall()
        {
            var confirm = MessageBox.Show(
                "Удалить DL Launcher с этого компьютера?\n(Ваши миры saves/ и моды mods/ останутся нетронутыми.)",
                "Удаление DL Launcher",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) return;

            try
            {
                foreach (var p in Process.GetProcessesByName("DLLauncher"))
                {
                    try { p.Kill(); } catch { }
                }

                var desktopLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DL Launcher.lnk");
                var startLink = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DL Launcher.lnk");
                if (File.Exists(desktopLink)) File.Delete(desktopLink);
                if (File.Exists(startLink)) File.Delete(startLink);

                string installDir = null;
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DLLauncher"))
                    {
                        if (key != null)
                            installDir = key.GetValue("InstallLocation") as string;
                    }
                    Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DLLauncher", false);
                }
                catch { }

                if (string.IsNullOrWhiteSpace(installDir))
                    installDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher");

                var launcherExe = Path.Combine(installDir, "DLLauncher.exe");
                if (File.Exists(launcherExe)) File.Delete(launcherExe);

                MessageBox.Show("DL Launcher успешно удалён.", "DL Launcher", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Ошибка при удалении: " + ex.Message, "DL Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal enum ParticleKind
    {
        Snow,
        Petal,
        Ember,
        Firefly
    }

    internal sealed class SetupThemeDef
    {
        public string Key;
        public string ShortName;
        public string FullTitle;
        public string ResourceName;
        public Color Accent1;
        public Color Accent2;
        public Color BgTop;
        public Color BgBottom;
        public ParticleKind Particles;

        public SetupThemeDef(
            string key,
            string shortName,
            string fullTitle,
            string resourceName,
            string hex1,
            string hex2,
            string bgTopHex,
            string bgBotHex,
            ParticleKind particles)
        {
            Key = key;
            ShortName = shortName;
            FullTitle = fullTitle;
            ResourceName = resourceName;
            Accent1 = ColorTranslator.FromHtml(hex1);
            Accent2 = ColorTranslator.FromHtml(hex2);
            BgTop = ColorTranslator.FromHtml(bgTopHex);
            BgBottom = ColorTranslator.FromHtml(bgBotHex);
            Particles = particles;
        }
    }

    internal static class GdiHelper
    {
        private static readonly Dictionary<string, Image> ResourceImages = new Dictionary<string, Image>();
        private static Bitmap _noiseBitmap;
        private static TextureBrush _noiseBrush;
        private static PrivateFontCollection _pfc;
        private static FontFamily _manropeRegular;
        private static FontFamily _manropeBold;
        private static bool _fontsLoaded;

        public static Font CreateFont(float size, FontStyle style)
        {
            EnsureFontsLoaded();
            bool wantBold = (style & FontStyle.Bold) == FontStyle.Bold;
            FontFamily fam = wantBold ? _manropeBold : _manropeRegular;
            if (fam != null)
            {
                try
                {
                    // Static weight files map cleanly to Regular style inside their FontFamily
                    return new Font(fam, size, FontStyle.Regular);
                }
                catch { }
            }
            return new Font("Segoe UI", size, style);
        }

        private static void EnsureFontsLoaded()
        {
            if (_fontsLoaded) return;
            _fontsLoaded = true;
            try
            {
                _pfc = new PrivateFontCollection();
                _manropeRegular = LoadFontFamilyFromResource("Manrope-Regular.ttf");
                _manropeBold = LoadFontFamilyFromResource("Manrope-Bold.ttf") ?? _manropeRegular;
            }
            catch
            {
                _manropeRegular = null;
                _manropeBold = null;
            }
        }

        private static FontFamily LoadFontFamilyFromResource(string resName)
        {
            var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resName);
            if (stream == null) return null;
            using (stream)
            {
                var bytes = new byte[stream.Length];
                int read = 0;
                while (read < bytes.Length)
                {
                    int n = stream.Read(bytes, read, bytes.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                IntPtr ptr = Marshal.AllocCoTaskMem(bytes.Length);
                Marshal.Copy(bytes, 0, ptr, bytes.Length);
                int before = _pfc.Families.Length;
                _pfc.AddMemoryFont(ptr, bytes.Length);
                if (_pfc.Families.Length > before)
                    return _pfc.Families[_pfc.Families.Length - 1];
                if (_pfc.Families.Length > 0)
                    return _pfc.Families[0];
            }
            return null;
        }

        public static Image LoadEmbeddedImage(string resourceName)
        {
            if (string.IsNullOrEmpty(resourceName)) return null;
            Image cached;
            if (ResourceImages.TryGetValue(resourceName, out cached))
                return cached;

            try
            {
                var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
                if (stream != null)
                {
                    var img = Image.FromStream(stream);
                    ResourceImages[resourceName] = img;
                    return img;
                }
            }
            catch { }

            return null;
        }

        public static TextureBrush GetNoiseBrush()
        {
            if (_noiseBrush != null) return _noiseBrush;

            const int size = 128;
            _noiseBitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            var rng = new Random(2026);
            var rect = new Rectangle(0, 0, size, size);
            var data = _noiseBitmap.LockBits(rect, ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try
            {
                var bytes = new byte[Math.Abs(data.Stride) * size];
                for (int y = 0; y < size; y++)
                {
                    int row = y * data.Stride;
                    for (int x = 0; x < size; x++)
                    {
                        int idx = row + x * 4;
                        byte luma = (byte)(rng.Next(2) == 0 ? 230 : 20);
                        byte alpha = (byte)rng.Next(5, 10);
                        bytes[idx] = luma;
                        bytes[idx + 1] = luma;
                        bytes[idx + 2] = luma;
                        bytes[idx + 3] = alpha;
                    }
                }
                Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
            }
            finally
            {
                _noiseBitmap.UnlockBits(data);
            }

            _noiseBrush = new TextureBrush(_noiseBitmap, WrapMode.Tile);
            return _noiseBrush;
        }

        public static GraphicsPath CreateRoundedRect(RectangleF rect, float radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0.1f)
            {
                path.AddRectangle(rect);
                return path;
            }
            float d = radius * 2f;
            if (d > rect.Width) d = rect.Width;
            if (d > rect.Height) d = rect.Height;

            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void DrawCoverImageTransformed(Graphics g, Image img, RectangleF dest, float alpha, float zoom, float panX, float panY)
        {
            if (img == null || dest.Width <= 1 || dest.Height <= 1) return;
            if (zoom < 1.0f) zoom = 1.0f;

            float srcRatio = img.Width / (float)img.Height;
            float dstRatio = dest.Width / dest.Height;
            float baseW, baseH;

            if (srcRatio > dstRatio)
            {
                baseH = img.Height;
                baseW = baseH * dstRatio;
            }
            else
            {
                baseW = img.Width;
                baseH = baseW / dstRatio;
            }

            float sw = baseW / zoom;
            float sh = baseH / zoom;
            float sx = (img.Width - sw) * 0.5f - panX;
            float sy = (img.Height - sh) * 0.5f - panY;

            if (sx < 0f) sx = 0f;
            if (sy < 0f) sy = 0f;
            if (sx + sw > img.Width) sx = img.Width - sw;
            if (sy + sh > img.Height) sy = img.Height - sh;

            if (alpha >= 0.99f)
            {
                g.DrawImage(img, dest, new RectangleF(sx, sy, sw, sh), GraphicsUnit.Pixel);
            }
            else
            {
                var cm = new ColorMatrix();
                cm.Matrix33 = Math.Max(0f, Math.Min(1f, alpha));
                using (var ia = new ImageAttributes())
                {
                    ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);
                    var intDest = new Rectangle((int)dest.X, (int)dest.Y, (int)Math.Ceiling(dest.Width), (int)Math.Ceiling(dest.Height));
                    g.DrawImage(img, intDest, sx, sy, sw, sh, GraphicsUnit.Pixel, ia);
                }
            }
        }

        public static Color Blend(Color a, Color b, float t)
        {
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t),
                (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t),
                (int)(a.B + (b.B - a.B) * t));
        }

        public static bool IsBrightColor(Color c)
        {
            double luma = (0.299 * c.R + 0.587 * c.G + 0.114 * c.B) / 255.0;
            return luma > 0.65;
        }
    }

    internal sealed class BiomeHeroPanel : Control
    {
        private sealed class Particle
        {
            public float X, Y, Vx, Vy, Ovx, Ovy, Depth, Size, Phase, Alpha;
        }

        private readonly List<Particle> _particles = new List<Particle>();
        private readonly Random _rng = new Random(2026);
        private SetupThemeDef _theme;
        private SetupThemeDef _prevTheme;
        private float _crossfade = 1.0f;
        private float _time;
        private float _smoothMx;
        private float _smoothMy;
        private readonly Image _logo;

        private readonly Font _titleFont;
        private readonly Font _subFont;
        private readonly Font _themeFont;

        public event MouseEventHandler DragMouseDown;

        public BiomeHeroPanel(SetupThemeDef initialTheme, Image logo)
        {
            _theme = initialTheme;
            _prevTheme = initialTheme;
            _logo = logo;

            _titleFont = GdiHelper.CreateFont(18.5f, FontStyle.Bold);
            _subFont = GdiHelper.CreateFont(9.2f, FontStyle.Regular);
            _themeFont = GdiHelper.CreateFont(9.3f, FontStyle.Bold);

            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw,
                true);

            InitParticles();
        }

        public void SetTheme(SetupThemeDef next)
        {
            if (_theme == next) return;
            _prevTheme = _theme;
            _theme = next;
            _crossfade = 0.0f;
            Invalidate();
        }

        private void InitParticles()
        {
            _particles.Clear();
            for (int i = 0; i < 48; i++)
            {
                _particles.Add(new Particle
                {
                    X = (float)_rng.NextDouble() * 300f,
                    Y = (float)_rng.NextDouble() * 540f,
                    Vx = (float)(_rng.NextDouble() * 0.7 - 0.35),
                    Vy = 0.48f + (float)_rng.NextDouble() * 1.05f,
                    Depth = 0.65f + (float)_rng.NextDouble() * 0.75f,
                    Size = 1.8f + (float)_rng.NextDouble() * 3.2f,
                    Phase = (float)(_rng.NextDouble() * Math.PI * 2.0),
                    Alpha = 0.25f + (float)_rng.NextDouble() * 0.65f
                });
            }
        }

        public void StepAnimation(float dt, Point mouseInPanel, bool mouseInsideForm)
        {
            _time += dt;

            if (_crossfade < 1.0f)
            {
                _crossfade += dt * 3.4f;
                if (_crossfade >= 1.0f) _crossfade = 1.0f;
            }

            float w = Math.Max(300f, Width);
            float h = Math.Max(540f, Height);

            float targetMx = 0f;
            float targetMy = 0f;
            if (mouseInsideForm)
            {
                targetMx = Math.Max(-1f, Math.Min(1f, (mouseInPanel.X / w - 0.5f) * 2f));
                targetMy = Math.Max(-1f, Math.Min(1f, (mouseInPanel.Y / h - 0.5f) * 2f));
            }
            float mLerp = Math.Min(1f, dt * 6.0f);
            _smoothMx += (targetMx - _smoothMx) * mLerp;
            _smoothMy += (targetMy - _smoothMy) * mLerp;

            float scale = dt * 60f;
            float damp = (float)Math.Pow(0.08, dt);

            for (int i = 0; i < _particles.Count; i++)
            {
                var p = _particles[i];
                p.Phase += dt * 2.2f;

                if (mouseInsideForm)
                {
                    float rx = p.X + _smoothMx * 14f * p.Depth;
                    float ry = p.Y + _smoothMy * 10f * p.Depth;
                    float dx = rx - mouseInPanel.X;
                    float dy = ry - mouseInPanel.Y;
                    float distSq = dx * dx + dy * dy;
                    if (distSq > 1f && distSq < 95f * 95f)
                    {
                        float dist = (float)Math.Sqrt(distSq);
                        float force = (1f - dist / 95f) * 180f * dt * p.Depth;
                        p.Ovx += (dx / dist) * force;
                        p.Ovy += (dy / dist) * force;
                    }
                }

                p.Ovx *= damp;
                p.Ovy *= damp;

                if (_theme.Particles == ParticleKind.Ember)
                {
                    p.X += ((float)Math.Sin(p.Phase) * 0.35f + p.Vx * 0.35f) * scale + p.Ovx * dt;
                    p.Y -= p.Vy * 0.72f * scale - p.Ovy * dt;
                    if (p.Y < -10) { p.Y = h + 10; p.X = (float)_rng.NextDouble() * w; }
                }
                else if (_theme.Particles == ParticleKind.Firefly)
                {
                    p.X += (float)Math.Sin(p.Phase * 0.8f) * 0.42f * scale + p.Ovx * dt;
                    p.Y += (float)Math.Cos(p.Phase * 0.6f) * 0.32f * scale + p.Ovy * dt;
                    if (p.X < 0) p.X = w;
                    if (p.X > w) p.X = 0;
                    if (p.Y < 0) p.Y = h;
                    if (p.Y > h) p.Y = 0;
                }
                else
                {
                    p.X += ((float)Math.Sin(p.Phase) * 0.36f + p.Vx * 0.4f) * scale + p.Ovx * dt;
                    p.Y += p.Vy * (_theme.Particles == ParticleKind.Petal ? 0.56f : 0.72f) * scale + p.Ovy * dt;
                    if (p.Y > h + 10) { p.Y = -10; p.X = (float)_rng.NextDouble() * w; }
                }

                if (p.X < -12) p.X = w + 10;
                if (p.X > w + 12) p.X = -10;
            }

            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (DragMouseDown != null) DragMouseDown(this, e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(0, 0, Width, Height);

            // 1. Ken Burns slow zoom + mouse parallax backdrop with crossfade
            float kbZoom = 1.07f + 0.045f * (float)Math.Sin(_time * 0.35);
            float kbPanX = (float)Math.Sin(_time * 0.24) * 14f - _smoothMx * 10f;
            float kbPanY = (float)Math.Cos(_time * 0.19) * 10f - _smoothMy * 8f;

            DrawThemeBackdrop(g, _prevTheme, rect, 1.0f, kbZoom, kbPanX, kbPanY);
            if (_crossfade < 1.0f)
                DrawThemeBackdrop(g, _theme, rect, _crossfade, kbZoom, kbPanX, kbPanY);
            else
                DrawThemeBackdrop(g, _theme, rect, 1.0f, kbZoom, kbPanX, kbPanY);

            // 2. Smooth vertical dark scrim at bottom (integer top + TileFlipXY prevents 1px seam)
            int scrimTop = (int)(Height * 0.30f);
            using (var scrim = new LinearGradientBrush(
                new Point(0, scrimTop),
                new Point(0, Height),
                Color.FromArgb(0, 15, 17, 23),
                Color.FromArgb(245, 15, 17, 23)))
            {
                scrim.WrapMode = WrapMode.TileFlipXY;
                g.FillRectangle(scrim, 0, scrimTop + 1, Width, Height - scrimTop);
            }

            // 3. Subtle film-grain noise texture over artwork
            g.FillRectangle(GdiHelper.GetNoiseBrush(), rect);

            // 4. Interactive parallax particles tinted to theme accent
            for (int i = 0; i < _particles.Count; i++)
            {
                var p = _particles[i];
                float px = p.X + _smoothMx * 14f * p.Depth;
                float py = p.Y + _smoothMy * 10f * p.Depth;

                var col = i % 2 == 0 ? _theme.Accent2 : Color.White;
                if (_theme.Particles == ParticleKind.Petal) col = _theme.Accent1;
                if (_theme.Particles == ParticleKind.Ember) col = i % 2 == 0 ? _theme.Accent1 : _theme.Accent2;

                int a = (int)(p.Alpha * (_theme.Particles == ParticleKind.Firefly
                    ? (0.45f + 0.55f * Math.Sin(p.Phase * 1.4f))
                    : 0.78f) * 255);
                a = Math.Max(20, Math.Min(230, a));

                using (var br = new SolidBrush(Color.FromArgb(a, col.R, col.G, col.B)))
                {
                    if (_theme.Particles == ParticleKind.Petal)
                    {
                        var state = g.Save();
                        g.TranslateTransform(px, py);
                        g.RotateTransform(p.Phase * 42f);
                        g.FillEllipse(br, -p.Size * 0.85f, -p.Size * 0.45f, p.Size * 1.7f, p.Size * 0.9f);
                        g.Restore(state);
                    }
                    else if (_theme.Particles == ParticleKind.Snow)
                    {
                        float r = p.Size * 0.72f;
                        using (var pen = new Pen(Color.FromArgb(a, col.R, col.G, col.B), 1.15f))
                        {
                            for (int k = 0; k < 3; k++)
                            {
                                double ang = (p.Phase + k * 1.0472);
                                float dx = (float)Math.Cos(ang) * r;
                                float dy = (float)Math.Sin(ang) * r;
                                g.DrawLine(pen, px - dx, py - dy, px + dx, py + dy);
                            }
                        }
                    }
                    else
                    {
                        g.FillEllipse(br, px, py, p.Size, p.Size);
                    }
                }
            }

            // Right hairline divider
            using (var divPen = new Pen(Color.FromArgb(44, 255, 255, 255), 1f))
                g.DrawLine(divPen, Width - 1, 0, Width - 1, Height);

            // 5. Bottom Logo (DL_logo.svg rendered PNG) + Brand
            int padX = 24;
            int logoY = Height - 142;

            using (var halo = new SolidBrush(Color.FromArgb(32, 52, 211, 153)))
                g.FillEllipse(halo, padX - 6, logoY - 6, 66, 66);

            if (_logo != null)
                g.DrawImage(_logo, new Rectangle(padX, logoY, 54, 54));

            using (var whiteBr = new SolidBrush(Color.FromArgb(226, 232, 240)))
            using (var mutedBr = new SolidBrush(Color.FromArgb(148, 163, 184)))
            using (var accBr = new SolidBrush(_theme.Accent2))
            {
                g.DrawString("DL Launcher", _titleFont, whiteBr, padX + 64, logoY + 3);
                g.DrawString("by dimaladno • v1.4", _subFont, mutedBr, padX + 66, logoY + 34);

                var badgeRect = new RectangleF(padX, Height - 66, Width - padX * 2, 34);
                using (var path = GdiHelper.CreateRoundedRect(badgeRect, 10f))
                using (var bgBr = new SolidBrush(Color.FromArgb(185, 15, 17, 23)))
                using (var borderPen = new Pen(Color.FromArgb(135, _theme.Accent1.R, _theme.Accent1.G, _theme.Accent1.B), 1.2f))
                {
                    g.FillPath(bgBr, path);
                    g.DrawPath(borderPen, path);
                }

                using (var dotBr = new SolidBrush(_theme.Accent1))
                    g.FillEllipse(dotBr, padX + 12, Height - 53, 8, 8);

                g.DrawString(_theme.FullTitle, _themeFont, accBr, padX + 28, Height - 58);
            }
        }

        private static void DrawThemeBackdrop(Graphics g, SetupThemeDef theme, RectangleF rect, float alpha, float zoom, float panX, float panY)
        {
            int a = (int)(alpha * 255);
            var c1 = Color.FromArgb(a, theme.BgTop);
            var c2 = Color.FromArgb(a, theme.BgBottom);
            using (var grad = new LinearGradientBrush(rect, c1, c2, 135f))
                g.FillRectangle(grad, rect);

            // Multi-node procedural radial mesh glows (100% pure code, zero external images)
            DrawRadialMeshGlow(g, new RectangleF(-70 + panX * 0.7f, 20 + panY * 0.6f, 280 * zoom, 280 * zoom), theme.Accent1, (int)(92 * alpha));
            DrawRadialMeshGlow(g, new RectangleF(75 - panX * 0.6f, 175 - panY * 0.5f, 260 * zoom, 260 * zoom), theme.Accent2, (int)(74 * alpha));
            DrawRadialMeshGlow(g, new RectangleF(30 + panX * 0.3f, -55 + panY * 0.4f, 220, 190), theme.Accent2, (int)(48 * alpha));
        }

        private static void DrawRadialMeshGlow(Graphics g, RectangleF bounds, Color color, int maxAlpha)
        {
            if (maxAlpha <= 1 || bounds.Width <= 2 || bounds.Height <= 2) return;
            using (var path = new GraphicsPath())
            {
                path.AddEllipse(bounds);
                using (var pgb = new PathGradientBrush(path))
                {
                    pgb.CenterColor = Color.FromArgb(Math.Min(255, maxAlpha), color.R, color.G, color.B);
                    pgb.SurroundColors = new Color[] { Color.FromArgb(0, color.R, color.G, color.B) };
                    g.FillEllipse(pgb, bounds);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _titleFont.Dispose();
                _subFont.Dispose();
                _themeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class CaptionIconButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private readonly bool _isClose;
        private readonly Font _font;

        public CaptionIconButton(string symbol, bool isClose)
        {
            Text = symbol;
            _isClose = isClose;
            _font = GdiHelper.CreateFont(_isClose ? 10f : 9.5f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f);
            Color bg = Color.FromArgb(24, 255, 255, 255);
            Color fg = Color.FromArgb(200, 210, 232);

            if (_hover)
            {
                bg = _isClose ? Color.FromArgb(215, 255, 76, 108) : Color.FromArgb(55, 255, 255, 255);
                fg = Color.White;
            }
            if (_pressed)
                bg = _isClose ? Color.FromArgb(255, 225, 50, 82) : Color.FromArgb(80, 255, 255, 255);

            using (var path = GdiHelper.CreateRoundedRect(rect, 8f))
            using (var br = new SolidBrush(bg))
                g.FillPath(br, path);

            using (var fgBr = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(Text, _font, fgBr, rect, sf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class PillButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private bool _active;
        private float _hoverAnim;
        private Color _accent1 = Color.FromArgb(56, 189, 248);
        private Color _accent2 = Color.FromArgb(165, 243, 252);
        private float _radius = 16f;
        private readonly Font _fontNormal;
        private readonly Font _fontBold;

        public bool Active
        {
            get { return _active; }
            set { _active = value; Invalidate(); }
        }

        public float CornerRadius
        {
            get { return _radius; }
            set { _radius = value; Invalidate(); }
        }

        public PillButton(string text)
        {
            Text = text;
            _fontNormal = GdiHelper.CreateFont(8.8f, FontStyle.Regular);
            _fontBold = GdiHelper.CreateFont(8.8f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        public void SetAccent(Color a1, Color a2)
        {
            _accent1 = a1;
            _accent2 = a2;
            Invalidate();
        }

        public void StepAnimation()
        {
            float target = _hover ? 1f : 0f;
            float diff = target - _hoverAnim;
            if (Math.Abs(diff) > 0.01f)
            {
                _hoverAnim += diff * 0.24f;
                Invalidate();
            }
            else if (_hoverAnim != target)
            {
                _hoverAnim = target;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            float r = _radius > 100f ? rect.Height * 0.5f : _radius;

            Color bg = GdiHelper.Blend(Color.FromArgb(22, 27, 38), Color.FromArgb(36, 46, 70), _hoverAnim);
            Color border = GdiHelper.Blend(Color.FromArgb(48, 255, 255, 255), Color.FromArgb(155, _accent1.R, _accent1.G, _accent1.B), _hoverAnim);
            Color fg = GdiHelper.Blend(Color.FromArgb(186, 198, 222), Color.White, _hoverAnim);

            if (_active)
            {
                bg = Color.FromArgb(64, _accent1.R, _accent1.G, _accent1.B);
                border = _accent2;
                fg = Color.White;
            }
            if (_pressed)
                bg = Color.FromArgb(92, _accent1.R, _accent1.G, _accent1.B);

            using (var path = GdiHelper.CreateRoundedRect(rect, r))
            using (var br = new SolidBrush(bg))
            using (var pen = new Pen(border, _active ? 1.4f : 1.0f))
            {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }

            using (var fgBr = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(Text, _active ? _fontBold : _fontNormal, fgBr, rect, sf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fontNormal.Dispose();
                _fontBold.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class RoundedPathBoxPanel : Control
    {
        private bool _focused;
        private bool _hasError;
        private Color _accent = Color.FromArgb(56, 189, 248);

        public RoundedPathBoxPanel()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        public void SetFocused(bool focused) { _focused = focused; Invalidate(); }
        public void SetError(bool hasError) { _hasError = hasError; Invalidate(); }
        public void SetAccent(Color accent) { _accent = accent; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            Color borderCol = _hasError
                ? Color.FromArgb(255, 92, 122)
                : (_focused ? _accent : Color.FromArgb(46, 56, 78));

            using (var path = GdiHelper.CreateRoundedRect(rect, 10f))
            using (var br = new SolidBrush(Color.FromArgb(22, 27, 38)))
            using (var pen = new Pen(borderCol, (_focused || _hasError) ? 1.5f : 1.0f))
            {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }

            // Crisp custom vector Folder Icon on left side (x=11..25)
            Color iconCol = _hasError
                ? Color.FromArgb(255, 92, 122)
                : (_focused ? _accent : Color.FromArgb(148, 163, 184));
            float ix = 11f;
            float iy = (Height - 13f) * 0.5f;
            using (var folderPath = new GraphicsPath())
            {
                folderPath.AddLines(new PointF[]
                {
                    new PointF(ix, iy + 2f),
                    new PointF(ix, iy + 12f),
                    new PointF(ix + 14.5f, iy + 12f),
                    new PointF(ix + 14.5f, iy + 3.2f),
                    new PointF(ix + 7.2f, iy + 3.2f),
                    new PointF(ix + 5.6f, iy + 1.2f),
                    new PointF(ix + 1.2f, iy + 1.2f)
                });
                folderPath.CloseFigure();
                using (var iconBr = new SolidBrush(Color.FromArgb(55, iconCol.R, iconCol.G, iconCol.B)))
                using (var iconPen = new Pen(iconCol, 1.3f))
                {
                    g.FillPath(iconBr, folderPath);
                    g.DrawPath(iconPen, folderPath);
                }
            }
        }
    }

    internal sealed class ThemeCardTile : Control
    {
        public readonly SetupThemeDef ThemeDef;
        private bool _selected;
        private bool _hover;
        private float _hoverAnim;
        private readonly Font _fontNormal;
        private readonly Font _fontBold;

        public bool Selected
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public ThemeCardTile(SetupThemeDef def)
        {
            ThemeDef = def;
            _fontNormal = GdiHelper.CreateFont(8.0f, FontStyle.Regular);
            _fontBold = GdiHelper.CreateFont(8.0f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        public void StepAnimation()
        {
            float target = _hover ? 1f : 0f;
            float diff = target - _hoverAnim;
            if (Math.Abs(diff) > 0.01f)
            {
                _hoverAnim += diff * 0.22f;
                Invalidate();
            }
            else if (_hoverAnim != target)
            {
                _hoverAnim = target;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Smooth 1.0 -> 1.05 hover scale expansion without clipping control bounds
            float inset = 3.0f - _hoverAnim * 2.0f;
            var rect = new RectangleF(inset, inset, Width - inset * 2f, Height - inset * 2f);

            float glowStrength = _selected ? 1.0f : _hoverAnim * 0.72f;
            if (glowStrength > 0.04f)
            {
                using (var glowPath = GdiHelper.CreateRoundedRect(new RectangleF(rect.X - 1f, rect.Y - 1f, rect.Width + 2f, rect.Height + 2f), 10.5f))
                using (var glowPen = new Pen(Color.FromArgb((int)(100 * glowStrength), ThemeDef.Accent2), 2.6f))
                    g.DrawPath(glowPen, glowPath);
            }

            using (var clipPath = GdiHelper.CreateRoundedRect(rect, 9f))
            {
                var prevClip = g.Clip;
                g.SetClip(clipPath);

                using (var grad = new LinearGradientBrush(rect, ThemeDef.BgTop, ThemeDef.BgBottom, 45f))
                    g.FillRectangle(grad, rect);

                using (var meshPath = new GraphicsPath())
                {
                    var orbRect = new RectangleF(rect.X - 10, rect.Y - 12, rect.Width * 0.9f, rect.Height * 0.9f);
                    meshPath.AddEllipse(orbRect);
                    using (var pgb = new PathGradientBrush(meshPath))
                    {
                        pgb.CenterColor = Color.FromArgb(135, ThemeDef.Accent1);
                        pgb.SurroundColors = new Color[] { Color.FromArgb(0, ThemeDef.Accent1) };
                        g.FillEllipse(pgb, orbRect);
                    }
                }
                using (var dotBr = new SolidBrush(Color.FromArgb(200, ThemeDef.Accent2)))
                    g.FillEllipse(dotBr, rect.X + rect.Width - 22, rect.Y + 8, 10, 10);

                using (var scrim = new LinearGradientBrush(
                    new PointF(0, rect.Y + rect.Height * 0.34f),
                    new PointF(0, rect.Bottom),
                    Color.FromArgb(0, 10, 14, 22),
                    Color.FromArgb(232, 10, 14, 22)))
                {
                    scrim.WrapMode = WrapMode.TileFlipXY;
                    g.FillRectangle(scrim, rect.X, rect.Y + rect.Height * 0.35f, rect.Width, rect.Height * 0.65f);
                }

                if (_hoverAnim > 0.02f && !_selected)
                {
                    using (var hBr = new SolidBrush(Color.FromArgb((int)(28 * _hoverAnim), 255, 255, 255)))
                        g.FillRectangle(hBr, rect);
                }

                g.Clip = prevClip;

                Color borderCol = _selected
                    ? ThemeDef.Accent2
                    : GdiHelper.Blend(Color.FromArgb(52, 255, 255, 255), Color.FromArgb(190, ThemeDef.Accent2.R, ThemeDef.Accent2.G, ThemeDef.Accent2.B), _hoverAnim);

                using (var borderPen = new Pen(borderCol, _selected ? 2.0f : (1.0f + _hoverAnim * 0.5f)))
                    g.DrawPath(borderPen, clipPath);
            }

            using (var br = new SolidBrush(_selected || _hoverAnim > 0.5f ? Color.White : Color.FromArgb(226, 232, 240)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Far })
                g.DrawString(ThemeDef.ShortName, _selected ? _fontBold : _fontNormal, br, new RectangleF(rect.X + 2, rect.Y, rect.Width - 4, rect.Height - 4), sf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _fontNormal.Dispose();
                _fontBold.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal sealed class ToggleSwitchRow : Control
    {
        private bool _checked;
        private bool _hover;
        private float _knobPos;
        private float _knobVel;
        private Color _accent1 = Color.FromArgb(56, 189, 248);
        private Color _accent2 = Color.FromArgb(165, 243, 252);
        private readonly Font _font;

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set
            {
                if (_checked == value) return;
                _checked = value;
                Invalidate();
                if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty);
            }
        }

        public ToggleSwitchRow(string label, bool initial)
        {
            Text = label;
            _checked = initial;
            _knobPos = initial ? 1.0f : 0.0f;
            _font = GdiHelper.CreateFont(9.0f, FontStyle.Regular);
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        public void SetAccent(Color a1, Color a2)
        {
            _accent1 = a1;
            _accent2 = a2;
            Invalidate();
        }

        public void StepAnimation()
        {
            float target = _checked ? 1.0f : 0.0f;
            float diff = target - _knobPos;
            if (Math.Abs(diff) > 0.004f || Math.Abs(_knobVel) > 0.004f)
            {
                _knobVel += diff * 0.26f;
                _knobVel *= 0.66f;
                _knobPos += _knobVel;
                if (_knobPos < -0.08f) _knobPos = -0.08f;
                if (_knobPos > 1.08f) _knobPos = 1.08f;
                Invalidate();
            }
            else if (_knobPos != target)
            {
                _knobPos = target;
                _knobVel = 0f;
                Invalidate();
            }
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Checked = !Checked; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            if (_hover)
            {
                using (var bgPath = GdiHelper.CreateRoundedRect(new RectangleF(0, 0, Width - 1, Height - 1), 8f))
                using (var bgBr = new SolidBrush(Color.FromArgb(18, 255, 255, 255)))
                    g.FillPath(bgBr, bgPath);
            }

            var trackRect = new RectangleF(4f, (Height - 20f) * 0.5f, 38f, 20f);
            float blendT = Math.Max(0f, Math.Min(1f, _knobPos));

            using (var trackPath = GdiHelper.CreateRoundedRect(trackRect, 10f))
            {
                if (blendT > 0.04f)
                {
                    var c1 = GdiHelper.Blend(Color.FromArgb(32, 39, 58), _accent1, blendT);
                    var c2 = GdiHelper.Blend(Color.FromArgb(32, 39, 58), _accent2, blendT);
                    using (var grad = new LinearGradientBrush(trackRect, c1, c2, 0f))
                        g.FillPath(grad, trackPath);
                }
                else
                {
                    using (var offBr = new SolidBrush(Color.FromArgb(32, 39, 58)))
                        g.FillPath(offBr, trackPath);
                }

                using (var borderPen = new Pen(Color.FromArgb(_checked ? 145 : 52, 255, 255, 255), 1f))
                    g.DrawPath(borderPen, trackPath);
            }

            float knobX = trackRect.X + 3f + _knobPos * 18f;
            float knobY = trackRect.Y + 3f;
            using (var knobBr = new SolidBrush(Color.White))
                g.FillEllipse(knobBr, knobX, knobY, 14f, 14f);

            using (var txtBr = new SolidBrush(_checked ? Color.FromArgb(226, 232, 240) : Color.FromArgb(148, 163, 184)))
            using (var sf = new StringFormat { LineAlignment = StringAlignment.Center })
                g.DrawString(Text, _font, txtBr, new RectangleF(50f, 0, Width - 52f, Height), sf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class ModernProgressBar : Control
    {
        private float _targetValue;
        private float _displayValue;
        private Color _accent1 = Color.FromArgb(56, 189, 248);
        private Color _accent2 = Color.FromArgb(165, 243, 252);

        public float Value
        {
            get { return _targetValue; }
            set { _targetValue = Math.Max(0f, Math.Min(100f, value)); }
        }

        public ModernProgressBar()
        {
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        public void SetAccent(Color a1, Color a2)
        {
            _accent1 = a1;
            _accent2 = a2;
            Invalidate();
        }

        public void StepAnimation()
        {
            float diff = _targetValue - _displayValue;
            if (Math.Abs(diff) > 0.25f)
            {
                _displayValue += diff * 0.22f;
                Invalidate();
            }
            else if (_displayValue != _targetValue)
            {
                _displayValue = _targetValue;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var trackRect = new RectangleF(0, 0, Width, Height);
            using (var trackPath = GdiHelper.CreateRoundedRect(trackRect, Height * 0.5f))
            using (var trackBr = new SolidBrush(Color.FromArgb(28, 34, 52)))
                g.FillPath(trackBr, trackPath);

            if (_displayValue > 0.5f)
            {
                float fillW = Math.Max(Height, Width * (_displayValue / 100f));
                var fillRect = new RectangleF(0, 0, fillW, Height);
                using (var fillPath = GdiHelper.CreateRoundedRect(fillRect, Height * 0.5f))
                using (var grad = new LinearGradientBrush(fillRect, _accent1, _accent2, 0f))
                    g.FillPath(grad, fillPath);
            }
        }
    }

    internal sealed class NeonActionButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private bool _isSuccess;
        private float _time;
        private float _sheenPos = -0.5f;
        private bool _sheenActive;
        private Color _accent1 = Color.FromArgb(56, 189, 248);
        private Color _accent2 = Color.FromArgb(165, 243, 252);
        private readonly Font _font;

        public NeonActionButton(string text)
        {
            Text = text;
            _font = GdiHelper.CreateFont(11.2f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(
                ControlStyles.UserPaint |
                ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.SupportsTransparentBackColor,
                true);
            BackColor = Color.Transparent;
        }

        public void SetAccent(Color a1, Color a2)
        {
            _accent1 = a1;
            _accent2 = a2;
            Invalidate();
        }

        public void SetSuccessState(bool success, string text)
        {
            _isSuccess = success;
            Text = text;
            Invalidate();
        }

        public void StepAnimation(float dt)
        {
            _time += dt;
            if (_sheenActive)
            {
                _sheenPos += dt * 1.9f;
                if (_sheenPos > 1.5f) _sheenActive = false;
            }
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hover = true;
            _sheenPos = -0.4f;
            _sheenActive = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color c1 = _isSuccess ? Color.FromArgb(52, 211, 153) : _accent1;
            Color c2 = _isSuccess ? Color.FromArgb(16, 185, 129) : _accent2;

            float pulse = 0.55f + 0.45f * (float)Math.Sin(_time * 2.8);
            float glowScale = _hover ? 1.25f : (0.48f + 0.35f * pulse);

            if (!Enabled)
            {
                c1 = Color.FromArgb(90, c1.R, c1.G, c1.B);
                c2 = Color.FromArgb(90, c2.R, c2.G, c2.B);
                glowScale = 0f;
            }
            else if (_pressed)
            {
                c1 = GdiHelper.Blend(c1, Color.Black, 0.18f);
                c2 = GdiHelper.Blend(c2, Color.Black, 0.18f);
                glowScale = 0.4f;
            }

            if (glowScale > 0.05f)
            {
                for (int i = 3; i >= 1; i--)
                {
                    var glowRect = new RectangleF(4 - i, 4 - i, Width - 8 + i * 2, Height - 8 + i * 2);
                    int alpha = Math.Min(110, (int)(20 * (4 - i) * glowScale));
                    using (var gp = GdiHelper.CreateRoundedRect(glowRect, 12f + i))
                    using (var pen = new Pen(Color.FromArgb(alpha, c1.R, c1.G, c1.B), 2.5f))
                        g.DrawPath(pen, gp);
                }
            }

            var btnRect = new RectangleF(4f, 4f, Width - 8f, Height - 8f);
            using (var path = GdiHelper.CreateRoundedRect(btnRect, 12f))
            {
                using (var grad = new LinearGradientBrush(btnRect, c1, c2, 0f))
                    g.FillPath(grad, path);

                if (_sheenActive)
                {
                    var prevClip = g.Clip;
                    g.SetClip(path);
                    float cx = btnRect.X + _sheenPos * btnRect.Width;
                    var sheenRect = new RectangleF(cx - 55f, btnRect.Y, 110f, btnRect.Height);
                    using (var sheenBr = new LinearGradientBrush(sheenRect, Color.FromArgb(0, 255, 255, 255), Color.FromArgb(0, 255, 255, 255), 20f))
                    {
                        var cb = new ColorBlend();
                        cb.Positions = new float[] { 0f, 0.5f, 1f };
                        cb.Colors = new Color[]
                        {
                            Color.FromArgb(0, 255, 255, 255),
                            Color.FromArgb(80, 255, 255, 255),
                            Color.FromArgb(0, 255, 255, 255)
                        };
                        sheenBr.InterpolationColors = cb;
                        g.FillRectangle(sheenBr, sheenRect);
                    }
                    g.Clip = prevClip;
                }
            }

            bool darkText = GdiHelper.IsBrightColor(GdiHelper.Blend(c1, c2, 0.5f));
            Color fg = Enabled ? (darkText ? Color.FromArgb(10, 14, 24) : Color.White) : Color.FromArgb(190, 200, 220);

            using (var br = new SolidBrush(fg))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(Text, _font, br, btnRect, sf);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class SetupForm : Form
    {
        private sealed class StaggerTarget
        {
            public Control Ctrl;
            public int TargetY;
            public float DelaySeconds;
        }

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly SetupThemeDef[] _themes = new SetupThemeDef[]
        {
            new SetupThemeDef("Winter", "Зима", "Зима • Снежная тайга", null, "#38BDF8", "#A5F3FC", "#081326", "#132844", ParticleKind.Snow),
            new SetupThemeDef("Spring", "Весна", "Весна • Вишнёвая роща", null, "#F472B6", "#6EE7B7", "#101F1C", "#29172C", ParticleKind.Petal),
            new SetupThemeDef("Summer", "Лето", "Лето • Закатный берег", null, "#22D3EE", "#FDE047", "#091E29", "#281D16", ParticleKind.Firefly),
            new SetupThemeDef("Autumn", "Осень", "Осень • Золотая тайга", null, "#F97316", "#FBBF24", "#1B0F0A", "#321912", ParticleKind.Petal),
            new SetupThemeDef("Campfire", "Костёр", "Уют • Костёр в тайге", null, "#FB923C", "#FDE68A", "#14111A", "#241816", ParticleKind.Ember),
            new SetupThemeDef("Space", "Сияние", "Ночь • Полярное сияние", null, "#7B5CFF", "#38E1FF", "#0B0E1A", "#151A2E", ParticleKind.Firefly),
            new SetupThemeDef("EndCity", "Энд", "Энд • Острова Края", null, "#A855F7", "#F0ABFC", "#11091F", "#201136", ParticleKind.Firefly),
            new SetupThemeDef("Nether", "Незер", "Незер • Багровый лес", null, "#FF5C7A", "#FB923C", "#1A0A0E", "#2B1117", ParticleKind.Ember),
            new SetupThemeDef("DeepDark", "Deep Dark", "Deep Dark • Древний город", null, "#06B6D4", "#2DD4BF", "#050D12", "#091C24", ParticleKind.Firefly),
            new SetupThemeDef("LushCaves", "Пещеры", "Пещеры • Светящиеся ягоды", null, "#4ADE80", "#FBBF24", "#0E1912", "#1E2414", ParticleKind.Firefly),
            new SetupThemeDef("Emerald", "Изумруд", "Изумруд • Тёмный неон", null, "#10B981", "#6EE7B7", "#071310", "#0D211B", ParticleKind.Firefly),
            new SetupThemeDef("MinimalOled", "OLED", "OLED • Чистый минимал", null, "#F64B00", "#FF8A3D", "#090A0E", "#101218", ParticleKind.Ember)
        };

        private SetupThemeDef _activeTheme;
        private readonly BiomeHeroPanel _heroPanel;
        private readonly RoundedPathBoxPanel _pathPanel;
        private readonly TextBox _pathBox;
        private readonly PillButton _btnBrowse;
        private readonly PillButton[] _presetChips;
        private readonly string[] _presetPaths;
        private readonly ThemeCardTile[] _themeTiles;
        private readonly ToggleSwitchRow _swMods;
        private readonly ToggleSwitchRow _swDesktop;
        private readonly ToggleSwitchRow _swStartMenu;
        private readonly ToggleSwitchRow _swLaunchNow;
        private readonly Label _lblStatus;
        private readonly ModernProgressBar _progressBar;
        private readonly NeonActionButton _btnInstall;

        private readonly Timer _frameTimer;
        private readonly List<StaggerTarget> _staggerTargets = new List<StaggerTarget>();
        private DateTime _lastTickUtc = DateTime.UtcNow;
        private float _entranceElapsed;
        private bool _entranceDone;

        public SetupForm()
        {
            _activeTheme = _themes[0];

            Text = "DL Launcher — Установка";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(860, 540);
            BackColor = Color.FromArgb(15, 17, 23);
            ForeColor = Color.FromArgb(226, 232, 240);
            DoubleBuffered = true;
            Opacity = 0.0;

            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            var logoImg = GdiHelper.LoadEmbeddedImage("dl-logo.png");

            // 1. Left Hero Panel (300px)
            _heroPanel = new BiomeHeroPanel(_activeTheme, logoImg)
            {
                Location = new Point(0, 0),
                Size = new Size(300, 540)
            };
            _heroPanel.DragMouseDown += (s, e) => BeginWindowDrag(e);
            Controls.Add(_heroPanel);

            int rx = 332;
            int rw = 496;

            // Caption Controls
            var btnMin = new CaptionIconButton("—", false) { Location = new Point(Width - 82, 16), Size = new Size(30, 30) };
            btnMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            var btnClose = new CaptionIconButton("✕", true) { Location = new Point(Width - 46, 16), Size = new Size(30, 30) };
            btnClose.Click += (s, e) => Close();
            Controls.Add(btnMin);
            Controls.Add(btnClose);

            // Header Title & Subtitle
            var lblHeader = new Label
            {
                Text = "Установка",
                Font = GdiHelper.CreateFont(19.5f, FontStyle.Bold),
                ForeColor = Color.FromArgb(226, 232, 240),
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(rx - 2, 18)
            };
            var lblSub = new Label
            {
                Text = "Лаунчер, встроенный скин-сервер и папка mods в одном корне",
                Font = GdiHelper.CreateFont(9.2f, FontStyle.Regular),
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(rx, 52)
            };
            lblHeader.MouseDown += (s, e) => BeginWindowDrag(e);
            lblSub.MouseDown += (s, e) => BeginWindowDrag(e);
            Controls.Add(lblHeader);
            Controls.Add(lblSub);
            RegisterStagger(lblHeader, 0.00f);
            RegisterStagger(lblSub, 0.03f);

            // SECTION 1: Install Folder
            var lblDirSec = CreateSectionLabel("ПАПКА УСТАНОВКИ", rx, 88);
            Controls.Add(lblDirSec);
            RegisterStagger(lblDirSec, 0.06f);

            var cGames = @"C:\Games\DLLauncher";
            bool hasD = Directory.Exists(@"D:\");
            var altPath = hasD
                ? @"D:\Games\DLLauncher"
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DLLauncher");
            var appDataPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher");

            _pathPanel = new RoundedPathBoxPanel { Location = new Point(rx, 108), Size = new Size(406, 36) };
            _pathBox = new TextBox
            {
                Text = cGames,
                BorderStyle = BorderStyle.None,
                BackColor = Color.FromArgb(22, 27, 38),
                ForeColor = Color.FromArgb(226, 232, 240),
                Font = GdiHelper.CreateFont(9.8f, FontStyle.Regular),
                Location = new Point(34, 8),
                Width = 360
            };
            _pathBox.GotFocus += (s, e) => { _pathPanel.SetError(false); _pathPanel.SetFocused(true); };
            _pathBox.LostFocus += (s, e) => _pathPanel.SetFocused(false);
            _pathBox.TextChanged += (s, e) => { _pathPanel.SetError(false); SyncActivePresetChip(); };
            _pathPanel.Controls.Add(_pathBox);
            Controls.Add(_pathPanel);
            RegisterStagger(_pathPanel, 0.08f);

            _btnBrowse = new PillButton("Обзор...") { Location = new Point(rx + 414, 108), Size = new Size(82, 36), CornerRadius = 10f };
            _btnBrowse.Click += (s, e) =>
            {
                using (var fbd = new FolderBrowserDialog { SelectedPath = _pathBox.Text })
                {
                    if (fbd.ShowDialog(this) == DialogResult.OK)
                    {
                        var picked = fbd.SelectedPath;
                        if (!picked.EndsWith("DLLauncher", StringComparison.OrdinalIgnoreCase))
                            picked = Path.Combine(picked, "DLLauncher");
                        _pathBox.Text = picked;
                    }
                }
            };
            Controls.Add(_btnBrowse);
            RegisterStagger(_btnBrowse, 0.08f);

            _presetPaths = new string[] { cGames, altPath, appDataPath };
            _presetChips = new PillButton[]
            {
                new PillButton(@"C:\Games") { Location = new Point(rx, 151), Size = new Size(106, 26), CornerRadius = 999f },
                new PillButton(hasD ? @"D:\Games" : "Рабочий стол") { Location = new Point(rx + 114, 151), Size = new Size(122, 26), CornerRadius = 999f },
                new PillButton("AppData") { Location = new Point(rx + 244, 151), Size = new Size(106, 26), CornerRadius = 999f }
            };
            for (int i = 0; i < _presetChips.Length; i++)
            {
                int idx = i;
                _presetChips[i].Click += (s, e) => _pathBox.Text = _presetPaths[idx];
                Controls.Add(_presetChips[i]);
                RegisterStagger(_presetChips[i], 0.11f);
            }

            // SECTION 2: 12 Seasonal & Biome Theme Cards (6 x 2 grid)
            var lblThemeSec = CreateSectionLabel("ТЕМА ОФОРМЛЕНИЯ", rx, 190);
            Controls.Add(lblThemeSec);
            RegisterStagger(lblThemeSec, 0.14f);

            _themeTiles = new ThemeCardTile[_themes.Length];
            int tileW = 78;
            int tileH = 52;
            int gap = 5;
            for (int i = 0; i < _themes.Length; i++)
            {
                int col = i % 6;
                int row = i / 6;
                var tile = new ThemeCardTile(_themes[i])
                {
                    Location = new Point(rx + col * (tileW + gap), 210 + row * (tileH + 6)),
                    Size = new Size(tileW, tileH),
                    Selected = (i == 0)
                };
                tile.Click += (s, e) => SelectTheme(((ThemeCardTile)s).ThemeDef);
                _themeTiles[i] = tile;
                Controls.Add(tile);
                RegisterStagger(tile, 0.16f + row * 0.04f);
            }

            // SECTION 3: 4 Spring-Physics Toggle Switches (2 x 2 grid)
            var lblOptSec = CreateSectionLabel("ПАРАМЕТРЫ", rx, 332);
            Controls.Add(lblOptSec);
            RegisterStagger(lblOptSec, 0.22f);

            _swMods = new ToggleSwitchRow("Папки mods и resourcepacks", true) { Location = new Point(rx, 352), Size = new Size(242, 28) };
            _swDesktop = new ToggleSwitchRow("Ярлык на рабочем столе", true) { Location = new Point(rx + 252, 352), Size = new Size(242, 28) };
            _swStartMenu = new ToggleSwitchRow("Добавить в меню «Пуск»", true) { Location = new Point(rx, 384), Size = new Size(242, 28) };
            _swLaunchNow = new ToggleSwitchRow("Запустить после установки", true) { Location = new Point(rx + 252, 384), Size = new Size(242, 28) };
            Controls.Add(_swMods);
            Controls.Add(_swDesktop);
            Controls.Add(_swStartMenu);
            Controls.Add(_swLaunchNow);
            RegisterStagger(_swMods, 0.24f);
            RegisterStagger(_swDesktop, 0.24f);
            RegisterStagger(_swStartMenu, 0.27f);
            RegisterStagger(_swLaunchNow, 0.27f);

            // SECTION 4: Bottom Progress + Pulsing Neon Action Button
            _lblStatus = new Label
            {
                Text = "~22 МБ • Low-End режим, Java 8/17/21 и скин-сервер встроены",
                Font = GdiHelper.CreateFont(8.8f, FontStyle.Regular),
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.Transparent,
                AutoSize = false,
                Size = new Size(rw, 20),
                Location = new Point(rx, 428)
            };
            Controls.Add(_lblStatus);
            RegisterStagger(_lblStatus, 0.30f);

            _progressBar = new ModernProgressBar
            {
                Location = new Point(rx, 452),
                Size = new Size(rw, 6),
                Value = 0f,
                Visible = false
            };
            Controls.Add(_progressBar);

            _btnInstall = new NeonActionButton("Установить DL Launcher")
            {
                Location = new Point(rx - 4, 464),
                Size = new Size(rw + 8, 54)
            };
            _btnInstall.Click += async (s, e) => await InstallAsync();
            Controls.Add(_btnInstall);
            RegisterStagger(_btnInstall, 0.32f);

            SyncActivePresetChip();
            ApplyThemeToControls();

            _frameTimer = new Timer { Interval = 16 };
            _frameTimer.Tick += OnFrameTick;
            _frameTimer.Start();
        }

        private void RegisterStagger(Control ctrl, float delay)
        {
            _staggerTargets.Add(new StaggerTarget
            {
                Ctrl = ctrl,
                TargetY = ctrl.Top,
                DelaySeconds = delay
            });
            ctrl.Top += 18;
        }

        public void CompleteEntranceForCapture()
        {
            _entranceElapsed = 1.0f;
            _entranceDone = true;
            Opacity = 1.0;
            for (int i = 0; i < _staggerTargets.Count; i++)
                _staggerTargets[i].Ctrl.Top = _staggerTargets[i].TargetY;
        }

        private void OnFrameTick(object sender, EventArgs e)
        {
            var now = DateTime.UtcNow;
            float dt = (float)(now - _lastTickUtc).TotalSeconds;
            _lastTickUtc = now;
            if (dt < 0.001f) dt = 0.016f;
            if (dt > 0.06f) dt = 0.06f;

            if (!_entranceDone)
            {
                _entranceElapsed += dt;
                double op = Math.Min(1.0, _entranceElapsed / 0.22);
                if (Opacity != op) Opacity = op;

                bool allSettled = true;
                for (int i = 0; i < _staggerTargets.Count; i++)
                {
                    var st = _staggerTargets[i];
                    float localT = (_entranceElapsed - st.DelaySeconds) / 0.36f;
                    if (localT < 0f) localT = 0f;
                    if (localT > 1f) localT = 1f;
                    else allSettled = false;

                    float easeOut = 1f - (1f - localT) * (1f - localT) * (1f - localT);
                    int nextY = st.TargetY + (int)Math.Round((1f - easeOut) * 18f);
                    if (st.Ctrl.Top != nextY) st.Ctrl.Top = nextY;
                }

                if (allSettled && _entranceElapsed >= 0.72f)
                {
                    _entranceDone = true;
                    Opacity = 1.0;
                }
            }

            var mouseForm = PointToClient(Cursor.Position);
            bool insideForm = ClientRectangle.Contains(mouseForm);
            _heroPanel.StepAnimation(dt, mouseForm, insideForm);

            for (int i = 0; i < _themeTiles.Length; i++)
                _themeTiles[i].StepAnimation();
            for (int i = 0; i < _presetChips.Length; i++)
                _presetChips[i].StepAnimation();
            _btnBrowse.StepAnimation();
            _swMods.StepAnimation();
            _swDesktop.StepAnimation();
            _swStartMenu.StepAnimation();
            _swLaunchNow.StepAnimation();
            _progressBar.StepAnimation();
            _btnInstall.StepAnimation(dt);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyRoundedWindowRegion();
            try
            {
                int pref = 2;
                DwmSetWindowAttribute(Handle, 33, ref pref, 4);
            }
            catch { }
        }

        private void ApplyRoundedWindowRegion()
        {
            using (var path = GdiHelper.CreateRoundedRect(new RectangleF(0, 0, Width, Height), 18f))
                Region = new Region(path);
        }

        private void BeginWindowDrag(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1, 2, 0);
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            BeginWindowDrag(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var rightRect = new RectangleF(300, 0, Width - 300, Height);
            using (var bg = new LinearGradientBrush(
                rightRect,
                Color.FromArgb(15, 17, 23),
                Color.FromArgb(21, 28, 44),
                135f))
            {
                g.FillRectangle(bg, rightRect);
            }

            using (var cornerGlow = new SolidBrush(Color.FromArgb(18, _activeTheme.Accent1.R, _activeTheme.Accent1.G, _activeTheme.Accent1.B)))
                g.FillEllipse(cornerGlow, Width - 220, -100, 320, 320);

            g.FillRectangle(GdiHelper.GetNoiseBrush(), rightRect);

            using (var borderPath = GdiHelper.CreateRoundedRect(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), 18f))
            using (var pen = new Pen(Color.FromArgb(110, _activeTheme.Accent1.R, _activeTheme.Accent1.G, _activeTheme.Accent1.B), 1.4f))
                g.DrawPath(pen, borderPath);
        }

        private Label CreateSectionLabel(string text, int x, int y)
        {
            var lbl = new Label
            {
                Text = text,
                Font = GdiHelper.CreateFont(8.2f, FontStyle.Bold),
                ForeColor = Color.FromArgb(148, 163, 184),
                BackColor = Color.Transparent,
                AutoSize = true,
                Location = new Point(x, y)
            };
            lbl.MouseDown += (s, e) => BeginWindowDrag(e);
            return lbl;
        }

        private void SelectTheme(SetupThemeDef def)
        {
            _activeTheme = def;
            for (int i = 0; i < _themeTiles.Length; i++)
                _themeTiles[i].Selected = (_themeTiles[i].ThemeDef == def);

            _heroPanel.SetTheme(def);
            ApplyThemeToControls();
            Invalidate();
        }

        private void ApplyThemeToControls()
        {
            var a1 = _activeTheme.Accent1;
            var a2 = _activeTheme.Accent2;

            _pathPanel.SetAccent(a1);
            _btnBrowse.SetAccent(a1, a2);
            for (int i = 0; i < _presetChips.Length; i++)
                _presetChips[i].SetAccent(a1, a2);

            _swMods.SetAccent(a1, a2);
            _swDesktop.SetAccent(a1, a2);
            _swStartMenu.SetAccent(a1, a2);
            _swLaunchNow.SetAccent(a1, a2);
            _progressBar.SetAccent(a1, a2);
            _btnInstall.SetAccent(a1, a2);
        }

        private void SyncActivePresetChip()
        {
            var current = _pathBox.Text.Trim().TrimEnd('\\');
            for (int i = 0; i < _presetChips.Length; i++)
            {
                var p = _presetPaths[i].TrimEnd('\\');
                _presetChips[i].Active = string.Equals(current, p, StringComparison.OrdinalIgnoreCase);
            }
        }

        private static bool TryValidateInstallPath(string raw, out string fullPath, out string error)
        {
            fullPath = null;
            error = null;
            if (string.IsNullOrWhiteSpace(raw))
            {
                error = "Укажите папку установки (например, C:\\Games\\DLLauncher).";
                return false;
            }

            if (raw.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
            {
                error = "Путь содержит недопустимые символы.";
                return false;
            }

            try
            {
                if (!Path.IsPathRooted(raw))
                {
                    error = "Укажите полный путь с буквой диска (например, C:\\Games\\DLLauncher).";
                    return false;
                }

                fullPath = Path.GetFullPath(raw);
                var root = Path.GetPathRoot(fullPath);
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root))
                {
                    error = "Указанный диск «" + root + "» не найден на компьютере.";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = "Некорректный путь: " + ex.Message;
                return false;
            }
        }

        private async Task InstallAsync()
        {
            var rawDir = _pathBox.Text.Trim();
            if (string.IsNullOrWhiteSpace(rawDir))
                rawDir = @"C:\Games\DLLauncher";

            string targetDir;
            string validationError;
            if (!TryValidateInstallPath(rawDir, out targetDir, out validationError))
            {
                _pathPanel.SetError(true);
                _lblStatus.ForeColor = Color.FromArgb(255, 92, 122);
                _lblStatus.Text = validationError;
                return;
            }

            _pathPanel.SetError(false);
            _btnInstall.Enabled = false;
            _btnInstall.SetSuccessState(false, "Установка…");
            _progressBar.Visible = true;
            _progressBar.Value = 12f;

            var selectedTheme = _activeTheme.Key;
            var createRootFolders = _swMods.Checked;

            try
            {
                _lblStatus.ForeColor = Color.FromArgb(165, 243, 252);
                _lblStatus.Text = "Подготовка целевой папки...";

                foreach (var p in Process.GetProcessesByName("DLLauncher"))
                {
                    try { p.Kill(); p.WaitForExit(1500); } catch { }
                }

                Directory.CreateDirectory(targetDir);
                if (createRootFolders)
                {
                    Directory.CreateDirectory(Path.Combine(targetDir, "mods"));
                    Directory.CreateDirectory(Path.Combine(targetDir, "resourcepacks"));
                    Directory.CreateDirectory(Path.Combine(targetDir, "shaderpacks"));
                    Directory.CreateDirectory(Path.Combine(targetDir, "saves"));
                }

                var targetExe = Path.Combine(targetDir, "DLLauncher.exe");

                _lblStatus.Text = "Распаковка DL Launcher и настройка выбранной темы...";
                _progressBar.Value = 45f;

                await Task.Run(() =>
                {
                    var asm = Assembly.GetExecutingAssembly();
                    var gzRes = asm.GetManifestResourceStream("DLLauncher.exe.gz");
                    if (gzRes != null)
                    {
                        using (gzRes)
                        using (var gz = new GZipStream(gzRes, CompressionMode.Decompress))
                        using (var fs = File.Create(targetExe))
                        {
                            gz.CopyTo(fs);
                        }
                    }
                    else
                    {
                        using (var res = asm.GetManifestResourceStream("DLLauncher.exe"))
                        {
                            if (res == null)
                                throw new InvalidOperationException("Встроенный пакет DLLauncher.exe не найден.");

                            using (var fs = File.Create(targetExe))
                                res.CopyTo(fs);
                        }
                    }

                    ApplySelectedThemeAndRootConfig(targetDir, selectedTheme);

                    var selfPath = Assembly.GetExecutingAssembly().Location;
                    var uninstallExe = Path.Combine(targetDir, "Uninstall-DLLauncher.exe");
                    if (!string.Equals(selfPath, uninstallExe, StringComparison.OrdinalIgnoreCase))
                    {
                        try { File.Copy(selfPath, uninstallExe, true); } catch { }
                    }
                });

                _progressBar.Value = 82f;
                _lblStatus.Text = "Создание ярлыков и завершение настройки...";

                if (_swDesktop.Checked)
                {
                    var desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DL Launcher.lnk");
                    CreateShortcut(desktopLnk, targetExe, targetDir, "DL Launcher by dimaladno");
                }

                if (_swStartMenu.Checked)
                {
                    var startLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DL Launcher.lnk");
                    CreateShortcut(startLnk, targetExe, targetDir, "DL Launcher by dimaladno");
                }

                RegisterUninstaller(targetDir, targetExe);

                _progressBar.Value = 100f;
                _lblStatus.ForeColor = Color.FromArgb(52, 211, 153);
                _lblStatus.Text = "Готово! DL Launcher успешно установлен.";
                _btnInstall.SetSuccessState(true, "Готово ✓");

                if (_swLaunchNow.Checked)
                {
                    Process.Start(new ProcessStartInfo { FileName = targetExe, WorkingDirectory = targetDir, UseShellExecute = true });
                }

                await Task.Delay(700);
                Close();
            }
            catch (Exception ex)
            {
                _lblStatus.ForeColor = Color.FromArgb(255, 92, 122);
                _lblStatus.Text = "Ошибка: " + ex.Message;
                _btnInstall.SetSuccessState(false, "Повторить установку");
                _btnInstall.Enabled = true;
            }
        }

        private static void ApplySelectedThemeAndRootConfig(string targetDir, string themeKey)
        {
            try
            {
                var dataDir = Path.Combine(targetDir, "data");
                Directory.CreateDirectory(dataDir);
                var cfgPath = Path.Combine(dataDir, "config.json");
                var escapedDir = targetDir.Replace("\\", "\\\\").Replace("\"", "\\\"");

                if (!File.Exists(cfgPath))
                {
                    var initialJson =
                        "{\r\n" +
                        "  \"game\": {\r\n" +
                        "    \"gameDirectory\": \"" + escapedDir + "\"\r\n" +
                        "  },\r\n" +
                        "  \"appearance\": {\r\n" +
                        "    \"theme\": \"" + themeKey + "\"\r\n" +
                        "  }\r\n" +
                        "}\r\n";
                    File.WriteAllText(cfgPath, initialJson, Encoding.UTF8);
                }
                else
                {
                    var existing = File.ReadAllText(cfgPath, Encoding.UTF8);
                    var updated = Regex.Replace(existing, "\"theme\"\\s*:\\s*\"[^\"]+\"", "\"theme\": \"" + themeKey + "\"");
                    File.WriteAllText(cfgPath, updated, Encoding.UTF8);
                }
            }
            catch { }
        }

        private static void CreateShortcut(string shortcutPath, string targetExe, string workDir, string description)
        {
            try
            {
                var shellType = Type.GetTypeFromProgID("WScript.Shell");
                if (shellType == null) return;
                dynamic shell = Activator.CreateInstance(shellType);
                dynamic lnk = shell.CreateShortcut(shortcutPath);
                lnk.TargetPath = targetExe;
                lnk.WorkingDirectory = workDir;
                lnk.IconLocation = targetExe + ",0";
                lnk.Description = description;
                lnk.Save();
            }
            catch { }
        }

        private static void RegisterUninstaller(string installDir, string targetExe)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DLLauncher"))
                {
                    if (key == null) return;
                    key.SetValue("DisplayName", "DL Launcher");
                    key.SetValue("DisplayVersion", "1.2.0");
                    key.SetValue("Publisher", "dimaladno");
                    key.SetValue("DisplayIcon", targetExe);
                    key.SetValue("InstallLocation", installDir);
                    key.SetValue("UninstallString", "\"" + Path.Combine(installDir, "Uninstall-DLLauncher.exe") + "\" --uninstall");
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _frameTimer.Dispose();
            base.Dispose(disposing);
        }
    }
}
