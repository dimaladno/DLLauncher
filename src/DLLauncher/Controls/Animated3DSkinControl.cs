using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DLLauncher.Services;

namespace DLLauncher.Controls;

/// <summary>
/// High-detail procedural 3D Minecraft character & articulated waving cape renderer (60 FPS).
/// Features:
/// - Auto-detection of Slim (3px Alex) vs Classic (4px Steve) arm geometry directly from PNG UVs.
/// - Bulletproof alpha-channel enforcement: base body 100% solid (alpha=255), overlay snapped cleanly (0 or 255),
///   legacy solid matte removal, and 1.026 subpixel bleed eliminating seams and Z-fighting.
/// - Dynamic 3-point key/fill lighting + Rim Light edge tier + multi-layer Neon Podium & dynamic cast shadow.
/// - Articulated 5-segment waving 3D Cape (supports custom CapeBytes or procedural DL Prism cape).
/// - Smooth idle turntable + 360-degree interactive mouse drag with inertia momentum.
/// </summary>
public sealed class Animated3DSkinControl : Control
{
    public static readonly StyledProperty<byte[]?> SkinBytesProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, byte[]?>(nameof(SkinBytes));

    public static readonly StyledProperty<byte[]?> CapeBytesProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, byte[]?>(nameof(CapeBytes));

    public static readonly StyledProperty<string> SkinModelProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, string>(nameof(SkinModel), "classic");

    public static readonly StyledProperty<string> PlayerNameProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, string>(nameof(PlayerName), string.Empty);

