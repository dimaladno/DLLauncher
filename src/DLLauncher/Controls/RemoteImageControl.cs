using System;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace DLLauncher.Controls;

/// <summary>
/// Lightweight async cached thumbnail renderer for Modrinth / CurseForge content icons
/// with a refined rounded squircle clip and stylized monogram fallback.
/// </summary>
public sealed class RemoteImageControl : Control
{
    private static readonly HttpClient SharedHttp = CreateHttpClient();
    private static readonly ConcurrentDictionary<string, Bitmap?> MemoryCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new(StringComparer.Ordinal);

    public static readonly StyledProperty<string?> SourceUrlProperty =
        AvaloniaProperty.Register<RemoteImageControl, string?>(nameof(SourceUrl));

    public static readonly StyledProperty<string> FallbackTextProperty =
        AvaloniaProperty.Register<RemoteImageControl, string>(nameof(FallbackText), "DL");

    public static readonly StyledProperty<double> CornerRadiusProperty =
        AvaloniaProperty.Register<RemoteImageControl, double>(nameof(CornerRadius), 10.0);

    public string? SourceUrl
    {
        get => GetValue(SourceUrlProperty);
        set => SetValue(SourceUrlProperty, value);
    }

    public string FallbackText
    {
        get => GetValue(FallbackTextProperty);
        set => SetValue(FallbackTextProperty, value);
    }

    public double CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    private Bitmap? _bitmap;
    private string? _activeUrl;

    static RemoteImageControl()
    {
        SourceUrlProperty.Changed.AddClassHandler<RemoteImageControl>((c, _) => c.OnSourceUrlChanged());
        FallbackTextProperty.Changed.AddClassHandler<RemoteImageControl>((c, _) => c.InvalidateVisual());
        CornerRadiusProperty.Changed.AddClassHandler<RemoteImageControl>((c, _) => c.InvalidateVisual());
    }

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("DLLauncher/2.1 (by dimaladno)");
        return http;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        OnSourceUrlChanged();
    }

    private void OnSourceUrlChanged()
    {
        var url = SourceUrl;
        _activeUrl = url;

        if (string.IsNullOrWhiteSpace(url))
        {
            _bitmap = null;
            InvalidateVisual();
            return;
        }

        if (MemoryCache.TryGetValue(url, out var cached))
        {
            _bitmap = cached;
            InvalidateVisual();
            return;
        }

        _bitmap = null;
        InvalidateVisual();
        _ = LoadAsync(url);
    }

    private async Task LoadAsync(string url)
    {
        try
        {
            var bmp = await InFlight.GetOrAdd(url, FetchBitmapAsync);
            if (MemoryCache.Count > 180)
                MemoryCache.Clear();
            MemoryCache[url] = bmp;
            InFlight.TryRemove(url, out _);

            if (string.Equals(_activeUrl, url, StringComparison.Ordinal))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (string.Equals(_activeUrl, url, StringComparison.Ordinal))
                    {
                        _bitmap = bmp;
                        InvalidateVisual();
                    }
                });
            }
        }
        catch
        {
            InFlight.TryRemove(url, out _);
        }
    }

    private static async Task<Bitmap?> FetchBitmapAsync(string url)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            var bytes = await SharedHttp.GetByteArrayAsync(url, cts.Token).ConfigureAwait(false);
            if (bytes.Length < 32 || bytes.Length > 2 * 1024 * 1024)
                return null;
            using var ms = new MemoryStream(bytes);
            return Bitmap.DecodeToWidth(ms, 96);
        }
        catch
        {
            return null;
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 2 || bounds.Height <= 2) return;

        var rect = new Rect(0, 0, bounds.Width, bounds.Height);
        var radius = Math.Min(CornerRadius, Math.Min(bounds.Width, bounds.Height) * 0.5);

        using (context.PushClip(new RoundedRect(rect, radius)))
        {
            if (_bitmap is not null)
            {
                var bgBrush = new SolidColorBrush(Color.FromArgb(200, 15, 20, 32));
                context.FillRectangle(bgBrush, rect);
                context.DrawImage(_bitmap, rect);
            }
            else
            {
                var hash = StringComparer.OrdinalIgnoreCase.GetHashCode(FallbackText ?? "DL");
                var hueTint = (Math.Abs(hash) % 5) switch
                {
                    0 => Color.FromRgb(37, 99, 235),
                    1 => Color.FromRgb(16, 185, 129),
                    2 => Color.FromRgb(139, 92, 246),
                    3 => Color.FromRgb(14, 165, 233),
                    _ => Color.FromRgb(245, 158, 11)
                };

                var fallbackBrush = new LinearGradientBrush
                {
                    StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                    EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                    GradientStops =
                    [
                        new GradientStop(Color.FromArgb(95, hueTint.R, hueTint.G, hueTint.B), 0.0),
                        new GradientStop(Color.FromArgb(40, 15, 23, 42), 1.0)
                    ]
                };
                context.FillRectangle(fallbackBrush, rect);

                var label = BuildInitials(FallbackText);
                var ft = new FormattedText(
                    label,
                    CultureInfo.CurrentCulture,
                    FlowDirection.LeftToRight,
                    new Typeface("Manrope, Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.Bold),
                    Math.Clamp(bounds.Height * 0.34, 11, 22),
                    new SolidColorBrush(Color.FromArgb(220, 241, 245, 249)));

                context.DrawText(ft, new Point((bounds.Width - ft.Width) * 0.5, (bounds.Height - ft.Height) * 0.5));
            }
        }

        // Crisp 1px inner-bezel hairline border
        var borderPen = new Pen(new SolidColorBrush(Color.FromArgb(38, 255, 255, 255)), 1.0);
        context.DrawRectangle(null, borderPen, rect.Deflate(0.5), radius, radius);
    }

    private static string BuildInitials(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "DL";
        var trimmed = text.Trim();
        return trimmed.Length >= 2 ? trimmed[..2].ToUpperInvariant() : trimmed.ToUpperInvariant();
    }
}
