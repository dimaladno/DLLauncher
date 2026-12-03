using System;
using System.Globalization;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DLLauncher.Controls;

/// <summary>
/// Crisp pixel-art Minecraft head avatar (face 8x8 + hat overlay 40,8..48,16)
/// with automatic initials fallback when no skin bitmap is available.
/// </summary>
public sealed class SkinHeadAvatarControl : Control
{
    public static readonly StyledProperty<byte[]?> SkinBytesProperty =
        AvaloniaProperty.Register<SkinHeadAvatarControl, byte[]?>(nameof(SkinBytes));

    public static readonly StyledProperty<string> FallbackInitialsProperty =
        AvaloniaProperty.Register<SkinHeadAvatarControl, string>(nameof(FallbackInitials), "DL");

    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<SkinHeadAvatarControl, double>(nameof(CornerRadius), 10.0);

    public byte[]? SkinBytes
    {
        get => GetValue(SkinBytesProperty);
        set => SetValue(SkinBytesProperty, value);
    }

    public string FallbackInitials
    {
        get => GetValue(FallbackInitialsProperty);
        set => SetValue(FallbackInitialsProperty, value);
    }

    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    private Bitmap? _bitmap;

    static SkinHeadAvatarControl()
    {
        SkinBytesProperty.Changed.AddClassHandler<SkinHeadAvatarControl>((c, _) => c.ReloadBitmap());
        FallbackInitialsProperty.Changed.AddClassHandler<SkinHeadAvatarControl>((c, _) => c.InvalidateVisual());
        CornerRadiusProperty.Changed.AddClassHandler<SkinHeadAvatarControl>((c, _) => c.InvalidateVisual());
    }

    public SkinHeadAvatarControl()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _bitmap?.Dispose();
        _bitmap = null;
    }

    private void ReloadBitmap()
    {
        _bitmap?.Dispose();
        _bitmap = null;

        if (SkinBytes is { Length: > 24 })
        {
            try
            {
                using var ms = new MemoryStream(SkinBytes);
                _bitmap = new Bitmap(ms);
            }
            catch
            {
                _bitmap = null;
            }
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width < 8 || bounds.Height < 8) return;

        var rect = new Rect(0, 0, bounds.Width, bounds.Height);
        var r = Math.Min(CornerRadius, Math.Min(bounds.Width, bounds.Height) * 0.5);

        using (context.PushClip(new RoundedRect(rect, r)))
        {
            if (_bitmap is not null && _bitmap.PixelSize.Width >= 64 && _bitmap.PixelSize.Height >= 32)
            {
                // Base face (8,8,8,8) + helmet/hair overlay (40,8,8,8)
                context.DrawImage(_bitmap, new Rect(8, 8, 8, 8), rect);
                var hatPad = bounds.Width * 0.04;
                var hatRect = new Rect(-hatPad, -hatPad, bounds.Width + hatPad * 2, bounds.Height + hatPad * 2);
                context.DrawImage(_bitmap, new Rect(40, 8, 8, 8), hatRect);
            }
            else
            {
                var bg = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Color.Parse("#7B5CFF"), 0.0),
                        new GradientStop(Color.Parse("#38E1FF"), 1.0)
                    ]
                };
                context.FillRectangle(bg, rect);

                var label = string.IsNullOrWhiteSpace(FallbackInitials) ? "DL" : FallbackInitials;
                var ft = new FormattedText(
                    label,
                    CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.ExtraBold),
                    Math.Max(11, bounds.Width * 0.36),
                    Brushes.White);

                context.DrawText(ft, new Point((bounds.Width - ft.Width) * 0.5, (bounds.Height - ft.Height) * 0.5));
            }
        }

        context.DrawRectangle(
            null,
            new Pen(new SolidColorBrush(Color.FromArgb(65, 255, 255, 255)), 1),
            rect.Deflate(0.5),
            (float)r,
            (float)r);
    }
}
