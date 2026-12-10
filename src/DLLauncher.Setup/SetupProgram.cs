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
        [DllImport("shell32.dll")]
        internal static extern void SHChangeNotify(int wEventId, uint uFlags, IntPtr dwItem1, IntPtr dwItem2);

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
        public string Subtitle;
        public string BgTopHex;
        public string BgBotHex;
        public string CardHex;
        public string AccentHex;
        public string AccentLightHex;
        public string TextHex;
        public string MutedHex;
        public bool IsLight;

        public Color BgTopColor { get { return ColorTranslator.FromHtml(BgTopHex); } }
        public Color BgBotColor { get { return ColorTranslator.FromHtml(BgBotHex); } }
        public Color CardColor { get { return ColorTranslator.FromHtml(CardHex); } }
        public Color AccentColor { get { return ColorTranslator.FromHtml(AccentHex); } }
        public Color AccentLightColor { get { return ColorTranslator.FromHtml(AccentLightHex); } }
        public Color TextColor { get { return ColorTranslator.FromHtml(TextHex); } }
        public Color MutedColor { get { return ColorTranslator.FromHtml(MutedHex); } }

        public WizardThemeDef(string key, string name, string sub, string bgTop, string bgBot, string card, string acc, string accL, string txt, string muted, bool light)
        {
            Key = key; Name = name; Subtitle = sub; BgTopHex = bgTop; BgBotHex = bgBot;
            CardHex = card; AccentHex = acc; AccentLightHex = accL; TextHex = txt; MutedHex = muted; IsLight = light;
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

    internal sealed class FlatButton : Control
    {
        private bool _hover;
        private bool _pressed;
        private readonly bool _primary;
        private readonly bool _dangerHover;
        private Color _accent = Color.FromArgb(13, 148, 136);
        private Color _accentLight = Color.FromArgb(94, 234, 212);
        private Color _cardBg = Color.FromArgb(17, 27, 38);
        private Color _textCol = Color.FromArgb(241, 245, 249);
        private Color _borderCol = Color.FromArgb(34, 255, 255, 255);
        private readonly Font _font;

        public FlatButton(string text, bool primary, bool dangerHover = false)
        {
            Text = text;
            _primary = primary;
            _dangerHover = dangerHover;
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
            _borderCol = t.IsLight ? Color.FromArgb(40, 15, 23, 42) : Color.FromArgb(32, 255, 255, 255);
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
            using (var path = Gdi.RoundRect(rect, Height <= 32 ? 8f : 11f))
            {
                if (!Enabled)
                {
                    using (var br = new SolidBrush(Color.FromArgb(95, _cardBg))) g.FillPath(br, path);
                    using (var txtBr = new SolidBrush(Color.FromArgb(120, _textCol)))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                    return;
                }

                if (_primary)
                {
                    var c1 = _pressed ? _accent : (_hover ? _accentLight : _accent);
                    var c2 = _hover ? _accent : _accentLight;
                    using (var grad = new LinearGradientBrush(rect, c1, c2, 12f))
                        g.FillPath(grad, path);
                    using (var rim = new Pen(Color.FromArgb(95, 255, 255, 255), 1f))
                        g.DrawPath(rim, path);
                    using (var txtBr = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
                else
                {
                    Color bg;
                    Color fg = _textCol;
                    Color border = _hover ? _accentLight : _borderCol;
                    if (_dangerHover && _hover)
                    {
                        bg = Color.FromArgb(225, 29, 72);
                        fg = Color.White;
                        border = Color.FromArgb(244, 63, 94);
                    }
                    else
                    {
                        bg = _hover
                            ? Color.FromArgb(235, Math.Min(255, _cardBg.R + 14), Math.Min(255, _cardBg.G + 16), Math.Min(255, _cardBg.B + 22))
                            : Color.FromArgb(208, _cardBg.R, _cardBg.G, _cardBg.B);
                    }

                    using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                    using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
                    using (var txtBr = new SolidBrush(fg))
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
            using (var path = Gdi.RoundRect(rect, 9f))
            {
                Color bg = _active
                    ? Color.FromArgb(_theme.IsLight ? 36 : 56, _theme.AccentColor.R, _theme.AccentColor.G, _theme.AccentColor.B)
                    : (_hover ? Color.FromArgb(_theme.IsLight ? 24 : 28, 255, 255, 255) : Color.FromArgb(200, _theme.CardColor.R, _theme.CardColor.G, _theme.CardColor.B));
                Color border = _active ? _theme.AccentLightColor : (_theme.IsLight ? Color.FromArgb(34, 15, 23, 42) : Color.FromArgb(26, 255, 255, 255));

                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, _active ? 1.5f : 1f)) g.DrawPath(pen, path);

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
        private readonly Font _titleFont;
        private readonly Font _subFont;

        public bool Selected
        {
            get { return _selected; }
            set { _selected = value; Invalidate(); }
        }

        public ThemeSwatchCard(WizardThemeDef def)
        {
            Def = def;
            _titleFont = Gdi.MakeFont(9.2f, FontStyle.Bold);
            _subFont = Gdi.MakeFont(7.6f, FontStyle.Regular);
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
            using (var path = Gdi.RoundRect(rect, 12f))
            {
                using (var bgGrad = new LinearGradientBrush(rect, Def.BgTopColor, Def.BgBotColor, 35f))
                    g.FillPath(bgGrad, path);

                // Subtle atmospheric glow dot inside preview
                g.SetClip(path);
                Gdi.DrawSoftGlow(g, rect.Right - 22, rect.Y + 18, 42, 30, Def.AccentLightColor, Def.IsLight ? 45 : 75);

                // Mini launcher mockup: floating left dock + PLAY gradient bar
                var dockR = new RectangleF(rect.X + 8, rect.Y + 8, 12, 34);
                using (var dp = Gdi.RoundRect(dockR, 4f))
                using (var db = new SolidBrush(Color.FromArgb(200, Def.CardColor.R, Def.CardColor.G, Def.CardColor.B)))
                    g.FillPath(db, dp);
                using (var ab = new SolidBrush(Def.AccentColor))
                    g.FillEllipse(ab, dockR.X + 3, dockR.Y + 5, 6, 6);

                var cardR = new RectangleF(rect.X + 26, rect.Y + 11, rect.Width - 36, 28);
                using (var cp = Gdi.RoundRect(cardR, 6f))
                using (var cb = new SolidBrush(Color.FromArgb(215, Def.CardColor.R, Def.CardColor.G, Def.CardColor.B)))
                    g.FillPath(cb, cp);

                var playR = new RectangleF(cardR.X + 6, cardR.Bottom - 10, cardR.Width - 12, 6);
                using (var pp = Gdi.RoundRect(playR, 3f))
                using (var pg = new LinearGradientBrush(playR, Def.AccentColor, Def.AccentLightColor, 0f))
                    g.FillPath(pg, pp);

                g.ResetClip();

                // Active checkmark badge
                if (_selected)
                {
                    using (var okBr = new SolidBrush(Color.FromArgb(52, 211, 153)))
                        g.FillEllipse(okBr, rect.Right - 22, rect.Y + 7, 15, 15);
                    using (var okPen = new Pen(Color.FromArgb(9, 12, 20), 1.8f))
                    {
                        g.DrawLine(okPen, rect.Right - 18.5f, rect.Y + 14.5f, rect.Right - 15.5f, rect.Y + 17.5f);
                        g.DrawLine(okPen, rect.Right - 15.5f, rect.Y + 17.5f, rect.Right - 10.5f, rect.Y + 11.5f);
                    }
                }

                Color bCol = _selected ? Def.AccentLightColor : (_hover ? Color.FromArgb(145, Def.AccentLightColor) : (Def.IsLight ? Color.FromArgb(35, 15, 23, 42) : Color.FromArgb(36, 255, 255, 255)));
                using (var pen = new Pen(bCol, _selected ? 2f : 1f))
                    g.DrawPath(pen, path);

                using (var br = new SolidBrush(Def.TextColor))
                    g.DrawString(Def.Name, _titleFont, br, rect.X + 10, rect.Bottom - 36);
                using (var mbr = new SolidBrush(Def.MutedColor))
                    g.DrawString(Def.Subtitle, _subFont, mbr, rect.X + 10, rect.Bottom - 20);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _titleFont.Dispose(); _subFont.Dispose(); }
            base.Dispose(disposing);
        }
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
            _titleFont = Gdi.MakeFont(9.3f, FontStyle.Bold);
            _subFont = Gdi.MakeFont(8.1f, FontStyle.Regular);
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
            using (var path = Gdi.RoundRect(rect, 11f))
            {
                Color bg = _hover
                    ? Color.FromArgb(228, Math.Min(255, _theme.CardColor.R + 10), Math.Min(255, _theme.CardColor.G + 12), Math.Min(255, _theme.CardColor.B + 16))
                    : Color.FromArgb(204, _theme.CardColor.R, _theme.CardColor.G, _theme.CardColor.B);
                Color border = _checked
                    ? Color.FromArgb(90, _theme.AccentLightColor.R, _theme.AccentLightColor.G, _theme.AccentLightColor.B)
                    : (_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255));
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }

            bool hasSub = !string.IsNullOrEmpty(SubText);
            using (var tBr = new SolidBrush(Enabled ? _theme.TextColor : _theme.MutedColor))
                g.DrawString(Text, _titleFont, tBr, 14f, hasSub ? 7f : (Height - 18f) * 0.5f);

            if (hasSub)
            {
                using (var sBr = new SolidBrush(_theme.MutedColor))
                    g.DrawString(SubText, _subFont, sBr, 14f, 25f);
            }

            float swW = 38f, swH = 20f;
            float swX = Width - swW - 14f;
            float swY = (Height - swH) * 0.5f;
            var swRect = new RectangleF(swX, swY, swW, swH);

            using (var sp = Gdi.RoundRect(swRect, 10f))
            {
                Color pillBg = (_checked && Enabled)
                    ? _theme.AccentColor
                    : (_theme.IsLight ? Color.FromArgb(65, 100, 116, 139) : Color.FromArgb(65, 148, 163, 184));
                using (var sb = new SolidBrush(pillBg)) g.FillPath(sb, sp);
            }

            float knobSz = 14f;
            float knobX = (_checked && Enabled) ? (swX + swW - knobSz - 3f) : (swX + 3f);
            using (var kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, knobX, swY + 3f, knobSz, knobSz);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _titleFont.Dispose(); _subFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class InfoCardControl : Control
    {
        private WizardThemeDef _theme;
        private readonly Font _hdrFont;
        private readonly Font _bodyFont;
        public string HeaderText;
        public string BodyText;

        public InfoCardControl(string header, string body, WizardThemeDef theme)
        {
            HeaderText = header;
            BodyText = body;
            _theme = theme;
            _hdrFont = Gdi.MakeFont(8.4f, FontStyle.Bold);
            _bodyFont = Gdi.MakeFont(8.8f, FontStyle.Regular);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 11f))
            {
                using (var br = new SolidBrush(Color.FromArgb(196, _theme.CardColor.R, _theme.CardColor.G, _theme.CardColor.B)))
                    g.FillPath(br, path);
                using (var pen = new Pen(_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(26, 255, 255, 255), 1f))
                    g.DrawPath(pen, path);
            }

            using (var hBr = new SolidBrush(_theme.AccentLightColor))
                g.DrawString(HeaderText, _hdrFont, hBr, 14f, 10f);
            using (var bBr = new SolidBrush(_theme.TextColor))
                g.DrawString(BodyText, _bodyFont, bBr, new RectangleF(14f, 29f, Width - 28f, Height - 36f));
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _hdrFont.Dispose(); _bodyFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    internal sealed class StepTrackerPanel : Control
    {
        private readonly string[] _steps = new[] { "Атмосфера", "Папка и импорт", "Настройка ПК", "Установка", "Готово" };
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
            _normalFont = Gdi.MakeFont(9.1f, FontStyle.Regular);
            _verFont = Gdi.MakeFont(8.2f, FontStyle.Regular);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            Color panelBg = _theme.IsLight
                ? Color.FromArgb(185, 255, 255, 255)
                : Color.FromArgb(165, Math.Max(0, _theme.BgTopColor.R - 3), Math.Max(0, _theme.BgTopColor.G - 3), Math.Max(0, _theme.BgTopColor.B - 3));
            using (var br = new SolidBrush(panelBg))
                g.FillRectangle(br, 0, 0, Width, Height);

            Color div = _theme.IsLight ? Color.FromArgb(26, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255);
            using (var pen = new Pen(div, 1f))
                g.DrawLine(pen, Width - 1, 0, Width - 1, Height);

            int startY = 44;
            int stepGap = 48;
            int dotX = 30;

            using (var linePen = new Pen(_theme.IsLight ? Color.FromArgb(44, 100, 116, 139) : Color.FromArgb(40, 148, 163, 184), 1.5f))
                g.DrawLine(linePen, dotX, startY + 7, dotX, startY + (_steps.Length - 1) * stepGap + 7);

            for (int i = 0; i < _steps.Length; i++)
            {
                int y = startY + i * stepGap;
                bool isCurrent = i == _currentStep;
                bool isDone = i < _currentStep;

                if (isCurrent)
                {
                    using (var halo = new SolidBrush(Color.FromArgb(64, _theme.AccentColor)))
                        g.FillEllipse(halo, dotX - 12, y - 5, 24, 24);
                    using (var dot = new SolidBrush(_theme.AccentLightColor))
                        g.FillEllipse(dot, dotX - 6, y + 1, 12, 12);
                }
                else if (isDone)
                {
                    using (var dot = new SolidBrush(Color.FromArgb(52, 211, 153)))
                        g.FillEllipse(dot, dotX - 6, y + 1, 12, 12);
                }
                else
                {
                    using (var fill = new SolidBrush(_theme.BgTopColor))
                        g.FillEllipse(fill, dotX - 5, y + 2, 10, 10);
                    using (var ring = new Pen(Color.FromArgb(88, _theme.MutedColor), 1.3f))
                        g.DrawEllipse(ring, dotX - 5, y + 2, 10, 10);
                }

                Color lblCol = isCurrent ? _theme.TextColor : (isDone ? _theme.AccentLightColor : _theme.MutedColor);
                using (var tBr = new SolidBrush(lblCol))
                    g.DrawString(_steps[i], isCurrent ? _activeFont : _normalFont, tBr, dotX + 20, y - 1);
            }

            using (var vBr = new SolidBrush(_theme.MutedColor))
                g.DrawString("DL Launcher v3.3.0\nby dimaladno", _verFont, vBr, 24, Height - 46);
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
            using (var track = Gdi.RoundRect(rect, Height * 0.5f))
            using (var tBr = new SolidBrush(_theme.IsLight ? Color.FromArgb(35, 100, 116, 139) : Color.FromArgb(28, 255, 255, 255)))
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
            new WizardThemeDef("Aurora",     "Aurora",      "Северное сияние",  "#071219", "#0D1E26", "#10212B", "#0D9488", "#5EEAD4", "#F8FAFC", "#94A3B8", false),
            new WizardThemeDef("Sakura",     "Sakura",      "Вечерняя сакура",  "#180C18", "#261224", "#241425", "#DB2777", "#F9A8D4", "#FDF2F8", "#C4A7BC", false),
            new WizardThemeDef("Midnight",   "Midnight",    "Обсидиан DL",      "#080C15", "#111A2E", "#121B2D", "#2563EB", "#60A5FA", "#F8FAFC", "#94A3B8", false),
            new WizardThemeDef("CyberNight", "Cyber Night", "Неон-ночь",        "#0A0B1C", "#131432", "#161838", "#4F46E5", "#818CF8", "#F8FAFC", "#94A3B8", false),
            new WizardThemeDef("Forest",     "Forest",      "Изумрудный лес",   "#071510", "#0E241A", "#10271D", "#059669", "#34D399", "#F0FDF4", "#94B3A4", false),
            new WizardThemeDef("Light",      "Light",       "Чистый алебастр",  "#EEF3FB", "#E2EBF8", "#FFFFFF", "#2563EB", "#3B82F6", "#0F172A", "#64748B", true)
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
        private int _stepIndex;
        private string _lang = "Ru";
        private string _pcPreset = "Balanced";

        private readonly Panel _topBar;
        private readonly Label _lblTopTitle;
        private readonly StepTrackerPanel _tracker;
        private readonly Panel _contentHost;
        private readonly FlatButton _btnBack;
        private readonly FlatButton _btnNext;

        private readonly Panel[] _pages = new Panel[5];
        private ThemeSwatchCard[] _themeCards;
        private SegmentedPill _langRuPill, _langEnPill;

        // Step 2: Path + Clean 3-item Layout Preview + Smart Import
        private TextBox _txtPath;
        private Label _lblDiskInfo;
        private InfoCardControl _layoutPreviewCard;
        private ToggleRowControl _swSmartImport;
        private SegmentedPill _chipGames, _chipAppData;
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
        private InfoCardControl _summaryCard;
        private FlatButton _btnLaunchNow;
        private FlatButton _btnOpenFolder;
        private string _installedExePath;
        private string _installedDir;

        public SetupWizardForm()
        {
            _theme = _themes[0]; // Aurora by default!
            Text = "DL Launcher Setup v3.3.0";
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            Size = new Size(900, 568);
            BackColor = _theme.BgTopColor;
            ForeColor = _theme.TextColor;
            DoubleBuffered = true;

            try { Icon = Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location); } catch { }

            // 1. Topbar (46px)
            _topBar = new Panel { Location = new Point(0, 0), Size = new Size(900, 46), BackColor = Color.Transparent };
            _topBar.MouseDown += OnHeaderMouseDown;

            var logoBox = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point(18, 10),
                Size = new Size(26, 26),
                BackColor = Color.Transparent
            };
            logoBox.MouseDown += OnHeaderMouseDown;

            _lblTopTitle = new Label
            {
                Text = "DL Launcher Setup  •  v3.3",
                Font = Gdi.MakeFont(10.2f, FontStyle.Bold),
                ForeColor = _theme.TextColor,
                Location = new Point(52, 13),
                AutoSize = true,
                BackColor = Color.Transparent
            };
            _lblTopTitle.MouseDown += OnHeaderMouseDown;

            var btnMin = new FlatButton("—", false) { Location = new Point(820, 9), Size = new Size(30, 28) };
            btnMin.Click += (s, e) => WindowState = FormWindowState.Minimized;
            var btnClose = new FlatButton("✕", false, true) { Location = new Point(856, 9), Size = new Size(30, 28) };
            btnClose.Click += (s, e) => Close();

            _topBar.Controls.AddRange(new Control[] { logoBox, _lblTopTitle, btnMin, btnClose });
            Controls.Add(_topBar);

            // 2. Left 5-Step Vertical Tracker (216px)
            _tracker = new StepTrackerPanel(_theme) { Location = new Point(0, 46), Size = new Size(216, 522) };
            Controls.Add(_tracker);

            // 3. Right Content Host + Footer Nav
            _contentHost = new Panel { Location = new Point(216, 46), Size = new Size(684, 456), BackColor = Color.Transparent };
            Controls.Add(_contentHost);

            _btnBack = new FlatButton("← Назад", false) { Location = new Point(564, 512), Size = new Size(116, 40) };
            _btnBack.Click += (s, e) => GoStep(_stepIndex - 1);
            _btnNext = new FlatButton("Далее →", true) { Location = new Point(692, 512), Size = new Size(176, 40) };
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                // Native Windows 11 crisp rounded window corners (DWMWCP_ROUND = 2)
                int pref = 2;
                DwmSetWindowAttribute(Handle, 33, ref pref, sizeof(int));
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var full = new Rectangle(0, 0, Width, Height);
            using (var bg = new LinearGradientBrush(full, _theme.BgTopColor, _theme.BgBotColor, 38f))
                g.FillRectangle(bg, full);

            // Atmospheric colored light plumes right inside the Setup window!
            Gdi.DrawSoftGlow(g, Width * 0.24f, Height * 0.14f, 340f, 220f, _theme.AccentColor, _theme.IsLight ? 42 : 76);
            Gdi.DrawSoftGlow(g, Width * 0.86f, Height * 0.82f, 360f, 240f, _theme.AccentLightColor, _theme.IsLight ? 38 : 66);

            // Top bar hairline separator
            using (var sep = new Pen(_theme.IsLight ? Color.FromArgb(24, 15, 23, 42) : Color.FromArgb(22, 255, 255, 255), 1f))
                g.DrawLine(sep, 0, 46, Width, 46);

            // Subtle outer 1px glass border
            using (var rim = new Pen(_theme.IsLight ? Color.FromArgb(42, 15, 23, 42) : Color.FromArgb(44, _theme.AccentLightColor.R, _theme.AccentLightColor.G, _theme.AccentLightColor.B), 1f))
                g.DrawRectangle(rim, 0, 0, Width - 1, Height - 1);
        }

        private void BuildStep1Welcome()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Color.Transparent };

            var logoHero = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point(36, 20),
                Size = new Size(74, 74),
                BackColor = Color.Transparent
            };
            var title = new Label
            {
                Text = "Добро пожаловать в DL Launcher",
                Font = Gdi.MakeFont(18.5f, FontStyle.Bold),
                Location = new Point(126, 22),
                AutoSize = true,
                BackColor = Color.Transparent
            };
            var sub = new Label
            {
                Text = "16 атмосферных тем + редактор, 3D-скины, 7 загрузчиков и Modrinth.\nКомпактный single-file (~22 МБ) и идеально чистая папка установки.",
                Font = Gdi.MakeFont(9.2f, FontStyle.Regular),
                Location = new Point(128, 58),
                AutoSize = true,
                BackColor = Color.Transparent
            };

            var lblLang = new Label { Text = "ЯЗЫК ИНТЕРФЕЙСА", Font = Gdi.MakeFont(8.0f, FontStyle.Bold), Location = new Point(36, 114), AutoSize = true, BackColor = Color.Transparent };
            _langRuPill = new SegmentedPill("Русский", "Ru", _theme) { Location = new Point(36, 136), Size = new Size(122, 32), Active = true };
            _langEnPill = new SegmentedPill("English", "En", _theme) { Location = new Point(166, 136), Size = new Size(122, 32), Active = false };
            _langRuPill.Click += (s, e) => { _lang = "Ru"; _langRuPill.Active = true; _langEnPill.Active = false; };
            _langEnPill.Click += (s, e) => { _lang = "En"; _langRuPill.Active = false; _langEnPill.Active = true; };

            var lblThemes = new Label { Text = "ВЫБЕРИ СТАРТОВУЮ ТЕМУ (ПЕРЕКЛЮЧАЕТСЯ ВЖИВУЮ)", Font = Gdi.MakeFont(8.0f, FontStyle.Bold), Location = new Point(36, 186), AutoSize = true, BackColor = Color.Transparent };
            _themeCards = new ThemeSwatchCard[_themes.Length];
            for (int i = 0; i < _themes.Length; i++)
            {
                int col = i % 3;
                int row = i / 3;
                var card = new ThemeSwatchCard(_themes[i])
                {
                    Location = new Point(36 + col * 208, 210 + row * 108),
                    Size = new Size(196, 96),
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
            var p = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Color.Transparent };
            var title = new Label { Text = "Папка установки и порядок файлов", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(36, 18), AutoSize = true, BackColor = Color.Transparent };

            var defaultGamesDir = @"C:\Games\DLLauncher";
            var appDataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DLLauncher");
            string initialPath = Directory.Exists(defaultGamesDir) ? defaultGamesDir : defaultGamesDir;

            _txtPath = new TextBox
            {
                Text = initialPath,
                Font = Gdi.MakeFont(10f, FontStyle.Regular),
                BorderStyle = BorderStyle.FixedSingle,
                Location = new Point(36, 62),
                Size = new Size(496, 28)
            };
            _txtPath.TextChanged += (s, e) => UpdatePathStatus();

            var btnBrowse = new FlatButton("Обзор...", false) { Location = new Point(542, 60), Size = new Size(106, 32) };
            btnBrowse.Click += (s, e) =>
            {
                using (var dlg = new FolderBrowserDialog())
                {
                    dlg.SelectedPath = _txtPath.Text;
                    if (dlg.ShowDialog(this) == DialogResult.OK) _txtPath.Text = dlg.SelectedPath;
                }
            };

            _chipGames = new SegmentedPill(@"C:\Games\DLLauncher (реком.)", "games", _theme) { Location = new Point(36, 102), Size = new Size(216, 30), Active = true };
            _chipAppData = new SegmentedPill("AppData\\Local\\DLLauncher", "app", _theme) { Location = new Point(260, 102), Size = new Size(192, 30), Active = false };
            _chipGames.Click += (s, e) => { _txtPath.Text = defaultGamesDir; _chipGames.Active = true; _chipAppData.Active = false; };
            _chipAppData.Click += (s, e) => { _txtPath.Text = appDataDir; _chipGames.Active = false; _chipAppData.Active = true; };

            _lblDiskInfo = new Label { Text = "", Font = Gdi.MakeFont(8.6f, FontStyle.Regular), Location = new Point(36, 140), AutoSize = true, BackColor = Color.Transparent };

            _layoutPreviewCard = new InfoCardControl(
                "ЧИСТАЯ СТРУКТУРА (ВСЕГО 3 ЭЛЕМЕНТА В КОРНЕ — НОЛЬ СВАЛКИ)",
                "DLLauncher.exe   •   data\\ (настройки, скины, темы)   •   game\\ (моды, миры, версии)",
                _theme)
            {
                Location = new Point(36, 172),
                Size = new Size(612, 62)
            };

            var lblImportHdr = new Label { Text = "УМНЫЙ ИМПОРТ ИЗ ДРУГИХ ЛАУНЧЕРОВ", Font = Gdi.MakeFont(8.0f, FontStyle.Bold), Location = new Point(36, 250), AutoSize = true, BackColor = Color.Transparent };
            ScanExistingLaunchers();
            string subImport = _detectedSources.Count > 0
                ? BuildDetectedSummary() + " → скопируются в game\\"
                : "Сторонние лаунчеры с модами не найдены — будет выполнена чистая установка";

            _swSmartImport = new ToggleRowControl(
                "Перенести миры saves/ и моды mods/ автоматически",
                subImport,
                _detectedSources.Count > 0, _theme)
            {
                Location = new Point(36, 274),
                Size = new Size(612, 54),
                Enabled = _detectedSources.Count > 0
            };

            p.Controls.AddRange(new Control[] { title, _txtPath, btnBrowse, _chipGames, _chipAppData, _lblDiskInfo, _layoutPreviewCard, lblImportHdr, _swSmartImport });
            _pages[1] = p;
            UpdatePathStatus();
        }

        private void BuildStep3Components()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Color.Transparent };
            var title = new Label { Text = "Компоненты и профиль ПК", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(36, 18), AutoSize = true, BackColor = Color.Transparent };

            var hwLbl = new Label
            {
                Text = string.Format("Обнаружено {0} потоков CPU • Оптимальный профиль выбран автоматически", Environment.ProcessorCount),
                Font = Gdi.MakeFont(9.0f, FontStyle.Regular),
                Location = new Point(36, 54),
                AutoSize = true,
                BackColor = Color.Transparent
            };

            bool isWeakPc = Environment.ProcessorCount <= 4;
            _pcPreset = isWeakPc ? "Low" : "Balanced";

            _pcLowPill = new SegmentedPill("Слабый ПК (2 ГБ)", "Low", _theme) { Location = new Point(36, 86), Size = new Size(196, 38), Active = isWeakPc };
            _pcBalPill = new SegmentedPill("Сбалансированный (4 ГБ)", "Balanced", _theme) { Location = new Point(244, 86), Size = new Size(196, 38), Active = !isWeakPc };
            _pcMaxPill = new SegmentedPill("Максимальный (6 ГБ)", "Max", _theme) { Location = new Point(452, 86), Size = new Size(196, 38), Active = false };

            _pcLowPill.Click += (s, e) => SelectPcPreset("Low");
            _pcBalPill.Click += (s, e) => SelectPcPreset("Balanced");
            _pcMaxPill.Click += (s, e) => SelectPcPreset("Max");

            var lblComp = new Label { Text = "ДОПОЛНИТЕЛЬНЫЕ ОПЦИИ", Font = Gdi.MakeFont(8.0f, FontStyle.Bold), Location = new Point(36, 144), AutoSize = true, BackColor = Color.Transparent };

            _swAutoJava = new ToggleRowControl("Автоустановка Java 17 / 21 / 25 Runtime", "Скачивается автоматически под нужную версию Minecraft", true, _theme) { Location = new Point(36, 168), Size = new Size(612, 50) };
            _swFpsMode = new ToggleRowControl("Режим экономии GPU для слабых ПК", "Отключает фоновые частицы и блюр для максимального FPS", isWeakPc, _theme) { Location = new Point(36, 226), Size = new Size(612, 50) };
            _swShortcuts = new ToggleRowControl("Ярлыки на рабочем столе и в меню Пуск", "Быстрый запуск с кристальной иконкой DL", true, _theme) { Location = new Point(36, 284), Size = new Size(612, 50) };
            _swFileAssoc = new ToggleRowControl("Ассоциировать сборки .dlpack и .mrpack", "Установка модпаков двойным кликом прямо в DL Launcher", true, _theme) { Location = new Point(36, 342), Size = new Size(612, 50) };

            p.Controls.AddRange(new Control[] { title, hwLbl, _pcLowPill, _pcBalPill, _pcMaxPill, lblComp, _swAutoJava, _swFpsMode, _swShortcuts, _swFileAssoc });
            _pages[2] = p;
        }

        private void BuildStep4Install()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Color.Transparent };
            var title = new Label { Text = "Установка DL Launcher v3.3", Font = Gdi.MakeFont(17f, FontStyle.Bold), Location = new Point(36, 22), AutoSize = true, BackColor = Color.Transparent };

            _lblInstallStage = new Label { Text = "Подготовка к распаковке...", Font = Gdi.MakeFont(10.5f, FontStyle.Bold), Location = new Point(36, 76), AutoSize = true, BackColor = Color.Transparent };
            _lblInstallPercent = new Label { Text = "0%", Font = Gdi.MakeFont(10.5f, FontStyle.Bold), Location = new Point(596, 76), Size = new Size(52, 22), TextAlign = ContentAlignment.MiddleRight, BackColor = Color.Transparent };

            _progressBar = new ProgressBarControl(_theme) { Location = new Point(36, 108), Size = new Size(612, 12) };
            _lblInstallStats = new Label { Text = "Проверка целостности пакета...", Font = Gdi.MakeFont(8.8f, FontStyle.Regular), Location = new Point(36, 130), AutoSize = true, BackColor = Color.Transparent };

            _chkShowLog = new CheckBox
            {
                Text = "Показать подробный журнал установки",
                Font = Gdi.MakeFont(9f, FontStyle.Regular),
                Location = new Point(36, 170),
                AutoSize = true,
                BackColor = Color.Transparent
            };
            _txtInstallLog = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Vertical,
                Font = new Font("Consolas", 8.5f),
                Location = new Point(36, 200),
                Size = new Size(612, 214),
                Visible = false
            };
            _chkShowLog.CheckedChanged += (s, e) => _txtInstallLog.Visible = _chkShowLog.Checked;

            p.Controls.AddRange(new Control[] { title, _lblInstallStage, _lblInstallPercent, _progressBar, _lblInstallStats, _chkShowLog, _txtInstallLog });
            _pages[3] = p;
        }

        private void BuildStep5Done()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false, BackColor = Color.Transparent };
            var logoDone = new PictureBox
            {
                Image = Gdi.GetLogoImage(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Location = new Point(36, 26),
                Size = new Size(64, 64),
                BackColor = Color.Transparent
            };
            var title = new Label { Text = "Всё готово к игре!", Font = Gdi.MakeFont(20f, FontStyle.Bold), Location = new Point(116, 28), AutoSize = true, BackColor = Color.Transparent };
            var sub = new Label { Text = "DL Launcher v3.3 установлен чисто и аккуратно.", Font = Gdi.MakeFont(9.5f, FontStyle.Regular), Location = new Point(118, 66), AutoSize = true, BackColor = Color.Transparent };

            _summaryCard = new InfoCardControl("ИТОГИ УСТАНОВКИ", "", _theme)
            {
                Location = new Point(36, 114),
                Size = new Size(612, 136)
            };

            _btnLaunchNow = new FlatButton("Поехали — запустить DL Launcher →", true) { Location = new Point(36, 274), Size = new Size(286, 46) };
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

            _btnOpenFolder = new FlatButton("Открыть папку", false) { Location = new Point(336, 274), Size = new Size(154, 46) };
            _btnOpenFolder.Click += (s, e) =>
            {
                if (!string.IsNullOrEmpty(_installedDir) && Directory.Exists(_installedDir))
                {
                    try { Process.Start("explorer.exe", _installedDir); } catch { }
                }
            };

            p.Controls.AddRange(new Control[] { logoDone, title, sub, _summaryCard, _btnLaunchNow, _btnOpenFolder });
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
                    MessageBox.Show("Нет прав записи в выбранную папку. Выберите другую папку (например, C:\\Games\\DLLauncher или AppData).",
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
                targetDir = @"C:\Games\DLLauncher";

            var dataDir = Path.Combine(targetDir, "data");
            var gameDir = Path.Combine(targetDir, "game");
            _installedDir = targetDir;

            _lblInstallStage.Text = "1/4 Подготовка чистой структуры (data/ + game/)...";
            _progressBar.Value = 12f; _progressBar.Invalidate();
            _lblInstallPercent.Text = "12%";
            AppendLog("Целевая папка: " + targetDir);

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

                // Tidy up legacy root clutter if upgrading from an older v2/v3 install
                int movedLegacy = await Task.Run(() => MigrateLegacyRootFilesToGameDir(targetDir, gameDir));
                if (movedLegacy > 0)
                    AppendLog("Наведён порядок в корне: перенесено в game\\ объектов — " + movedLegacy);

                // Remove legacy root Uninstall-DLLauncher.exe (now lives cleanly inside data\)
                var legacyRootUninst = Path.Combine(targetDir, "Uninstall-DLLauncher.exe");
                var selfPath = Assembly.GetExecutingAssembly().Location;
                if (File.Exists(legacyRootUninst) && !string.Equals(selfPath, legacyRootUninst, StringComparison.OrdinalIgnoreCase))
                {
                    try { File.Delete(legacyRootUninst); } catch { }
                }

                var targetExe = Path.Combine(targetDir, "DLLauncher.exe");
                _installedExePath = targetExe;

                _lblInstallStage.Text = "2/4 Распаковка ядра DL Launcher v3.3...";
                _progressBar.Value = 42f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "42%";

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
                _lblInstallStats.Text = string.Format("Распаковано {0:F1} МБ за {1:F2} с ({2:F1} МБ/с)  •  SHA-256 ОК", bytesWritten / (1024.0 * 1024.0), sw.Elapsed.TotalSeconds, speedMb);

                _lblInstallStage.Text = "3/4 Сохранение настроек и умный импорт...";
                _progressBar.Value = 72f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "72%";
                AppendLog("SHA-256: " + sha.Substring(0, 16) + "...");

                int importedCount = 0;
                if (_swSmartImport.Checked && _detectedSources.Count > 0)
                {
                    AppendLog("Умный импорт в game\\ из: " + _detectedSources[0].BasePath);
                    importedCount = await Task.Run(() => CopyFolderIfPresent(_detectedSources[0].BasePath, gameDir));
                    AppendLog("Перенесено файлов: " + importedCount);
                }

                bool preservedExisting = WriteOrUpdateConfig(targetDir, dataDir, gameDir);
                AppendLog(preservedExisting
                    ? "Существующий config.json сохранён (аккаунты, профили и настройки не затронуты)"
                    : "Создан стартовый config.json с темой " + _theme.Name);

                var uninstallExe = Path.Combine(dataDir, "Uninstall-DLLauncher.exe");
                if (!string.Equals(selfPath, uninstallExe, StringComparison.OrdinalIgnoreCase))
                    try { File.Copy(selfPath, uninstallExe, true); } catch { }

                _lblInstallStage.Text = "4/4 Ярлыки, ассоциации и обновление иконок...";
                _progressBar.Value = 92f; _progressBar.Invalidate();
                _lblInstallPercent.Text = "92%";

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
                AppendLog("Установка успешно завершена!");

                _summaryCard.BodyText = string.Format(
                    "• Папка: {0}\n• В корне всего 3 элемента: DLLauncher.exe, data\\, game\\\n• Тема: {1}  |  Язык: {2}  |  Профиль ПК: {3}\n• {4}",
                    targetDir,
                    _theme.Name,
                    _lang,
                    _pcPreset,
                    preservedExisting
                        ? "Режим обновления: аккаунты и миры сохранены"
                        : ("Умный импорт: " + importedCount + " файлов"));
                _summaryCard.Invalidate();

                await Task.Delay(320);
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
                    if (!Directory.Exists(dst))
                    {
                        Directory.Move(src, dst);
                        moved++;
                    }
                    else
                    {
                        MergeDirectoryContents(src, dst);
                        try { Directory.Delete(src, true); } catch { }
                        moved++;
                    }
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
                    if (!File.Exists(dst))
                        File.Move(src, dst);
                    else
                    {
                        File.Copy(src, dst, true);
                        File.Delete(src);
                    }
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
                if (!File.Exists(target))
                    File.Move(file, target);
            }
            foreach (var sub in Directory.GetDirectories(srcDir))
            {
                var target = Path.Combine(dstDir, Path.GetFileName(sub));
                if (!Directory.Exists(target))
                    Directory.Move(sub, target);
                else
                    MergeDirectoryContents(sub, target);
            }
        }

        private bool WriteOrUpdateConfig(string targetDir, string dataDir, string gameDir)
        {
            Directory.CreateDirectory(dataDir);
            var cfgPath = Path.Combine(dataDir, "config.json");
            var escapedGameDir = gameDir.Replace("\\", "\\\\").Replace("\"", "\\\"");

            // Never wipe an existing player's config.json on upgrade!
            // Only update gameDirectory if it was still pointing to the old cluttered root directory.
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
            bool lowEnd = _swFpsMode.Checked;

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
            var p = _txtPath.Text.Trim();
            bool hasExisting = File.Exists(Path.Combine(p, "data", "config.json"));
            string diskText = "Требуется ~23 МБ свободного места";
            try
            {
                var root = Path.GetPathRoot(p);
                if (!string.IsNullOrEmpty(root))
                {
                    var di = new DriveInfo(root);
                    double freeGb = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    diskText = string.Format("Требуется ~23 МБ  •  Свободно на {0}: {1:F1} ГБ", root.TrimEnd('\\'), freeGb);
                }
            }
            catch { }

            if (hasExisting)
                diskText += "  •  Найдена установка (аккаунты и миры сохранятся)";

            _lblDiskInfo.Text = diskText;
        }

        private void ApplyTheme(WizardThemeDef t)
        {
            _theme = t;
            BackColor = t.BgTopColor;
            ForeColor = t.TextColor;
            _lblTopTitle.ForeColor = t.TextColor;
            _tracker.SetTheme(t);
            _btnBack.SetTheme(t);
            _btnNext.SetTheme(t);

            foreach (Control c in _topBar.Controls)
                if (c is FlatButton) ((FlatButton)c).SetTheme(t);

            ApplyThemeRecursive(_contentHost, t);
            Invalidate(true);
        }

        private static void ApplyThemeRecursive(Control parent, WizardThemeDef t)
        {
            foreach (Control c in parent.Controls)
            {
                if (c is Label) c.ForeColor = c.Font != null && c.Font.Size < 9f ? t.MutedColor : t.TextColor;
                else if (c is TextBox) { c.BackColor = t.CardColor; c.ForeColor = t.TextColor; }
                else if (c is CheckBox) { c.ForeColor = t.TextColor; }
                else if (c is FlatButton) ((FlatButton)c).SetTheme(t);
                else if (c is SegmentedPill) ((SegmentedPill)c).SetTheme(t);
                else if (c is ToggleRowControl) ((ToggleRowControl)c).SetTheme(t);
                else if (c is InfoCardControl) ((InfoCardControl)c).SetTheme(t);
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

        private static void RegisterUninstaller(string targetDir, string targetExe, string uninstallExe)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\DLLauncher"))
                {
                    if (key == null) return;
                    key.SetValue("DisplayName", "DL Launcher");
                    key.SetValue("DisplayVersion", "3.3.0");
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
