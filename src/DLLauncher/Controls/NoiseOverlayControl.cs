using System;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace DLLauncher.Controls;

/// <summary>
/// Zero-CPU tiled procedural micro-grain overlay (~3.5% opacity) that adds subtle tactile depth
/// over flat dark gradients and glass surfaces without impacting frame times.
/// </summary>
public sealed class NoiseOverlayControl : Control
{
    private const int TileSize = 128;
    private static readonly Lazy<ImageBrush> CachedNoiseBrush = new(CreateNoiseBrush);

    public NoiseOverlayControl()
    {
        IsHitTestVisible = false;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        context.FillRectangle(CachedNoiseBrush.Value, new Rect(bounds.Size));
    }

    private static ImageBrush CreateNoiseBrush()
    {
        var bmp = new WriteableBitmap(
            new PixelSize(TileSize, TileSize),
            new Avalonia.Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);

        using (var fb = bmp.Lock())
        {
            var bytes = new byte[fb.RowBytes * TileSize];
            var rng = new Random(202607);
            for (var y = 0; y < TileSize; y++)
            {
                var rowOffset = y * fb.RowBytes;
                for (var x = 0; x < TileSize; x++)
                {
                    var idx = rowOffset + x * 4;
                    var luma = (byte)(rng.Next(2) == 0 ? 225 : 18);
                    var alpha = (byte)rng.Next(6, 12); // ~2.5-4.3% subtle film grain
                    bytes[idx] = luma;     // B
                    bytes[idx + 1] = luma; // G
                    bytes[idx + 2] = luma; // R
                    bytes[idx + 3] = alpha;
                }
            }

            Marshal.Copy(bytes, 0, fb.Address, bytes.Length);
        }

        return new ImageBrush(bmp)
        {
            TileMode = TileMode.Tile,
            Stretch = Stretch.None,
            DestinationRect = new RelativeRect(0, 0, TileSize, TileSize, RelativeUnit.Absolute)
        };
    }
}
