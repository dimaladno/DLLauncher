using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DLLauncher.Setup
{
    internal sealed class WizardThemeDef
    {
        public string Key, Name, BgHex, SurfaceHex, AccentHex, AccentLightHex, TextHex, MutedHex;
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
            if (fam != null) { try { return new Font(fam, size, style, GraphicsUnit.Point); } catch { } }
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
        private bool _hover, _pressed;
        private readonly bool _primary, _dangerHover, _ghostOnly, _dangerSolid;
        private WizardThemeDef _theme;
        private readonly Font _font;

        public ModernButton(string text, bool primary, bool dangerHover = false, bool ghostOnly = false, bool dangerSolid = false)
        {
            Text = text; _primary = primary; _dangerHover = dangerHover; _ghostOnly = ghostOnly; _dangerSolid = dangerSolid;
            _font = Gdi.MakeFont(ghostOnly ? 9.2f : 9.6f, (primary || dangerSolid) ? FontStyle.Bold : FontStyle.Regular);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; _pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _pressed = true; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _pressed = false; Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Cursor = Enabled ? Cursors.Hand : Cursors.Default; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (_theme == null) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            float rad = _ghostOnly ? 8f : (Height >= 40 ? 11f : 9f);

            using (var path = Gdi.RoundRect(rect, rad))
            {
                if (!Enabled)
                {
                    using (var br = new SolidBrush(_theme.IsLight ? Color.FromArgb(226, 232, 240) : Color.FromArgb(22, 27, 40))) g.FillPath(br, path);
                    using (var pen = new Pen(_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(20, 255, 255, 255), 1f)) g.DrawPath(pen, path);
                    using (var txtBr = new SolidBrush(Color.FromArgb(120, _theme.MutedColor)))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                    return;
                }
                if (_dangerSolid)
                {
                    Color c1 = _pressed ? Color.FromArgb(190, 18, 60) : (_hover ? Color.FromArgb(244, 63, 94) : Color.FromArgb(225, 29, 72));
                    using (var br = new SolidBrush(c1)) g.FillPath(br, path);
                    using (var rim = new Pen(Color.FromArgb(65, 255, 255, 255), 1f)) g.DrawPath(rim, path);
                    using (var txtBr = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
                else if (_primary)
                {
                    Color c1 = _pressed ? _theme.AccentColor : (_hover ? _theme.AccentLightColor : _theme.AccentColor);
                    Color c2 = _hover ? _theme.AccentColor : _theme.AccentLightColor;
                    using (var grad = new LinearGradientBrush(rect, c1, c2, 12f)) g.FillPath(grad, path);
                    using (var rim = new Pen(Color.FromArgb(75, 255, 255, 255), 1f)) g.DrawPath(rim, path);
                    using (var txtBr = new SolidBrush(Color.White))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
                else if (_ghostOnly)
                {
                    Color bg = _dangerHover && _hover ? Color.FromArgb(220, 225, 29, 72) : (_hover ? (_theme.IsLight ? Color.FromArgb(22, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255)) : Color.Transparent);
                    Color fg = (_dangerHover && _hover) ? Color.White : (_hover ? _theme.TextColor : _theme.MutedColor);
                    if (bg.A > 0) using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                    using (var txtBr = new SolidBrush(fg))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
                else
                {
                    Color bg = _hover
                        ? (_theme.IsLight ? Color.FromArgb(245, 241, 245, 249) : Color.FromArgb(250, Math.Min(255, _theme.SurfaceColor.R + 12), Math.Min(255, _theme.SurfaceColor.G + 14), Math.Min(255, _theme.SurfaceColor.B + 18)))
                        : Color.FromArgb(248, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B);
                    Color border = _hover ? Color.FromArgb(125, _theme.AccentLightColor) : (_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(28, 255, 255, 255));
                    using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                    using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
                    using (var txtBr = new SolidBrush(_theme.TextColor))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(Text, _font, txtBr, rect, sf);
                }
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) _font.Dispose(); base.Dispose(disposing); }
    }

    internal sealed class ActionOptionCard : Control
    {
        private bool _selected, _hover;
        private WizardThemeDef _theme;
        private readonly bool _dangerAccent;
        private readonly Font _titleFont, _subFont, _badgeFont;
        public string SubText, BadgeText;

        public bool Selected { get { return _selected; } set { _selected = value; Invalidate(); } }

        public ActionOptionCard(string title, string sub, string badge, WizardThemeDef theme, bool dangerAccent = false)
        {
            Text = title; SubText = sub; BadgeText = badge; _theme = theme; _dangerAccent = dangerAccent;
            _titleFont = Gdi.MakeFont(10.0f, FontStyle.Bold);
            _subFont = Gdi.MakeFont(8.3f, FontStyle.Regular);
            _badgeFont = Gdi.MakeFont(7.6f, FontStyle.Bold);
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
            Color accent = _dangerAccent ? Color.FromArgb(244, 63, 94) : _theme.AccentLightColor;

            using (var path = Gdi.RoundRect(rect, 12f))
            {
                Color bg = _selected
                    ? (_theme.IsLight ? Color.FromArgb(245, 240, 246, 255) : Color.FromArgb(250, Math.Min(255, _theme.SurfaceColor.R + 10), Math.Min(255, _theme.SurfaceColor.G + 12), Math.Min(255, _theme.SurfaceColor.B + 18)))
                    : (_hover ? (_theme.IsLight ? Color.FromArgb(245, 248, 250, 252) : Color.FromArgb(248, Math.Min(255, _theme.SurfaceColor.R + 6), Math.Min(255, _theme.SurfaceColor.G + 8), Math.Min(255, _theme.SurfaceColor.B + 12)))
                              : Color.FromArgb(248, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B));
                Color border = _selected ? accent : (_hover ? Color.FromArgb(120, accent) : (_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(26, 255, 255, 255)));
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, _selected ? 1.6f : 1f)) g.DrawPath(pen, path);
            }

            float dotY = (Height - 16f) * 0.5f;
            using (var ring = new Pen(_selected ? accent : _theme.MutedColor, 1.5f)) g.DrawEllipse(ring, 16f, dotY, 16f, 16f);
            if (_selected) using (var fill = new SolidBrush(accent)) g.FillEllipse(fill, 20f, dotY + 4f, 8f, 8f);

            float textLeft = 44f;
            using (var tBr = new SolidBrush(_dangerAccent && _selected ? Color.FromArgb(253, 164, 175) : _theme.TextColor))
                g.DrawString(Text, _titleFont, tBr, new RectangleF(textLeft, 11f, Width - textLeft - 140f, 22f));
            using (var sBr = new SolidBrush(_theme.MutedColor))
                g.DrawString(SubText, _subFont, sBr, new RectangleF(textLeft, 33f, Width - textLeft - 16f, Height - 38f));

            if (!string.IsNullOrEmpty(BadgeText))
            {
                var badgeRect = new RectangleF(Width - 130f, 11f, 114f, 20f);
                using (var bp = Gdi.RoundRect(badgeRect, 10f))
                using (var bBg = new SolidBrush(Color.FromArgb(32, accent)))
                using (var bFg = new SolidBrush(accent))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                {
                    g.FillPath(bBg, bp);
                    g.DrawString(BadgeText, _badgeFont, bFg, badgeRect, sf);
                }
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) { _titleFont.Dispose(); _subFont.Dispose(); _badgeFont.Dispose(); } base.Dispose(disposing); }
    }

    internal sealed class MinimalThemeTile : Control
    {
        public readonly WizardThemeDef Def;
        private bool _selected, _hover;
        private readonly Font _nameFont;
        public bool Selected { get { return _selected; } set { _selected = value; Invalidate(); } }

        public MinimalThemeTile(WizardThemeDef def)
        {
            Def = def; _nameFont = Gdi.MakeFont(8.8f, FontStyle.Bold); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var rect = new RectangleF(1.2f, 1.2f, Width - 2.4f, Height - 2.4f);
            using (var path = Gdi.RoundRect(rect, 11f))
            {
                using (var bg = new SolidBrush(Def.SurfaceColor)) g.FillPath(bg, path);
                var orbRect = new RectangleF(rect.X + 12, rect.Y + (rect.Height - 16f) * 0.5f, 16f, 16f);
                using (var og = new LinearGradientBrush(orbRect, Def.AccentColor, Def.AccentLightColor, 35f)) g.FillEllipse(og, orbRect);
                var textRect = new RectangleF(orbRect.Right + 9f, rect.Y, rect.Width - 52f, rect.Height);
                using (var tBr = new SolidBrush(Def.TextColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter })
                    g.DrawString(Def.Name, _nameFont, tBr, textRect, sf);
                if (_selected) using (var okBr = new SolidBrush(Def.AccentLightColor)) g.FillEllipse(okBr, rect.Right - 16f, rect.Y + (rect.Height - 7f) * 0.5f, 7f, 7f);
                Color border = _selected ? Def.AccentLightColor : (_hover ? Color.FromArgb(120, Def.AccentLightColor) : (Def.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(26, 255, 255, 255)));
                using (var pen = new Pen(border, _selected ? 1.5f : 1f)) g.DrawPath(pen, path);
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) _nameFont.Dispose(); base.Dispose(disposing); }
    }

    internal sealed class SegmentedPill : Control
    {
        private bool _active, _hover;
        private WizardThemeDef _theme;
        private readonly Font _font;
        public bool Active { get { return _active; } set { _active = value; Invalidate(); } }

        public SegmentedPill(string text, WizardThemeDef theme)
        {
            Text = text; _theme = theme; _font = Gdi.MakeFont(8.8f, FontStyle.Bold); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 9f))
            {
                Color bg = _active ? Color.FromArgb(_theme.IsLight ? 28 : 48, _theme.AccentColor.R, _theme.AccentColor.G, _theme.AccentColor.B)
                    : (_hover ? (_theme.IsLight ? Color.FromArgb(18, 15, 23, 42) : Color.FromArgb(20, 255, 255, 255)) : Color.FromArgb(245, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B));
                Color border = _active ? _theme.AccentLightColor : (_theme.IsLight ? Color.FromArgb(28, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255));
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, _active ? 1.4f : 1f)) g.DrawPath(pen, path);
                using (var txtBr = new SolidBrush(_active ? (_theme.IsLight ? _theme.AccentColor : Color.White) : _theme.MutedColor))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(Text, _font, txtBr, rect, sf);
            }
        }
        protected override void Dispose(bool disposing) { if (disposing) _font.Dispose(); base.Dispose(disposing); }
    }

    internal sealed class ToggleRowControl : Control
    {
        private bool _checked, _hover;
        private WizardThemeDef _theme;
        private readonly Font _titleFont, _subFont;
        public string SubText;
        public bool Checked { get { return _checked; } set { _checked = value; Invalidate(); } }

        public ToggleRowControl(string title, string sub, bool initChecked, WizardThemeDef theme)
        {
            Text = title; SubText = sub; _checked = initChecked; _theme = theme;
            _titleFont = Gdi.MakeFont(9.1f, FontStyle.Bold); _subFont = Gdi.MakeFont(8.0f, FontStyle.Regular); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = false; Invalidate(); }
        protected override void OnClick(EventArgs e) { base.OnClick(e); if (Enabled) Checked = !Checked; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 11f))
            {
                Color bg = _hover && Enabled
                    ? (_theme.IsLight ? Color.FromArgb(245, 241, 245, 249) : Color.FromArgb(250, Math.Min(255, _theme.SurfaceColor.R + 10), Math.Min(255, _theme.SurfaceColor.G + 12), Math.Min(255, _theme.SurfaceColor.B + 16)))
                    : Color.FromArgb(248, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B);
                Color border = _theme.IsLight ? Color.FromArgb(26, 15, 23, 42) : Color.FromArgb(24, 255, 255, 255);
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }
            bool hasSub = !string.IsNullOrEmpty(SubText);
            using (var tBr = new SolidBrush(Enabled ? _theme.TextColor : _theme.MutedColor)) g.DrawString(Text, _titleFont, tBr, 14f, hasSub ? 7f : (Height - 17f) * 0.5f);
            if (hasSub) using (var sBr = new SolidBrush(_theme.MutedColor)) g.DrawString(SubText, _subFont, sBr, 14f, 25f);
            float swW = 36f, swH = 20f, swX = Width - swW - 14f, swY = (Height - swH) * 0.5f;
            using (var sp = Gdi.RoundRect(new RectangleF(swX, swY, swW, swH), 10f))
            using (var sb = new SolidBrush((_checked && Enabled) ? _theme.AccentColor : (_theme.IsLight ? Color.FromArgb(70, 100, 116, 139) : Color.FromArgb(55, 148, 163, 184))))
                g.FillPath(sb, sp);
            using (var kb = new SolidBrush(Color.White))
                g.FillEllipse(kb, (_checked && Enabled) ? (swX + swW - 17f) : (swX + 3f), swY + 3f, 14f, 14f);
        }
        protected override void Dispose(bool disposing) { if (disposing) { _titleFont.Dispose(); _subFont.Dispose(); } base.Dispose(disposing); }
    }

    internal sealed class RoundedPathBox : Control
    {
        private WizardThemeDef _theme;
        public readonly TextBox InnerBox;
        public readonly ModernButton BrowseButton;
        public string PathText { get { return InnerBox.Text; } set { InnerBox.Text = value; } }
        public event EventHandler PathChanged;

        public RoundedPathBox(string initialPath, WizardThemeDef theme)
        {
            _theme = theme;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            InnerBox = new TextBox { Text = initialPath, BorderStyle = BorderStyle.None, Font = Gdi.MakeFont(9.6f, FontStyle.Regular), Location = new Point(16, 13), Size = new Size(460, 22) };
            InnerBox.TextChanged += (s, e) => { if (PathChanged != null) PathChanged(this, EventArgs.Empty); };
            BrowseButton = new ModernButton("Обзор…", false) { Size = new Size(96, 32) };
            Controls.Add(InnerBox); Controls.Add(BrowseButton);
            SetTheme(theme);
        }
        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            BrowseButton.Location = new Point(Width - BrowseButton.Width - 6, (Height - BrowseButton.Height) / 2);
            InnerBox.Location = new Point(16, (Height - InnerBox.Height) / 2 + 1);
            InnerBox.Width = Math.Max(120, BrowseButton.Left - 24);
        }
        public void SetTheme(WizardThemeDef t) { _theme = t; InnerBox.BackColor = t.SurfaceColor; InnerBox.ForeColor = t.TextColor; BrowseButton.SetTheme(t); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 12f))
            {
                using (var br = new SolidBrush(_theme.SurfaceColor)) g.FillPath(br, path);
                using (var pen = new Pen(_theme.IsLight ? Color.FromArgb(30, 15, 23, 42) : Color.FromArgb(32, 255, 255, 255), 1f)) g.DrawPath(pen, path);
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
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(0, 0, Width, Height);
            using (var track = Gdi.RoundRect(rect, Height * 0.5f))
            using (var tBr = new SolidBrush(_theme.IsLight ? Color.FromArgb(32, 15, 23, 42) : Color.FromArgb(28, 255, 255, 255)))
                g.FillPath(tBr, track);
            if (Value > 0.5f)
            {
                float fillW = Math.Max(Height, rect.Width * Math.Max(0f, Math.Min(100f, Value)) / 100f);
                var fillRect = new RectangleF(0, 0, fillW, Height);
                using (var fp = Gdi.RoundRect(fillRect, Height * 0.5f))
                using (var grad = new LinearGradientBrush(fillRect, _theme.AccentColor, _theme.AccentLightColor, 0f))
                    g.FillPath(grad, fp);
            }
        }
    }

    internal sealed class SurfaceCard : Panel
    {
        private WizardThemeDef _theme;
        private readonly bool _danger;
        public SurfaceCard(WizardThemeDef theme, bool danger = false)
        {
            _theme = theme; _danger = danger;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }
        public void SetTheme(WizardThemeDef t) { _theme = t; Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            if (_theme == null) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            var rect = new RectangleF(1f, 1f, Width - 2f, Height - 2f);
            using (var path = Gdi.RoundRect(rect, 12f))
            {
                Color bg = _danger ? (_theme.IsLight ? Color.FromArgb(255, 241, 242) : Color.FromArgb(250, 32, 12, 20))
                    : Color.FromArgb(250, _theme.SurfaceColor.R, _theme.SurfaceColor.G, _theme.SurfaceColor.B);
                Color border = _danger ? Color.FromArgb(145, 244, 63, 94)
                    : (_theme.IsLight ? Color.FromArgb(28, 15, 23, 42) : Color.FromArgb(26, 255, 255, 255));
                using (var br = new SolidBrush(bg)) g.FillPath(br, path);
                using (var pen = new Pen(border, 1f)) g.DrawPath(pen, path);
            }
        }
    }
}