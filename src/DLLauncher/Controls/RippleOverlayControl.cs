using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace DLLauncher.Controls;

/// <summary>
/// Renders cursor-origin click ripples and a smooth diagonal hover light-sheen sweep at 60 FPS,
/// automatically stopping its timer when idle for zero background CPU usage.
/// </summary>
public sealed class RippleOverlayControl : Control
{
    private sealed class RippleWave
    {
        public Point Origin;
        public double Elapsed;
        public double Duration = 0.55;
        public double MaxRadius;
    }

    private readonly List<RippleWave> _waves = [];
    private readonly DispatcherTimer _timer;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private bool _isHovered;
    private double _sheenProgress = -0.45;
    private bool _sheenActive;

    public bool IsHovered
    {
        get => _isHovered;
        set
        {
            if (_isHovered == value) return;
            _isHovered = value;
            if (value)
            {
                _sheenProgress = -0.45;
                _sheenActive = true;
                EnsureTimerRunning();
            }
            InvalidateVisual();
        }
    }

    public RippleOverlayControl()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(1000.0 / 60.0)
        };
        _timer.Tick += OnTick;
    }

    public void TriggerRipple(Point origin)
    {
        var w = Bounds.Width > 1 ? Bounds.Width : 205;
        var h = Bounds.Height > 1 ? Bounds.Height : 48;

        var d1 = Hypot(origin.X, origin.Y);
        var d2 = Hypot(w - origin.X, origin.Y);
        var d3 = Hypot(origin.X, h - origin.Y);
        var d4 = Hypot(w - origin.X, h - origin.Y);
        var maxR = Math.Max(Math.Max(d1, d2), Math.Max(d3, d4)) * 1.15;

        _waves.Add(new RippleWave
        {
            Origin = origin,
            Elapsed = 0,
            Duration = 0.56,
            MaxRadius = maxR
        });

        EnsureTimerRunning();
        InvalidateVisual();
    }

    private void EnsureTimerRunning()
    {
        if (!_timer.IsEnabled)
        {
            _lastTickUtc = DateTime.UtcNow;
            _timer.Start();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _timer.Stop();
        _waves.Clear();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        var now = DateTime.UtcNow;
        var dt = Math.Clamp((now - _lastTickUtc).TotalSeconds, 0.001, 0.05);
        _lastTickUtc = now;

        for (var i = _waves.Count - 1; i >= 0; i--)
        {
            _waves[i].Elapsed += dt;
            if (_waves[i].Elapsed >= _waves[i].Duration)
                _waves.RemoveAt(i);
        }

        if (_sheenActive)
        {
            _sheenProgress += dt * 1.85;
            if (_sheenProgress >= 1.45)
                _sheenActive = false;
        }

        InvalidateVisual();

        if (_waves.Count == 0 && !_sheenActive)
            _timer.Stop();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        // 1. Diagonal hover light-sheen sweep
        if (_sheenActive)
        {
            var bandCenter = _sheenProgress * bounds.Width;
            var bandHalf = Math.Max(42.0, bounds.Width * 0.24);
            var startX = (bandCenter - bandHalf) / bounds.Width;
            var midX = bandCenter / bounds.Width;
            var endX = (bandCenter + bandHalf) / bounds.Width;

            var sheenBrush = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(startX, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(endX, 0.45, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb(62, 255, 255, 255), Math.Clamp(0.5, 0.0, 1.0)),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0)
                ]
            };
            _ = midX;
            context.FillRectangle(sheenBrush, new Rect(bounds.Size));
        }

        // 2. Cursor-origin expanding ripple waves
        foreach (var wave in _waves)
        {
            var t = Math.Clamp(wave.Elapsed / wave.Duration, 0.0, 1.0);
            var easeOut = 1.0 - Math.Pow(1.0 - t, 3.0);
            var radius = Math.Max(4.0, wave.MaxRadius * easeOut);
            var alpha = (byte)Math.Clamp((1.0 - t) * 96.0, 0.0, 255.0);

            var brush = new RadialGradientBrush
            {
                Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
                RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
                RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
                GradientStops =
                [
                    new GradientStop(Color.FromArgb((byte)(alpha * 0.45), 255, 255, 255), 0.0),
                    new GradientStop(Color.FromArgb(alpha, 255, 255, 255), 0.72),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1.0)
                ]
            };

            context.DrawEllipse(brush, null, wave.Origin, radius, radius);
        }
    }

    private static double Hypot(double x, double y) => Math.Sqrt(x * x + y * y);
}
