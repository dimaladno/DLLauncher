using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using DLLauncher.Models;
using DLLauncher.Services;
using DLLauncher.Services.Interfaces;

namespace DLLauncher.Controls;

/// <summary>
/// 100% zero-image procedural 4-season atmospheric renderer.
/// Generates animated 4-node mesh gradients, aurora borealis ribbons, summer sunbeams/heat haze,
/// 6-pointed crystal snowflakes, curved sakura petals, and 5-lobed autumn leaves purely in code at 60 FPS.
/// </summary>
public sealed class ParticleBackgroundControl : Control
{
    private const double CrossfadeDurationSeconds = 1.25;

    public static readonly StyledProperty<ThemeType> SeasonalThemeProperty =
        AvaloniaProperty.Register<ParticleBackgroundControl, ThemeType>(nameof(SeasonalTheme), ThemeType.Winter);

    public static readonly StyledProperty<bool> AnimationsEnabledProperty =
        AvaloniaProperty.Register<ParticleBackgroundControl, bool>(nameof(AnimationsEnabled), true);

    public static readonly StyledProperty<bool> LowGpuModeProperty =
        AvaloniaProperty.Register<ParticleBackgroundControl, bool>(nameof(LowGpuMode), false);

    public static readonly StyledProperty<int> TargetFpsProperty =
        AvaloniaProperty.Register<ParticleBackgroundControl, int>(nameof(TargetFps), 60);

    public ThemeType SeasonalTheme
    {
        get => GetValue(SeasonalThemeProperty);
        set => SetValue(SeasonalThemeProperty, value);
    }

    public bool AnimationsEnabled
    {
        get => GetValue(AnimationsEnabledProperty);
        set => SetValue(AnimationsEnabledProperty, value);
    }

    public bool LowGpuMode
    {
        get => GetValue(LowGpuModeProperty);
        set => SetValue(LowGpuModeProperty, value);
    }

    public int TargetFps
    {
        get => GetValue(TargetFpsProperty);
        set => SetValue(TargetFpsProperty, value);
    }

    private sealed class Particle
    {
        public double X;
        public double Y;
        public double Vx;
        public double Vy;
        public double OffsetVx;
        public double OffsetVy;
        public double Depth = 1.0;
        public double Size;
        public double Alpha;
        public double Phase;
        public double Rotation;
        public double RotationSpeed;
        public bool UseSecondaryColor;
    }

    // Reusable procedural StreamGeometries (zero allocations per frame)
    private static readonly StreamGeometry SakuraPetalGeometry = CreateSakuraPetalGeometry();
    private static readonly StreamGeometry AutumnLeafGeometry = CreateAutumnLeafGeometry();
    private static readonly Lazy<Bitmap?> HeroBackdropBitmap = new(LoadHeroBackdropBitmap);

