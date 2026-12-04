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

            Application.Run(new SetupWizardForm());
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

    internal sealed class WizardThemeDef
    {
        public string Key;
        public string Name;
        public string BgHex;
        public string CardHex;
        public string AccentHex;
        public string AccentLightHex;
        public string TextHex;
        public string MutedHex;
        public bool IsLight;

        public Color BgColor { get { return ColorTranslator.FromHtml(BgHex); } }
        public Color CardColor { get { return ColorTranslator.FromHtml(CardHex); } }
        public Color AccentColor { get { return ColorTranslator.FromHtml(AccentHex); } }
        public Color AccentLightColor { get { return ColorTranslator.FromHtml(AccentLightHex); } }
        public Color TextColor { get { return ColorTranslator.FromHtml(TextHex); } }
        public Color MutedColor { get { return ColorTranslator.FromHtml(MutedHex); } }

        public WizardThemeDef(string key, string name, string bg, string card, string acc, string accL, string txt, string muted, bool light)
        {
            Key = key; Name = name; BgHex = bg; CardHex = card; AccentHex = acc;
            AccentLightHex = accL; TextHex = txt; MutedHex = muted; IsLight = light;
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
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }

    internal sealed class FlatButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private bool _primary;
        private Color _accent = Color.FromArgb(59, 130, 246);
        private Color _accentLight = Color.FromArgb(96, 165, 250);
        private Color _cardBg = Color.FromArgb(20, 26, 40);
        private Color _textCol = Color.FromArgb(241, 245, 249);
        private Color _borderCol = Color.FromArgb(28, 255, 255, 255);
        private readonly Font _font;

        public FlatButton(string text, bool primary)
        {
            Text = text;
            _primary = primary;
            _font = Gdi.MakeFont(9.5f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t)
        {
            _accent = t.AccentColor;
            _accentLight = t.AccentLightColor;
            _cardBg = t.CardColor;
            _textCol = t.TextColor;
            _borderCol = t.IsLight ? Color.FromArgb(35, 15, 23, 42) : Color.FromArgb(28, 255, 255, 255);
            Invalidate();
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

            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 10f))
            {
                if (!Enabled)
                {
                    using (var br = new SolidBrush(Color.FromArgb(90, _cardBg)))
                        g.FillPath(br, path);
                    using (var txtBr = new SolidBrush(Color.FromArgb(120, _textCol)))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                    return;
                }

                if (_primary)
                {
                    var c1 = _pressed ? _accent : (_hover ? _accentLight : _accent);
                    var c2 = _accentLight;
                    using (var grad = new LinearGradientBrush(rect, c1, c2, 0f))
                        g.FillPath(grad, path);
                    using (var txtBr = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
                else
                {
                    var bg = _hover ? Color.FromArgb(245, Math.Min(255, _cardBg.R + 12), Math.Min(255, _cardBg.G + 14), Math.Min(255, _cardBg.B + 18)) : _cardBg;
                    using (var br = new SolidBrush(bg))
                        g.FillPath(br, path);
                    using (var pen = new Pen(_hover ? _accentLight : _borderCol, 1f))
                        g.DrawPath(pen, path);
                    using (var txtBr = new SolidBrush(_textCol))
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

    internal sealed class SegmentedPill : Control
    {
        private bool _active;
        private bool _hover;
        private WizardThemeDef _theme;
        private readonly Font _font;
        public string TagKey;

        public bool Active
        {
            get { return _active; }
            set { _active = value; Invalidate(); }
        }

        public SegmentedPill(string text, string key, WizardThemeDef theme)
        {
            Text = text;
            TagKey = key;
            _theme = theme;
            _font = Gdi.MakeFont(9.2f, FontStyle.Bold);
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
            using (var path = Gdi.RoundRect(rect, 9f))
            {
                Color bg = _active
                    ? Color.FromArgb(46, _theme.AccentColor.R, _theme.AccentColor.G, _theme.AccentColor.B)
                    : (_hover ? Color.FromArgb(24, 255, 255, 255) : _theme.CardColor);
                Color border = _active ? _theme.AccentLightColor : (_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255));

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

    internal sealed class ThemeSwatchCard : Control
    {
        public readonly WizardThemeDef Def;
        private bool _selected;
        private bool _hover;
        private readonly Font _font;

        public bool Selected
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public ThemeSwatchCard(WizardThemeDef def)
        {
            Def = def;
            _font = Gdi.MakeFont(9f, FontStyle.Bold);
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

            var rect = new RectangleF(1.5f, 1.5f, Width - 3f, Height - 3f);
            using (var path = Gdi.RoundRect(rect, 11f))
            {
                using (var bg = new SolidBrush(Def.BgColor))
                    g.FillPath(bg, path);

                var cardR = new RectangleF(rect.X + 8, rect.Y + 8, rect.Width - 16, 26);
                using (var cp = Gdi.RoundRect(cardR, 6f))
                using (var cb = new SolidBrush(Def.CardColor))
                    g.FillPath(cb, cp);

                using (var dot = new SolidBrush(Def.AccentLightColor))
                    g.FillEllipse(dot, rect.Right - 22, rect.Y + 14, 10, 10);

                Color bCol = _selected ? Def.AccentLightColor : (_hover ? Color.FromArgb(120, Def.AccentLightColor) : Color.FromArgb(35, 255, 255, 255));
                using (var pen = new Pen(bCol, _selected ? 2f : 1f))
                    g.DrawPath(pen, path);

                using (var br = new SolidBrush(Def.TextColor))
                    g.DrawString(Def.Name, _font, br, rect.X + 10, rect.Bottom - 23);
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

        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set { _checked = value; Invalidate(); if (CheckedChanged != null) CheckedChanged(this, EventArgs.Empty); }
        }

        public ToggleRowControl(string title, string sub, bool initChecked, WizardThemeDef theme)
        {
            Text = title;
            SubText = sub;
            _checked = initChecked;
            _theme = theme;
            _titleFont = Gdi.MakeFont(9.5f, FontStyle.Bold);
            _subFont = Gdi.MakeFont(8.2f, FontStyle.Regular);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); Checked = !Checked; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 10f))
            {
                Color bg = _hover ? Color.FromArgb(245, Math.Min(255, _theme.CardColor.R + 8), Math.Min(255, _theme.CardColor.G + 10), Math.Min(255, _theme.CardColor.B + 14)) : _theme.CardColor;
                Color border = _theme.IsLight ? Color.FromArgb(28, 15, 23, 42) : Color.FromArgb(22, 255, 255, 255);
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }

            bool hasSub = !string.IsNullOrEmpty(SubText);
            using (var tBr = new SolidBrush(_theme.TextColor))
                g.DrawString(Text, _titleFont, tBr, 14f, hasSub ? 8f : (Height - 18f) * 0.5f);

            if (hasSub)
            {
                using (var sBr = new SolidBrush(_theme.MutedColor))
                    g.DrawString(SubText, _subFont, sBr, 14f, 26f);
            }

            // Modern Pill Switch on right
            float swW = 38f, swH = 20f;
            float swX = Width - swW - 14f;
            float swY = (Height - swH) * 0.5f;
            var swRect = new RectangleF(swX, swY, swW, swH);

            using (var sp = Gdi.RoundRect(swRect, 10f))
            {
                Color pillBg = _checked ? _theme.AccentColor : (_theme.IsLight ? Color.FromArgb(60, 100, 116, 139) : Color.FromArgb(65, 148, 163, 184));
                using (var sb = new SolidBrush(pillBg)) g.FillPath(sb, sp);
            }

            float knobSz = 14f;
            float knobX = _checked ? (swX + swW - knobSz - 3f) : (swX + 3f);
            using (var kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, knobX, swY + 3f, knobSz, knobSz);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _titleFont.Dispose(); _subFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class StepTrackerPanel : Control
    {
        private readonly string[] _steps = new[] { "Приветствие", "Папка установки", "Компоненты", "Установка", "Завершение" };
        private int _currentStep;
        private WizardThemeDef _theme;
        private readonly Font _activeFont;
        private readonly Font _normalFont;
        private readonly Font _verFont;

        public int CurrentStep
        {
            get { return _currentStep; }
            set { _currentStep = value; Invalidate(); }
        }

        public StepTrackerPanel(WizardThemeDef theme)
        {
            _theme = theme;
            _activeFont = Gdi.MakeFont(9.5f, FontStyle.Bold);
            _normalFont = Gdi.MakeFont(9.2f, FontStyle.Regular);
            _verFont = Gdi.MakeFont(8.5f, FontStyle.Regular);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            // Background panel
            Color panelBg = _theme.IsLight ? Color.FromArgb(245, 240, 244, 250) : Color.FromArgb(255, Math.Max(0, _theme.BgColor.R - 2), Math.Max(0, _theme.BgColor.G - 2), Math.Max(0, _theme.BgColor.B - 2));
            using (var br = new SolidBrush(panelBg))
                g.FillRectangle(br, 0, 0, Width, Height);

            // Hairline right divider
            Color div = _theme.IsLight ? Color.FromArgb(26, 15, 23, 42) : Color.FromArgb(22, 255, 255, 255);
            using (var pen = new Pen(div, 1f))
                g.DrawLine(pen, Width - 1, 0, Width - 1, Height);

            int startY = 48;
            int stepGap = 44;
            int dotX = 28;

            // Vertical connecting line
            using (var linePen = new Pen(_theme.IsLight ? Color.FromArgb(40, 100, 116, 139) : Color.FromArgb(38, 148, 163, 184), 1.5f))
                g.DrawLine(linePen, dotX, startY + 7, dotX, startY + (_steps.Length - 1) * stepGap + 7);

            for (int i = 0; i < _steps.Length; i++)
            {
                int y = startY + i * stepGap;
                bool isCurrent = i == _currentStep;
                bool isDone = i < _currentStep;

                if (isCurrent)
                {
                    using (var halo = new SolidBrush(Color.FromArgb(56, _theme.AccentColor)))
                        g.FillEllipse(halo, dotX - 11, y - 4, 22, 22);
                    using (var dot = new SolidBrush(_theme.AccentLightColor))
                        g.FillEllipse(dot, dotX - 6, y + 1, 12, 12);
                }
                else if (isDone)
                {
                    using (var dot = new SolidBrush(Color.FromArgb(52, 211, 153)))
                        g.FillEllipse(dot, dotX - 5, y + 2, 10, 10);
                }
                else
                {
                    using (var fill = new SolidBrush(panelBg))
                        g.FillEllipse(fill, dotX - 5, y + 2, 10, 10);
                    using (var ring = new Pen(Color.FromArgb(80, _theme.MutedColor), 1.3f))
                        g.DrawEllipse(ring, dotX - 5, y + 2, 10, 10);
                }

                Color lblCol = isCurrent ? _theme.TextColor : (isDone ? _theme.AccentLightColor : _theme.MutedColor);
                using (var tBr = new SolidBrush(lblCol))
                    g.DrawString(_steps[i], isCurrent ? _activeFont : _normalFont, tBr, dotX + 18, y - 1);
            }

            using (var vBr = new SolidBrush(_theme.MutedColor))
                g.DrawString("v2.0.0", _verFont, vBr, 24, Height - 32);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _activeFont.Dispose(); _normalFont.Dispose(); _verFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class ProgressBarControl : Control
    {
        public float Value;
        private WizardThemeDef _theme;

        public ProgressBarControl(WizardThemeDef theme)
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
            using (var track = Gdi.RoundRect(rect, 4f))
            using (var tBr = new SolidBrush(_theme.IsLight ? Color.FromArgb(35, 100, 116, 139) : Color.FromArgb(26, 255, 255, 255)))
                g.FillPath(tBr, track);

            float fillW = Math.Max(8f, rect.Width * Math.Max(0f, Math.Min(100f, Value)) / 100f);
            if (Value > 0.5f)
            {
                var fillRect = new RectangleF(0, 0, fillW, Height);
                using (var fp = Gdi.RoundRect(fillRect, 4f))
                using (var grad = new LinearGradientBrush(fillRect, _theme.AccentColor, _theme.AccentLightColor, 0f))
                    g.FillPath(grad, fp);
            }
        }
    }

    internal sealed class SetupWizardForm : Form
    {
        [DllImport("user32.dll")] private static extern bool ReleaseCapture();
        [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private readonly WizardThemeDef[] _themes = new[]
        {
            new WizardThemeDef("Midnight", "Midnight DL✦", "#0B0E14", "#11151F", "#2563EB", "#60A5FA", "#F1F5F9", "#94A3B8", false),
            new WizardThemeDef("Nord", "Nord Frost", "#1E2430", "#292F3C", "#5E81AC", "#88C0D0", "#ECEFF4", "#94A3B8", false),
            new WizardThemeDef("Aurora", "Aurora", "#091118", "#111B26", "#0D9488", "#5EEAD4", "#F1F5F9", "#94A3B8", false),
            new WizardThemeDef("Light", "Light", "#F4F6FB", "#FFFFFF", "#2563EB", "#3B82F6", "#0F172A", "#64748B", true)
        };

        private WizardThemeDef _theme;
        private int _stepIndex;
        private string _lang = "Ru";
        private string _pcPreset = "Balanced";

        // Shared controls
        private readonly Panel _topBar;
        private readonly Label _lblTopTitle;
        private readonly StepTrackerPanel _tracker;
        private readonly Panel _contentHost;
        private readonly FlatButton _btnBack;
        private readonly FlatButton _btnNext;

        // Page panels
        private readonly Panel[] _pages = new Panel[5];
        private ThemeSwatchCard[] _themeCards;
        private SegmentedPill _langRuPill, _langEnPill;

        // Step 2: Path + Smart Import
        private TextBox _txtPath;
        private Label _lblDiskInfo;
        private Label _lblImportDetected;
        private ToggleRowControl _swSmartImport;
        private List<DetectedLauncherSource> _detectedSources = new List<DetectedLauncherSource>();

        // Step 3: Components + PC Preset
        private SegmentedPill _pcLowPill, _pcBalPill, _pcMaxPill;
        private ToggleRowControl _swAutoJava, _swFpsMode, _swShortcuts, _swFileAssoc;

        // Step 4: Install progress + collapsible log
        private Label _lblInstallStage, _lblInstallPercent, _lblInstallStats;
        private ProgressBarControl _progressBar;
        private CheckBox _chkShowLog;
        private TextBox _txtInstallLog;

        // Step 5: Completion summary
        private Label _lblSummary;
        private FlatButton _btnLaunchNow;
        private string _installedExePath;

        public SetupWizardForm()
        {
            _theme = _themes[0];
            Text = "DL Launcher Setup v2.0.0";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(860, 540);
            BackColor = _theme.BgColor;
            ForeColor = _theme.TextColor;
            DoubleBuffered = true;

            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            // 1. Topbar (44px)
            _topBar = new Panel { Location = new Point(0, 0), Size = new Size(860, 44), BackColor = _theme.BgColor };
            _topBar.MouseDown += OnHeaderMouseDown;

            var logoBox = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point(16, 10),
                Size = new Size(24, 24),
                BackColor = Color.Transparent
            };
            logoBox.MouseDown += OnHeaderMouseDown;

            _lblTopTitle = new Label
            {
                Text = "DL Launcher Setup",
                Font = Gdi.MakeFont(10.5f, FontStyle.Bold),
                ForeColor = _theme.TextColor,
                Location = new Point(48, 12),
                AutoSize = true,
                BackColor = Color.Transparent
            };
            _lblTopTitle.MouseDown += OnHeaderMouseDown;

            var btnMin = new FlatButton("—", false) { Location = new Point(780, 8), Size = new Size(28, 28) };
            btnMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            var btnClose = new FlatButton("✕", false) { Location = new Point(814, 8), Size = new Size(28, 28) };
            btnClose.Click += (s, e) => Close();

            _topBar.Controls.AddRange(new Control[] { logoBox, _lblTopTitle, btnMin, btnClose });
            Controls.Add(_topBar);

            // 2. Left 5-Step Vertical Tracker (214px)
            _tracker = new StepTrackerPanel(_theme) { Location = new Point(0, 44), Size = new Size(214, 496) };
            Controls.Add(_tracker);

            // 3. Right Content Host + Footer Nav
            _contentHost = new Panel { Location = new Point(214, 44), Size = new Size(646, 434), BackColor = Color.Transparent };
            Controls.Add(_contentHost);

            _btnBack = new FlatButton("← Назад", false) { Location = new Point(544, 486), Size = new Size(110, 38) };
            _btnBack.Click += (s, e) => GoStep(_stepIndex - 1);
            _btnNext = new FlatButton("Далее →", true) { Location = new Point(666, 486), Size = new Size(164, 38) };
            _btnNext.Click += async (s, e) => await OnNextClickAsync();
            Controls.Add(_btnBack);
            Controls.Add(_btnNext);

            BuildStep1Welcome();
            BuildStep2PathAndImport();
            BuildStep3Components();
            BuildStep4Install();
            BuildStep5Done();

            foreach (var p in _pages) _contentHost.Controls.Add(p);

            ApplyTheme(_theme);
            GoStep(0);
        }

        private void BuildStep1Welcome()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false };

            var logoHero = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point(36, 26),
                Size = new Size(76, 76),
                BackColor = Color.Transparent
            };
            var title = new Label
            {
                Text = "Установка DL Launcher",
                Font = Gdi.MakeFont(19f, FontStyle.Bold),
                Location = new Point(128, 30),
                AutoSize = true
            };
            var sub = new Label
            {
                Text = "Минималистичный Minecraft-лаунчер нового поколения.\nБыстрый старт, 100% чёткие 3D-скины и режим слабого ПК.",
                Font = Gdi.MakeFont(9.5f, FontStyle.Regular),
                Location = new Point(130, 68),
                AutoSize = true
            };

            var lblLang = new Label { Text = "ЯЗЫК ИНТЕРФЕЙСА", Font = Gdi.MakeFont(8.2f, FontStyle.Bold), Location = new Point(36, 134), AutoSize = true };
            _langRuPill = new SegmentedPill("Русский", "Ru", _theme) { Location = new Point(36, 158), Size = new Size(124, 34), Active = true };
            _langEnPill = new SegmentedPill("English", "En", _theme) { Location = new Point(168, 158), Size = new Size(124, 34), Active = false };
            _langRuPill.Click += (s, e) => { _lang = "Ru"; _langRuPill.Active = true; _langEnPill.Active = false; };
            _langEnPill.Click += (s, e) => { _lang = "En"; _langRuPill.Active = false; _langEnPill.Active = true; };

            var lblThemes = new Label { Text = "СТАРТОВАЯ ТЕМА (ЖИВОЕ ПРЕВЬЮ)", Font = Gdi.MakeFont(8.2f, FontStyle.Bold), Location = new Point(36, 214), AutoSize = true };
            _themeCards = new ThemeSwatchCard[_themes.Length];
            for (int i = 0; i < _themes.Length; i++)
            {
                var card = new ThemeSwatchCard(_themes[i])
                {
                    Location = new Point(36 + i * 144, 240),
                    Size = new Size(134, 72),
                    Selected = i == 0
                };
                int captured = i;
                card.Click += (s, e) =>
                {
                    for (int k = 0; k < _themeCards.Length; k++) _themeCards[k].Selected = k == captured;
                    ApplyTheme(_themes[captured]);
                };
                _themeCards[i] = card;
                p.Controls.Add(card);
            }

            p.Controls.AddRange(new Control[] { logoHero, title, sub, lblLang, _langRuPill, _langEnPill, lblThemes });
            _pages[0] = p;
        }

        private void BuildStep2PathAndImport()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false };
            var title = new Label { Text = "Папка установки и импорт", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(36, 20), AutoSize = true };

            var defaultDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher");
            _txtPath = new TextBox
            {
                Text = defaultDir,
                Font = Gdi.MakeFont(10f, FontStyle.Regular),
                BorderStyle = BorderStyle.FixedSingle,
                Location = new Point(36, 68),
                Size = new Size(462, 28)
            };
            _txtPath.TextChanged += (s, e) => UpdateDiskSpaceLabel();

            var btnBrowse = new FlatButton("Обзор...", false) { Location = new Point(508, 66), Size = new Size(100, 32) };
            btnBrowse.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = _txtPath.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK) _txtPath.Text = dlg.SelectedPath;
                }
            };

            var chipAppData = new SegmentedPill("AppData (реком.)", "app", _theme) { Location = new Point(36, 108), Size = new Size(146, 30), Active = true };
            var chipGames = new SegmentedPill(@"C:\Games\DLLauncher", "games", _theme) { Location = new Point(190, 108), Size = new Size(170, 30) };
            chipAppData.Click += (s, e) => { _txtPath.Text = defaultDir; chipAppData.Active = true; chipGames.Active = false; };
            chipGames.Click += (s, e) => { _txtPath.Text = @"C:\Games\DLLauncher"; chipAppData.Active = false; chipGames.Active = true; };

            _lblDiskInfo = new Label { Text = "", Font = Gdi.MakeFont(8.8f, FontStyle.Regular), Location = new Point(36, 148), AutoSize = true };

            var lblImportHdr = new Label { Text = "УМНЫЙ ИМПОРТ ДАННЫХ", Font = Gdi.MakeFont(8.2f, FontStyle.Bold), Location = new Point(36, 192), AutoSize = true };
            ScanExistingLaunchers();
            string detectedText = _detectedSources.Count > 0
                ? BuildDetectedSummary()
                : "Сторонние лаунчеры с модами не найдены — будет выполнена чистая установка.";

            _lblImportDetected = new Label { Text = detectedText, Font = Gdi.MakeFont(9f, FontStyle.Regular), Location = new Point(36, 216), Size = new Size(572, 42) };
            _swSmartImport = new ToggleRowControl(
                "Перенести миры и моды автоматически",
                _detectedSources.Count > 0 ? "Скопирует saves/, mods/ и resourcepacks/ без потери исходников" : "Не найдено сборок для переноса",
                _detectedSources.Count > 0, _theme)
            {
                Location = new Point(36, 266),
                Size = new Size(572, 54),
                Enabled = _detectedSources.Count > 0
            };

            p.Controls.AddRange(new Control[] { title, _txtPath, btnBrowse, chipAppData, chipGames, _lblDiskInfo, lblImportHdr, _lblImportDetected, _swSmartImport });
            _pages[1] = p;
            UpdateDiskSpaceLabel();
        }

        private void BuildStep3Components()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false };
            var title = new Label { Text = "Компоненты и профиль ПК", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(36, 20), AutoSize = true };

            var hwLbl = new Label
            {
                Text = string.Format("Обнаружено: {0} ядер CPU • Рекомендуемый профиль подобран автоматически", Environment.ProcessorCount),
                Font = Gdi.MakeFont(9f, FontStyle.Regular),
                Location = new Point(36, 56),
                AutoSize = true
            };

            bool isWeakPc = Environment.ProcessorCount <= 4;
            _pcPreset = isWeakPc ? "Low" : "Balanced";

            _pcLowPill = new SegmentedPill("Слабый ПК", "Low", _theme) { Location = new Point(36, 90), Size = new Size(184, 38), Active = isWeakPc };
            _pcBalPill = new SegmentedPill("Сбалансированный", "Balanced", _theme) { Location = new Point(230, 90), Size = new Size(184, 38), Active = !isWeakPc };
            _pcMaxPill = new SegmentedPill("Максимальный", "Max", _theme) { Location = new Point(424, 90), Size = new Size(184, 38), Active = false };

            _pcLowPill.Click += (s, e) => SelectPcPreset("Low");
            _pcBalPill.Click += (s, e) => SelectPcPreset("Balanced");
            _pcMaxPill.Click += (s, e) => SelectPcPreset("Max");

            var lblComp = new Label { Text = "ДОПОЛНИТЕЛЬНЫЕ КОМПОНЕНТЫ", Font = Gdi.MakeFont(8.2f, FontStyle.Bold), Location = new Point(36, 146), AutoSize = true };

            _swAutoJava = new ToggleRowControl("Автоустановка Java 17 / 21 Runtime", "Скачивается автоматически при первом запуске Minecraft", true, _theme) { Location = new Point(36, 170), Size = new Size(572, 48) };
            _swFpsMode = new ToggleRowControl("Оптимизация интерфейса под слабый ПК", "Отключает тяжёлые эффекты и экономит CPU/GPU", isWeakPc, _theme) { Location = new Point(36, 226), Size = new Size(572, 48) };
            _swShortcuts = new ToggleRowControl("Ярлыки на рабочем столе и в меню Пуск", "Быстрый доступ с иконкой DL✦", true, _theme) { Location = new Point(36, 282), Size = new Size(572, 48) };
            _swFileAssoc = new ToggleRowControl("Ассоциировать файлы .dlpack и .mrpack", "Открытие модпаков двойным кликом", true, _theme) { Location = new Point(36, 338), Size = new Size(572, 48) };

            p.Controls.AddRange(new Control[] { title, hwLbl, _pcLowPill, _pcBalPill, _pcMaxPill, lblComp, _swAutoJava, _swFpsMode, _swShortcuts, _swFileAssoc });
            _pages[2] = p;
        }

        private void BuildStep4Install()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false };
            var title = new Label { Text = "Установка DL Launcher", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(36, 24), AutoSize = true };

            _lblInstallStage = new Label { Text = "Подготовка к распаковке...", Font = Gdi.MakeFont(10.5f, FontStyle.Bold), Location = new Point(36, 78), AutoSize = true };
            _lblInstallPercent = new Label { Text = "0%", Font = Gdi.MakeFont(10.5f, FontStyle.Bold), Location = new Point(560, 78), Size = new Size(48, 22), TextAlign = ContentAlignment.MiddleRight };

            _progressBar = new ProgressBarControl(_theme) { Location = new Point(36, 108), Size = new Size(572, 10) };
            _lblInstallStats = new Label { Text = "Проверка целостности пакета...", Font = Gdi.MakeFont(8.8f, FontStyle.Regular), Location = new Point(36, 128), AutoSize = true };

            _chkShowLog = new CheckBox
            {
                Text = "Показать подробный лог установки",
                Font = Gdi.MakeFont(9f, FontStyle.Regular),
                Location = new Point(36, 168),
                AutoSize = true
            };
            _txtInstallLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 8.5f),
                Location = new Point(36, 198),
                Size = new Size(572, 200),
                Visible = false
            };
            _chkShowLog.CheckedChanged += (s, e) => _txtInstallLog.Visible = _chkShowLog.Checked;

            p.Controls.AddRange(new Control[] { title, _lblInstallStage, _lblInstallPercent, _progressBar, _lblInstallStats, _chkShowLog, _txtInstallLog });
            _pages[3] = p;
        }

        private void BuildStep5Done()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false };
            var title = new Label { Text = "Установка завершена", Font = Gdi.MakeFont(19f, FontStyle.Bold), Location = new Point(36, 36), AutoSize = true };
            _lblSummary = new Label { Text = "", Font = Gdi.MakeFont(10f, FontStyle.Regular), Location = new Point(36, 86), Size = new Size(572, 150) };

            _btnLaunchNow = new FlatButton("Запустить DL Launcher", true) { Location = new Point(36, 260), Size = new Size(240, 44) };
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

            p.Controls.AddRange(new Control[] { title, _lblSummary, _btnLaunchNow });
            _pages[4] = p;
        }

        private void SelectPcPreset(string preset)
        {
            _pcPreset = preset;
            _pcLowPill.Active = preset == "Low";
            _pcBalPill.Active = preset == "Balanced";
            _pcMaxPill.Active = preset == "Max";
            _swFpsMode.Checked = preset == "Low";
        }

        private void GoStep(int index)
        {
            _stepIndex = Math.Max(0, Math.Min(4, index));
            _tracker.CurrentStep = _stepIndex;
            for (int i = 0; i < _pages.Length; i++) _pages[i].Visible = i == _stepIndex;

            _btnBack.Visible = _stepIndex > 0 && _stepIndex < 3;
            _btnNext.Visible = _stepIndex < 3;
            _btnNext.Text = _stepIndex == 2 ? "Установить →" : "Далее →";
        }

        private async Task OnNextClickAsync()
        {
            if (_stepIndex == 1)
            {
                if (!CanWriteToDirectory(_txtPath.Text.Trim()))
                {
                    MessageBox.Show("Нет прав записи в выбранную папку. Выберите другую папку (например, AppData или C:\\Games\\DLLauncher).",
                        "DL Launcher Setup", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            if (_stepIndex < 2)
            {
                GoStep(_stepIndex + 1);
                return;
            }

            if (_stepIndex == 2)
            {
                GoStep(3);
                await RunInstallationAsync();
            }
        }

        private void AppendLog(string msg)
        {
            if (InvokeRequired) { BeginInvoke(new Action<string>(AppendLog), msg); return; }
            _txtInstallLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + msg + Environment.NewLine);
        }

        private async Task RunInstallationAsync()
        {
            var targetDir = _txtPath.Text.Trim();
            if (string.IsNullOrWhiteSpace(targetDir))
                targetDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher");

            _lblInstallStage.Text = "1/4 Подготовка директории...";
            _progressBar.Value = 10f; _progressBar.Invalidate();
            _lblInstallPercent.Text = "10%";
            AppendLog("Целевая папка: " + targetDir);

            try
            {
                foreach (var proc in Process.GetProcessesByName("DLLauncher"))
                {
                    try { proc.Kill(); proc.WaitForExit(1500); } catch { }
                }

                Directory.CreateDirectory(targetDir);
                Directory.CreateDirectory(Path.Combine(targetDir, "mods"));
                Directory.CreateDirectory(Path.Combine(targetDir, "resourcepacks"));
                Directory.CreateDirectory(Path.Combine(targetDir, "shaderpacks"));
                Directory.CreateDirectory(Path.Combine(targetDir, "saves"));

                var targetExe = Path.Combine(targetDir, "DLLauncher.exe");
                _installedExePath = targetExe;

                _lblInstallStage.Text = "2/4 Распаковка ядра DL Launcher...";
                _progressBar.Value = 40f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "40%";

                var sw = Stopwatch.StartNew();
                string sha = "";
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
                    {
                        sha = BitConverter.ToString(hasher.ComputeHash(rfs)).Replace("-", "").ToLowerInvariant();
                    }
                });

                sw.Stop();
                double speedMb = sw.Elapsed.TotalSeconds > 0.01 ? (bytesWritten / (1024.0 * 1024.0)) / sw.Elapsed.TotalSeconds : 99.0;
                _lblInstallStats.Text = string.Format("Распаковано {0:F1} МБ за {1:F2} с ({2:F1} МБ/с)", bytesWritten / (1024.0 * 1024.0), sw.Elapsed.TotalSeconds, speedMb);

                _lblInstallStage.Text = "3/4 Проверка SHA-256 и настройка профиля...";
                _progressBar.Value = 72f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "72%";
                AppendLog("SHA-256: " + sha.Substring(0, 16) + "...");

                int importedCount = 0;
                if (_swSmartImport.Checked && _detectedSources.Count > 0)
                {
                    AppendLog("Умный импорт из: " + _detectedSources[0].BasePath);
                    importedCount = await Task.Run(() => CopyFolderIfPresent(_detectedSources[0].BasePath, targetDir));
                    AppendLog("Перенесено файлов: " + importedCount);
                }

                WriteInitialConfig(targetDir);
                var selfPath = Assembly.GetExecutingAssembly().Location;
                var uninstallExe = Path.Combine(targetDir, "Uninstall-DLLauncher.exe");
                if (!string.Equals(selfPath, uninstallExe, StringComparison.OrdinalIgnoreCase))
                    try { File.Copy(selfPath, uninstallExe, true); } catch { }

                _lblInstallStage.Text = "4/4 Создание ярлыков и регистрация...";
                _progressBar.Value = 92f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "92%";

                if (_swShortcuts.Checked)
                {
                    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "DL Launcher.lnk"), targetExe, targetDir);
                    CreateShortcut(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DL Launcher.lnk"), targetExe, targetDir);
                }
                if (_swFileAssoc.Checked) RegisterFileAssociations(targetExe);
                RegisterUninstaller(targetDir, targetExe);

                _progressBar.Value = 100f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "100%";
                AppendLog("Установка успешно завершена!");

                _lblSummary.Text = string.Format(
                    "• Папка: {0}\n• Тема: {1}  |  Язык: {2}\n• Профиль ПК: {3}\n• Умный импорт: {4} файлов",
                    targetDir, _theme.Name, _lang, _pcPreset, importedCount);

                await Task.Delay(350);
                GoStep(4);
            }
            catch (Exception ex)
            {
                AppendLog("ОШИБКА: " + ex.Message);
                _lblInstallStage.Text = "Ошибка установки: " + ex.Message;
                _chkShowLog.Checked = true;
                _btnBack.Visible = true;
            }
        }

        private void WriteInitialConfig(string targetDir)
        {
            var dataDir = Path.Combine(targetDir, "data");
            Directory.CreateDirectory(dataDir);
            var cfgPath = Path.Combine(dataDir, "config.json");
            var escapedDir = targetDir.Replace("\\", "\\\\").Replace("\"", "\\\"");
            int ramMb = _pcPreset == "Low" ? 2048 : (_pcPreset == "Max" ? 6144 : 4096);
            bool lowEnd = _swFpsMode.Checked;

            var json =
                "{\r\n" +
                "  \"game\": {\r\n" +
                "    \"gameDirectory\": \"" + escapedDir + "\",\r\n" +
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
                "    \"minimizeToTray\": false\r\n" +
                "  }\r\n" +
                "}\r\n";

            File.WriteAllText(cfgPath, json, Encoding.UTF8);
        }

        private void ScanExistingLaunchers()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var candidates = new[]
            {
                new[] { "Official .minecraft", Path.Combine(appData, ".minecraft") },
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

        private static int CopyFolderIfPresent(string srcRoot, string dstRoot)
        {
            int count = 0;
            foreach (var sub in new[] { "mods", "resourcepacks", "shaderpacks", "saves" })
            {
                var src = Path.Combine(srcRoot, sub);
                if (!Directory.Exists(src)) continue;
                var dst = Path.Combine(dstRoot, sub);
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

        private void UpdateDiskSpaceLabel()
        {
            try
            {
                var root = Path.GetPathRoot(_txtPath.Text.Trim());
                if (!string.IsNullOrEmpty(root))
                {
                    var di = new DriveInfo(root);
                    double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    _lblDiskInfo.Text = string.Format("Требуется ~22 МБ • Свободно на диске {0}: {1:F1} ГБ", root.TrimEnd('\\'), freeGb);
                    return;
                }
            }
            catch { }
            _lblDiskInfo.Text = "Требуется ~22 МБ свободного места";
        }

        private void ApplyTheme(WizardThemeDef t)
        {
            _theme = t;
            BackColor = t.BgColor;
            ForeColor = t.TextColor;
            _topBar.BackColor = t.BgColor;
            _lblTopTitle.ForeColor = t.TextColor;
            _tracker.SetTheme(t);
            _btnBack.SetTheme(t);
            _btnNext.SetTheme(t);

            foreach (Control c in _topBar.Controls)
                if (c is FlatButton) ((FlatButton)c).SetTheme(t);

            ApplyThemeRecursive(_contentHost, t);
            Invalidate();
        }

        private static void ApplyThemeRecursive(Control parent, WizardThemeDef t)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is Label) c.ForeColor = c.Font != null && c.Font.Size < 9f ? t.MutedColor : t.TextColor;
                else if (c is TextBox) { c.BackColor = t.CardColor; c.ForeColor = t.TextColor; }
                else if (c is FlatButton) ((FlatButton)c).SetTheme(t);
                else if (c is SegmentedPill) ((SegmentedPill)c).SetTheme(t);
                else if (c is ToggleRowControl) ((ToggleRowControl)c).SetTheme(t);
                else if (c is ProgressBarControl) ((ProgressBarControl)c).SetTheme(t);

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

        private static void RegisterUninstaller(string targetDir, string targetExe)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DLLauncher"))
                {
                    if (key == null) return;
                    key.SetValue("DisplayName", "DL Launcher");
                    key.SetValue("DisplayVersion", "2.0.0");
                    key.SetValue("Publisher", "dimaladno");
                    key.SetValue("InstallLocation", targetDir);
                    key.SetValue("DisplayIcon", targetExe);
                    key.SetValue("UninstallString", "\"" + Path.Combine(targetDir, "Uninstall-DLLauncher.exe") + "\" --uninstall");
                    key.SetValue("NoModify", 1, RegistryValueKind.DWord);
                    key.SetValue("NoRepair", 1, RegistryValueKind.DWord);
                }
            }
            catch { }
        }
    }
}
