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
/// Atmospheric seasonal Minecraft biome wallpaper + procedural particle renderer.
/// Supports smooth 2.5s crossfade between embedded Minecraft biome wallpapers (Winter Taiga Photo #5,
/// Cosmic Night End, Cherry Grove Spring, Golden Taiga Autumn, Sunset Coast Summer, Crimson Nether, Deep Dark, OLED Minimal),
/// pixel-style snowfall / petals / leaves / embers, FPS capping, and static low-GPU mode.
/// </summary>
public sealed class ParticleBackgroundControl : Control
{
    private const double CrossfadeDurationSeconds = 2.5;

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

    private static readonly Dictionary<string, Bitmap> WallpaperCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Queue<string> WallpaperLruOrder = new();
    private static readonly object WallpaperLock = new();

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

    private void OnGovernorStateChanged()
    {
        Dispatcher.UIThread.Post(UpdateTimerState);
    }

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

        // Dynamic FPS & particle density throttling when frame time degrades on low-end GPUs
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

        // 1. Base gradient backdrop
        var bgBrush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(activePalette.BgTop, 0.0),
                new GradientStop(activePalette.BgBottom, 1.0)
            ]
        };
        context.FillRectangle(bgBrush, new Rect(bounds.Size));

        // 2. Living Minecraft Biome Wallpaper (Ken Burns slow zoom/drift + Mouse Parallax + 2.5s crossfade)
        var kbScale = liveMotion ? 1.055 + 0.035 * Math.Sin(_elapsedTime * 0.16) : 1.0;
        var kbPanX = liveMotion ? Math.Sin(_elapsedTime * 0.11) * 16.0 : 0.0;
        var kbPanY = liveMotion ? Math.Cos(_elapsedTime * 0.09) * 11.0 : 0.0;
        var bgParallaxX = liveMotion ? -_smoothMouseX * 16.0 : 0.0;
        var bgParallaxY = liveMotion ? -_smoothMouseY * 11.0 : 0.0;

        if (t < 1.0)
        {
            var prevBmp = LoadWallpaper(_previousPalette.WallpaperUri);
            if (prevBmp is not null)
                DrawCoverImage(context, prevBmp, bounds, 1.0 - t, kbScale, kbPanX + bgParallaxX, kbPanY + bgParallaxY);
        }

        var currBmp = LoadWallpaper(_currentPalette.WallpaperUri);
        if (currBmp is not null)
            DrawCoverImage(context, currBmp, bounds, t, kbScale, kbPanX + bgParallaxX, kbPanY + bgParallaxY);

        // 3. Balanced readability vignette over biome scenes (lets the scenic world shine clearly!)
        if (currBmp is not null || (t < 1.0 && LoadWallpaper(_previousPalette.WallpaperUri) is not null))
        {
            var scrimBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(92, activePalette.BgTop.R, activePalette.BgTop.G, activePalette.BgTop.B), 0.0),
                    new GradientStop(Color.FromArgb(78, activePalette.BgBottom.R, activePalette.BgBottom.G, activePalette.BgBottom.B), 0.5),
                    new GradientStop(Color.FromArgb(165, activePalette.BgTop.R, activePalette.BgTop.G, activePalette.BgTop.B), 1.0)
                ]
            };
            context.FillRectangle(scrimBrush, new Rect(bounds.Size));
        }

        // 4. Soft seasonal ambient glows
        DrawAmbientGlow(context, bounds, 0.14, 0.16, 0.44, activePalette.NebulaPrimary, 42);
        DrawAmbientGlow(context, bounds, 0.86, 0.80, 0.48, activePalette.NebulaSecondary, 34);

        // 5. Outgoing & incoming seasonal particles
        if (_previousParticles.Count > 0 && t < 1.0)
            DrawParticles(context, bounds, _previousParticles, _previousTheme, _previousPalette, 1.0 - t);

        if (SeasonalTheme != ThemeType.MinimalOled)
            DrawParticles(context, bounds, _currentParticles, SeasonalTheme, _currentPalette, t);
    }

    private static Bitmap? LoadWallpaper(string? uriStr)
    {
        if (string.IsNullOrWhiteSpace(uriStr)) return null;
        lock (WallpaperLock)
        {
            if (WallpaperCache.TryGetValue(uriStr, out var cached)) return cached;

            try
            {
                using var stream = AssetLoader.Open(new Uri(uriStr));
                var bmp = new Bitmap(stream);
                WallpaperCache[uriStr] = bmp;
                WallpaperLruOrder.Enqueue(uriStr);

                // Keep at most 2 bitmaps in RAM (current + previous for crossfade)
                while (WallpaperLruOrder.Count > 2)
                {
                    var oldUri = WallpaperLruOrder.Dequeue();
                    if (WallpaperCache.Remove(oldUri, out var oldBmp))
                        oldBmp.Dispose();
                }

                return bmp;
            }
            catch
            {
                return null;
            }
        }
    }

    private static void DrawCoverImage(
        DrawingContext context,
        Bitmap bmp,
        Rect bounds,
        double opacity,
        double zoom = 1.0,
        double panX = 0.0,
        double panY = 0.0)
    {
        if (opacity <= 0.01) return;

        var imgW = (double)bmp.PixelSize.Width;
        var imgH = (double)bmp.PixelSize.Height;
        if (imgW <= 0 || imgH <= 0) return;

        var scale = Math.Max(bounds.Width / imgW, bounds.Height / imgH) * Math.Max(1.0, zoom);
        var drawW = imgW * scale;
        var drawH = imgH * scale;
        var baseDx = (bounds.Width - drawW) * 0.5;
        var baseDy = (bounds.Height - drawH) * 0.5;
        var dx = Math.Clamp(baseDx + panX, bounds.Width - drawW, 0.0);
        var dy = Math.Clamp(baseDy + panY, bounds.Height - drawH, 0.0);

        using (context.PushOpacity(opacity))
        {
            context.DrawImage(bmp, new Rect(0, 0, imgW, imgH), new Rect(dx, dy, drawW, drawH));
        }
    }

    private static void DrawAmbientGlow(
        DrawingContext context, Rect bounds, double cxNorm, double cyNorm, double radiusNorm, Color color, byte maxAlpha)
    {
        var cx = bounds.Width * cxNorm;
        var cy = bounds.Height * cyNorm;
        var radius = Math.Max(bounds.Width, bounds.Height) * radiusNorm;

        var brush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.FromArgb(maxAlpha, color.R, color.G, color.B), 0.0),
                new GradientStop(Color.FromArgb(0, color.R, color.G, color.B), 1.0)
            ]
        };

        context.DrawEllipse(brush, null, new Point(cx, cy), radius, radius);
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
            var parallaxX = liveMotion ? _smoothMouseX * 22.0 * p.Depth : 0.0;
            var parallaxY = liveMotion ? _smoothMouseY * 16.0 * p.Depth : 0.0;
            var x = p.X * bounds.Width + parallaxX;
            var y = p.Y * bounds.Height + parallaxY;
            var baseColor = p.UseSecondaryColor ? palette.ParticleSecondary : palette.ParticlePrimary;

            var twinkle = theme is ThemeType.Space or ThemeType.DeepDark
                ? 0.55 + 0.45 * Math.Sin(_elapsedTime * 2.1 + p.Phase)
                : 0.78 + 0.22 * Math.Sin(_elapsedTime * 1.4 + p.Phase);

            var alpha = (byte)Math.Clamp(p.Alpha * twinkle * layerOpacity * 255.0, 0, 255);
            if (alpha < 4) continue;

            var brush = new SolidColorBrush(Color.FromArgb(alpha, baseColor.R, baseColor.G, baseColor.B));

            switch (theme)
            {
                case ThemeType.Winter:
                    // Crisp Minecraft pixel-snowflake squares matching Photo #5!
                    var s = p.Size * 1.4;
                    context.FillRectangle(brush, new Rect(x - s * 0.5, y - s * 0.5, s, s));
                    break;

                case ThemeType.Space:
                case ThemeType.EndCity:
                case ThemeType.DeepDark:
                case ThemeType.Emerald:
                    context.DrawEllipse(brush, null, new Point(x, y), p.Size, p.Size);
                    if (p.Size > 1.7)
                    {
                        var halo = new SolidColorBrush(Color.FromArgb((byte)(alpha / 4), baseColor.R, baseColor.G, baseColor.B));
                        context.DrawEllipse(halo, null, new Point(x, y), p.Size * 2.8, p.Size * 2.8);
                    }
                    break;

                case ThemeType.Autumn:
                case ThemeType.Spring:
                {
                    var rot = Matrix.CreateTranslation(-x, -y)
                              * Matrix.CreateRotation(p.Rotation)
                              * Matrix.CreateTranslation(x, y);
                    using (context.PushTransform(rot))
                    {
                        context.DrawEllipse(brush, null, new Point(x, y), p.Size * 1.65, p.Size * 0.8);
                    }
                    break;
                }

                case ThemeType.Summer:
                case ThemeType.Campfire:
                case ThemeType.Nether:
                case ThemeType.LushCaves:
                    var glow = new SolidColorBrush(Color.FromArgb((byte)(alpha / 3), baseColor.R, baseColor.G, baseColor.B));
                    context.DrawEllipse(glow, null, new Point(x, y), p.Size * 2.5, p.Size * 2.5);
                    context.DrawEllipse(brush, null, new Point(x, y), p.Size, p.Size);
                    break;
            }
        }
    }

    private void SeedParticles(List<Particle> list, ThemeType theme)
    {
        list.Clear();
        var count = theme switch
        {
            ThemeType.Winter => 78,
            ThemeType.Space or ThemeType.EndCity => 70,
            ThemeType.Autumn => 36,
            ThemeType.Spring => 42,
            ThemeType.Summer or ThemeType.Campfire => 46,
            ThemeType.Nether or ThemeType.LushCaves => 50,
            ThemeType.DeepDark or ThemeType.Emerald => 46,
            ThemeType.MinimalOled => 0,
            _ => 50
        };

        for (var i = 0; i < count; i++)
        {
            var p = new Particle
            {
                X = _rng.NextDouble(),
                Y = _rng.NextDouble(),
                Depth = 0.65 + _rng.NextDouble() * 0.70,
                Phase = _rng.NextDouble() * Math.PI * 2,
                Rotation = _rng.NextDouble() * Math.PI * 2,
                UseSecondaryColor = _rng.NextDouble() > 0.65
            };

            switch (theme)
            {
                case ThemeType.Winter:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.016;
                    p.Vy = 0.028 + _rng.NextDouble() * 0.048;
                    p.Size = 1.4 + _rng.NextDouble() * 2.4;
                    p.Alpha = 0.45 + _rng.NextDouble() * 0.48;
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

                case ThemeType.Autumn:
                    p.Vx = 0.015 + _rng.NextDouble() * 0.025;
                    p.Vy = 0.03 + _rng.NextDouble() * 0.045;
                    p.Size = 2.6 + _rng.NextDouble() * 2.4;
                    p.Alpha = 0.42 + _rng.NextDouble() * 0.42;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 2.4;
                    break;

                case ThemeType.Spring:
                    p.Vx = 0.012 + _rng.NextDouble() * 0.02;
                    p.Vy = 0.018 + _rng.NextDouble() * 0.03;
                    p.Size = 2.1 + _rng.NextDouble() * 2.2;
                    p.Alpha = 0.4 + _rng.NextDouble() * 0.45;
                    p.RotationSpeed = (_rng.NextDouble() - 0.5) * 2.0;
                    break;

                default:
                    p.Vx = (_rng.NextDouble() - 0.5) * 0.014;
                    p.Vy = -0.016 - _rng.NextDouble() * 0.028;
                    p.Size = 1.4 + _rng.NextDouble() * 2.3;
                    p.Alpha = 0.35 + _rng.NextDouble() * 0.55;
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
                ? Math.Sin(_elapsedTime * 1.5 + p.Phase) * 0.012
                : 0.0;

            if (_hasPointer)
            {
                var px = p.X * w + _smoothMouseX * 22.0 * p.Depth;
                var py = p.Y * h + _smoothMouseY * 16.0 * p.Depth;
                var dx = px - _mousePos.X;
                var dy = py - _mousePos.Y;
                var distSq = dx * dx + dy * dy;
                if (distSq > 0.5 && distSq < repelRadius * repelRadius)
                {
                    var dist = Math.Sqrt(distSq);
                    var nx = dx / dist;
                    var ny = dy / dist;
                    var force = (1.0 - dist / repelRadius) * 210.0 * dt * p.Depth;
                    // Smooth outward repulsion + gentle vortex swirl
                    p.OffsetVx += (nx - ny * 0.25) * force;
                    p.OffsetVy += (ny + nx * 0.25) * force;
                }
            }

            p.OffsetVx = Math.Clamp(p.OffsetVx * damp, -320.0, 320.0);
            p.OffsetVy = Math.Clamp(p.OffsetVy * damp, -320.0, 320.0);

            p.X += (p.Vx + sway) * dt + (p.OffsetVx * dt) / w;
            p.Y += p.Vy * dt + (p.OffsetVy * dt) / h;
            p.Rotation += p.RotationSpeed * dt;

            if (p.X < -0.04) p.X = 1.04;
            else if (p.X > 1.04) p.X = -0.04;

            if (p.Y < -0.04) p.Y = 1.04;
            else if (p.Y > 1.04) p.Y = -0.04;
        }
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
        b.WallpaperUri);

    private static ThemePalette FallbackPalette(ThemeType theme) => new(
        theme, "Зима • Снежная тайга", "Winter Taiga",
        Color.Parse("#0B1424"), Color.Parse("#162338"),
        Color.Parse("#38E1FF"), Color.Parse("#93C5FD"),
        Color.Parse("#131D30"), Color.Parse("#38BDF8"), Color.Parse("#A5F3FC"),
        Color.Parse("#FFFFFF"), Color.Parse("#BAE6FD"),
        "avares://DLLauncher/Assets/Wallpapers/winter.webp");
}
