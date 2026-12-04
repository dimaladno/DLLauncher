using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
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
        _themeService = themeService;
        _currentPalette = themeService.GetPalette(SeasonalTheme);
        _previousPalette = _currentPalette;
        SeedParticles(_currentParticles, SeasonalTheme);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _lastTickUtc = DateTime.UtcNow;
        PerformanceGovernor.StateChanged += OnGovernorStateChanged;
        UpdateTimerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        PerformanceGovernor.StateChanged -= OnGovernorStateChanged;
        _timer.Stop();
    }

    private void OnGovernorStateChanged() => Dispatcher.UIThread.Post(UpdateTimerState);

    private void OnThemeChanged()
    {
        var nextPalette = _themeService?.GetPalette(SeasonalTheme) ?? FallbackPalette(SeasonalTheme);
        _previousPalette = LerpPalette(_previousPalette, _currentPalette, _crossfadeProgress);
        _previousTheme = _currentPalette.Theme;
        _currentPalette = nextPalette;

        _previousParticles.Clear();
        _previousParticles.AddRange(_currentParticles);
        SeedParticles(_currentParticles, SeasonalTheme);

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

        var shouldAnimate = AnimationsEnabled && !LowGpuMode && SeasonalTheme != ThemeType.MinimalOled;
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
        _lastTickUtc = now;
        _elapsedTime += dt;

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

        // 2. Animated 4-node procedural Mesh Gradient blobs (pure vector math, 0 images!)
        var phase = liveMotion ? _elapsedTime : 0.0;
        DrawMeshOrb(context, bounds, 0.16 + Math.Sin(phase * 0.24) * 0.07, 0.18 + Math.Cos(phase * 0.19) * 0.06, 0.52, activePalette.NebulaPrimary, 78, px, py);
        DrawMeshOrb(context, bounds, 0.84 + Math.Cos(phase * 0.21) * 0.08, 0.78 + Math.Sin(phase * 0.27) * 0.06, 0.56, activePalette.NebulaSecondary, 66, -px * 0.8, -py * 0.8);
        DrawMeshOrb(context, bounds, 0.78 + Math.Sin(phase * 0.31) * 0.06, 0.16 + Math.Cos(phase * 0.22) * 0.05, 0.38, activePalette.AccentPrimary, 54, px * 0.6, py * 0.6);
        DrawMeshOrb(context, bounds, 0.22 + Math.Cos(phase * 0.17) * 0.07, 0.84 + Math.Sin(phase * 0.23) * 0.05, 0.42, activePalette.AccentSecondary, 44, -px * 0.5, -py * 0.5);

        // 3. Procedural seasonal atmospheric lighting layers
        if (t < 1.0)
            DrawSeasonalAtmosphere(context, bounds, _previousTheme, _previousPalette, phase, 1.0 - t, px, py);
        DrawSeasonalAtmosphere(context, bounds, SeasonalTheme, activePalette, phase, t, px, py);

        // 4. Outgoing & incoming procedural particles
        if (_previousParticles.Count > 0 && t < 1.0)
            DrawParticles(context, bounds, _previousParticles, _previousTheme, _previousPalette, 1.0 - t);

        if (SeasonalTheme != ThemeType.MinimalOled)
            DrawParticles(context, bounds, _currentParticles, SeasonalTheme, _currentPalette, t);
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
            case ThemeType.Summer:
            {
                // Procedural angled golden sunbeams (god-rays) + subtle heat haze glow
                var origin = new Point(bounds.Width * 0.92 + px * 0.5, -bounds.Height * 0.12 + py * 0.5);
                for (int r = 0; r < 5; r++)
                {
                    double pulse = 0.55 + 0.45 * Math.Sin(time * 0.65 + r * 1.15);
                    byte rayAlpha = (byte)Math.Clamp(opacity * pulse * 30.0, 0, 55);
                    if (rayAlpha < 2) continue;

                    double angleA = 2.02 + r * 0.14 + Math.Sin(time * 0.22 + r) * 0.018;
                    double angleB = angleA + 0.075;
                    double len = Math.Max(bounds.Width, bounds.Height) * 1.65;

                    var rayGeo = new StreamGeometry();
                    using (var gc = rayGeo.Open())
                    {
                        gc.BeginFigure(origin, true);
                        gc.LineTo(new Point(origin.X + Math.Cos(angleA) * len, origin.Y + Math.Sin(angleA) * len));
                        gc.LineTo(new Point(origin.X + Math.Cos(angleB) * len, origin.Y + Math.Sin(angleB) * len));
                        gc.EndFigure(true);
                    }

                    var rayBrush = new LinearGradientBrush
                    {
                        StartPoint = new RelativePoint(1, 0, RelativeUnit.Relative),
                        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                        GradientStops =
                        [
                            new GradientStop(Color.FromArgb(rayAlpha, 254, 240, 138), 0.0),
                            new GradientStop(Color.FromArgb((byte)(rayAlpha * 0.4), 251, 191, 36), 0.55),
                            new GradientStop(Color.FromArgb(0, 251, 191, 36), 1.0)
                        ]
                    };
                    context.DrawGeometry(rayBrush, null, rayGeo);
                }
                break;
            }

            case ThemeType.Winter:
            case ThemeType.Space:
            {
                // Drifting cold Aurora Borealis wave ribbon across the upper sky
                var auroraBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 0.35, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Color.FromArgb(0, palette.NebulaPrimary.R, palette.NebulaPrimary.G, palette.NebulaPrimary.B), 0.0),
                        new GradientStop(Color.FromArgb((byte)(42 * opacity), palette.NebulaPrimary.R, palette.NebulaPrimary.G, palette.NebulaPrimary.B), 0.32),
                        new GradientStop(Color.FromArgb((byte)(34 * opacity), 52, 211, 153), 0.62),
                        new GradientStop(Color.FromArgb(0, palette.NebulaSecondary.R, palette.NebulaSecondary.G, palette.NebulaSecondary.B), 1.0)
                    ]
                };

                var waveY = bounds.Height * (0.14 + Math.Sin(time * 0.35) * 0.025) + py * 0.35;
                var band = new StreamGeometry();
                using (var gc = band.Open())
                {
                    gc.BeginFigure(new Point(0, waveY), true);
                    for (int i = 1; i <= 8; i++)
                    {
                        double x = bounds.Width * (i / 8.0);
                        double y = waveY + Math.Sin(time * 0.55 + i * 0.9) * 32.0;
                        gc.LineTo(new Point(x, y));
                    }
                    gc.LineTo(new Point(bounds.Width, waveY + 140));
                    gc.LineTo(new Point(0, waveY + 140));
                    gc.EndFigure(true);
                }
                context.DrawGeometry(auroraBrush, null, band);
                break;
            }
        }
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

            var twinkle = theme is ThemeType.Space or ThemeType.DeepDark or ThemeType.Summer
                ? 0.55 + 0.45 * Math.Sin(_elapsedTime * 2.1 + p.Phase)
                : 0.78 + 0.22 * Math.Sin(_elapsedTime * 1.4 + p.Phase);

            var alpha = (byte)Math.Clamp(p.Alpha * twinkle * layerOpacity * 255.0, 0, 255);
            if (alpha < 4) continue;

            var col = Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B);
            var brush = new SolidColorBrush(col);

            switch (theme)
            {
                case ThemeType.Winter:
                {
                    // Pure procedural 6-pointed geometric crystal snowflake + soft frost halo
                    var r = p.Size * 1.85;
                    var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha / 4), baseColor.R, baseColor.G, baseColor.B));
                    context.DrawEllipse(halo, null, new Point(x, y), r * 1.35, r * 1.35);

                    if (p.Size >= 2.2)
                    {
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
                        context.DrawEllipse(brush, null, new Point(x, y), p.Size * 0.9, p.Size * 0.9);
                    }
                    break;
                }

                case ThemeType.Spring:
                {
                    // Procedural sakura petal with 3D wind tumble squash
                    double squashY = Math.Max(0.32, Math.Abs(Math.Cos(p.Rotation * 0.7 + p.Phase)));
                    double scale = p.Size * 1.45;
                    var mat = Matrix.CreateScale(scale, scale * squashY)
                              * Matrix.CreateRotation(p.Rotation)
                              * Matrix.CreateTranslation(x, y);
                    using (context.PushTransform(mat))
                    {
                        context.DrawGeometry(brush, null, SakuraPetalGeometry);
                    }
                    break;
                }

                case ThemeType.Autumn:
                {
                    // Procedural 5-lobed golden/crimson autumn leaf tumbling in breeze
                    double squashY = Math.Max(0.38, Math.Abs(Math.Cos(p.Rotation * 0.65 + p.Phase)));
                    double scale = p.Size * 1.35;
                    var mat = Matrix.CreateScale(scale, scale * squashY)
                              * Matrix.CreateRotation(p.Rotation)
                              * Matrix.CreateTranslation(x, y);
                    using (context.PushTransform(mat))
                    {
                        context.DrawGeometry(brush, null, AutumnLeafGeometry);
                    }
                    break;
                }

                case ThemeType.Summer:
                case ThemeType.Campfire:
                case ThemeType.Nether:
                case ThemeType.LushCaves:
                {
                    var glow = new SolidColorBrush(Color.FromArgb((byte)(alpha / 3), baseColor.R, baseColor.G, baseColor.B));
                    context.DrawEllipse(glow, null, new Point(x, y), p.Size * 2.8, p.Size * 2.8);
                    context.DrawEllipse(brush, null, new Point(x, y), p.Size, p.Size);
                    break;
                }

                default:
                {
                    context.DrawEllipse(brush, null, new Point(x, y), p.Size, p.Size);
                    if (p.Size > 1.7)
                    {
                        var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha / 4), baseColor.R, baseColor.G, baseColor.B));
                        context.DrawEllipse(halo, null, new Point(x, y), p.Size * 2.8, p.Size * 2.8);
                    }
                    break;
                }
            }
        }
    }

    private void SeedParticles(List<Particle> list, ThemeType theme)
    {
        list.Clear();
        var count = theme switch
        {
            ThemeType.Winter => 72,
            ThemeType.Space or ThemeType.EndCity => 68,
            ThemeType.Autumn => 34,
            ThemeType.Spring => 42,
            ThemeType.Summer or ThemeType.Campfire => 48,
            ThemeType.Nether or ThemeType.LushCaves => 48,
            ThemeType.DeepDark or ThemeType.Emerald => 46,
            ThemeType.MinimalOled => 0,
            _ => 48
        };

        for (var i = 0; i < count; i++)
        {
            var p = new Particle
            {
                X = _rng.NextDouble(),
                Y = _rng.NextDouble(),
                Depth = 0.60 + _rng.NextDouble() * 0.75,
                Phase = _rng.NextDouble() * Math.PI * 2,
                Rotation = _rng.NextDouble() * Math.PI * 2,
                UseSecondaryColor = _rng.NextDouble() > 0.60
            };

            switch (theme)
            {
                case ThemeType.Winter:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.016;
                    p.Vy = 0.026 + _rng.NextDouble() * 0.048;
                    p.Size = 1.5 + _rng.NextDouble() * 2.3;
                    p.Alpha = 0.45 + _rng.NextDouble() * 0.48;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 1.1;
                    break;

                case ThemeType.Autumn:
                    p.Vx = 0.018 + _rng.NextDouble() * 0.026;
                    p.Vy = 0.032 + _rng.NextDouble() * 0.046;
                    p.Size = 1.8 + _rng.NextDouble() * 1.5;
                    p.Alpha = 0.52 + _rng.NextDouble() * 0.42;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 2.6;
                    break;

                case ThemeType.Spring:
                    p.Vx = 0.014 + _rng.NextDouble() * 0.022;
                    p.Vy = 0.020 + _rng.NextDouble() * 0.032;
                    p.Size = 1.6 + _rng.NextDouble() * 1.4;
                    p.Alpha = 0.48 + _rng.NextDouble() * 0.45;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 2.2;
                    break;

                case ThemeType.Space:
                case ThemeType.EndCity:
                case ThemeType.DeepDark:
                case ThemeType.Emerald:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.004;
                    p.Vy = -0.003 - _rng.NextDouble() * 0.008;
                    p.Size = 0.8 + _rng.NextDouble() * 1.8;
                    p.Alpha = 0.28 + _rng.NextDouble() * 0.65;
                    break;

                default:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.014;
                    p.Vy = -0.016 - _rng.NextDouble() * 0.028;
                    p.Size = 1.4 + _rng.NextDouble() * 2.3;
                    p.Alpha = 0.38 + _rng.NextDouble() * 0.55;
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

        foreach (var p in list)
        {
            var sway = theme is ThemeType.Winter or ThemeType.Autumn or ThemeType.Spring
                ? Math.Sin(_elapsedTime * 1.5 + p.Phase) * 0.014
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
        theme, "Зима • Снежная тайга", "Winter Taiga",
        Color.Parse("#081326"), Color.Parse("#132844"),
        Color.Parse("#38E1FF"), Color.Parse("#60A5FA"),
        Color.Parse("#0F1A2D"), Color.Parse("#38BDF8"), Color.Parse("#A5F3FC"),
        Color.Parse("#FFFFFF"), Color.Parse("#7DD3FC"),
        null);
}