    private static Bitmap? LoadHeroBackdropBitmap()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://DLLauncher/Assets/hero-backdrop.jpg"));
            return new Bitmap(stream);
        }
        catch
        {
            return null;
        }
    }

    private readonly Random _rng = new(4207);
    private readonly DispatcherTimer _timer;
    private readonly List<Particle> _currentParticles = [];
    private readonly List<Particle> _previousParticles = [];

    private ThemePalette _currentPalette;
    private ThemePalette _previousPalette;
    private ThemeType _previousTheme = ThemeType.Winter;
    private double _crossfadeProgress = 1.0;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private double _elapsedTime;

    // Interactive mouse parallax + cursor repulsion state
    private double _targetMouseNormX;
    private double _targetMouseNormY;
    private double _smoothMouseX;
    private double _smoothMouseY;
    private Point _mousePos;
    private bool _hasPointer;

    // Adaptive Low-End FPS scaling
    private double _emaFrameMs = 16.7;
    private int _slowStreak;
    private int _fastStreak;
    private double _adaptiveParticleScale = 1.0;
    private bool _adaptiveEffectsDisabled;

    private IThemeService? _themeService;

    static ParticleBackgroundControl()
    {
        SeasonalThemeProperty.Changed.AddClassHandler<ParticleBackgroundControl>((c, _) => c.OnThemeChanged());
        AnimationsEnabledProperty.Changed.AddClassHandler<ParticleBackgroundControl>((c, _) => c.UpdateTimerState());
        LowGpuModeProperty.Changed.AddClassHandler<ParticleBackgroundControl>((c, _) => c.UpdateTimerState());
        TargetFpsProperty.Changed.AddClassHandler<ParticleBackgroundControl>((c, _) => c.UpdateTimerState());
    }

    public ParticleBackgroundControl()
    {
        IsHitTestVisible = false;
        _currentPalette = FallbackPalette(ThemeType.Winter);
        _previousPalette = _currentPalette;
        SeedParticles(_currentParticles, ThemeType.Winter);

        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1000.0 / 60.0)
        };
        _timer.Tick += OnTick;
    }

    public void UpdatePointerPosition(Point position, Size viewport)
    {
        if (viewport.Width <= 1 || viewport.Height <= 1) return;
        _mousePos = position;
        _targetMouseNormX = Math.Clamp((position.X / viewport.Width - 0.5) * 2.0, -1.0, 1.0);
        _targetMouseNormY = Math.Clamp((position.Y / viewport.Height - 0.5) * 2.0, -1.0, 1.0);
        _hasPointer = true;
    }

    public void ClearPointerPosition()
    {
        _hasPointer = false;
        _targetMouseNormX = 0;
        _targetMouseNormY = 0;
    }

    public void AttachThemeService(IThemeService themeService)
    {
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnExternalThemeChanged;

        _themeService = themeService;
        _themeService.ThemeChanged += OnExternalThemeChanged;
        _currentPalette = themeService.CurrentPalette;
        _previousPalette = _currentPalette;
        SeedParticles(_currentParticles, _currentPalette.Theme);
        InvalidateVisual();
    }

    private void OnExternalThemeChanged(object? sender, ThemePalette palette)
    {
        Dispatcher.UIThread.Post(() => ApplyPaletteTransition(palette));
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTickUtc = DateTime.UtcNow;
        PerformanceGovernor.StateChanged += OnGovernorStateChanged;
        if (_themeService is not null)
        {
            _themeService.ThemeChanged -= OnExternalThemeChanged;
            _themeService.ThemeChanged += OnExternalThemeChanged;
        }
        UpdateTimerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        PerformanceGovernor.StateChanged -= OnGovernorStateChanged;
        if (_themeService is not null)
            _themeService.ThemeChanged -= OnExternalThemeChanged;
        _timer.Stop();
    }

    private void OnGovernorStateChanged() => Dispatcher.UIThread.Post(UpdateTimerState);

    private void OnThemeChanged()
    {
        var nextPalette = _themeService is not null && _themeService.CurrentPalette.Theme == ThemeService.NormalizeTheme(SeasonalTheme)
            ? _themeService.CurrentPalette
            : (_themeService?.GetPalette(SeasonalTheme) ?? FallbackPalette(SeasonalTheme));
        ApplyPaletteTransition(nextPalette);
    }

    private void ApplyPaletteTransition(ThemePalette nextPalette)
    {
        _previousPalette = LerpPalette(_previousPalette, _currentPalette, _crossfadeProgress);
        _previousTheme = _currentPalette.Theme;
        _currentPalette = nextPalette;

        _previousParticles.Clear();
        _previousParticles.AddRange(_currentParticles);
        SeedParticles(_currentParticles, nextPalette.Theme);

        _crossfadeProgress = (!AnimationsEnabled || LowGpuMode) ? 1.0 : 0.0;
        _lastTickUtc = DateTime.UtcNow;
        UpdateTimerState();
        InvalidateVisual();
    }

    private void UpdateTimerState()
    {
        if (PerformanceGovernor.IsSuspended)
        {
            _timer.Stop();
            return;
        }

        var baseFps = Math.Clamp(TargetFps, 15, 60);
        var fps = PerformanceGovernor.IsBackgroundThrottled ? Math.Min(baseFps, 10) : baseFps;
        _timer.Interval = TimeSpan.FromMilliseconds(1000.0 / fps);

        if (LowGpuMode)
        {
            _adaptiveParticleScale = 0.0;
            _adaptiveEffectsDisabled = true;
        }
        else if (_adaptiveParticleScale <= 0.01)
        {
            _adaptiveParticleScale = 1.0;
            _adaptiveEffectsDisabled = false;
        }

        var effTheme = ThemeService.NormalizeTheme(SeasonalTheme);
        var hasAnimatedParticles = IsParticleTheme(effTheme);
        var shouldAnimate = AnimationsEnabled && !LowGpuMode && hasAnimatedParticles;
        if (shouldAnimate || _crossfadeProgress < 1.0)
        {
            if (!_timer.IsEnabled)
            {
                _lastTickUtc = DateTime.UtcNow;
                _timer.Start();
            }
        }
        else
        {
            _timer.Stop();
            InvalidateVisual();
        }
    }

    private static bool IsParticleTheme(ThemeType theme) =>
        ThemeService.NormalizeTheme(theme) != ThemeType.MinimalOled;

    private void OnTick(object? sender, EventArgs e)
    {
        if (PerformanceGovernor.IsSuspended)
        {
            _timer.Stop();
            return;
        }

        var now = DateTime.UtcNow;
        var rawElapsedMs = (now - _lastTickUtc).TotalMilliseconds;
        var dt = Math.Clamp(rawElapsedMs / 1000.0, 0.001, 0.1);
        var speedScale = Math.Clamp(_currentPalette.AnimationSpeed, 0.4, 1.6);
        _lastTickUtc = now;
        _elapsedTime += dt * speedScale;

        // Dynamic FPS & particle scaling on weak GPUs
        var targetMs = _timer.Interval.TotalMilliseconds;
        _emaFrameMs = _emaFrameMs * 0.85 + Math.Min(rawElapsedMs, 250.0) * 0.15;
        if (!PerformanceGovernor.IsBackgroundThrottled && !LowGpuMode && AnimationsEnabled)
        {
            if (_emaFrameMs > targetMs * 1.48)
            {
                _slowStreak++;
                _fastStreak = 0;
                if (_slowStreak >= 18)
                {
                    _slowStreak = 0;
                    _adaptiveEffectsDisabled = true;
                    _adaptiveParticleScale = _adaptiveParticleScale > 0.7 ? 0.65
                        : _adaptiveParticleScale > 0.4 ? 0.35
                        : 0.0;
                }
            }
            else if (_emaFrameMs < targetMs * 1.18)
            {
                _fastStreak++;
                _slowStreak = 0;
                if (_fastStreak >= 180)
                {
                    _fastStreak = 0;
                    if (_adaptiveParticleScale < 1.0)
                        _adaptiveParticleScale = Math.Min(1.0, _adaptiveParticleScale + 0.35);
                    if (_adaptiveParticleScale >= 0.99)
                        _adaptiveEffectsDisabled = false;
                }
            }
        }

        if (_crossfadeProgress < 1.0)
        {
            _crossfadeProgress = Math.Min(1.0, _crossfadeProgress + dt / CrossfadeDurationSeconds);
            if (_crossfadeProgress >= 1.0)
                _previousParticles.Clear();
        }

        if (AnimationsEnabled && !LowGpuMode && !_adaptiveEffectsDisabled)
        {
            var lerp = Math.Min(1.0, dt * 5.5);
            _smoothMouseX += (_targetMouseNormX - _smoothMouseX) * lerp;
            _smoothMouseY += (_targetMouseNormY - _smoothMouseY) * lerp;
        }
        else
        {
            _smoothMouseX = 0;
            _smoothMouseY = 0;
        }

        if (AnimationsEnabled && !LowGpuMode && SeasonalTheme != ThemeType.MinimalOled)
        {
            StepParticles(_currentParticles, SeasonalTheme, dt);
            if (_previousParticles.Count > 0)
                StepParticles(_previousParticles, _previousTheme, dt);
        }
        else if (_crossfadeProgress >= 1.0)
        {
            _timer.Stop();
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var t = SmoothStep(_crossfadeProgress);
        var activePalette = LerpPalette(_previousPalette, _currentPalette, t);
        var liveMotion = AnimationsEnabled && !LowGpuMode && !_adaptiveEffectsDisabled;
        var px = liveMotion ? -_smoothMouseX * 26.0 : 0.0;
        var py = liveMotion ? -_smoothMouseY * 18.0 : 0.0;

        // 1. Multi-stop procedural base canvas gradient
        var midColor = LerpColor(activePalette.BgTop, activePalette.BgBottom, 0.5);
        var bgBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(activePalette.BgTop, 0.0),
                new GradientStop(midColor, 0.52),
                new GradientStop(activePalette.BgBottom, 1.0)
            ]
        };
        context.FillRectangle(bgBrush, new Rect(bounds.Size));

        var normTheme = ThemeService.NormalizeTheme(_currentPalette.Theme);
        var isLight = _currentPalette.IsLight || normTheme == ThemeType.Light;

        // 1.5 Cinematic Voxel Valley Atmospheric Backdrop (rich theme-tinted depth, disabled on Low-End)
        if (!LowGpuMode && HeroBackdropBitmap.Value is { } heroBmp)
        {
            var imgAspect = heroBmp.PixelSize.Width / (double)heroBmp.PixelSize.Height;
            var viewAspect = bounds.Width / bounds.Height;
            double drawW, drawH;
            if (viewAspect > imgAspect)
            {
                drawW = bounds.Width * 1.06;
                drawH = drawW / imgAspect;
            }
            else
            {
                drawH = bounds.Height * 1.06;
                drawW = drawH * imgAspect;
            }
            var drawX = (bounds.Width - drawW) * 0.5 + px * 0.28;
            var drawY = (bounds.Height - drawH) * 0.5 + py * 0.22;
            var imgOpacity = isLight ? 0.16 : 0.62;
            using (context.PushOpacity(imgOpacity))
            {
                context.DrawImage(heroBmp, new Rect(drawX, drawY, drawW, drawH));
            }

            // Theme-matched cinematic color grading over voxel valley
            var gradedMid = LerpColor(activePalette.BgTop, activePalette.NebulaPrimary, isLight ? 0.08 : 0.28);
            var glazeTop = Color.FromArgb(isLight ? (byte)204 : (byte)132, activePalette.BgTop.R, activePalette.BgTop.G, activePalette.BgTop.B);
            var glazeMid = Color.FromArgb(isLight ? (byte)166 : (byte)76, gradedMid.R, gradedMid.G, gradedMid.B);
            var glazeBot = Color.FromArgb(isLight ? (byte)224 : (byte)196, activePalette.BgBottom.R, activePalette.BgBottom.G, activePalette.BgBottom.B);
            var glaze = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.22, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(glazeTop, 0.0),
                    new GradientStop(glazeMid, 0.44),
                    new GradientStop(glazeBot, 1.0)
                ]
            };
            context.FillRectangle(glaze, new Rect(bounds.Size));
        }

        // 2. Lush Volumetric Light Plumes (gives every one of the 16 themes unmistakable cinematic vibe)
        var phase = liveMotion ? _elapsedTime : 0.0;
        var orbAlpha = isLight ? (byte)54 : (byte)96;

        DrawMeshOrb(context, bounds, 0.16 + Math.Sin(phase * 0.11) * 0.03, 0.16 + Math.Cos(phase * 0.09) * 0.025, 0.60, activePalette.NebulaPrimary, orbAlpha, px * 0.30, py * 0.28);
        DrawMeshOrb(context, bounds, 0.84 + Math.Cos(phase * 0.09) * 0.03, 0.78 + Math.Sin(phase * 0.11) * 0.025, 0.62, activePalette.NebulaSecondary, (byte)(orbAlpha * 0.88), -px * 0.24, -py * 0.22);
        DrawMeshOrb(context, bounds, 0.74 + Math.Sin(phase * 0.08) * 0.025, 0.24 + Math.Cos(phase * 0.08) * 0.02, 0.46, activePalette.AccentSecondary, (byte)(orbAlpha * 0.62), px * 0.18, py * 0.18);

        // 3. Signature Per-Theme Atmospheric Effects (Aurora ribbons, Cyber grid, God-rays, Caustics, Moon halo, Bokeh)
        if (t < 1.0)
            DrawSeasonalAtmosphere(context, bounds, ThemeService.NormalizeTheme(_previousTheme), _previousPalette, phase, 1.0 - t, px, py);
        DrawSeasonalAtmosphere(context, bounds, normTheme, activePalette, phase, t, px, py);

        // 4. Layered Depth Particles with Glow Halos (disabled in Low-End mode)
        if (_previousParticles.Count > 0 && t < 1.0 && IsParticleTheme(_previousTheme))
            DrawParticles(context, bounds, _previousParticles, ThemeService.NormalizeTheme(_previousTheme), _previousPalette, 1.0 - t);

        if (IsParticleTheme(normTheme))
            DrawParticles(context, bounds, _currentParticles, normTheme, _currentPalette, t);

        // 5. Subtle Cinematic Edge Vignette (frames focus cleanly on hero & 3D character)
        if (!isLight)
        {
            var vignette = new RadialGradientBrush
            {
                Center = new RelativePoint(0.50, 0.48, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.50, 0.48, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.76, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.76, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(0, 0, 0, 0), 0.56),
                    new GradientStop(Color.FromArgb(72, 2, 4, 10), 1.0)
                ]
            };
            context.FillRectangle(vignette, new Rect(bounds.Size));
        }
    }

    private static void DrawMeshOrb(
        DrawingContext context, Rect bounds, double cxNorm, double cyNorm, double radiusNorm,
        Color color, byte centerAlpha, double shiftX, double shiftY)
    {
        var cx = bounds.Width * cxNorm + shiftX;
        var cy = bounds.Height * cyNorm + shiftY;
        var radius = Math.Max(bounds.Width, bounds.Height) * radiusNorm;

        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(centerAlpha, color.R, color.G, color.B), 0.0),
                new GradientStop(Color.FromArgb((byte)(centerAlpha * 0.38), color.R, color.G, color.B), 0.48),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0)
            ]
        };

        context.DrawEllipse(brush, null, new Point(cx, cy), radius, radius);
    }

    private static void DrawSeasonalAtmosphere(
        DrawingContext context, Rect bounds, ThemeType theme, ThemePalette palette, double time, double opacity, double px, double py)
    {
        if (opacity <= 0.02 || theme == ThemeType.MinimalOled) return;

        switch (theme)
        {
            case ThemeType.Midnight:
            {
                // Deep Space Indigo-Cyan Nebula Band + Occasional Shooting Star
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.56 + Math.Sin(time * 0.11) * 0.04, 0.24,
                    0.58, 0.24,
                    Color.FromRgb(59, 130, 246), (byte)Math.Clamp(64.0 * opacity, 0, 96), px * 0.28, py * 0.20);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.26 + Math.Cos(time * 0.09) * 0.03, 0.78,
                    0.46, 0.22,
                    Color.FromRgb(20, 184, 166), (byte)Math.Clamp(52.0 * opacity, 0, 78), -px * 0.22, -py * 0.18);

                // Subtle periodic meteor streak across upper sky (every 8 seconds)
                var meteorCycle = (time * 0.14) % 1.0;
                if (meteorCycle < 0.22)
                {
                    var mt = meteorCycle / 0.22;
                    var mAlpha = (byte)Math.Clamp(Math.Sin(mt * Math.PI) * 175.0 * opacity, 0, 185);
                    if (mAlpha > 8)
                    {
                        var sx = bounds.Width * (0.28 + mt * 0.44);
                        var sy = bounds.Height * (0.08 + mt * 0.24);
                        var tail = new Point(sx - 92, sy - 42);
                        var head = new Point(sx, sy);
                        var mBrush = new LinearGradientBrush
                        {
                            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                            GradientStops =
                            [
                                new GradientStop(Color.FromArgb(0, 147, 197, 253), 0.0),
                                new GradientStop(Color.FromArgb((byte)(mAlpha * 0.55), 96, 165, 250), 0.65),
                                new GradientStop(Color.FromArgb(mAlpha, 248, 250, 252), 1.0)
                            ]
                        };
                        context.DrawLine(new Pen(mBrush, 1.8), tail, head);
                    }
                }
                break;
            }

            case ThemeType.Nord:
            {
                // Crisp Arctic Frost Halo & Polar Horizon Glow
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.34 + Math.Sin(time * 0.14) * 0.04, 0.16,
                    0.60, 0.24,
                    Color.FromRgb(136, 192, 208), (byte)Math.Clamp(62.0 * opacity, 0, 88), px * 0.24, py * 0.18);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.78, 0.68,
                    0.48, 0.28,
                    Color.FromRgb(94, 129, 172), (byte)Math.Clamp(48.0 * opacity, 0, 74), -px * 0.18, -py * 0.15);
                break;
            }

            case ThemeType.Dracula:
            {
                // Gothic Amethyst Moon Halo + Crimson-Violet Twilight Plume
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.82 + Math.Sin(time * 0.10) * 0.02, 0.18,
                    0.34, 0.34,
                    Color.FromRgb(192, 132, 252), (byte)Math.Clamp(74.0 * opacity, 0, 108), px * 0.25, py * 0.20);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.22 + Math.Cos(time * 0.12) * 0.03, 0.72,
                    0.54, 0.28,
                    Color.FromRgb(236, 72, 153), (byte)Math.Clamp(56.0 * opacity, 0, 82), -px * 0.20, -py * 0.18);
                break;
            }

            case ThemeType.Catppuccin:
            {
                // Warm Lofi Mocha Twilight (Lavender + Peach Velvet Clouds)
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.28 + Math.Sin(time * 0.11) * 0.03, 0.20,
                    0.56, 0.30,
                    Color.FromRgb(203, 166, 247), (byte)Math.Clamp(66.0 * opacity, 0, 96), px * 0.22, py * 0.18);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.78 + Math.Cos(time * 0.10) * 0.03, 0.72,
                    0.52, 0.28,
                    Color.FromRgb(250, 179, 135), (byte)Math.Clamp(52.0 * opacity, 0, 78), -px * 0.18, -py * 0.15);
                break;
            }

            case ThemeType.TokyoNight:
            {
                // Neon Metropolis Dual Wash (Electric Blue Left + Neon Magenta Right)
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.20 + Math.Sin(time * 0.14) * 0.03, 0.28,
                    0.54, 0.36,
                    Color.FromRgb(122, 162, 247), (byte)Math.Clamp(72.0 * opacity, 0, 105), px * 0.28, py * 0.20);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.82 + Math.Cos(time * 0.13) * 0.03, 0.30,
                    0.52, 0.34,
                    Color.FromRgb(187, 154, 247), (byte)Math.Clamp(68.0 * opacity, 0, 98), -px * 0.24, py * 0.18);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.54, 0.86,
                    0.66, 0.20,
                    Color.FromRgb(125, 207, 255), (byte)Math.Clamp(44.0 * opacity, 0, 68), px * 0.15, -py * 0.15);
                break;
            }

            case ThemeType.Light:
            {
                // Airy VisionOS Daylight Watercolor Orbs
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.78 + Math.Sin(time * 0.10) * 0.03, 0.16,
                    0.48, 0.32,
                    Color.FromRgb(56, 189, 248), (byte)Math.Clamp(48.0 * opacity, 0, 68), px * 0.22, py * 0.18);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.20 + Math.Cos(time * 0.09) * 0.03, 0.80,
                    0.46, 0.28,
                    Color.FromRgb(129, 140, 248), (byte)Math.Clamp(40.0 * opacity, 0, 60), -px * 0.18, -py * 0.14);
                break;
            }

            case ThemeType.Summer:
            {
                // Lush Angled Golden Sunbeams (God-Rays) + Warm Solar Bloom
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.88, 0.08,
                    0.46, 0.38,
                    Color.FromRgb(253, 224, 71), (byte)Math.Clamp(72.0 * opacity, 0, 102), px * 0.30, py * 0.24);
                var origin = new Point(bounds.Width * 0.92 + px * 0.5, -bounds.Height * 0.10 + py * 0.5);
                for (int r = 0; r < 6; r++)
                {
                    double pulse = 0.58 + 0.42 * Math.Sin(time * 0.65 + r * 1.15);
                    byte rayAlpha = (byte)Math.Clamp(opacity * pulse * 52.0, 0, 82);
                    if (rayAlpha < 2) continue;

                    double angleA = 1.98 + r * 0.13 + Math.Sin(time * 0.22 + r) * 0.018;
                    double angleB = angleA + 0.085;
                    double len = Math.Max(bounds.Width, bounds.Height) * 1.65;

                    var outerGeo = new StreamGeometry();
                    using (var gc = outerGeo.Open())
                    {
                        gc.BeginFigure(origin, true);
                        gc.LineTo(new Point(origin.X + Math.Cos(angleA - 0.025) * len, origin.Y + Math.Sin(angleA - 0.025) * len));
                        gc.LineTo(new Point(origin.X + Math.Cos(angleB + 0.025) * len, origin.Y + Math.Sin(angleB + 0.025) * len));
                        gc.EndFigure(true);
                    }
                    var coreGeo = new StreamGeometry();
                    using (var gc = coreGeo.Open())
                    {
                        gc.BeginFigure(origin, true);
                        gc.LineTo(new Point(origin.X + Math.Cos(angleA) * len, origin.Y + Math.Sin(angleA) * len));
                        gc.LineTo(new Point(origin.X + Math.Cos(angleB) * len, origin.Y + Math.Sin(angleB) * len));
                        gc.EndFigure(true);
                    }

                    var outerBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.42), 254, 240, 138), 0.0),
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.16), 251, 191, 36), 0.55),
                            new GradientStop(Color.FromArgb(0, 251, 191, 36), 1.0)
                        ]
                    };
                    var coreBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.64), 254, 240, 138), 0.0),
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.25), 251, 191, 36), 0.55),
                            new GradientStop(Color.FromArgb(0, 251, 191, 36), 1.0)
                        ]
                    };
                    context.DrawGeometry(outerBrush, null, outerGeo);
                    context.DrawGeometry(coreBrush, null, coreGeo);
                }
                break;
            }

            case ThemeType.Autumn:
            {
                // Warm Copper Sunset Horizon Glow
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.55 + Math.Sin(time * 0.12) * 0.04, 0.72,
                    0.74, 0.30,
                    Color.FromRgb(234, 88, 12), (byte)Math.Clamp(72.0 * opacity, 0, 102), px * 0.20, py * 0.15);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.82, 0.20,
                    0.46, 0.28,
                    Color.FromRgb(251, 146, 60), (byte)Math.Clamp(54.0 * opacity, 0, 82), -px * 0.18, py * 0.14);
                break;
            }

            case ThemeType.Aurora:
            {
                // True Sweeping Northern Lights Ribbons (Emerald -> Cyan -> Indigo)
                DrawAuroraRibbon(context, bounds, 0.18, 0.11, time * 0.35, 0.0, Color.FromRgb(52, 211, 153), Color.FromRgb(45, 212, 191), opacity * 0.92, px * 0.28, py * 0.20);
                DrawAuroraRibbon(context, bounds, 0.28, 0.09, time * 0.28, 1.9, Color.FromRgb(34, 211, 238), Color.FromRgb(129, 140, 248), opacity * 0.78, -px * 0.22, py * 0.16);
                DrawAuroraRibbon(context, bounds, 0.12, 0.07, time * 0.22, 3.8, Color.FromRgb(167, 139, 250), Color.FromRgb(52, 211, 153), opacity * 0.62, px * 0.18, py * 0.12);
                break;
            }

            case ThemeType.Winter:
            case ThemeType.Christmas:
            {
                // Crisp Polar Aurora Ribbons + Warm Hearth Glow for Christmas
                DrawAuroraRibbon(
                    context, bounds, 0.16, 0.09, time * 0.26, 0.6,
                    theme == ThemeType.Christmas ? Color.FromRgb(16, 185, 129) : Color.FromRgb(56, 189, 248),
                    theme == ThemeType.Christmas ? Color.FromRgb(251, 191, 36) : Color.FromRgb(125, 211, 252),
                    opacity * 0.80, px * 0.25, py * 0.18);

                if (theme == ThemeType.Christmas)
                {
                    DrawVolumetricEllipticalPlume(
                        context, bounds,
                        0.24, 0.88,
                        0.58, 0.28,
                        Color.FromRgb(245, 158, 11), (byte)Math.Clamp(68.0 * opacity, 0, 96), px * 0.16, -py * 0.14);
                }
                else
                {
                    DrawVolumetricEllipticalPlume(
                        context, bounds,
                        0.72 + Math.Cos(time * 0.14) * 0.04, 0.24,
                        0.56, 0.26,
                        Color.FromRgb(14, 165, 233), (byte)Math.Clamp(62.0 * opacity, 0, 88), -px * 0.20, py * 0.15);
                }
                break;
            }

            case ThemeType.Golden:
            {
                // Luxury Champagne Gold Diagonal Sheen + Royal Amber Horizon
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.76 + Math.Sin(time * 0.12) * 0.03, 0.18,
                    0.56, 0.34,
                    Color.FromRgb(251, 191, 36), (byte)Math.Clamp(72.0 * opacity, 0, 102), px * 0.24, py * 0.18);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.22, 0.84,
                    0.54, 0.28,
                    Color.FromRgb(217, 119, 6), (byte)Math.Clamp(60.0 * opacity, 0, 86), -px * 0.18, -py * 0.16);
                break;
            }

            case ThemeType.Ocean:
            {
                // Animated Underwater Sun Caustic Rays Streaming Through Deep Water
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.46 + Math.Sin(time * 0.20) * 0.05, 0.04,
                    0.66, 0.28,
                    Color.FromRgb(56, 189, 248), (byte)Math.Clamp(76.0 * opacity, 0, 108), px * 0.26, py * 0.16);

                for (int r = 0; r < 5; r++)
                {
                    var sway = Math.Sin(time * 0.55 + r * 1.4) * 0.04;
                    var topX = bounds.Width * (0.14 + r * 0.19 + sway) + px * 0.3;
                    var spread = bounds.Width * 0.095;
                    var rayAlpha = (byte)Math.Clamp((0.55 + 0.45 * Math.Sin(time * 0.7 + r)) * 42.0 * opacity, 0, 62);
                    if (rayAlpha < 3) continue;

                    var outerGeo = new StreamGeometry();
                    using (var gc = outerGeo.Open())
                    {
                        gc.BeginFigure(new Point(topX - spread * 0.55, -10), true);
                        gc.LineTo(new Point(topX + spread * 0.55, -10));
                        gc.LineTo(new Point(topX + spread * 1.65 + 45, bounds.Height * 0.84));
                        gc.LineTo(new Point(topX - spread * 0.95 + 45, bounds.Height * 0.84));
                        gc.EndFigure(true);
                    }
                    var coreGeo = new StreamGeometry();
                    using (var gc = coreGeo.Open())
                    {
                        gc.BeginFigure(new Point(topX - spread * 0.25, -10), true);
                        gc.LineTo(new Point(topX + spread * 0.25, -10));
                        gc.LineTo(new Point(topX + spread * 1.05 + 45, bounds.Height * 0.80));
                        gc.LineTo(new Point(topX - spread * 0.35 + 45, bounds.Height * 0.80));
                        gc.EndFigure(true);
                    }
                    var outerBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.40), 125, 211, 252), 0.0),
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.16), 34, 211, 238), 0.55),
                            new GradientStop(Color.FromArgb(0, 6, 182, 212), 1.0)
                        ]
                    };
                    var coreBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.58), 186, 230, 253), 0.0),
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.22), 56, 189, 248), 0.55),
                            new GradientStop(Color.FromArgb(0, 6, 182, 212), 1.0)
                        ]
                    };
                    context.DrawGeometry(outerBrush, null, outerGeo);
                    context.DrawGeometry(coreBrush, null, coreGeo);
                }
                break;
            }

            case ThemeType.Forest:
            {
                // Emerald Canopy God-Rays + Bioluminescent Forest Mist
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.26 + Math.Sin(time * 0.14) * 0.03, 0.18,
                    0.56, 0.34,
                    Color.FromRgb(16, 185, 129), (byte)Math.Clamp(72.0 * opacity, 0, 102), px * 0.22, py * 0.16);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.78, 0.72,
                    0.50, 0.30,
                    Color.FromRgb(52, 211, 153), (byte)Math.Clamp(56.0 * opacity, 0, 82), -px * 0.18, -py * 0.16);

                var origin = new Point(bounds.Width * 0.16 + px * 0.35, -bounds.Height * 0.08);
                for (int r = 0; r < 4; r++)
                {
                    var pulse = 0.55 + 0.45 * Math.Sin(time * 0.5 + r * 1.3);
                    var rayA = (byte)Math.Clamp(pulse * 38.0 * opacity, 0, 56);
                    if (rayA < 3) continue;
                    double angleA = 0.52 + r * 0.17;
                    double angleB = angleA + 0.085;
                    double len = Math.Max(bounds.Width, bounds.Height) * 1.35;

                    var outerGeo = new StreamGeometry();
                    using (var gc = outerGeo.Open())
                    {
                        gc.BeginFigure(origin, true);
                        gc.LineTo(new Point(origin.X + Math.Cos(angleA - 0.03) * len, origin.Y + Math.Sin(angleA - 0.03) * len));
                        gc.LineTo(new Point(origin.X + Math.Cos(angleB + 0.03) * len, origin.Y + Math.Sin(angleB + 0.03) * len));
                        gc.EndFigure(true);
                    }
                    var coreGeo = new StreamGeometry();
                    using (var gc = coreGeo.Open())
                    {
                        gc.BeginFigure(origin, true);
                        gc.LineTo(new Point(origin.X + Math.Cos(angleA) * len, origin.Y + Math.Sin(angleA) * len));
                        gc.LineTo(new Point(origin.X + Math.Cos(angleB) * len, origin.Y + Math.Sin(angleB) * len));
                        gc.EndFigure(true);
                    }
                    var outerBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb((byte)(rayA * 0.42), 167, 243, 208), 0.0),
                            new GradientStop(Color.FromArgb((byte)(rayA * 0.16), 52, 211, 153), 0.55),
                            new GradientStop(Color.FromArgb(0, 16, 185, 129), 1.0)
                        ]
                    };
                    var coreBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb((byte)(rayA * 0.62), 209, 250, 229), 0.0),
                            new GradientStop(Color.FromArgb((byte)(rayA * 0.24), 52, 211, 153), 0.55),
                            new GradientStop(Color.FromArgb(0, 16, 185, 129), 1.0)
                        ]
                    };
                    context.DrawGeometry(outerBrush, null, outerGeo);
                    context.DrawGeometry(coreBrush, null, coreGeo);
                }
                break;
            }

            case ThemeType.Sakura:
            {
                // Vibrant Rose-Plum Blossom Twilight Glow + Warm Magenta Horizon Bloom
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.74 + Math.Sin(time * 0.15) * 0.035, 0.22,
                    0.58, 0.36,
                    Color.FromRgb(244, 114, 182), (byte)Math.Clamp(78.0 * opacity, 0, 112), px * 0.26, py * 0.18);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.24 + Math.Cos(time * 0.12) * 0.03, 0.78,
                    0.56, 0.30,
                    Color.FromRgb(192, 132, 252), (byte)Math.Clamp(60.0 * opacity, 0, 88), -px * 0.22, -py * 0.16);
                break;
            }

            case ThemeType.CyberNight:
            {
                // Synthwave Neon Horizon Bloom + Subtle Perspective Cyber Grid
                var horizonY = bounds.Height * 0.68;
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.50, 0.68,
                    0.78, 0.22,
                    Color.FromRgb(99, 102, 241), (byte)Math.Clamp(82.0 * opacity, 0, 116), px * 0.20, py * 0.10);
                DrawVolumetricEllipticalPlume(
                    context, bounds,
                    0.76, 0.30,
                    0.46, 0.28,
                    Color.FromRgb(6, 182, 212), (byte)Math.Clamp(66.0 * opacity, 0, 96), -px * 0.24, py * 0.15);

                // Clean perspective neon grid fading gently below horizon
                var vpX = bounds.Width * 0.50 + px * 0.45;
                var gridMaxA = Math.Clamp(44.0 * opacity, 0, 56);
                if (gridMaxA >= 4)
                {
                    var scroll = (time * 0.28) % 1.0;
                    for (int row = 0; row < 7; row++)
                    {
                        var prog = (row + scroll) / 7.0;
                        var y = horizonY + Math.Pow(prog, 1.85) * (bounds.Height - horizonY + 12);
                        var lineA = (byte)Math.Clamp(Math.Sin(prog * Math.PI) * gridMaxA, 0, 54);
                        if (lineA < 3) continue;
                        context.DrawLine(
                            new Pen(new SolidColorBrush(Color.FromArgb(lineA, 129, 140, 248)), 1.0),
                            new Point(0, y),
                            new Point(bounds.Width, y));
                    }

                    var rayBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb(0, 6, 182, 212), 0.0),
                            new GradientStop(Color.FromArgb((byte)(gridMaxA * 0.72), 6, 182, 212), 0.45),
                            new GradientStop(Color.FromArgb((byte)(gridMaxA * 0.25), 99, 102, 241), 1.0)
                        ]
                    };
                    var rayPen = new Pen(rayBrush, 1.0);
                    for (int col = -6; col <= 6; col++)
                    {
                        var topX = vpX + col * (bounds.Width * 0.06);
                        var botX = vpX + col * (bounds.Width * 0.22);
                        context.DrawLine(rayPen, new Point(topX, horizonY), new Point(botX, bounds.Height + 10));
                    }
                }
                break;
            }
        }
    }

    private static void DrawAuroraRibbon(
        DrawingContext context, Rect bounds, double yNorm, double heightNorm, double phase, double offset,
        Color colorStart, Color colorEnd, double opacity, double shiftX, double shiftY)
    {
        var a = (byte)Math.Clamp(opacity * 76.0, 0, 108);
        if (a < 4) return;

        // Zero-hard-edge volumetric Northern Lights curtain composed of overlapping feathered luminous plumes
        var baseY = bounds.Height * yNorm + shiftY;
        var bandH = bounds.Height * (heightNorm * 1.45);
        const int segments = 7;

        for (int i = 0; i < segments; i++)
        {
            var frac = i / (double)(segments - 1);
            var edgeFade = Math.Sin(frac * Math.PI);
            var segAlpha = (byte)Math.Clamp(a * (0.35 + 0.65 * edgeFade), 0, 105);
            if (segAlpha < 4) continue;

            var cx = bounds.Width * (0.08 + frac * 0.84) + shiftX + Math.Sin(phase * 0.7 + offset + i) * 26;
            var cy = baseY + Math.Sin(phase + offset + frac * 4.2) * 34 + (frac - 0.5) * 18;
            var rx = bounds.Width * (0.20 + 0.06 * Math.Sin(phase * 0.5 + i));
            var ry = bandH * (0.72 + 0.38 * Math.Cos(phase * 0.8 + offset + i * 1.1));
            var col = LerpColor(colorStart, colorEnd, frac);

            var plume = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.42, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(segAlpha, col.R, col.G, col.B), 0.0),
                    new GradientStop(Color.FromArgb((byte)(segAlpha * 0.44), col.R, col.G, col.B), 0.48),
                    new GradientStop(Color.FromArgb(0, col.R, col.G, col.B), 1.0)
                ]
            };
            context.DrawEllipse(plume, null, new Point(cx, cy), rx, ry);
        }
    }

    private static void DrawVolumetricEllipticalPlume(
        DrawingContext context, Rect bounds,
        double cxNorm, double cyNorm, double rxNorm, double ryNorm,
        Color color, byte centerAlpha, double shiftX, double shiftY)
    {
        if (centerAlpha < 2) return;
        var cx = bounds.Width * cxNorm + shiftX;
        var cy = bounds.Height * cyNorm + shiftY;
        var rx = bounds.Width * rxNorm;
        var ry = bounds.Height * ryNorm;

        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(centerAlpha, color.R, color.G, color.B), 0.0),
                new GradientStop(Color.FromArgb((byte)(centerAlpha * 0.42), color.R, color.G, color.B), 0.46),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0)
            ]
        };

        context.DrawEllipse(brush, null, new Point(cx, cy), rx, ry);
    }

    private void DrawParticles(
        DrawingContext context,
        Rect bounds,
        List<Particle> particles,
        ThemeType theme,
        ThemePalette palette,
        double layerOpacity)
    {
        if (layerOpacity <= 0.01 || _adaptiveParticleScale <= 0.01) return;

        var liveMotion = AnimationsEnabled && !LowGpuMode && !_adaptiveEffectsDisabled;
        var activeCount = Math.Clamp((int)Math.Ceiling(particles.Count * _adaptiveParticleScale), 0, particles.Count);

        for (var idx = 0; idx < activeCount; idx++)
        {
            var p = particles[idx];
            var parallaxX = liveMotion ? _smoothMouseX * 26.0 * p.Depth : 0.0;
            var parallaxY = liveMotion ? _smoothMouseY * 18.0 * p.Depth : 0.0;
            var x = p.X * bounds.Width + parallaxX;
            var y = p.Y * bounds.Height + parallaxY;
            var baseColor = p.UseSecondaryColor ? palette.ParticleSecondary : palette.ParticlePrimary;

            var norm = ThemeService.NormalizeTheme(theme);
            var twinkle = norm is ThemeType.Midnight or ThemeType.Nord or ThemeType.Dracula or ThemeType.Forest or ThemeType.Summer or ThemeType.Golden or ThemeType.Aurora
                ? 0.48 + 0.52 * Math.Sin(_elapsedTime * 2.2 + p.Phase)
                : 0.72 + 0.28 * Math.Sin(_elapsedTime * 1.4 + p.Phase);

            var alpha = (byte)Math.Clamp(p.Alpha * twinkle * layerOpacity * 255.0, 0, 255);
            if (alpha < 4) continue;

            var col = Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B);
            var brush = new SolidColorBrush(col);

            switch (norm)
            {
                case ThemeType.Winter:
                case ThemeType.Christmas:
                {
                    if (norm == ThemeType.Christmas && p.UseSecondaryColor)
                    {
                        // Warm glowing holiday fairy lights with soft halo
                        var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.26), baseColor.R, baseColor.G, baseColor.B));
                        context.DrawEllipse(halo, null, new Point(x, y), p.Size * 3.4, p.Size * 3.4);
                        context.DrawEllipse(brush, null, new Point(x, y), p.Size * 1.15, p.Size * 1.15);
                    }
                    else if (p.Size >= 2.2)
                    {
                        var r = p.Size * 1.95;
                        var pen = new Pen(brush, 1.15);
                        for (int k = 0; k < 3; k++)
                        {
                            double a = p.Rotation + k * (Math.PI / 3.0);
                            double dx = Math.Cos(a) * r;
                            double dy = Math.Sin(a) * r;
                            context.DrawLine(pen, new Point(x - dx, y - dy), new Point(x + dx, y + dy));
                        }
                    }
                    else
                    {
                        var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.22), baseColor.R, baseColor.G, baseColor.B));
                        context.DrawEllipse(halo, null, new Point(x, y), p.Size * 2.2, p.Size * 2.2);
                        context.DrawEllipse(brush, null, new Point(x, y), p.Size * 0.9, p.Size * 0.9);
                    }
                    break;
                }

                case ThemeType.Sakura:
                {
                    if (idx % 5 == 0)
                    {
                        // Soft dreamy rose bokeh lights behind petals
                        var bokeh = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.24), baseColor.R, baseColor.G, baseColor.B));
                        context.DrawEllipse(bokeh, null, new Point(x, y), p.Size * 4.2, p.Size * 4.2);
                    }
                    else
                    {
                        double squashY = Math.Max(0.32, Math.Abs(Math.Cos(p.Rotation * 0.7 + p.Phase)));
                        double scale = p.Size * 1.55;
                        var mat = Matrix.CreateScale(scale, scale * squashY)
                                  * Matrix.CreateRotation(p.Rotation)
                                  * Matrix.CreateTranslation(x, y);
                        using (context.PushTransform(mat))
                            context.DrawGeometry(brush, null, SakuraPetalGeometry);
                    }
                    break;
                }

                case ThemeType.Autumn:
                {
                    double squashY = Math.Max(0.36, Math.Abs(Math.Cos(p.Rotation * 0.65 + p.Phase)));
                    double scale = p.Size * 1.48;
                    var mat = Matrix.CreateScale(scale, scale * squashY)
                              * Matrix.CreateRotation(p.Rotation)
                              * Matrix.CreateTranslation(x, y);
                    using (context.PushTransform(mat))
                        context.DrawGeometry(brush, null, AutumnLeafGeometry);
                    break;
                }

                case ThemeType.Ocean:
                {
                    // Translucent rising ocean bubbles with crisp white specular glint
                    var r = p.Size * 1.85;
                    var fill = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.16), baseColor.R, baseColor.G, baseColor.B));
                    var rim = new Pen(new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.72), baseColor.R, baseColor.G, baseColor.B)), 1.0);
                    context.DrawEllipse(fill, rim, new Point(x, y), r, r);
                    var glint = new SolidColorBrush(Color.FromArgb((byte)Math.Min(255, alpha * 0.9), 255, 255, 255));
                    context.DrawEllipse(glint, null, new Point(x - r * 0.34, y - r * 0.34), Math.Max(0.8, r * 0.24), Math.Max(0.8, r * 0.24));
                    break;
                }

                case ThemeType.TokyoNight:
                case ThemeType.Catppuccin:
                case ThemeType.Light:
                {
                    // Soft atmospheric bokeh orbs (night city / cozy lofi / daylight glass)
                    var r = p.Size * (norm == ThemeType.Light ? 3.8 : 3.2);
                    var bokehFill = new SolidColorBrush(Color.FromArgb((byte)(alpha * (norm == ThemeType.Light ? 0.22 : 0.26)), baseColor.R, baseColor.G, baseColor.B));
                    var bokehRim = new Pen(new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.36), baseColor.R, baseColor.G, baseColor.B)), 0.9);
                    context.DrawEllipse(bokehFill, bokehRim, new Point(x, y), r, r);
                    if (norm != ThemeType.Light)
                        context.DrawEllipse(brush, null, new Point(x, y), p.Size * 0.75, p.Size * 0.75);
                    break;
                }

                case ThemeType.Midnight:
                case ThemeType.Nord:
                case ThemeType.Aurora:
                case ThemeType.Dracula:
                {
                    // Twinkling starfield with soft glow + 4-point star sparkles on larger stars
                    var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.28), baseColor.R, baseColor.G, baseColor.B));
                    context.DrawEllipse(halo, null, new Point(x, y), p.Size * 2.8, p.Size * 2.8);
                    context.DrawEllipse(brush, null, new Point(x, y), p.Size * 0.95, p.Size * 0.95);
                    if (p.Size >= 1.9)
                    {
                        var sp = p.Size * 3.1;
                        var spPen = new Pen(new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.65), baseColor.R, baseColor.G, baseColor.B)), 0.9);
                        context.DrawLine(spPen, new Point(x - sp, y), new Point(x + sp, y));
                        context.DrawLine(spPen, new Point(x, y - sp), new Point(x, y + sp));
                    }
                    break;
                }

                case ThemeType.CyberNight:
                {
                    // Vertical glowing cyber neon data sparks
                    var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.28), baseColor.R, baseColor.G, baseColor.B));
                    context.DrawEllipse(halo, null, new Point(x, y), p.Size * 2.8, p.Size * 3.8);
                    context.FillRectangle(brush, new Rect(x - p.Size * 0.55, y - p.Size * 1.6, p.Size * 1.1, p.Size * 3.2));
                    break;
                }

                default:
                {
                    // Forest fireflies, Summer golden dust, Golden champagne sparks (luminous core + warm halo)
                    var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha * 0.30), baseColor.R, baseColor.G, baseColor.B));
                    context.DrawEllipse(halo, null, new Point(x, y), p.Size * 3.4, p.Size * 3.4);
                    context.DrawEllipse(brush, null, new Point(x, y), p.Size * 1.05, p.Size * 1.05);
                    break;
                }
            }
        }
    }

    private void SeedParticles(List<Particle> list, ThemeType theme)
    {
        list.Clear();
        var norm = ThemeService.NormalizeTheme(theme);
        var count = norm switch
        {
            ThemeType.MinimalOled => 0,
            ThemeType.Light => 16,
            ThemeType.Winter or ThemeType.Christmas => 34,
            ThemeType.Midnight => 32,
            ThemeType.Forest => 30,
            ThemeType.Sakura or ThemeType.Aurora or ThemeType.CyberNight or ThemeType.TokyoNight or ThemeType.Ocean or ThemeType.Golden => 28,
            _ => 24
        };

        for (var i = 0; i < count; i++)
        {
            var p = new Particle
            {
                X = _rng.NextDouble(),
                Y = _rng.NextDouble(),
                Depth = 0.45 + _rng.NextDouble() * 0.75,
                Phase = _rng.NextDouble() * Math.PI * 2,
                Rotation = _rng.NextDouble() * Math.PI * 2,
                UseSecondaryColor = _rng.NextDouble() > 0.54
            };

            switch (norm)
            {
                case ThemeType.Winter:
                case ThemeType.Christmas:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.008;
                    p.Vy = 0.012 + _rng.NextDouble() * 0.020;
                    p.Size = 1.3 + _rng.NextDouble() * 1.7;
                    p.Alpha = 0.36 + _rng.NextDouble() * 0.40;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 0.55;
                    break;

                case ThemeType.Autumn:
                    p.Vx = 0.010 + _rng.NextDouble() * 0.015;
                    p.Vy = 0.013 + _rng.NextDouble() * 0.020;
                    p.Size = 1.6 + _rng.NextDouble() * 1.3;
                    p.Alpha = 0.42 + _rng.NextDouble() * 0.36;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 1.25;
                    break;

                case ThemeType.Sakura:
                    p.Vx = 0.009 + _rng.NextDouble() * 0.013;
                    p.Vy = 0.011 + _rng.NextDouble() * 0.018;
                    p.Size = 1.5 + _rng.NextDouble() * 1.4;
                    p.Alpha = 0.44 + _rng.NextDouble() * 0.36;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 1.15;
                    break;

                case ThemeType.Ocean:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.005;
                    p.Vy = -0.012 - _rng.NextDouble() * 0.018;
                    p.Size = 1.4 + _rng.NextDouble() * 1.9;
                    p.Alpha = 0.34 + _rng.NextDouble() * 0.36;
                    break;

                case ThemeType.TokyoNight:
                case ThemeType.Catppuccin:
                case ThemeType.Light:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.004;
                    p.Vy = -0.004 - _rng.NextDouble() * 0.007;
                    p.Size = 1.6 + _rng.NextDouble() * 2.2;
                    p.Alpha = norm == ThemeType.Light ? (0.34 + _rng.NextDouble() * 0.28) : (0.38 + _rng.NextDouble() * 0.36);
                    break;

                case ThemeType.CyberNight:
                    p.Vx = 0;
                    p.Vy = -0.014 - _rng.NextDouble() * 0.022;
                    p.Size = 1.3 + _rng.NextDouble() * 1.3;
                    p.Alpha = 0.42 + _rng.NextDouble() * 0.40;
                    break;

                default:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.005;
                    p.Vy = -0.004 - _rng.NextDouble() * 0.010;
                    p.Size = 1.1 + _rng.NextDouble() * 1.6;
                    p.Alpha = 0.38 + _rng.NextDouble() * 0.42;
                    break;
            }

            list.Add(p);
        }
    }

    private void StepParticles(List<Particle> list, ThemeType theme, double dt)
    {
        var w = Bounds.Width > 10 ? Bounds.Width : 1080.0;
        var h = Bounds.Height > 10 ? Bounds.Height : 680.0;
        const double repelRadius = 135.0;
        var damp = Math.Pow(0.06, dt);

        var norm = ThemeService.NormalizeTheme(theme);
        foreach (var p in list)
        {
            var sway = norm is ThemeType.Winter or ThemeType.Christmas or ThemeType.Autumn or ThemeType.Sakura
                ? Math.Sin(_elapsedTime * 1.4 + p.Phase) * 0.011
                : 0.0;

            if (_hasPointer)
            {
                var px = p.X * w + _smoothMouseX * 26.0 * p.Depth;
                var py = p.Y * h + _smoothMouseY * 18.0 * p.Depth;
                var dx = px - _mousePos.X;
                var dy = py - _mousePos.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq > 0.5 && distSq < repelRadius * repelRadius)
                {
                    var dist = Math.Sqrt(distSq);
                    var nx = dx / dist;
                    var ny = dy / dist;
                    var force = (1.0 - dist / repelRadius) * 210.0 * dt * p.Depth;
                    p.OffsetVx += (nx - ny * 0.25) * force;
                    p.OffsetVy += (ny + nx * 0.25) * force;
                }
            }

            p.OffsetVx = Math.Clamp(p.OffsetVx * damp, -320.0, 320.0);
            p.OffsetVy = Math.Clamp(p.OffsetVy * damp, -320.0, 320.0);

            p.X += (p.Vx + sway) * dt + (p.OffsetVx * dt) / w;
            p.Y += p.Vy * dt + (p.OffsetVy * dt) / h;
            p.Rotation += p.RotationSpeed * dt;

            if (p.X < -0.05) p.X = 1.05;
            else if (p.X > 1.05) p.X = -0.05;

            if (p.Y < -0.05) p.Y = 1.05;
            else if (p.Y > 1.05) p.Y = -0.05;
        }
    }

    private static StreamGeometry CreateSakuraPetalGeometry()
    {
        var g = new StreamGeometry();
        using var c = g.Open();
        c.BeginFigure(new Point(0, -3.5), true);
        c.QuadraticBezierTo(new Point(3.4, -1.0), new Point(2.2, 3.0));
        c.QuadraticBezierTo(new Point(0, 1.8), new Point(-2.2, 3.0));
        c.QuadraticBezierTo(new Point(-3.4, -1.0), new Point(0, -3.5));
        c.EndFigure(true);
        return g;
    }

    private static StreamGeometry CreateAutumnLeafGeometry()
    {
        var g = new StreamGeometry();
        using var c = g.Open();
        c.BeginFigure(new Point(0, -4.4), true);
        c.LineTo(new Point(1.6, -2.0));
        c.LineTo(new Point(4.2, -2.2));
        c.LineTo(new Point(2.4, 0.4));
        c.LineTo(new Point(3.6, 2.8));
        c.LineTo(new Point(0.7, 2.2));
        c.LineTo(new Point(0.3, 4.6));
        c.LineTo(new Point(-0.3, 4.6));
        c.LineTo(new Point(-0.7, 2.2));
        c.LineTo(new Point(-3.6, 2.8));
        c.LineTo(new Point(-2.4, 0.4));
        c.LineTo(new Point(-4.2, -2.2));
        c.LineTo(new Point(-1.6, -2.0));
        c.EndFigure(true);
        return g;
    }

    private static double SmoothStep(double x)
    {
        x = Math.Clamp(x, 0, 1);
        return x * x * (3 - 2 * x);
    }

    private static Color LerpColor(Color a, Color b, double t) => Color.FromArgb(
        (byte)(a.A + (b.A - a.A) * t),
        (byte)(a.R + (b.R - a.R) * t),
        (byte)(a.G + (b.G - a.G) * t),
        (byte)(a.B + (b.B - a.B) * t));

    private static ThemePalette LerpPalette(ThemePalette a, ThemePalette b, double t) => new(
        b.Theme,
        b.DisplayNameRu,
        b.DisplayNameEn,
        LerpColor(a.BgTop, b.BgTop, t),
        LerpColor(a.BgBottom, b.BgBottom, t),
        LerpColor(a.NebulaPrimary, b.NebulaPrimary, t),
        LerpColor(a.NebulaSecondary, b.NebulaSecondary, t),
        LerpColor(a.CardColor, b.CardColor, t),
        LerpColor(a.AccentPrimary, b.AccentPrimary, t),
        LerpColor(a.AccentSecondary, b.AccentSecondary, t),
        LerpColor(a.ParticlePrimary, b.ParticlePrimary, t),
        LerpColor(a.ParticleSecondary, b.ParticleSecondary, t),
        null);

    private static ThemePalette FallbackPalette(ThemeType theme) => new(
        theme, "Midnight • Классика DL✦", "Midnight DL✦",
        Color.Parse("#0B0E14"), Color.Parse("#11151F"),
        Color.Parse("#3B82F6"), Color.Parse("#1D4ED8"),
        Color.Parse("#11151F"), Color.Parse("#2563EB"), Color.Parse("#60A5FA"),
        Color.Parse("#93C5FD"), Color.Parse("#3B82F6"),
        null);
}
