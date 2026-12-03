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
/// Crisp, 100% solid opaque 3D animated Minecraft character renderer.
/// Enforces Mojang-accurate base-layer opacity, pre-baked per-texel daylight shading
/// (zero translucent overlay ghost boxes!), exact shoulder/hip/neck joint pivots,
/// continuous smooth walking, floating nameplate, and 360° mouse drag rotation.
/// </summary>
public sealed class Animated3DSkinControl : Control
{
    public static readonly StyledProperty<byte[]?> SkinBytesProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, byte[]?>(nameof(SkinBytes));

    public static readonly StyledProperty<string> SkinModelProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, string>(nameof(SkinModel), "classic");

    public static readonly StyledProperty<string> PlayerNameProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, string>(nameof(PlayerName), string.Empty);

    public static readonly StyledProperty<bool> ShowNameTagProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(ShowNameTag), true);

    public static readonly StyledProperty<bool> IsWalkingProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(IsWalking), true);

    public static readonly StyledProperty<bool> AnimateProperty =
        AvaloniaProperty.Register<Animated3DSkinControl, bool>(nameof(Animate), true);

    public byte[]? SkinBytes
    {
        get => GetValue(SkinBytesProperty);
        set => SetValue(SkinBytesProperty, value);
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

    private static readonly double[] ShadeFactors = [1.00, 0.94, 0.88, 0.82, 0.75];

    private readonly DispatcherTimer _timer;
    private WriteableBitmap[]? _shadedBitmaps;
    private byte[]? _alphaMap;
    private int _texWidth;
    private int _texHeight;
    private bool _autoDetectedSlim;
    private double _time;
    private DateTime _lastTick = DateTime.UtcNow;

    // Classic 3/4 isometric hero angle matching Minecraft showcase
    private double _yaw = -0.52;
    private double _pitch = 0.10;
    private bool _isDragging;
    private Point _lastPointerPos;

    private static readonly Vector3 LightDir = Vector3.Normalize(new Vector3(0.38f, -0.46f, 0.80f));

    static Animated3DSkinControl()
    {
        SkinBytesProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.ReloadBitmap());
        SkinModelProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.InvalidateVisual());
        PlayerNameProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.InvalidateVisual());
        AnimateProperty.Changed.AddClassHandler<Animated3DSkinControl>((c, _) => c.UpdateTimer());
    }

    public Animated3DSkinControl()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
        Cursor = new Cursor(StandardCursorType.Hand);
        ClipToBounds = false;
        Opacity = 1.0;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(28) }; // ~35 FPS smooth walk
        _timer.Tick += OnTick;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTick = DateTime.UtcNow;
        if (_shadedBitmaps is null && SkinBytes is { Length: > 24 })
            ReloadBitmap();
        PerformanceGovernor.StateChanged += OnGovernorStateChanged;
        UpdateTimer();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        PerformanceGovernor.StateChanged -= OnGovernorStateChanged;
        _timer.Stop();
        DisposeBitmaps();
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

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _isDragging = true;
            _lastPointerPos = e.GetPosition(this);
            e.Pointer.Capture(this);
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging) return;

        var pos = e.GetPosition(this);
        var dx = pos.X - _lastPointerPos.X;
        var dy = pos.Y - _lastPointerPos.Y;
        _lastPointerPos = pos;

        _yaw += dx * 0.015;
        _pitch = Math.Clamp(_pitch + dy * 0.008, -0.35, 0.45);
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

    /// <summary>
    /// Decodes the 64x64 / 64x32 skin texture, forces 100% solid alpha=255 on all base body UV parts
    /// (matching Mojang's official SkinTextureDownloader.setNoAlpha), strips broken solid-matte outer layers,
    /// and pre-bakes 5 crisp lighting levels so zero semi-transparent dark overlays are ever drawn!
    /// </summary>
    private void BuildOpaqueShadedTextures(Bitmap srcBmp)
    {
        int w = srcBmp.PixelSize.Width;
        int h = srcBmp.PixelSize.Height;
        if (w < 64 || h < 32) return;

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

        // Normalize into straight RGBA buffer [r, g, b, a]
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

        // Helper: force a base-layer UV rectangle to 100% opaque (alpha = 255).
        // If a broken skin left top/bottom caps transparent (alpha == 0), fill color from nearest vertical body row!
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

        // Auto-detect Alex / Slim (3px) arm skins on 64x64 textures BEFORE ForceBaseOpaque fills unused pixels:
        // Columns x=54..55 (right arm back-right edge in 4px Classic layout) are completely empty (alpha==0) on Slim skins.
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

        // Enforce 100% opacity on all 6 base body parts (Head, RightLeg, Torso, RightArm, LeftLeg, LeftArm)
        ForceBaseOpaque(8, 0, 16, 8, 8);                                  // Head top + bottom caps
        ForceBaseOpaque(0, 8, 32, 8, 10);                                 // Head sides/front/back
        ForceBaseOpaque(4, 16, 8, 4, 20);                                 // Right leg top/bottom caps
        ForceBaseOpaque(0, 20, 16, 12, 22);                               // Right leg sides
        ForceBaseOpaque(20, 16, 16, 4, 20);                               // Torso top/bottom caps
        ForceBaseOpaque(16, 20, 24, 12, 22);                              // Torso sides
        ForceBaseOpaque(44, 16, _autoDetectedSlim ? 6 : 8, 4, 20);        // Right arm top/bottom caps
        ForceBaseOpaque(40, 20, _autoDetectedSlim ? 14 : 16, 12, 22);     // Right arm sides

        if (h >= 64)
        {
            ForceBaseOpaque(20, 48, 8, 4, 52);                            // Left leg top/bottom caps
            ForceBaseOpaque(16, 52, 16, 12, 54);                          // Left leg sides
            ForceBaseOpaque(36, 48, _autoDetectedSlim ? 6 : 8, 4, 52);    // Left arm top/bottom caps
            ForceBaseOpaque(32, 52, _autoDetectedSlim ? 14 : 16, 12, 54); // Left arm sides
        }

        // Strip legacy solid-color matte in Hat region (32..63, 0..15) if a legacy skin exported without alpha
        StripSolidMatteOverlay(rgba, w, 32, 0, 32, 16);
        if (h >= 64)
        {
            StripSolidMatteOverlay(rgba, w, 0, 32, 56, 16);
            StripSolidMatteOverlay(rgba, w, 0, 48, 16, 16);
            StripSolidMatteOverlay(rgba, w, 48, 48, 16, 16);
        }

        // Snap alpha to binary (0 or 255) so partial/edge pixels on overlay layers never appear washed out or transparent
        _alphaMap = new byte[w * h];
        for (int i = 0; i < w * h; i++)
        {
            byte snapped = rgba[i * 4 + 3] >= 128 ? (byte)255 : (byte)0;
            rgba[i * 4 + 3] = snapped;
            _alphaMap[i] = snapped;
        }

        // Pre-bake 5 crisp shaded WriteableBitmaps (Premultiplied BGRA8888)
        var shaded = new WriteableBitmap[ShadeFactors.Length];
        for (int s = 0; s < ShadeFactors.Length; s++)
        {
            double factor = ShadeFactors[s];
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
                            double scale = factor * (a / 255.0);
                            rowBytes[dstIdx] = (byte)Math.Clamp(Math.Round(rgba[srcIdx + 2] * scale), 0, a);     // B
                            rowBytes[dstIdx + 1] = (byte)Math.Clamp(Math.Round(rgba[srcIdx + 1] * scale), 0, a); // G
                            rowBytes[dstIdx + 2] = (byte)Math.Clamp(Math.Round(rgba[srcIdx] * scale), 0, a);     // R
                            rowBytes[dstIdx + 3] = a;                                                            // A
                        }
                    }

                    Marshal.Copy(rowBytes, 0, fb.Address + py * fb.RowBytes, rowBytes.Length);
                }
            }
            shaded[s] = wb;
        }

        _shadedBitmaps = shaded;
        _texWidth = w;
        _texHeight = h;
    }

    private static void StripSolidMatteOverlay(byte[] rgba, int texW, int rx, int ry, int rw, int rh)
    {
        for (int py = ry; py < ry + rh; py++)
        {
            for (int px = rx; px < rx + rw; px++)
            {
                if (rgba[(py * texW + px) * 4 + 3] < 128)
                    return; // Has proper alpha channel, keep as-is!
            }
        }

        // Check if corner (rx, ry) matte color fills the unused corner area -> legacy non-alpha matte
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

        _timer.Interval = TimeSpan.FromMilliseconds(PerformanceGovernor.IsBackgroundThrottled ? 100 : 28);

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
        var dt = Math.Clamp((now - _lastTick).TotalSeconds, 0.001, 0.08);
        _lastTick = now;
        _time += dt;
        InvalidateVisual();
    }

    private sealed record QuadDrawCall(
        Point P00,
        Point P10,
        Point P01,
        Rect SrcRect,
        double Depth,
        int ShadeIndex,
        bool FlipX);

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width < 20 || bounds.Height < 20) return;

        var cx = bounds.Width * 0.5;
        var nameSpace = ShowNameTag && !string.IsNullOrWhiteSpace(PlayerName) ? 30.0 : 8.0;
        var availH = Math.Max(60, bounds.Height - nameSpace - 22);
        var scale = Math.Min((bounds.Width - 20) / 22.0, availH / 34.0);
        var baseCenterY = nameSpace + availH * 0.50;

        // Crisp ground shadow ellipse underneath walking feet
        var shadowBrush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#AA050811"), 0.0),
                new GradientStop(Color.Parse("#3838E1FF"), 0.65),
                new GradientStop(Color.Parse("#00000000"), 1.0)
            ]
        };
        context.DrawEllipse(shadowBrush, null, new Point(cx, baseCenterY + 16.2 * scale), 8.8 * scale, 2.5 * scale);

        if (_shadedBitmaps is null || _shadedBitmaps.Length == 0) return;

        var isModern64 = _texHeight >= 64;
        var isSlim = _autoDetectedSlim || string.Equals(SkinModel, "slim", StringComparison.OrdinalIgnoreCase);
        float armW = isSlim ? 3f : 4f;

        // Continuous lively Minecraft walk animation + subtle head look-around
        float t = (float)_time;
        const float walkSpeed = 4.4f;
        float walkCycle = Animate && IsWalking ? MathF.Sin(t * walkSpeed) : 0f;
        float stepBob = Animate && IsWalking ? -MathF.Abs(MathF.Cos(t * walkSpeed)) * 0.45f : MathF.Sin(t * 2.2f) * 0.2f;

        float autoYawOffset = Animate && !_isDragging ? MathF.Sin(t * 0.55f) * 0.16f : 0f;
        float headYaw = Animate ? MathF.Sin(t * 1.1f) * 0.20f : 0f;
        float headPitch = Animate ? MathF.Sin(t * 0.8f + 0.8f) * 0.06f : 0f;

        float armSwing = Animate
            ? (IsWalking ? walkCycle * 0.58f : MathF.Sin(t * 2.0f) * 0.07f)
            : 0f;
        float legSwing = Animate && IsWalking ? walkCycle * 0.56f : 0f;
        float armOutRoll = 0.015f;

        var camMat = Matrix4x4.CreateRotationY((float)(_yaw + autoYawOffset))
                     * Matrix4x4.CreateRotationX((float)_pitch);

        var drawCalls = new List<QuadDrawCall>(72);

        // Exact Minecraft player vertical coordinates (total height 32 units: -16..+16)
        float neckY = -8.0f + stepBob;

        // 1. Torso (8 x 12 x 4), center at (0, neckY + 6, 0)
        var torsoMat = Matrix4x4.CreateTranslation(0, neckY + 6.0f, 0);
        EmitMinecraftBox(drawCalls, 8, 12, 4, 16, 16, torsoMat, camMat, cx, baseCenterY, scale);
        if (isModern64)
            EmitMinecraftBox(drawCalls, 8.45f, 12.45f, 4.45f, 16, 32, torsoMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 2. Head (8 x 8 x 8), pivots cleanly at neck (0, neckY, 0)
        var headMat = Matrix4x4.CreateTranslation(0, -4.0f, 0)
                      * Matrix4x4.CreateRotationX(headPitch)
                      * Matrix4x4.CreateRotationY(headYaw)
                      * Matrix4x4.CreateTranslation(0, neckY, 0);
        EmitMinecraftBox(drawCalls, 8, 8, 8, 0, 0, headMat, camMat, cx, baseCenterY, scale);
        EmitMinecraftBox(drawCalls, 8.75f, 8.75f, 8.75f, 32, 0, headMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 3. Right Arm (-X side): shoulder joint tucked cleanly against torso
        var rArmX = -(3.95f + armW * 0.5f);
        var rArmMat = Matrix4x4.CreateTranslation(0, 4.0f, 0)
                      * Matrix4x4.CreateRotationZ(armOutRoll)
                      * Matrix4x4.CreateRotationX(armSwing)
                      * Matrix4x4.CreateTranslation(rArmX, neckY + 2.0f, 0);
        EmitMinecraftBox(drawCalls, armW, 12, 4, 40, 16, rArmMat, camMat, cx, baseCenterY, scale);
        if (isModern64)
            EmitMinecraftBox(drawCalls, armW + 0.45f, 12.45f, 4.45f, 40, 32, rArmMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 4. Left Arm (+X side): swings opposite to Right Arm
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

        // 5. Right Leg (-X side): hip joint at (-2, neckY + 12, 0)
        var rLegMat = Matrix4x4.CreateTranslation(0, 6.0f, 0)
                      * Matrix4x4.CreateRotationX(-legSwing)
                      * Matrix4x4.CreateTranslation(-2.0f, neckY + 12.0f, 0);
        EmitMinecraftBox(drawCalls, 4, 12, 4, 0, 16, rLegMat, camMat, cx, baseCenterY, scale);
        if (isModern64)
            EmitMinecraftBox(drawCalls, 4.4f, 12.4f, 4.4f, 0, 32, rLegMat, camMat, cx, baseCenterY, scale, isOverlay: true);

        // 6. Left Leg (+X side): swings opposite to Right Leg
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

        drawCalls.Sort((a, b) => a.Depth.CompareTo(b.Depth));

        foreach (var q in drawCalls)
        {
            var bmp = _shadedBitmaps[q.ShadeIndex];
            DrawTexturedParallelogram(context, bmp, q);
        }

        // Crisp Minecraft floating nameplate above head
        if (ShowNameTag && !string.IsNullOrWhiteSpace(PlayerName))
        {
            var ft = new FormattedText(
                PlayerName,
                CultureInfo.CurrentCulture,
                FlowDirection.LeftToRight,
                new Typeface("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.Bold),
                13,
                Brushes.White);

            var tagW = ft.Width + 18;
            var tagH = ft.Height + 6;
            var tagRect = new Rect(cx - tagW / 2.0, 2, tagW, tagH);

            context.FillRectangle(new SolidColorBrush(Color.Parse("#D8090D18")), tagRect, 6f);
            context.DrawText(ft, new Point(tagRect.X + 9, tagRect.Y + 3));
        }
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

            var e1 = v10 - v00;
            var e2 = v01 - v00;
            var normal = Vector3.Cross(e1, e2);
            if (normal.Z >= 0) return;

            var nUnit = Vector3.Normalize(-normal);
            var ndl = Math.Clamp(Vector3.Dot(nUnit, LightDir), -1f, 1f);
            // Map ndl (+1 brightest .. -1 darkest) onto 0 .. 4 shade index
            var normalizedDark = 1.0 - ((ndl + 1.0) * 0.5);
            int shadeIdx = Math.Clamp((int)Math.Round(normalizedDark * (ShadeFactors.Length - 1)), 0, ShadeFactors.Length - 1);

            var avgZ = (v00.Z + v10.Z + v01.Z + v11.Z) * 0.25 + (isOverlay ? 0.35 : 0.0);

            Point Proj(Vector3 v) => new(cx + v.X * scale, cy + v.Y * scale);
            output.Add(new QuadDrawCall(Proj(v00), Proj(v10), Proj(v01), srcRect, avgZ, shadeIdx, mirrorU));
        }

        AddFace(flt, frt, flb, frb, new Rect(uvX + td, uvY + td, tw, th));
        AddFace(brt, blt, brb, blb, new Rect(uvX + td + tw + td, uvY + td, tw, th));
        AddFace(blt, flt, blb, flb, new Rect(uvX, uvY + td, td, th));
        AddFace(frt, brt, frb, brb, new Rect(uvX + td + tw, uvY + td, td, th));
        AddFace(blt, brt, flt, frt, new Rect(uvX + td, uvY, tw, td));
        AddFace(flb, frb, blb, brb, new Rect(uvX + td + tw, uvY, tw, td));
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

        // Symmetric 4-edge 1.2% subpixel bleed eliminates hairline seams between cube faces
        var ox = p00.X - (ux + vx) * 0.012;
        var oy = p00.Y - (uy + vy) * 0.012;
        var m = new Matrix(ux * 1.024, uy * 1.024, vx * 1.024, vy * 1.024, ox, oy);

        using (context.PushTransform(m))
        {
            context.DrawImage(bitmap, q.SrcRect, new Rect(0, 0, 1, 1));
        }
    }
}
