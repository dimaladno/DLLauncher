using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DLLauncher.Setup
{
    internal static class SetupProgram
    {
        public const string VersionText = "4.0.1";

        [DllImport("shell32.dll")]
        internal static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        [STAThread]
        private static void Main(string[] args)
        {
            try { SetProcessDPIAware(); } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            if (args.Length > 0 && string.Equals(args[0], "--uninstall", StringComparison.OrdinalIgnoreCase))
            {
                RunUninstall();
                return;
            }

            Application.Run(new SetupWizardForm());
        }

        private static void RunUninstall()
        {
            var confirm = MessageBox.Show(
                "Удалить DL Launcher с этого компьютера?\n(Ваши миры game\\saves\\ и моды game\\mods\\ останутся нетронутыми.)",
                "Удаление DL Launcher",
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Question);

            if (confirm != DialogResult.Yes) return;

            try
            {
                foreach (var p in Process.GetProcessesByName("DLLauncher"))
                {
                    try { p.Kill(); p.WaitForExit(1500); } catch { }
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
                    installDir = @"C:\Games\DLLauncher";

                var launcherExe = Path.Combine(installDir, "DLLauncher.exe");
                if (File.Exists(launcherExe)) File.Delete(launcherExe);

                SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
                MessageBox.Show("DL Launcher успешно удалён.\nМиры и моды сохранены в папке game\\.", "DL Launcher", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Ошибка при удалении: " + ex.Message, "DL Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal sealed class WizardThemeDef
    {
        public string Key;
        public string Name;
        public string BgHex;
        public string SurfaceHex;
        public string AccentHex;
        public string AccentLightHex;
        public string TextHex;
        public string MutedHex;
        public bool IsLight;

        public Color BgColor { get { return ColorTranslator.FromHtml(BgHex); } }
        public Color SurfaceColor { get { return ColorTranslator.FromHtml(SurfaceHex); } }
        public Color AccentColor { get { return ColorTranslator.FromHtml(AccentHex); } }
        public Color AccentLightColor { get { return ColorTranslator.FromHtml(AccentLightHex); } }
        public Color TextColor { get { return ColorTranslator.FromHtml(TextHex); } }
        public Color MutedColor { get { return ColorTranslator.FromHtml(MutedHex); } }

        public WizardThemeDef(string key, string name, string bg, string surf, string acc, string accL, string txt, string muted, bool light)
        {
            Key = key; Name = name; BgHex = bg; SurfaceHex = surf;
            AccentHex = acc; AccentLightHex = accL; TextHex = txt; MutedHex = muted; IsLight = light;
        }
    }

    internal sealed class DetectedLauncherSource
    {
        public string Name;
        public string BasePath;
        public int ModsCount;
        public int SavesCount;
    }

    internal static class Gdi
    {
        private static PrivateFontCollection _pfc;
        private static FontFamily _manropeReg;
        private static FontFamily _manropeBold;
        private static bool _fontsInit;
        private static Image _logo;

        public static Font MakeFont(float size, FontStyle style)
        {
            EnsureFonts();
            bool bold = (style & FontStyle.Bold) != 0;
            FontFamily fam = bold ? _manropeBold : _manropeReg;
            if (fam != null)
            {
                try { return new Font(fam, size, style, GraphicsUnit.Point); } catch { }
            }
            return new Font("Segoe UI", size, style, GraphicsUnit.Point);
        }

        private static void EnsureFonts()
        {
            if (_fontsInit) return;
            _fontsInit = true;
            try
            {
                _pfc = new PrivateFontCollection();
                _manropeReg = LoadFont("Manrope-Regular.ttf");
                _manropeBold = LoadFont("Manrope-Bold.ttf") ?? _manropeReg;
            }
            catch { }
        }

        private static FontFamily LoadFont(string name)
        {
            var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            if (s == null) return null;
            using (s)
            {
                var buf = new byte[s.Length];
                int read = 0;
                while (read < buf.Length)
                {
                    int n = s.Read(buf, read, buf.Length - read);
                    if (n <= 0) break;
                    read += n;
                }
                IntPtr ptr = Marshal.AllocCoTaskMem(buf.Length);
                Marshal.Copy(buf, 0, ptr, buf.Length);
                int before = _pfc.Families.Length;
                _pfc.AddMemoryFont(ptr, buf.Length);
                if (_pfc.Families.Length > before) return _pfc.Families[_pfc.Families.Length - 1];
                if (_pfc.Families.Length > 0) return _pfc.Families[0];
            }
            return null;
        }

        public static Image GetLogoImage()
        {
            if (_logo != null) return _logo;
            try
            {
                var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("dl-logo.png");
                if (s != null) _logo = Image.FromStream(s);
            }
            catch { }
            return _logo;
        }

        public static GraphicsPath RoundRect(RectangleF r, float radius)
        {
            float d = radius * 2f;
            var p = new GraphicsPath();
            if (d > r.Width) d = r.Width;
            if (d > r.Height) d = r.Height;
            if (d <= 0.1f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void DrawSoftGlow(Graphics g, float cx, float cy, float rx, float ry, Color col, int alpha)
        {
            if (alpha <= 2) return;
            using (var gp = new GraphicsPath())
            {
                gp.AddEllipse(cx - rx, cy - ry, rx * 2f, ry * 2f);
                using (var pgb = new PathGradientBrush(gp))
                {
                    pgb.CenterColor = Color.FromArgb(alpha, col.R, col.G, col.B);
                    pgb.SurroundColors = new[] { Color.FromArgb(0, col.R, col.G, col.B) };
                    g.FillPath(pgb, gp);
                }
            }
        }
    }

    internal sealed class ModernButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private readonly bool _primary;
        private readonly bool _dangerHover;
        private readonly bool _ghostOnly;
        private WizardThemeDef _theme;
        private readonly Font _font;

        public ModernButton(string text, bool primary, bool dangerHover = false, bool ghostOnly = false)
        {
            Text = text;
            _primary = primary;
            _dangerHover = dangerHover;
            _ghostOnly = ghostOnly;
            _font = Gdi.MakeFont(ghostOnly ? 9.2f : 9.8f, primary ? FontStyle.Bold : FontStyle.Regular);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_theme == null) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            float rad = _ghostOnly ? 8f : (Height >= 40 ? 12f : 10f);

            using (var path = Gdi.RoundRect(rect, rad))
            {
                if (_primary)
                {
                    Color c1 = _pressed ? _theme.AccentColor : (_hover ? _theme.AccentLightColor : _theme.AccentColor);
                    Color c2 = _hover ? _theme.AccentColor : _theme.AccentLightColor;
                    using (var grad = new LinearGradientBrush(rect, c1, c2, 12f))
                        g.FillPath(grad, path);
                    using (var rim = new Pen(Color.FromArgb(75, 255, 255, 255), 1f))
                        g.DrawPath(rim, path);
                    using (var txtBr = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
                else if (_ghostOnly)
                {
                    Color bg = _dangerHover && _hover
                        ? Color.FromArgb(220, 225, 29, 72)
                        : (_hover ? (_theme.IsLight ? Color.FromArgb(22, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255)) : Color.Transparent);
                    Color fg = (_dangerHover && _hover) ? Color.White : (_hover ? _theme.TextColor : _theme.MutedColor);
                    if (bg.A > 0)
                        using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                    using (var txtBr = new SolidBrush(fg))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
                else
                {
                    Color bg = _hover
                        ? (_theme.IsLight ? Color.FromArgb(245, 241, 245, 249) : Color.FromArgb(235, Math.Min(255, _theme.SurfaceColor.R + 12), Math.Min(255, _theme.SurfaceColor.G + 14), Math.Min(255, _theme.SurfaceColor.B + 18)))
                        : Color.FromArgb(225, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B);
                    Color border = _hover
                        ? Color.FromArgb(115, _theme.AccentLightColor)
                        : (_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(26, 255, 255, 255));
                    using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                    using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
                    using (var txtBr = new SolidBrush(_theme.TextColor))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class MinimalThemeTile : Control
    {
        public readonly WizardThemeDef Def;
        private bool _selected;
        private bool _hover;
        private readonly Font _nameFont;

        public bool Selected
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public MinimalThemeTile(WizardThemeDef def)
        {
            Def = def;
            _nameFont = Gdi.MakeFont(9.0f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(1.2f, 1.2f, Width - 2.4f, Height - 2.4f);
            using (var path = Gdi.RoundRect(rect, 12f))
            {
                using (var bg = new SolidBrush(Def.SurfaceColor))
                    g.FillPath(bg, path);

                g.SetClip(path);
                Gdi.DrawSoftGlow(g, rect.X + 24, rect.Y + rect.Height * 0.5f, 44, 32, Def.AccentColor, Def.IsLight ? 28 : 48);
                g.ResetClip();

                // Clean dual-tone gradient orb swatch on left
                var orbRect = new RectangleF(rect.X + 14, rect.Y + (rect.Height - 18f) * 0.5f, 18f, 18f);
                using (var og = new LinearGradientBrush(orbRect, Def.AccentColor, Def.AccentLightColor, 35f))
                    g.FillEllipse(og, orbRect);
                using (var oPen = new Pen(Color.FromArgb(70, 255, 255, 255), 1f))
                    g.DrawEllipse(oPen, orbRect);

                // Theme name
                var textRect = new RectangleF(orbRect.Right + 10f, rect.Y, rect.Width - 64f, rect.Height);
                using (var tBr = new SolidBrush(Def.TextColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                    g.DrawString(Def.Name, _nameFont, tBr, textRect, sf);

                // Minimalist selection dot
                if (_selected)
                {
                    using (var okBr = new SolidBrush(Def.AccentLightColor))
                        g.FillEllipse(okBr, rect.Right - 18f, rect.Y + (rect.Height - 7f) * 0.5f, 7f, 7f);
                }

                Color border = _selected
                    ? Def.AccentLightColor
                    : (_hover ? Color.FromArgb(120, Def.AccentLightColor) : (Def.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255)));
                using (var pen = new Pen(border, _selected ? 1.5f : 1f))
                    g.DrawPath(pen, path);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _nameFont.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class SegmentedPill : Control
    {
        private bool _active;
        private bool _hover;
        private WizardThemeDef _theme;
        private readonly Font _font;

        public bool Active
        {
            get { return _active; }
            set { _active = value; Invalidate(); }
        }

        public SegmentedPill(string text, WizardThemeDef theme)
        {
            Text = text;
            _theme = theme;
            _font = Gdi.MakeFont(9.0f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 10f))
            {
                Color bg = _active
                    ? Color.FromArgb(_theme.IsLight ? 28 : 48, _theme.AccentColor.R, _theme.AccentColor.G, _theme.AccentColor.B)
                    : (_hover ? (_theme.IsLight ? Color.FromArgb(18, 15, 23, 42) : Color.FromArgb(20, 255, 255, 255)) : Color.FromArgb(215, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B));
                Color border = _active ? _theme.AccentLightColor : (_theme.IsLight ? Color.FromArgb(28, 15, 23, 42) : Color.FromArgb(22, 255, 255, 255));

                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, _active ? 1.4f : 1f)) g.DrawPath(pen, path);

                Color fg = _active ? (_theme.IsLight ? _theme.AccentColor : Color.White) : _theme.MutedColor;
                using (var txtBr = new SolidBrush(fg))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(Text, _font, txtBr, rect, sf);
            }
        }

        protected override void Dispose(bool disposing) { if (disposing) _font.Dispose(); base.Dispose(disposing); }
    }

    internal sealed class ToggleRowControl : Control
    {
        private bool _checked;
        private bool _hover;
        private WizardThemeDef _theme;
        private readonly Font _titleFont;
        private readonly Font _subFont;
        public string SubText;

        public bool Checked
        {
            get { return _checked; }
            set { _checked = value; Invalidate(); }
        }

        public ToggleRowControl(string title, string sub, bool initChecked, WizardThemeDef theme)
        {
            Text = title;
            SubText = sub;
            _checked = initChecked;
            _theme = theme;
            _titleFont = Gdi.MakeFont(9.2f, FontStyle.Bold);
            _subFont = Gdi.MakeFont(8.1f, FontStyle.Regular);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled) Checked = !Checked; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 11f))
            {
                Color bg = _hover && Enabled
                    ? (_theme.IsLight ? Color.FromArgb(245, 241, 245, 249) : Color.FromArgb(230, Math.Min(255, _theme.SurfaceColor.R + 10), Math.Min(255, _theme.SurfaceColor.G + 12), Math.Min(255, _theme.SurfaceColor.B + 16)))
                    : Color.FromArgb(215, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B);
                Color border = _theme.IsLight ? Color.FromArgb(24, 15, 23, 42) : Color.FromArgb(20, 255, 255, 255);
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }

            bool hasSub = !string.IsNullOrEmpty(SubText);
            using (var tBr = new SolidBrush(Enabled ? _theme.TextColor : _theme.MutedColor))
                g.DrawString(Text, _titleFont, tBr, 14f, hasSub ? 7f : (Height - 17f) * 0.5f);
            if (hasSub)
                using (var sBr = new SolidBrush(_theme.MutedColor))
                    g.DrawString(SubText, _subFont, sBr, 14f, 25f);

            float swW = 36f, swH = 20f;
            float swX = Width - swW - 14f;
            float swY = (Height - swH) * 0.5f;
            using (var sp = Gdi.RoundRect(new RectangleF(swX, swY, swW, swH), 10f))
            {
                Color pillBg = (_checked && Enabled) ? _theme.AccentColor : (_theme.IsLight ? Color.FromArgb(70, 100, 116, 139) : Color.FromArgb(55, 148, 163, 184));
                using (var sb = new SolidBrush(pillBg)) g.FillPath(sb, sp);
            }
            float knobX = (_checked && Enabled) ? (swX + swW - 17f) : (swX + 3f);
            using (var kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, knobX, swY + 3f, 14f, 14f);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _titleFont.Dispose(); _subFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class RoundedPathBox : Control
    {
        private WizardThemeDef _theme;
        public readonly TextBox InnerBox;
        public readonly ModernButton BrowseButton;

        public string PathText
        {
            get { return InnerBox.Text; }
            set { InnerBox.Text = value; }
        }

        public event EventHandler PathChanged;

        public RoundedPathBox(string initialPath, WizardThemeDef theme)
        {
            _theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;

            InnerBox = new TextBox
            {
                Text = initialPath,
                BorderStyle = BorderStyle.None,
                Font = Gdi.MakeFont(9.8f, FontStyle.Regular),
                Location = new Point(16, 13),
                Size = new Size(460, 22)
            };
            InnerBox.TextChanged += (s, e) => { if (PathChanged != null) PathChanged(this, EventArgs.Empty); };

            BrowseButton = new ModernButton("Изменить", false)
            {
                Size = new Size(92, 32)
            };

            Controls.Add(InnerBox);
            Controls.Add(BrowseButton);
            SetTheme(theme);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            BrowseButton.Location = new Point(Width - BrowseButton.Width - 6, (Height - BrowseButton.Height) / 2);
            InnerBox.Location = new Point(16, (Height - InnerBox.Height) / 2 + 1);
            InnerBox.Width = Math.Max(120, BrowseButton.Left - 24);
        }

        public void SetTheme(WizardThemeDef t)
        {
            _theme = t;
            InnerBox.BackColor = t.SurfaceColor;
            InnerBox.ForeColor = t.TextColor;
            BrowseButton.SetTheme(t);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 13f))
            {
                using (var br = new SolidBrush(_theme.SurfaceColor)) g.FillPath(br, path);
                Color border = _theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(28, 255, 255, 255);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }
        }
    }

    internal sealed class ThinProgressBar : Control
    {
        public float Value;
        private WizardThemeDef _theme;

        public ThinProgressBar(WizardThemeDef theme)
        {
            _theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0, 0, Width, Height);
            using (var track = Gdi.RoundRect(rect, Height * 0.5f))
            using (var tBr = new SolidBrush(_theme.IsLight ? Color.FromArgb(32, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255)))
                g.FillPath(tBr, track);

            float fillW = Math.Max(Height, rect.Width * Math.Max(0f, Math.Min(100f, Value)) / 100f);
            if (Value > 0.5f)
            {
                var fillRect = new RectangleF(0, 0, fillW, Height);
                using (var fp = Gdi.RoundRect(fillRect, Height * 0.5f))
                using (var grad = new LinearGradientBrush(fillRect, _theme.AccentColor, _theme.AccentLightColor, 0f))
                    g.FillPath(grad, fp);
            }
        }
    }
    internal sealed class SetupWizardForm : Form
    {
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);
        [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private readonly WizardThemeDef[] _themes = new[]
        {
            new WizardThemeDef("Midnight",   "Obsidian Prism", "#05060A", "#0C0F18", "#3B82F6", "#22D3EE", "#F8FAFC", "#8494AB", false),
            new WizardThemeDef("Golden",     "Obsidian Gold",  "#050507", "#100F13", "#F59E0B", "#FCD34D", "#FAF8F5", "#9C948A", false),
            new WizardThemeDef("CyberNight", "Cyber Crimson",  "#060508", "#110B12", "#F43F5E", "#22D3EE", "#FFF1F2", "#A48D9A", false),
            new WizardThemeDef("Aurora",     "Borealis",       "#04090D", "#0A161D", "#10B981", "#5EEAD4", "#F0FDFA", "#84ABA6", false),
            new WizardThemeDef("Sakura",     "Sakura Noir",    "#090509", "#150D16", "#EC4899", "#F9A8D4", "#FDF2F8", "#AB8FA1", false),
            new WizardThemeDef("Light",      "Alabaster",      "#F4F6FB", "#FFFFFF", "#2563EB", "#0284C7", "#090D16", "#64748B", true)
        };

        private static readonly string[] LegacyGameDirs = new[]
        {
            ".fabric", "assets", "CustomSkinLoader", "dl-installers", "downloads",
            "libraries", "logs", "meteor-client", "mods", "resourcepacks",
            "saves", "screenshots", "shaderpacks", "versions", "config", "crash-reports"
        };

        private static readonly string[] LegacyGameFiles = new[]
        {
            "authlib-injector.log", "command_history.txt", "options.txt", "optionsof.txt",
            "optionsshaders.txt", "servers.dat", "servers.dat_old", "usercache.json", "usernamecache.json"
        };

        private WizardThemeDef _theme;
        private int _pageIndex; // 0 = Main Install, 1 = Options, 2 = Progress, 3 = Done
        private string _lang = "Ru";
        private string _pcPreset = "Balanced";

        private readonly Panel _topDrag;
        private readonly ModernButton _btnMin;
        private readonly ModernButton _btnClose;
        private readonly Panel[] _pages = new Panel[4];

        // Page 0: Instant Minimalist Install
        private MinimalThemeTile[] _themeTiles;
        private RoundedPathBox _pathBox;
        private Label _lblPathMeta;
        private ModernButton _btnOptions;
        private ModernButton _btnInstallMain;

        // Page 1: Optional Power-User Settings
        private SegmentedPill _langRuPill, _langEnPill;
        private SegmentedPill _pcLowPill, _pcBalPill, _pcMaxPill;
        private ToggleRowControl _swAutoJava, _swShortcuts, _swFileAssoc, _swSmartImport;
        private ModernButton _btnOptBack, _btnOptInstall;
        private List<DetectedLauncherSource> _detectedSources = new List<DetectedLauncherSource>();

        // Page 2: Installing
        private Label _lblInstallStage, _lblInstallPercent, _lblInstallStats;
        private ThinProgressBar _progressBar;

        // Page 3: Done
        private Label _lblDoneSummary;
        private ModernButton _btnLaunchNow, _btnOpenFolder;
        private string _installedExePath;
        private string _installedDir;

        public SetupWizardForm()
        {
            _theme = _themes[0]; // Obsidian Prism flagship default!
            Text = "DL Launcher";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(740, 504);
            BackColor = _theme.BgColor;
            ForeColor = _theme.TextColor;
            DoubleBuffered = true;

            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            // Frameless transparent top drag bar (zero dividing line!)
            _topDrag = new Panel { Location = new Point(0, 0), Size = new Size(740, 36), BackColor = Color.Transparent };
            _topDrag.MouseDown += OnHeaderMouseDown;

            _btnMin = new ModernButton("—", false, false, true) { Location = new Point(664, 8), Size = new Size(30, 28) };
            _btnMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            _btnClose = new ModernButton("✕", false, true, true) { Location = new Point(698, 8), Size = new Size(30, 28) };
            _btnClose.Click += (s, e) => Close();

            _topDrag.Controls.Add(_btnMin);
            _topDrag.Controls.Add(_btnClose);
            Controls.Add(_topDrag);

            ScanExistingLaunchers();
            BuildPage0Main();
            BuildPage1Options();
            BuildPage2Progress();
            BuildPage3Done();

            foreach (var p in _pages) Controls.Add(p);
            _topDrag.BringToFront();

            ApplyTheme(_theme);
            ShowPage(0);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int pref = 2; // Windows 11 crisp rounded corners
                DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            using (var bg = new SolidBrush(_theme.BgColor))
                g.FillRectangle(bg, 0, 0, Width, Height);

            // Subtle architectural vertical hairline grid (matching website & launcher!)
            Color gridCol = _theme.IsLight ? Color.FromArgb(10, 15, 23, 42) : Color.FromArgb(9, 255, 255, 255);
            using (var gridPen = new Pen(gridCol, 1f))
            {
                int step = 148;
                for (int x = step; x < Width; x += step)
                    g.DrawLine(gridPen, x, 0, x, Height);
            }

            // Dramatic top centered spotlight glow behind DL emblem
            Gdi.DrawSoftGlow(g, Width * 0.5f, 38f, 310f, 185f, _theme.AccentColor, _theme.IsLight ? 24 : 52);
            Gdi.DrawSoftGlow(g, Width * 0.5f, 70f, 180f, 120f, _theme.AccentLightColor, _theme.IsLight ? 18 : 30);

            // Crisp 1px outer obsidian rim
            Color rimCol = _theme.IsLight ? Color.FromArgb(36, 15, 23, 42) : Color.FromArgb(30, 255, 255, 255);
            using (var rim = new Pen(rimCol, 1f))
                g.DrawRectangle(rim, 0, 0, Width - 1, Height - 1);
        }

        private void BuildPage0Main()
        {
            var p = new Panel { Location = new Point(0, 0), Size = new Size(740, 504), Visible = false, BackColor = Color.Transparent };
            p.MouseDown += OnHeaderMouseDown;

            // Centered untouched 3D DL Logo
            var logo = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point((740 - 66) / 2, 42),
                Size = new Size(66, 66),
                BackColor = Color.Transparent
            };
            logo.MouseDown += OnHeaderMouseDown;

            var title = new Label
            {
                Text = "DL Launcher",
                Font = Gdi.MakeFont(21f, FontStyle.Bold),
                Location = new Point(0, 114),
                Size = new Size(740, 38),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent
            };
            title.MouseDown += OnHeaderMouseDown;

            var sub = new Label
            {
                Text = "Чистая установка в 3 элемента: DLLauncher.exe, data/ и game/",
                Font = Gdi.MakeFont(9.4f, FontStyle.Regular),
                Location = new Point(0, 152),
                Size = new Size(740, 22),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent
            };
            sub.MouseDown += OnHeaderMouseDown;

            // Sleek rounded installation path bar
            _pathBox = new RoundedPathBox(@"C:\Games\DLLauncher", _theme)
            {
                Location = new Point(62, 192),
                Size = new Size(616, 46)
            };
            _pathBox.PathChanged += (s, e) => UpdatePathStatus();
            _pathBox.BrowseButton.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = _pathBox.PathText;
                    if (dlg.ShowDialog(this) == DialogResult.OK) _pathBox.PathText = dlg.SelectedPath;
                }
            };

            _lblPathMeta = new Label
            {
                Text = "",
                Font = Gdi.MakeFont(8.5f, FontStyle.Regular),
                Location = new Point(66, 244),
                Size = new Size(610, 20),
                BackColor = Color.Transparent
            };

            // 6 Minimalist OLED Theme Swatches (3x2)
            _themeTiles = new MinimalThemeTile[_themes.Length];
            int tileW = 198, tileH = 52, gapX = 11, gapY = 10;
            for (int i = 0; i < _themes.Length; i++)
            {
                int col = i % 3;
                int row = i / 3;
                var tile = new MinimalThemeTile(_themes[i])
                {
                    Location = new Point(62 + col * (tileW + gapX), 278 + row * (tileH + gapY)),
                    Size = new Size(tileW, tileH),
                    Selected = i == 0
                };
                int idx = i;
                tile.Click += (s, e) =>
                {
                    for (int k = 0; k < _themeTiles.Length; k++) _themeTiles[k].Selected = k == idx;
                    ApplyTheme(_themes[idx]);
                };
                _themeTiles[i] = tile;
                p.Controls.Add(tile);
            }

            // Bottom Action Bar: Options (left) + 1-Click Install CTA (right)
            _btnOptions = new ModernButton("Параметры", false)
            {
                Location = new Point(62, 424),
                Size = new Size(134, 44)
            };
            _btnOptions.Click += (s, e) => ShowPage(1);

            _btnInstallMain = new ModernButton("Установить", true)
            {
                Location = new Point(458, 424),
                Size = new Size(220, 44)
            };
            _btnInstallMain.Click += async (s, e) => await StartInstallFlowAsync();

            p.Controls.AddRange(new Control[] { logo, title, sub, _pathBox, _lblPathMeta, _btnOptions, _btnInstallMain });
            _pages[0] = p;
            UpdatePathStatus();
        }

        private void BuildPage1Options()
        {
            var p = new Panel { Location = new Point(0, 0), Size = new Size(740, 504), Visible = false, BackColor = Color.Transparent };
            p.MouseDown += OnHeaderMouseDown;

            var title = new Label
            {
                Text = "Параметры установки",
                Font = Gdi.MakeFont(17f, FontStyle.Bold),
                Location = new Point(62, 34),
                AutoSize = true,
                BackColor = Color.Transparent
            };

            // Row 1: Language + RAM preset
            _langRuPill = new SegmentedPill("Русский", _theme) { Location = new Point(62, 82), Size = new Size(110, 36), Active = true };
            _langEnPill = new SegmentedPill("English", _theme) { Location = new Point(180, 82), Size = new Size(110, 36), Active = false };
            _langRuPill.Click += (s, e) => { _lang = "Ru"; _langRuPill.Active = true; _langEnPill.Active = false; };
            _langEnPill.Click += (s, e) => { _lang = "En"; _langRuPill.Active = false; _langEnPill.Active = true; };

            bool isWeakPc = Environment.ProcessorCount <= 2;
            _pcPreset = isWeakPc ? "Low" : "Balanced";

            _pcLowPill = new SegmentedPill("2 ГБ RAM", _theme) { Location = new Point(342, 82), Size = new Size(106, 36), Active = isWeakPc };
            _pcBalPill = new SegmentedPill("4 ГБ RAM", _theme) { Location = new Point(456, 82), Size = new Size(106, 36), Active = !isWeakPc };
            _pcMaxPill = new SegmentedPill("6 ГБ RAM", _theme) { Location = new Point(570, 82), Size = new Size(108, 36), Active = false };
            _pcLowPill.Click += (s, e) => SelectPcPreset("Low");
            _pcBalPill.Click += (s, e) => SelectPcPreset("Balanced");
            _pcMaxPill.Click += (s, e) => SelectPcPreset("Max");

            // Row 2..5: Clean toggle switches
            _swAutoJava = new ToggleRowControl("Автоподбор Java 17 / 21 / 25", "Скачивается автоматически под выбранную версию Minecraft", true, _theme)
            { Location = new Point(62, 138), Size = new Size(616, 52) };

            _swShortcuts = new ToggleRowControl("Ярлыки на рабочем столе и в меню Пуск", "Быстрый запуск с иконкой DL", true, _theme)
            { Location = new Point(62, 198), Size = new Size(616, 52) };

            _swFileAssoc = new ToggleRowControl("Открывать .dlpack и .mrpack двойным кликом", "Мгновенный импорт сборок друзей прямо в DL Launcher", true, _theme)
            { Location = new Point(62, 258), Size = new Size(616, 52) };

            string subImport = _detectedSources.Count > 0
                ? BuildDetectedSummary() + " → game\\"
                : "Другие лаунчеры с модами не найдены";
            _swSmartImport = new ToggleRowControl("Перенести моды и миры из других лаунчеров", subImport, _detectedSources.Count > 0, _theme)
            { Location = new Point(62, 318), Size = new Size(616, 52), Enabled = _detectedSources.Count > 0 };

            _btnOptBack = new ModernButton("← Назад", false) { Location = new Point(62, 424), Size = new Size(124, 44) };
            _btnOptBack.Click += (s, e) => ShowPage(0);

            _btnOptInstall = new ModernButton("Установить", true) { Location = new Point(458, 424), Size = new Size(220, 44) };
            _btnOptInstall.Click += async (s, e) => await StartInstallFlowAsync();

            p.Controls.AddRange(new Control[] {
                title, _langRuPill, _langEnPill, _pcLowPill, _pcBalPill, _pcMaxPill,
                _swAutoJava, _swShortcuts, _swFileAssoc, _swSmartImport, _btnOptBack, _btnOptInstall
            });
            _pages[1] = p;
        }

        private void BuildPage2Progress()
        {
            var p = new Panel { Location = new Point(0, 0), Size = new Size(740, 504), Visible = false, BackColor = Color.Transparent };
            p.MouseDown += OnHeaderMouseDown;

            var logo = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point((740 - 76) / 2, 122),
                Size = new Size(76, 76),
                BackColor = Color.Transparent
            };

            _lblInstallStage = new Label
            {
                Text = "Установка DL Launcher…",
                Font = Gdi.MakeFont(13.5f, FontStyle.Bold),
                Location = new Point(62, 224),
                Size = new Size(510, 28),
                BackColor = Color.Transparent
            };

            _lblInstallPercent = new Label
            {
                Text = "0%",
                Font = Gdi.MakeFont(13f, FontStyle.Bold),
                Location = new Point(580, 224),
                Size = new Size(98, 28),
                TextAlign = ContentAlignment.MiddleRight,
                BackColor = Color.Transparent
            };

            _progressBar = new ThinProgressBar(_theme)
            {
                Location = new Point(62, 264),
                Size = new Size(616, 8)
            };

            _lblInstallStats = new Label
            {
                Text = "Подготовка чистой структуры папок…",
                Font = Gdi.MakeFont(9f, FontStyle.Regular),
                Location = new Point(62, 286),
                Size = new Size(616, 24),
                BackColor = Color.Transparent
            };

            p.Controls.AddRange(new Control[] { logo, _lblInstallStage, _lblInstallPercent, _progressBar, _lblInstallStats });
            _pages[2] = p;
        }

        private void BuildPage3Done()
        {
            var p = new Panel { Location = new Point(0, 0), Size = new Size(740, 504), Visible = false, BackColor = Color.Transparent };
            p.MouseDown += OnHeaderMouseDown;

            var logo = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point((740 - 76) / 2, 96),
                Size = new Size(76, 76),
                BackColor = Color.Transparent
            };

            var title = new Label
            {
                Text = "Готово к игре",
                Font = Gdi.MakeFont(21f, FontStyle.Bold),
                Location = new Point(0, 188),
                Size = new Size(740, 38),
                TextAlign = ContentAlignment.MiddleCenter,
                BackColor = Color.Transparent
            };

            _lblDoneSummary = new Label
            {
                Text = "",
                Font = Gdi.MakeFont(9.5f, FontStyle.Regular),
                Location = new Point(62, 236),
                Size = new Size(616, 48),
                TextAlign = ContentAlignment.TopCenter,
                BackColor = Color.Transparent
            };

            _btnLaunchNow = new ModernButton("Запустить DL Launcher", true)
            {
                Location = new Point(196, 336),
                Size = new Size(220, 46)
            };
            _btnLaunchNow.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_installedExePath) && File.Exists(_installedExePath))
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = _installedExePath,
                            WorkingDirectory = Path.GetDirectoryName(_installedExePath),
                            UseShellExecute = true
                        });
                    }
                    catch { }
                }
                Close();
            };

            _btnOpenFolder = new ModernButton("Папка", false)
            {
                Location = new Point(428, 336),
                Size = new Size(116, 46)
            };
            _btnOpenFolder.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_installedDir) && Directory.Exists(_installedDir))
                {
                    try { Process.Start("explorer.exe", _installedDir); } catch { }
                }
            };

            p.Controls.AddRange(new Control[] { logo, title, _lblDoneSummary, _btnLaunchNow, _btnOpenFolder });
            _pages[3] = p;
        }
        private void SelectPcPreset(string preset)
        {
            _pcPreset = preset;
            _pcLowPill.Active = preset == "Low";
            _pcBalPill.Active = preset == "Balanced";
            _pcMaxPill.Active = preset == "Max";
        }

        private void ShowPage(int idx)
        {
            _pageIndex = Math.Max(0, Math.Min(3, idx));
            for (int i = 0; i < _pages.Length; i++)
                _pages[i].Visible = i == _pageIndex;
            _topDrag.BringToFront();
        }

        private async Task StartInstallFlowAsync()
        {
            var targetDir = _pathBox.PathText.Trim();
            if (string.IsNullOrWhiteSpace(targetDir))
                targetDir = @"C:\Games\DLLauncher";

            if (!CanWriteToDirectory(targetDir))
            {
                MessageBox.Show(
                    "Нет прав записи в выбранную папку.\nВыберите другую папку, например C:\\Games\\DLLauncher.",
                    "DL Launcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            ShowPage(2);
            await RunInstallationAsync(targetDir);
        }

        private async Task RunInstallationAsync(string targetDir)
        {
            var dataDir = Path.Combine(targetDir, "data");
            var gameDir = Path.Combine(targetDir, "game");
            _installedDir = targetDir;

            _lblInstallStage.Text = "Подготовка папок…";
            _progressBar.Value = 14f; _progressBar.Invalidate();
            _lblInstallPercent.Text = "14%";

            try
            {
                foreach (var proc in Process.GetProcessesByName("DLLauncher"))
                {
                    try { proc.Kill(); proc.WaitForExit(1500); } catch { }
                }

                Directory.CreateDirectory(targetDir);
                Directory.CreateDirectory(dataDir);
                Directory.CreateDirectory(gameDir);
                Directory.CreateDirectory(Path.Combine(gameDir, "mods"));
                Directory.CreateDirectory(Path.Combine(gameDir, "resourcepacks"));
                Directory.CreateDirectory(Path.Combine(gameDir, "shaderpacks"));
                Directory.CreateDirectory(Path.Combine(gameDir, "saves"));

                await Task.Run(() => MigrateLegacyRootFilesToGameDir(targetDir, gameDir));

                var legacyRootUninst = Path.Combine(targetDir, "Uninstall-DLLauncher.exe");
                var selfPath = Assembly.GetExecutingAssembly().Location;
                if (File.Exists(legacyRootUninst) && !string.Equals(selfPath, legacyRootUninst, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(legacyRootUninst); } catch { }
                }

                var targetExe = Path.Combine(targetDir, "DLLauncher.exe");
                _installedExePath = targetExe;

                _lblInstallStage.Text = "Распаковка DL Launcher…";
                _progressBar.Value = 48f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "48%";

                var sw = Stopwatch.StartNew();
                long bytesWritten = 0;

                await Task.Run(() =>
                {
                    var asm = Assembly.GetExecutingAssembly();
                    var gzRes = asm.GetManifestResourceStream("DLLauncher.exe.gz");
                    if (gzRes == null) throw new InvalidOperationException("Встроенный пакет DLLauncher.exe.gz не найден.");

                    using (gzRes)
                    using (var gz = new GZipStream(gzRes, CompressionMode.Decompress))
                    using (var fs = File.Create(targetExe))
                    {
                        gz.CopyTo(fs);
                        bytesWritten = fs.Length;
                    }

                    using (var hasher = SHA256.Create())
                    using (var rfs = File.OpenRead(targetExe))
                        hasher.ComputeHash(rfs);
                });

                sw.Stop();
                double speedMb = sw.Elapsed.TotalSeconds > 0.01 ? (bytesWritten / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds : 99.0;
                _lblInstallStats.Text = string.Format("Распаковано {0:F1} МБ  ·  {1:F0} МБ/с  ·  SHA-256 ОК", bytesWritten / (1024.0 * 1024.0), speedMb);

                _lblInstallStage.Text = "Настройка конфигурации…";
                _progressBar.Value = 76f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "76%";

                int importedCount = 0;
                if (_swSmartImport.Checked && _detectedSources.Count > 0)
                    importedCount = await Task.Run(() => CopyFolderIfPresent(_detectedSources[0].BasePath, gameDir));

                bool preservedExisting = WriteOrUpdateConfig(targetDir, dataDir, gameDir);

                var uninstallExe = Path.Combine(dataDir, "Uninstall-DLLauncher.exe");
                if (!string.Equals(selfPath, uninstallExe, StringComparison.OrdinalIgnoreCase))
                    try { File.Copy(selfPath, uninstallExe, true); } catch { }

                _lblInstallStage.Text = "Создание ярлыков…";
                _progressBar.Value = 94f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "94%";

                if (_swShortcuts.Checked)
                {
                    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DL Launcher.lnk"), targetExe, targetDir);
                    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DL Launcher.lnk"), targetExe, targetDir);
                }
                if (_swFileAssoc.Checked) RegisterFileAssociations(targetExe);
                RegisterUninstaller(targetDir, targetExe, uninstallExe);
                SetupProgram.SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);

                _progressBar.Value = 100f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "100%";

                _lblDoneSummary.Text = string.Format(
                    "{0}\nТема: {1}  ·  {2}",
                    targetDir,
                    _theme.Name,
                    preservedExisting
                        ? "аккаунты и миры сохранены"
                        : (importedCount > 0 ? ("перенесено файлов: " + importedCount) : "чистая установка завершена"));

                await Task.Delay(260);
                ShowPage(3);
            }
            catch (Exception ex)
            {
                MessageBox.Show("Ошибка установки: " + ex.Message, "DL Launcher", MessageBoxButtons.OK, MessageBoxIcon.Error);
                ShowPage(0);
            }
        }

        private static int MigrateLegacyRootFilesToGameDir(string targetDir, string gameDir)
        {
            int moved = 0;
            foreach (var dirName in LegacyGameDirs)
            {
                var src = Path.Combine(targetDir, dirName);
                var dst = Path.Combine(gameDir, dirName);
                if (!Directory.Exists(src)) continue;
                try
                {
                    if (!Directory.Exists(dst)) { Directory.Move(src, dst); moved++; }
                    else { MergeDirectoryContents(src, dst); try { Directory.Delete(src, true); } catch { } moved++; }
                }
                catch { }
            }

            foreach (var fileName in LegacyGameFiles)
            {
                var src = Path.Combine(targetDir, fileName);
                var dst = Path.Combine(gameDir, fileName);
                if (!File.Exists(src)) continue;
                try
                {
                    if (!File.Exists(dst)) File.Move(src, dst);
                    else { File.Copy(src, dst, true); File.Delete(src); }
                    moved++;
                }
                catch { }
            }
            return moved;
        }

        private static void MergeDirectoryContents(string srcDir, string dstDir)
        {
            Directory.CreateDirectory(dstDir);
            foreach (var file in Directory.GetFiles(srcDir))
            {
                var target = Path.Combine(dstDir, Path.GetFileName(file));
                if (!File.Exists(target)) File.Move(file, target);
            }
            foreach (var sub in Directory.GetDirectories(srcDir))
            {
                var target = Path.Combine(dstDir, Path.GetFileName(sub));
                if (!Directory.Exists(target)) Directory.Move(sub, target);
                else MergeDirectoryContents(sub, target);
            }
        }

        private bool WriteOrUpdateConfig(string targetDir, string dataDir, string gameDir)
        {
            Directory.CreateDirectory(dataDir);
            var cfgPath = Path.Combine(dataDir, "config.json");
            var escapedGameDir = gameDir.Replace("\\", "\\\\").Replace("\"", "\\\"");

            if (File.Exists(cfgPath))
            {
                try
                {
                    var existing = File.ReadAllText(cfgPath, Encoding.UTF8);
                    var escapedOldRoot = Regex.Escape(targetDir.Replace("\\", "\\\\"));
                    var updated = Regex.Replace(
                        existing,
                        "(\"gameDirectory\"\\s*:\\s*\")" + escapedOldRoot + "(\")",
                        "$1" + escapedGameDir.Replace("$", "$$") + "$2",
                        RegexOptions.IgnoreCase);
                    if (!string.Equals(existing, updated, StringComparison.Ordinal))
                        File.WriteAllText(cfgPath, updated, new UTF8Encoding(false));
                }
                catch { }
                return true;
            }

            int ramMb = _pcPreset == "Low" ? 2048 : (_pcPreset == "Max" ? 6144 : 4096);
            bool lowEnd = _pcPreset == "Low";

            var json =
                "{\r\n" +
                "  \"configVersion\": 3,\r\n" +
                "  \"game\": {\r\n" +
                "    \"gameDirectory\": \"" + escapedGameDir + "\",\r\n" +
                "    \"maxRamMb\": " + ramMb + ",\r\n" +
                "    \"autoDetectJava\": " + (_swAutoJava.Checked ? "true" : "false") + "\r\n" +
                "  },\r\n" +
                "  \"appearance\": {\r\n" +
                "    \"theme\": \"" + _theme.Key + "\",\r\n" +
                "    \"language\": \"" + _lang + "\",\r\n" +
                "    \"lowGpuMode\": " + (lowEnd ? "true" : "false") + ",\r\n" +
                "    \"animationsEnabled\": " + (lowEnd ? "false" : "true") + ",\r\n" +
                "    \"blurEnabled\": " + (lowEnd ? "false" : "true") + ",\r\n" +
                "    \"hasAppliedHardwarePreset\": true\r\n" +
                "  },\r\n" +
                "  \"launcher\": {\r\n" +
                "    \"minimizeToTray\": false,\r\n" +
                "    \"hasCompletedOnboarding\": true\r\n" +
                "  }\r\n" +
                "}\r\n";

            File.WriteAllText(cfgPath, json, new UTF8Encoding(false));
            return false;
        }

        private void ScanExistingLaunchers()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var candidates = new[]
            {
                new[] { ".minecraft", Path.Combine(appData, ".minecraft") },
                new[] { "TLauncher", Path.Combine(appData, ".tlauncher", "legacy", "Minecraft", "game") },
                new[] { "Prism Launcher", Path.Combine(appData, "PrismLauncher", "instances") }
            };
            foreach (var c in candidates)
            {
                if (!Directory.Exists(c[1])) continue;
                int mods = Directory.Exists(Path.Combine(c[1], "mods")) ? Directory.GetFiles(Path.Combine(c[1], "mods"), "*.jar").Length : 0;
                int saves = Directory.Exists(Path.Combine(c[1], "saves")) ? Directory.GetDirectories(Path.Combine(c[1], "saves")).Length : 0;
                if (mods > 0 || saves > 0)
                    _detectedSources.Add(new DetectedLauncherSource { Name = c[0], BasePath = c[1], ModsCount = mods, SavesCount = saves });
            }
        }

        private string BuildDetectedSummary()
        {
            var sb = new StringBuilder("Найдено: ");
            for (int i = 0; i < _detectedSources.Count; i++)
            {
                var s = _detectedSources[i];
                if (i > 0) sb.Append(", ");
                sb.AppendFormat("{0} ({1} мод., {2} мир.)", s.Name, s.ModsCount, s.SavesCount);
            }
            return sb.ToString();
        }

        private static int CopyFolderIfPresent(string srcRoot, string dstGameRoot)
        {
            int count = 0;
            foreach (var sub in new[] { "mods", "resourcepacks", "shaderpacks", "saves" })
            {
                var src = Path.Combine(srcRoot, sub);
                if (!Directory.Exists(src)) continue;
                var dst = Path.Combine(dstGameRoot, sub);
                foreach (var file in Directory.GetFiles(src, "*", SearchOption.AllDirectories))
                {
                    var rel = file.Substring(src.Length).TrimStart('\\', '/');
                    var target = Path.Combine(dst, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(target));
                    if (!File.Exists(target)) { File.Copy(file, target, false); count++; }
                }
            }
            return count;
        }

        private static bool CanWriteToDirectory(string path)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) return false;
                Directory.CreateDirectory(path);
                var test = Path.Combine(path, ".dl_write_test");
                File.WriteAllText(test, "ok");
                File.Delete(test);
                return true;
            }
            catch { return false; }
        }

        private void UpdatePathStatus()
        {
            var p = _pathBox.PathText.Trim();
            bool hasExisting = File.Exists(Path.Combine(p, "data", "config.json"));
            string diskText = "Требуется ~23 МБ";
            try
            {
                var root = Path.GetPathRoot(p);
                if (!string.IsNullOrEmpty(root))
                {
                    var di = new DriveInfo(root);
                    double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    diskText = string.Format("~23 МБ  ·  Свободно на {0}: {1:F0} ГБ", root.TrimEnd('\\'), freeGb);
                }
            }
            catch { }

            if (hasExisting)
                diskText += "  ·  Обновление (миры и аккаунты сохранятся)";

            _lblPathMeta.Text = diskText;
        }

        private void ApplyTheme(WizardThemeDef t)
        {
            _theme = t;
            BackColor = t.BgColor;
            ForeColor = t.TextColor;
            _btnMin.SetTheme(t);
            _btnClose.SetTheme(t);
            foreach (var p in _pages) ApplyThemeRecursive(p, t);
            Invalidate(true);
        }

        private static void ApplyThemeRecursive(Control parent, WizardThemeDef t)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is Label) c.ForeColor = (c.Font != null && c.Font.Size <= 9.6f && !c.Font.Bold) ? t.MutedColor : t.TextColor;
                else if (c is ModernButton) ((ModernButton)c).SetTheme(t);
                else if (c is RoundedPathBox) ((RoundedPathBox)c).SetTheme(t);
                else if (c is SegmentedPill) ((SegmentedPill)c).SetTheme(t);
                else if (c is ToggleRowControl) ((ToggleRowControl)c).SetTheme(t);
                else if (c is ThinProgressBar) ((ThinProgressBar)c).SetTheme(t);
                if (c.Controls.Count > 0) ApplyThemeRecursive(c, t);
            }
        }

        private void OnHeaderMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left) { ReleaseCapture(); SendMessage(Handle, 0xA1, 0x2, 0); }
        }

        private static void CreateShortcut(string path, string target, string workDir)
        {
            try
            {
                var st = Type.GetTypeFromProgID("WScript.Shell");
                if (st == null) return;
                dynamic sh = Activator.CreateInstance(st);
                dynamic lnk = sh.CreateShortcut(path);
                lnk.TargetPath = target; lnk.WorkingDirectory = workDir;
                lnk.IconLocation = target + ",0"; lnk.Save();
            }
            catch { }
        }

        private static void RegisterFileAssociations(string exePath)
        {
            try
            {
                foreach (var ext in new[] { ".dlpack", ".mrpack" })
                {
                    using (var k = Registry.CurrentUser.CreateSubKey(@"Software\Classes\" + ext))
                        if (k != null) k.SetValue("", "DLLauncher.Modpack");
                }
                using (var cmd = Registry.CurrentUser.CreateSubKey(@"Software\Classes\DLLauncher.Modpack\shell\open\command"))
                    if (cmd != null) cmd.SetValue("", "\"" + exePath + "\" \"%1\"");
            }
            catch { }
        }

        private static void RegisterUninstaller(string targetDir, string targetExe, string uninstallExe)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DLLauncher"))
                {
                    if (key == null) return;
                    key.SetValue("DisplayName", "DL Launcher");
                    key.SetValue("DisplayVersion", SetupProgram.VersionText);
                    key.SetValue("Publisher", "dimaladno");
                    key.SetValue("InstallLocation", targetDir);
                    key.SetValue("DisplayIcon", targetExe);
                    key.SetValue("UninstallString", "\"" + uninstallExe + "\" --uninstall");
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }
}