    public static readonly StyledProperty<bool> ShowNameTagProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(ShowNameTag), true);

    public static readonly StyledProperty<bool> ShowCapeProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(ShowCape), true);

    public static readonly StyledProperty<bool> IsWalkingProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(IsWalking), false);

    public static readonly StyledProperty<bool> AnimateProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(Animate), true);

    public static readonly StyledProperty<bool> AutoRotateProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(AutoRotate), true);

    public static readonly StyledProperty<Color> AccentColorProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, Color>(nameof(AccentColor), Color.Parse("#3B82F6"));

    public byte[]? SkinBytes
    {
        get => GetValue(SkinBytesProperty);
        set => SetValue(SkinBytesProperty, value);
    }

    public byte[]? CapeBytes
    {
        get => GetValue(CapeBytesProperty);
        set => SetValue(CapeBytesProperty, value);
    }

    public string SkinModel
    {
        get => GetValue(SkinModelProperty);
        set => SetValue(SkinModelProperty, value);
    }

    public string PlayerName
    {
        get => GetValue(PlayerNameProperty);
        set => SetValue(PlayerNameProperty, value);
    }

    public bool ShowNameTag
    {
        get => GetValue(ShowNameTagProperty);
        set => SetValue(ShowNameTagProperty, value);
    }

    public bool ShowCape
    {
        get => GetValue(ShowCapeProperty);
        set => SetValue(ShowCapeProperty, value);
    }

    public bool IsWalking
    {
        get => GetValue(IsWalkingProperty);
        set => SetValue(IsWalkingProperty, value);
    }

    public bool Animate
    {
        get => GetValue(AnimateProperty);
        set => SetValue(AnimateProperty, value);
    }

    public bool AutoRotate
    {
        get => GetValue(AutoRotateProperty);
        set => SetValue(AutoRotateProperty, value);
    }

    public Color AccentColor
    {
        get => GetValue(AccentColorProperty);
        set => SetValue(AccentColorProperty, value);
    }

    // 5 directional diffuse shade levels + index 5 for grazing Rim Light highlight
    private static readonly double[] ShadeFactors = [1.02, 0.94, 0.86, 0.78, 0.70, 1.08];

    private readonly DispatcherTimer _timer;
    private WriteableBitmap[]? _shadedBitmaps;
    private byte[]? _alphaMap;
    private int _texWidth;
    private int _texHeight;
    private bool _autoDetectedSlim;

    private WriteableBitmap[]? _capeBitmaps;
    private int _capeTexW;
    private int _capeTexH;

    private WriteableBitmap[]? _pedestalBitmaps;
    private bool _pedestalBuiltForLight;

    private double _time;
    private DateTime _lastTick = DateTime.UtcNow;

    // 360-degree camera state + wheel zoom + smooth drag inertia (crisp isometric 3/4 showcase pose)
    private double _yaw = -0.38;
    private double _pitch = -0.14;
    private double _targetYaw = -0.38;
    private double _targetPitch = -0.14;
    private bool _hasCameraTarget;
    private double _zoom = 1.0;
    private double _yawVel;
    private double _pitchVel;
    private bool _isDragging;
    private Point _lastPointerPos;

    public void SetCameraAngle(double yaw, double pitch, bool autoRotate)
    {
        AutoRotate = autoRotate;
        _yawVel = 0;
        _pitchVel = 0;
        _targetYaw = yaw;
        _targetPitch = Math.Clamp(pitch, -0.55, 0.55);
        _hasCameraTarget = !autoRotate;
        InvalidateVisual();
    }

    private static readonly Vector3 KeyLightDir = Vector3.Normalize(new Vector3(0.42f, -0.48f, 0.77f));
    private static readonly Vector3 RimLightDir = Vector3.Normalize(new Vector3(-0.72f, -0.25f, -0.64f));

    static Animated3DSkinControl()
    {
        SkinBytesProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.ReloadBitmap());
        CapeBytesProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.ReloadCapeBitmap());
        AccentColorProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) =>
        {
            c.ReloadBitmap();
            c.ReloadCapeBitmap();
        });
        SkinModelProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.InvalidateVisual());
        PlayerNameProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.InvalidateVisual());
        ShowCapeProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.InvalidateVisual());
        AnimateProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.UpdateTimer());
    }

    public Animated3DSkinControl()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = false;
        Opacity = 1.0;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) }; // 60 FPS smooth GPU transform loop
        _timer.Tick += OnTick;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTick = DateTime.UtcNow;
        if (_shadedBitmaps is null && SkinBytes is { Length: > 24 })
            ReloadBitmap();
        if (_capeBitmaps is null)
            ReloadCapeBitmap();
        PerformanceGovernor.StateChanged += OnGovernorStateChanged;
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        PerformanceGovernor.StateChanged -= OnGovernorStateChanged;
        _timer.Stop();
        DisposeBitmaps();
        DisposeCapeBitmaps();
    }

    private void OnGovernorStateChanged() => Dispatcher.UIThread.Post(UpdateTimer);

    private void DisposeBitmaps()
    {
        if (_shadedBitmaps is not null)
        {
            foreach (var bmp in _shadedBitmaps)
                bmp.Dispose();
            _shadedBitmaps = null;
        }
        _alphaMap = null;
        _texWidth = 0;
        _texHeight = 0;
        _autoDetectedSlim = false;
    }

    private void DisposeCapeBitmaps()
    {
        if (_capeBitmaps is not null)
        {
            foreach (var bmp in _capeBitmaps)
                bmp.Dispose();
            _capeBitmaps = null;
        }
        _capeTexW = 0;
        _capeTexH = 0;
    }

    private void DisposePedestalBitmaps()
    {
        if (_pedestalBitmaps is not null)
        {
            foreach (var bmp in _pedestalBitmaps)
                bmp.Dispose();
            _pedestalBitmaps = null;
        }
    }

    private void ReloadPedestalBitmap(bool invalidate = true)
    {
        DisposePedestalBitmaps();
        try
        {
            var isLight = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light;
            _pedestalBuiltForLight = isLight;
            var rgba = GenerateProceduralPedestalRgba(AccentColor, isLight);
            _pedestalBitmaps = BakeShadedTextures(rgba, 48, 16, AccentColor);
        }
        catch
        {
            DisposePedestalBitmaps();
        }
        if (invalidate)
            InvalidateVisual();
    }

    private static byte[] GenerateProceduralPedestalRgba(Color accent, bool isLight)
    {
        // 48x16 pixel-art Minecraft stone atlas:
        // [0..15]  Top carved polished deepslate/obsidian slab with contact shadow under boots
        // [16..31] Side carved stone masonry + hairline glowing prism vein
        // [32..47] Recessed underside obsidian-prism core
        const int w = 48, h = 16;
        var rgba = new byte[w * h * 4];

        void SetPx(int x, int y, double r, double g, double b)
        {
            if (x < 0 || x >= w || y < 0 || y >= h) return;
            int idx = (y * w + x) * 4;
            rgba[idx] = (byte)Math.Clamp(Math.Round(r), 0, 255);
            rgba[idx + 1] = (byte)Math.Clamp(Math.Round(g), 0, 255);
            rgba[idx + 2] = (byte)Math.Clamp(Math.Round(b), 0, 255);
            rgba[idx + 3] = 255;
        }

        static double HashNoise(int x, int y, int seed)
        {
            uint n = (uint)(x * 374761393 + y * 668265263 + seed * 1442695041);
            n = (n ^ (n >> 13)) * 1274126177;
            return ((n ^ (n >> 16)) & 0xFF) / 255.0;
        }

        double baseR = isLight ? 214 : 20;
        double baseG = isLight ? 222 : 24;
        double baseB = isLight ? 235 : 34;

        // 1. TOP FACE (0..15, 0..15)
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                double n = (HashNoise(x, y, 7) - 0.5) * (isLight ? 14 : 11);
                double r = baseR + n;
                double g = baseG + n;
                double b = baseB + n * 1.15;

                bool outerRim = x == 0 || x == 15 || y == 0 || y == 15;
                bool innerGroove = (x == 2 || x == 13) && y >= 2 && y <= 13
                                || (y == 2 || y == 13) && x >= 2 && x <= 13;
                bool cornerGem = (x == 1 || x == 14) && (y == 1 || y == 14);

                if (outerRim)
                {
                    bool litEdge = x == 0 || y == 0;
                    double delta = litEdge ? (isLight ? 18 : 14) : (isLight ? -16 : -7);
                    r += delta; g += delta; b += delta + 2;
                }
                else if (innerGroove)
                {
                    double delta = isLight ? -18 : -8;
                    r += delta; g += delta; b += delta;
                }

                // Subtle ambient occlusion shadow directly beneath the character's boots
                double dx = (x - 7.5) / 5.2;
                double dy = (y - 7.5) / 3.8;
                double distSq = dx * dx + dy * dy;
                if (distSq < 1.0)
                {
                    double ao = (1.0 - distSq) * (isLight ? 0.24 : 0.44);
                    r *= (1.0 - ao);
                    g *= (1.0 - ao);
                    b *= (1.0 - ao);
                }

                if (cornerGem)
                {
                    r = r * 0.45 + accent.R * 0.55;
                    g = g * 0.45 + accent.G * 0.55;
                    b = b * 0.45 + accent.B * 0.55;
                }

                SetPx(x, y, r, g, b);
            }
        }

        // 2. SIDE FACE (16..31, 0..15)
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                double n = (HashNoise(x, y, 23) - 0.5) * (isLight ? 12 : 10);
                double r = baseR - (isLight ? 10 : 4) + n;
                double g = baseG - (isLight ? 10 : 4) + n;
                double b = baseB - (isLight ? 8 : 3) + n;

                if (y <= 1)
                {
                    // Crisp upper stone lip
                    double lip = isLight ? 16 : 13;
                    r += lip; g += lip; b += lip + 2;
                }
                else if (y == 2 || y == 14 || y == 15)
                {
                    // Carved shadow groove
                    double d = isLight ? -18 : -8;
                    r += d; g += d; b += d;
                }
                else if (y == 12)
                {
                    // Razor-thin glowing inlaid prism seam (stronger near center, fading toward corners)
                    double glow = (x >= 2 && x <= 13) ? 0.62 : 0.22;
                    r = r * (1.0 - glow) + accent.R * glow;
                    g = g * (1.0 - glow) + accent.G * glow;
                    b = b * (1.0 - glow) + accent.B * glow;
                }
                else if (x == 0 || x == 15 || (y == 7 && (x % 4 == 0)) || (y > 2 && y < 12 && (x == 5 || x == 10)))
                {
                    // Subtle Minecraft chiseled stone masonry joints
                    double j = isLight ? -10 : -5;
                    r += j; g += j; b += j;
                }

                SetPx(16 + x, y, r, g, b);
            }
        }

        // 3. LOWER PRISM UNDERSIDE CORE (32..47, 0..15)
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                double n = (HashNoise(x, y, 91) - 0.5) * 8;
                double glow = (y >= 4 && y <= 11) ? 0.42 : 0.16;
                double r = (isLight ? 170 : 12) * (1.0 - glow) + accent.R * glow + n;
                double g = (isLight ? 182 : 15) * (1.0 - glow) + accent.G * glow + n;
                double b = (isLight ? 200 : 24) * (1.0 - glow) + accent.B * glow + n;
                SetPx(32 + x, y, r, g, b);
            }
        }

        return rgba;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            _hasCameraTarget = false;
            _yawVel = 0;
            _pitchVel = 0;
            _lastPointerPos = e.GetPosition(this);
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _zoom = Math.Clamp(_zoom + e.Delta.Y * 0.07, 0.78, 1.38);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging) return;

        var pos = e.GetPosition(this);
        var dx = pos.X - _lastPointerPos.X;
        var dy = pos.Y - _lastPointerPos.Y;
        _lastPointerPos = pos;

        var dYaw = dx * 0.015;
        var dPitch = dy * 0.008;
        _yaw += dYaw;
        _pitch = Math.Clamp(_pitch + dPitch, -0.55, 0.55);
        _yawVel = Math.Clamp(dYaw * 24.0, -7.5, 7.5);
        _pitchVel = Math.Clamp(dPitch * 18.0, -4.0, 4.0);
        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isDragging)
        {
            _isDragging = false;
            e.Pointer.Capture(null);
        }
    }

    private void ReloadBitmap()
    {
        DisposeBitmaps();

        if (SkinBytes is { Length: > 24 })
        {
            try
            {
                using var ms = new MemoryStream(SkinBytes);
                using var srcBmp = new Bitmap(ms);
                BuildOpaqueShadedTextures(srcBmp);
            }
            catch
            {
                DisposeBitmaps();
            }
        }

        InvalidateVisual();
    }

    private void ReloadCapeBitmap()
    {
        DisposeCapeBitmaps();

        try
        {
            if (CapeBytes is { Length: > 24 })
            {
                using var ms = new MemoryStream(CapeBytes);
                using var bmp = new Bitmap(ms);
                var rgba = DecodeBitmapToStraightRgba(bmp, out int w, out int h);
                ForceRectOpaque(rgba, w, h, 0, 0, Math.Min(w, 64), Math.Min(h, 32));
                _capeBitmaps = BakeShadedTextures(rgba, w, h, AccentColor);
                _capeTexW = w;
                _capeTexH = h;
            }
            else
            {
                // Procedural zero-image DL Cyber Prism 64x32 cape texture
                const int cw = 64, ch = 32;
                var rgba = GenerateProceduralDlCapeRgba(AccentColor);
                _capeBitmaps = BakeShadedTextures(rgba, cw, ch, AccentColor);
                _capeTexW = cw;
                _capeTexH = ch;
            }
        }
        catch
        {
            DisposeCapeBitmaps();
        }

        InvalidateVisual();
    }

    /// <summary>
    /// Decodes 64x64 / 64x32 skin texture, auto-detects Slim (3px) vs Classic (4px) geometry,
    /// enforces 100% solid alpha=255 on all 6 base body cubes, strips legacy solid matte overlays,
    /// snaps overlay alpha cleanly (0 or 255), and pre-bakes 6 lighting + Rim Light tiers.
    /// </summary>
    private void BuildOpaqueShadedTextures(Bitmap srcBmp)
    {
        var rgba = DecodeBitmapToStraightRgba(srcBmp, out int w, out int h);
        if (w < 64 || h < 32) return;

        // Auto-detect Alex / Slim (3px) arm skins on 64x64 textures BEFORE ForceBaseOpaque fills unused pixels:
        // Columns x=54..55 (4px right arm back-right edge) are transparent on Slim skins.
        _autoDetectedSlim = false;
        if (w >= 64 && h >= 64)
        {
            bool hasSlimArmContent = false;
            bool hasClassicRightEdge = false;
            for (int py = 20; py < 32; py++)
            {
                for (int px = 44; px <= 46; px++)
                {
                    if (rgba[(py * w + px) * 4 + 3] > 16) { hasSlimArmContent = true; break; }
                }
                for (int px = 54; px <= 55; px++)
                {
                    if (rgba[(py * w + px) * 4 + 3] > 16) { hasClassicRightEdge = true; break; }
                }
            }
            if (hasSlimArmContent && !hasClassicRightEdge)
                _autoDetectedSlim = true;
        }

        void ForceBaseOpaque(int rx, int ry, int rw, int rh, int fallbackSampleY)
        {
            for (int py = ry; py < ry + rh && py < h; py++)
            {
                for (int px = rx; px < rx + rw && px < w; px++)
                {
                    int idx = (py * w + px) * 4;
                    if (rgba[idx + 3] < 255)
                    {
                        if (rgba[idx + 3] == 0)
                        {
                            int sy = Math.Clamp(fallbackSampleY, 0, h - 1);
                            int sIdx = (sy * w + px) * 4;
                            if (rgba[sIdx + 3] > 0)
                            {
                                rgba[idx] = rgba[sIdx];
                                rgba[idx + 1] = rgba[sIdx + 1];
                                rgba[idx + 2] = rgba[sIdx + 2];
                            }
                            else
                            {
                                rgba[idx] = 56;
                                rgba[idx + 1] = 68;
                                rgba[idx + 2] = 96;
                            }
                        }
                        rgba[idx + 3] = 255;
                    }
                }
            }
        }

        // Enforce 100% opacity on all 6 base body parts
        ForceBaseOpaque(8, 0, 16, 8, 8);                                  // Head caps
        ForceBaseOpaque(0, 8, 32, 8, 10);                                 // Head sides
        ForceBaseOpaque(4, 16, 8, 4, 20);                                 // Right leg caps
        ForceBaseOpaque(0, 20, 16, 12, 22);                               // Right leg sides
        ForceBaseOpaque(20, 16, 16, 4, 20);                               // Torso caps
        ForceBaseOpaque(16, 20, 24, 12, 22);                              // Torso sides
        ForceBaseOpaque(44, 16, _autoDetectedSlim ? 6 : 8, 4, 20);        // Right arm caps
        ForceBaseOpaque(40, 20, _autoDetectedSlim ? 14 : 16, 12, 22);     // Right arm sides

        if (h >= 64)
        {
            ForceBaseOpaque(20, 48, 8, 4, 52);                            // Left leg caps
            ForceBaseOpaque(16, 52, 16, 12, 54);                          // Left leg sides
            ForceBaseOpaque(36, 48, _autoDetectedSlim ? 6 : 8, 4, 52);    // Left arm caps
            ForceBaseOpaque(32, 52, _autoDetectedSlim ? 14 : 16, 12, 54); // Left arm sides
        }

        // Strip legacy solid matte from overlay layers if exported without alpha channel
        StripSolidMatteOverlay(rgba, w, 32, 0, 32, 16);
        if (h >= 64)
        {
            StripSolidMatteOverlay(rgba, w, 0, 32, 56, 16);
            StripSolidMatteOverlay(rgba, w, 0, 48, 16, 16);
            StripSolidMatteOverlay(rgba, w, 48, 48, 16, 16);
        }

        // Snap alpha strictly to 0 or 255 so invisible pixels stay 100% transparent and solids stay 100% opaque
        _alphaMap = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            byte snapped = rgba[i * 4 + 3] >= 128 ? (byte)255 : (byte)0;
            rgba[i * 4 + 3] = snapped;
            _alphaMap[i] = snapped;
        }

        _shadedBitmaps = BakeShadedTextures(rgba, w, h, AccentColor);
        _texWidth = w;
        _texHeight = h;
    }

    private static byte[] DecodeBitmapToStraightRgba(Bitmap srcBmp, out int w, out int h)
    {
        w = srcBmp.PixelSize.Width;
        h = srcBmp.PixelSize.Height;
        var raw = new byte[w * h * 4];
        var handle = GCHandle.Alloc(raw, GCHandleType.Pinned);
        try
        {
            srcBmp.CopyPixels(new PixelRect(0, 0, w, h), handle.AddrOfPinnedObject(), raw.Length, w * 4);
        }
        finally
        {
            handle.Free();
        }

        bool isRgba = srcBmp.Format == PixelFormat.Rgba8888;
        bool isPremul = srcBmp.AlphaFormat == AlphaFormat.Premul;

        var rgba = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++)
        {
            int idx = i * 4;
            byte b0 = raw[idx];
            byte b1 = raw[idx + 1];
            byte b2 = raw[idx + 2];
            byte a = raw[idx + 3];

            byte r = isRgba ? b0 : b2;
            byte g = b1;
            byte b = isRgba ? b2 : b0;

            if (isPremul && a > 0 && a < 255)
            {
                r = (byte)Math.Min(255, (r * 255 + a / 2) / a);
                g = (byte)Math.Min(255, (g * 255 + a / 2) / a);
                b = (byte)Math.Min(255, (b * 255 + a / 2) / a);
            }

            rgba[idx] = r;
            rgba[idx + 1] = g;
            rgba[idx + 2] = b;
            rgba[idx + 3] = a;
        }

        return rgba;
    }

    private static WriteableBitmap[] BakeShadedTextures(byte[] rgba, int w, int h, Color rimColor)
    {
        var shaded = new WriteableBitmap[ShadeFactors.Length];
        for (int s = 0; s < ShadeFactors.Length; s++)
        {
            double factor = ShadeFactors[s];
            bool isRimTier = s == ShadeFactors.Length - 1;
            var wb = new WriteableBitmap(new PixelSize(w, h), new Avalonia.Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            using (var fb = wb.Lock())
            {
                var rowBytes = new byte[w * 4];
                for (int py = 0; py < h; py++)
                {
                    for (int px = 0; px < w; px++)
                    {
                        int srcIdx = (py * w + px) * 4;
                        byte a = rgba[srcIdx + 3];
                        int dstIdx = px * 4;

                        if (a == 0)
                        {
                            rowBytes[dstIdx] = 0;
                            rowBytes[dstIdx + 1] = 0;
                            rowBytes[dstIdx + 2] = 0;
                            rowBytes[dstIdx + 3] = 0;
                        }
                        else
                        {
                            double r = rgba[srcIdx] * factor;
                            double g = rgba[srcIdx + 1] * factor;
                            double b = rgba[srcIdx + 2] * factor;

                            if (isRimTier)
                            {
                                // Subtle seasonal Rim Light mix on grazing edges
                                r = r * 0.78 + rimColor.R * 0.28;
                                g = g * 0.78 + rimColor.G * 0.28;
                                b = b * 0.78 + rimColor.B * 0.28;
                            }

                            double alphaScale = a / 255.0;
                            rowBytes[dstIdx] = (byte)Math.Clamp(Math.Round(b * alphaScale), 0, a);     // B
                            rowBytes[dstIdx + 1] = (byte)Math.Clamp(Math.Round(g * alphaScale), 0, a); // G
                            rowBytes[dstIdx + 2] = (byte)Math.Clamp(Math.Round(r * alphaScale), 0, a); // R
                            rowBytes[dstIdx + 3] = a;                                                  // A
                        }
                    }

                    Marshal.Copy(rowBytes, 0, fb.Address + py * fb.RowBytes, rowBytes.Length);
                }
            }
            shaded[s] = wb;
        }
        return shaded;
    }

    private static byte[] GenerateProceduralDlCapeRgba(Color accent)
    {
        const int w = 64, h = 32;
        var rgba = new byte[w * h * 4];

        void SetPx(int x, int y, byte r, byte g, byte b)
        {
            if (x < 0 || x >= w || y < 0 || y >= h) return;
            int idx = (y * w + x) * 4;
            rgba[idx] = r;
            rgba[idx + 1] = g;
            rgba[idx + 2] = b;
            rgba[idx + 3] = 255;
        }

        // Fill 64x32 dark obsidian base cape
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                double grad = y / (double)(h - 1);
                byte r = (byte)(14 + grad * 12);
                byte g = (byte)(18 + grad * 16);
                byte b = (byte)(34 + grad * 22);
                SetPx(x, y, r, g, b);
            }
        }

        // Outer neon trim & glowing Cyber Prism diamond emblem on front/back cape UV (1..10, 1..16)
        byte ar = accent.R, ag = accent.G, ab = accent.B;
        byte er = 52, eg = 211, eb = 153; // emerald DL accent

        for (int y = 1; y <= 16; y++)
        {
            for (int x = 1; x <= 10; x++)
            {
                bool isBorder = x == 1 || x == 10 || y == 1 || y == 16;
                if (isBorder)
                {
                    SetPx(x, y, ar, ag, ab);
                    SetPx(x + 11, y, (byte)(ar / 2), (byte)(ag / 2), (byte)(ab / 2));
                    continue;
                }

                // Centered isometric prism diamond at (5.5, 8.5)
                double dx = Math.Abs(x - 5.5);
                double dy = Math.Abs(y - 8.5);
                double manhattan = dx + dy * 0.72;
                if (manhattan <= 1.9)
                    SetPx(x, y, 240, 253, 250);
                else if (manhattan <= 3.1)
                    SetPx(x, y, er, eg, eb);
                else if (manhattan <= 4.1)
                    SetPx(x, y, ar, ag, ab);
            }
        }

        return rgba;
    }

    private static void ForceRectOpaque(byte[] rgba, int w, int h, int rx, int ry, int rw, int rh)
    {
        for (int py = ry; py < ry + rh && py < h; py++)
            for (int px = rx; px < rx + rw && px < w; px++)
                rgba[(py * w + px) * 4 + 3] = 255;
    }

    private static void StripSolidMatteOverlay(byte[] rgba, int texW, int rx, int ry, int rw, int rh)
    {
        for (int py = ry; py < ry + rh; py++)
        {
            for (int px = rx; px < rx + rw; px++)
            {
                if (rgba[(py * texW + px) * 4 + 3] < 128)
                    return; // Proper alpha channel present
            }
        }

        int cIdx = (ry * texW + rx) * 4;
        byte mr = rgba[cIdx], mg = rgba[cIdx + 1], mb = rgba[cIdx + 2];
        if ((mr == 0 && mg == 0 && mb == 0) || (mr == 255 && mg == 255 && mb == 255))
        {
            for (int py = ry; py < ry + rh; py++)
            {
                for (int px = rx; px < rx + rw; px++)
                {
                    int idx = (py * texW + px) * 4;
                    if (rgba[idx] == mr && rgba[idx + 1] == mg && rgba[idx + 2] == mb)
                        rgba[idx + 3] = 0;
                }
            }
        }
    }

    private bool HasVisiblePixels(Rect srcRect)
    {
        if (_alphaMap is null) return false;
        int x0 = Math.Clamp((int)srcRect.X, 0, _texWidth);
        int y0 = Math.Clamp((int)srcRect.Y, 0, _texHeight);
        int x1 = Math.Clamp((int)(srcRect.X + srcRect.Width), 0, _texWidth);
        int y1 = Math.Clamp((int)(srcRect.Y + srcRect.Height), 0, _texHeight);

        for (int py = y0; py < y1; py++)
        {
            int row = py * _texWidth;
            for (int px = x0; px < x1; px++)
            {
                if (_alphaMap[row + px] > 16)
                    return true;
            }
        }
        return false;
    }

    private void UpdateTimer()
    {
        if (PerformanceGovernor.IsSuspended)
        {
            _timer.Stop();
            return;
        }

        _timer.Interval = TimeSpan.FromMilliseconds(PerformanceGovernor.IsBackgroundThrottled ? 100 : 16);

        if (Animate)
        {
            if (!_timer.IsEnabled)
            {
                _lastTick = DateTime.UtcNow;
                _timer.Start();
            }
        }
        else
        {
            _timer.Stop();
            InvalidateVisual();
        }
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastTick).TotalSeconds, 0.001, 0.06);
        _lastTick = now;
        _time += dt;

        if (!_isDragging)
        {
            if (_hasCameraTarget)
            {
                var blend = Math.Min(1.0, dt * 10.0);
                _yaw += (_targetYaw - _yaw) * blend;
                _pitch += (_targetPitch - _pitch) * blend;
                if (Math.Abs(_targetYaw - _yaw) < 0.004 && Math.Abs(_targetPitch - _pitch) < 0.004)
                {
                    _yaw = _targetYaw;
                    _pitch = _targetPitch;
                    _hasCameraTarget = false;
                }
            }
            else
            {
                // Smooth inertial glide after drag release + subtle idle turntable when AutoRotate is on
                var damp = Math.Pow(0.05, dt);
                _yawVel *= damp;
                _pitchVel *= damp;

                _yaw += _yawVel * dt + (AutoRotate ? dt * 0.34 : 0.0);
                _pitch = Math.Clamp(_pitch + _pitchVel * dt, -0.55, 0.55);
            }
        }

        InvalidateVisual();
    }

    private sealed record QuadDrawCall(
        Point P00,
        Point P10,
        Point P01,
        Rect SrcRect,
        double Depth,
        int ShadeIndex,
        bool FlipX,
        int TextureSource);

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width < 20 || bounds.Height < 20) return;

        var cx = bounds.Width * 0.5;
        var nameSpace = ShowNameTag && !string.IsNullOrWhiteSpace(PlayerName) ? 32.0 : 8.0;
        var availH = Math.Max(60, bounds.Height - nameSpace - 28);
        var scale = Math.Min((bounds.Width - 28) / 24.0, availH / 38.5) * _zoom;
        var baseCenterY = nameSpace + availH * 0.44;
        var blockBottomY = baseCenterY + 20.2 * scale;

        float t = (float)_time;
        const float walkSpeed = 3.8f;
        float walkCycle = Animate && IsWalking ? MathF.Sin(t * walkSpeed) : 0f;
        float stepBob = Animate && IsWalking
            ? -MathF.Abs(MathF.Cos(t * walkSpeed)) * 0.34f
            : MathF.Sin(t * 1.45f) * 0.08f;

        var neonCol = AccentColor;
        var isLight = Application.Current?.ActualThemeVariant == Avalonia.Styling.ThemeVariant.Light;
        if (_pedestalBitmaps is null || _pedestalBuiltForLight != isLight)
            ReloadPedestalBitmap(invalidate: false);

        // 1. Whisper-soft feathered volumetric backlight behind the character (zero hard circle edge)
        var backBloom = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.46, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.46, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(isLight ? (byte)16 : (byte)28, neonCol.R, neonCol.G, neonCol.B), 0.0),
                new GradientStop(Color.FromArgb(isLight ? (byte)5 : (byte)10, neonCol.R, neonCol.G, neonCol.B), 0.45),
                new GradientStop(Color.FromArgb(0, neonCol.R, neonCol.G, neonCol.B), 1.0)
            ]
        };
        context.DrawEllipse(backBloom, null, new Point(cx, baseCenterY - 1.0 * scale), 15.5 * scale, 18.5 * scale);

        // 2. Soft floating ambient drop shadow beneath the 3D obsidian voxel plinth (no rings, no ovals)
        var floatShadow = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops = isLight
                ? [
                    new GradientStop(Color.FromArgb(44, 15, 23, 42), 0.0),
                    new GradientStop(Color.FromArgb(14, 15, 23, 42), 0.52),
                    new GradientStop(Color.FromArgb(0, 15, 23, 42), 1.0)
                  ]
                : [
                    new GradientStop(Color.FromArgb(92, 0, 0, 0), 0.0),
                    new GradientStop(Color.FromArgb(32, 0, 0, 0), 0.52),
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 1.0)
                  ]
        };
        context.DrawEllipse(floatShadow, null, new Point(cx, blockBottomY + 1.8 * scale), 11.4 * scale, 2.8 * scale);
        if (_shadedBitmaps is null || _shadedBitmaps.Length == 0) return;

        var isModern64 = _texHeight >= 64;
        var isSlim = _autoDetectedSlim || string.Equals(SkinModel, "slim", StringComparison.OrdinalIgnoreCase);
        float armW = isSlim ? 3f : 4f;

        // Serene, unhurried breathing idle vs smooth walk motion
        float headYaw = Animate
            ? (IsWalking ? MathF.Sin(t * 0.95f) * 0.14f : MathF.Sin(t * 0.52f) * 0.06f)
            : 0f;
        float headPitch = Animate
            ? (IsWalking ? MathF.Sin(t * 0.72f + 0.8f) * 0.045f : MathF.Sin(t * 0.40f + 0.8f) * 0.022f)
            : 0f;

        float armSwing = Animate
            ? (IsWalking ? walkCycle * 0.50f : MathF.Sin(t * 1.45f) * 0.026f)
            : 0f;
        float legSwing = Animate && IsWalking ? walkCycle * 0.48f : 0f;
        float armOutRoll = 0.016f;

        var camMat = Matrix4x4.CreateRotationY((float)_yaw)
                     * Matrix4x4.CreateRotationX((float)_pitch);

        var drawCalls = new List<QuadDrawCall>(96);
        float neckY = -8.0f + stepBob;

        // 1. Torso
        var torsoMat = Matrix4x4.CreateTranslation(0, neckY + 6.0f, 0);
        EmitMinecraftBox(drawCalls, 8, 12, 4, 16, 16, torsoMat, camMat, cx, baseCenterY, scale);
        if (isModern64)
            EmitMinecraftBox(drawCalls, 8.45f, 12.45f, 4.45f, 16, 32, torsoMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 2. Head
        var headMat = Matrix4x4.CreateTranslation(0, -4.0f, 0)
                      * Matrix4x4.CreateRotationX(headPitch)
                      * Matrix4x4.CreateRotationY(headYaw)
                      * Matrix4x4.CreateTranslation(0, neckY, 0);
        EmitMinecraftBox(drawCalls, 8, 8, 8, 0, 0, headMat, camMat, cx, baseCenterY, scale);
        EmitMinecraftBox(drawCalls, 8.75f, 8.75f, 8.75f, 32, 0, headMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 3. Right Arm (-X)
        var rArmX = -(3.95f + armW * 0.5f);
        var rArmMat = Matrix4x4.CreateTranslation(0, 4.0f, 0)
                      * Matrix4x4.CreateRotationZ(armOutRoll)
                      * Matrix4x4.CreateRotationX(armSwing)
                      * Matrix4x4.CreateTranslation(rArmX, neckY + 2.0f, 0);
        EmitMinecraftBox(drawCalls, armW, 12, 4, 40, 16, rArmMat, camMat, cx, baseCenterY, scale);
        if (isModern64)
            EmitMinecraftBox(drawCalls, armW + 0.45f, 12.45f, 4.45f, 40, 32, rArmMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 4. Left Arm (+X)
        var lArmX = 3.95f + armW * 0.5f;
        var lArmMat = Matrix4x4.CreateTranslation(0, 4.0f, 0)
                      * Matrix4x4.CreateRotationZ(-armOutRoll)
                      * Matrix4x4.CreateRotationX(-armSwing)
                      * Matrix4x4.CreateTranslation(lArmX, neckY + 2.0f, 0);
        if (isModern64)
        {
            EmitMinecraftBox(drawCalls, armW, 12, 4, 32, 48, lArmMat, camMat, cx, baseCenterY, scale);
            EmitMinecraftBox(drawCalls, armW + 0.45f, 12.45f, 4.45f, 48, 48, lArmMat, camMat, cx, baseCenterY, scale, isOverlay: true);
        }
        else
        {
            EmitMinecraftBox(drawCalls, armW, 12, 4, 40, 16, lArmMat, camMat, cx, baseCenterY, scale, mirrorU: true);
        }

        // 5. Right Leg (-X)
        var rLegMat = Matrix4x4.CreateTranslation(0, 6.0f, 0)
                      * Matrix4x4.CreateRotationX(-legSwing)
                      * Matrix4x4.CreateTranslation(-2.0f, neckY + 12.0f, 0);
        EmitMinecraftBox(drawCalls, 4, 12, 4, 0, 16, rLegMat, camMat, cx, baseCenterY, scale);
        if (isModern64)
            EmitMinecraftBox(drawCalls, 4.4f, 12.4f, 4.4f, 0, 32, rLegMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 6. Left Leg (+X)
        var lLegMat = Matrix4x4.CreateTranslation(0, 6.0f, 0)
                      * Matrix4x4.CreateRotationX(legSwing)
                      * Matrix4x4.CreateTranslation(2.0f, neckY + 12.0f, 0);
        if (isModern64)
        {
            EmitMinecraftBox(drawCalls, 4, 12, 4, 16, 48, lLegMat, camMat, cx, baseCenterY, scale);
            EmitMinecraftBox(drawCalls, 4.4f, 12.4f, 4.4f, 0, 48, lLegMat, camMat, cx, baseCenterY, scale, isOverlay: true);
        }
        else
        {
            EmitMinecraftBox(drawCalls, 4, 12, 4, 0, 16, lLegMat, camMat, cx, baseCenterY, scale, mirrorU: true);
        }

        // 7. Articulated 5-segment waving 3D Cape attached behind upper back
        if (ShowCape && _capeBitmaps is { Length: > 0 })
        {
            EmitWavingCape(drawCalls, t, IsWalking && Animate, neckY, camMat, cx, baseCenterY, scale);
        }

        // 8. True 3D Rotating Pixel-Art Minecraft Obsidian/Deepslate Prism Plinth directly under boots
        if (_pedestalBitmaps is { Length: > 0 })
        {
            float depthBias = _pitch <= 0.16 ? -2.8f : 0.0f;
            float plinthFloat = MathF.Sin(t * 1.45f) * 0.06f;
            EmitPedestalBox(drawCalls, 13.6f, 2.5f, 13.6f, 0, 16, Matrix4x4.CreateTranslation(0, 17.3f + plinthFloat, 0), camMat, cx, baseCenterY, scale, depthBias);
            EmitPedestalBox(drawCalls, 11.2f, 0.72f, 11.2f, 32, 32, Matrix4x4.CreateTranslation(0, 18.92f + plinthFloat, 0), camMat, cx, baseCenterY, scale, depthBias - 0.5f);
        }

        drawCalls.Sort((a, b) => a.Depth.CompareTo(b.Depth));

        foreach (var q in drawCalls)
        {
            var bmp = q.TextureSource switch
            {
                1 => _capeBitmaps![q.ShadeIndex],
                2 => _pedestalBitmaps![q.ShadeIndex],
                _ => _shadedBitmaps[q.ShadeIndex]
            };
            DrawTexturedParallelogram(context, bmp, q);
        }

        // Floating nameplate above head
        if (ShowNameTag && !string.IsNullOrWhiteSpace(PlayerName))
        {
            var ft = new FormattedText(
                PlayerName,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface("Manrope, Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.Bold),
                13,
                Brushes.White);

            var tagW = ft.Width + 18;
            var tagH = ft.Height + 6;
            var tagRect = new Rect(cx - tagW / 2.0, 2, tagW, tagH);

            context.FillRectangle(new SolidColorBrush(Color.Parse("#D8090D18")), tagRect, 7f);
            context.DrawText(ft, new Point(tagRect.X + 9, tagRect.Y + 3));
        }
    }

    private static void EmitWavingCape(
        List<QuadDrawCall> output,
        float t,
        bool isWalking,
        float neckY,
        Matrix4x4 camMat,
        double cx, double cy, double scale)
    {
        const int segments = 5;
        const float segH = 3.2f;
        const float capeW = 10.0f;
        const float capeD = 0.55f;

        // Hinge starts cleanly behind top shoulders
        var pivotPos = new Vector3(0f, neckY + 0.5f, -2.25f);
        float baseSweep = isWalking ? 0.26f : 0.10f;
        float windAmp = isWalking ? 0.10f : 0.028f;
        float windFreq = isWalking ? 4.0f : 1.9f;

        var worldAccMat = Matrix4x4.Identity;
        for (int s = 0; s < segments; s++)
        {
            float segAngle = baseSweep * (s == 0 ? 1f : 0.18f) + MathF.Sin(t * windFreq - s * 0.72f) * (windAmp + s * (isWalking ? 0.022f : 0.008f));
            var segRot = Matrix4x4.CreateRotationX(-segAngle);
            var segLocal = Matrix4x4.CreateTranslation(0, segH * 0.5f, -capeD * 0.5f) * segRot;

            Matrix4x4 curTransform;
            if (s == 0)
            {
                curTransform = segLocal * Matrix4x4.CreateTranslation(pivotPos);
                worldAccMat = Matrix4x4.CreateTranslation(0, segH, 0) * segRot * Matrix4x4.CreateTranslation(pivotPos);
            }
            else
            {
                curTransform = segLocal * worldAccMat;
                worldAccMat = Matrix4x4.CreateTranslation(0, segH, 0) * segRot * worldAccMat;
            }

            // Slice 64x32 cape texture cleanly across the 5 vertical segments (outer 1..10, 1..16 + inner 12..21, 1..16)
            int srcY = 1 + (int)Math.Round(s * (15.0 / segments));
            int nextY = 1 + (int)Math.Round((s + 1) * (15.0 / segments));
            int sliceH = Math.Max(1, nextY - srcY);

            EmitCapeSliceBox(output, capeW, segH, capeD, srcY, sliceH, curTransform, camMat, cx, cy, scale);
        }
    }

    private static void EmitCapeSliceBox(
        List<QuadDrawCall> output,
        float w, float h, float d,
        int uvY, int uvH,
        Matrix4x4 localTransform,
        Matrix4x4 cameraTransform,
        double cx, double cy, double scale)
    {
        float hw = w * 0.5f, hh = h * 0.5f, hd = d * 0.5f;
        var worldMat = localTransform * cameraTransform;
        Vector3 T(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), worldMat);

        var flt = T(-hw, -hh, hd);
        var frt = T(hw, -hh, hd);
        var flb = T(-hw, hh, hd);
        var frb = T(hw, hh, hd);

        var blt = T(-hw, -hh, -hd);
        var brt = T(hw, -hh, -hd);
        var blb = T(-hw, hh, -hd);
        var brb = T(hw, hh, -hd);

        void AddCapeFace(Vector3 v00, Vector3 v10, Vector3 v01, Vector3 v11, Rect srcRect)
        {
            var normal = Vector3.Cross(v10 - v00, v01 - v00);
            if (normal.Z <= 0) return;

            var nUnit = Vector3.Normalize(normal);
            int shadeIdx = ComputeShadeIndex(nUnit);
            var avgZ = (v00.Z + v10.Z + v01.Z + v11.Z) * 0.25;
            Point Proj(Vector3 v) => new(cx + v.X * scale, cy + v.Y * scale);
            output.Add(new QuadDrawCall(Proj(v00), Proj(v10), Proj(v01), srcRect, avgZ, shadeIdx, false, 1));
        }

        // Back (outer visible embroidered face), Front (inner lining facing player's back), and thin edges
        AddCapeFace(brt, blt, brb, blb, new Rect(1, uvY, 10, uvH));
        AddCapeFace(flt, frt, flb, frb, new Rect(12, uvY, 10, uvH));
        AddCapeFace(blt, flt, blb, flb, new Rect(0, uvY, 1, uvH));
        AddCapeFace(frt, brt, frb, brb, new Rect(11, uvY, 1, uvH));
    }

    private void EmitMinecraftBox(
        List<QuadDrawCall> output,
        float w, float h, float d,
        int uvX, int uvY,
        Matrix4x4 localTransform,
        Matrix4x4 cameraTransform,
        double cx, double cy, double scale,
        bool isOverlay = false,
        bool mirrorU = false)
    {
        var hw = w * 0.5f;
        var hh = h * 0.5f;
        var hd = d * 0.5f;

        int tw = (int)MathF.Floor(w);
        int th = (int)MathF.Floor(h);
        int td = (int)MathF.Floor(d);

        var worldMat = localTransform * cameraTransform;
        Vector3 T(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), worldMat);

        var flt = T(-hw, -hh, hd);
        var frt = T(hw, -hh, hd);
        var flb = T(-hw, hh, hd);
        var frb = T(hw, hh, hd);

        var blt = T(-hw, -hh, -hd);
        var brt = T(hw, -hh, -hd);
        var blb = T(-hw, hh, -hd);
        var brb = T(hw, hh, -hd);

        void AddFace(Vector3 v00, Vector3 v10, Vector3 v01, Vector3 v11, Rect srcRect)
        {
            if (isOverlay && !HasVisiblePixels(srcRect))
                return;

            var normal = Vector3.Cross(v10 - v00, v01 - v00);
            if (normal.Z <= 0) return;

            var nUnit = Vector3.Normalize(normal);
            int shadeIdx = ComputeShadeIndex(nUnit);

            var avgZ = (v00.Z + v10.Z + v01.Z + v11.Z) * 0.25 + (isOverlay ? 0.42 : 0.0);

            Point Proj(Vector3 v) => new(cx + v.X * scale, cy + v.Y * scale);
            output.Add(new QuadDrawCall(Proj(v00), Proj(v10), Proj(v01), srcRect, avgZ, shadeIdx, mirrorU, 0));
        }

        AddFace(flt, frt, flb, frb, new Rect(uvX + td, uvY + td, tw, th));
        AddFace(brt, blt, brb, blb, new Rect(uvX + td + tw + td, uvY + td, tw, th));
        AddFace(blt, flt, blb, flb, new Rect(uvX, uvY + td, td, th));
        AddFace(frt, brt, frb, brb, new Rect(uvX + td + tw, uvY + td, td, th));
        AddFace(blt, brt, flt, frt, new Rect(uvX + td, uvY, tw, td));
        AddFace(flb, frb, blb, brb, new Rect(uvX + td + tw, uvY, tw, td));
    }

    private static void EmitPedestalBox(
        List<QuadDrawCall> output,
        float w, float h, float d,
        int topUvX, int sideUvX,
        Matrix4x4 localTransform,
        Matrix4x4 cameraTransform,
        double cx, double cy, double scale,
        double depthBias)
    {
        float hw = w * 0.5f, hh = h * 0.5f, hd = d * 0.5f;
        var worldMat = localTransform * cameraTransform;
        Vector3 T(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z), worldMat);

        var flt = T(-hw, -hh, hd);
        var frt = T(hw, -hh, hd);
        var flb = T(-hw, hh, hd);
        var frb = T(hw, hh, hd);

        var blt = T(-hw, -hh, -hd);
        var brt = T(hw, -hh, -hd);
        var blb = T(-hw, hh, -hd);
        var brb = T(hw, hh, -hd);

        void AddFace(Vector3 v00, Vector3 v10, Vector3 v01, Vector3 v11, Rect srcRect)
        {
            var normal = Vector3.Cross(v10 - v00, v01 - v00);
            if (normal.Z <= 0) return;

            var nUnit = Vector3.Normalize(normal);
            int shadeIdx = ComputeShadeIndex(nUnit);
            var avgZ = (v00.Z + v10.Z + v01.Z + v11.Z) * 0.25 + depthBias;
            Point Proj(Vector3 v) => new(cx + v.X * scale, cy + v.Y * scale);
            output.Add(new QuadDrawCall(Proj(v00), Proj(v10), Proj(v01), srcRect, avgZ, shadeIdx, false, 2));
        }

        var topRect = new Rect(topUvX, 0, 16, 16);
        var sideRect = new Rect(sideUvX, 0, 16, 16);
        var bottomRect = new Rect(32, 0, 16, 16);

        AddFace(flt, frt, flb, frb, sideRect);
        AddFace(brt, blt, brb, blb, sideRect);
        AddFace(blt, flt, blb, flb, sideRect);
        AddFace(frt, brt, frb, brb, sideRect);
        AddFace(blt, brt, flt, frt, topRect);
        AddFace(flb, frb, blb, brb, bottomRect);
    }

    private static int ComputeShadeIndex(Vector3 nUnit)
    {
        float ndl = Math.Clamp(Vector3.Dot(nUnit, KeyLightDir), -1f, 1f);
        float rim = Vector3.Dot(nUnit, RimLightDir);

        // Grazing silhouette backlit rim highlight uses index 5 (neon-tinted Rim Light tier)
        if (Math.Abs(nUnit.Z) < 0.48f && rim > 0.22f)
            return ShadeFactors.Length - 1;

        var normalizedDark = 1.0 - ((ndl + 1.0) * 0.5);
        return Math.Clamp((int)Math.Round(normalizedDark * (ShadeFactors.Length - 2)), 0, ShadeFactors.Length - 2);
    }

    private static void DrawTexturedParallelogram(DrawingContext context, IImage bitmap, QuadDrawCall q)
    {
        var p00 = q.FlipX ? q.P10 : q.P00;
        var p10 = q.FlipX ? q.P00 : q.P10;
        var p01 = q.FlipX
            ? new Point(q.P10.X + (q.P01.X - q.P00.X), q.P10.Y + (q.P01.Y - q.P00.Y))
            : q.P01;

        var ux = p10.X - p00.X;
        var uy = p10.Y - p00.Y;
        var vx = p01.X - p00.X;
        var vy = p01.Y - p00.Y;

        if (Math.Abs(ux * vy - uy * vx) < 0.05) return;

        // Symmetric 4-edge 1.3% subpixel bleed eliminates hairline seams between cube faces
        var ox = p00.X - (ux + vx) * 0.013;
        var oy = p00.Y - (uy + vy) * 0.013;
        var m = new Matrix(ux * 1.026, uy * 1.026, vx * 1.026, vy * 1.026, ox, oy);

        using (context.PushTransform(m))
        {
            context.DrawImage(bitmap, q.SrcRect, new Rect(0, 0, 1, 1));
        }
    }
}
