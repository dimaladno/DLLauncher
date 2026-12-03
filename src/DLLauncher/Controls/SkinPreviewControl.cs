using System;
using System.IO;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace DLLauncher.Controls;

/// <summary>
/// Crisp pixel-art 2D Minecraft character preview control.
/// Composites real Minecraft UV skin textures (supports both modern 64x64 with overlay layers and legacy 64x32),
/// Classic (4px arms) vs Slim/Alex (3px arms), and Front/Back orientation.
/// </summary>
public sealed class SkinPreviewControl : Control
{
    public static readonly StyledProperty<byte[]?> SkinBytesProperty =
        AvaloniaProperty.Register<SkinPreviewControl, byte[]?>(nameof(SkinBytes));

    public static readonly StyledProperty<string> SkinModelProperty =
        AvaloniaProperty.Register<SkinPreviewControl, string>(nameof(SkinModel), "classic");

    public static readonly StyledProperty<bool> ShowBackProperty =
        AvaloniaProperty.Register<SkinPreviewControl, bool>(nameof(ShowBack), false);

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

    public bool ShowBack
    {
        get => GetValue(ShowBackProperty);
        set => SetValue(ShowBackProperty, value);
    }

    private Bitmap? _skinBitmap;

    static SkinPreviewControl()
    {
        SkinBytesProperty.Changed.AddClassHandler<SkinPreviewControl>((c, _) => c.ReloadBitmap());
        SkinModelProperty.Changed.AddClassHandler<SkinPreviewControl>((c, _) => c.InvalidateVisual());
        ShowBackProperty.Changed.AddClassHandler<SkinPreviewControl>((c, _) => c.InvalidateVisual());
    }

    public SkinPreviewControl()
    {
        RenderOptions.SetBitmapInterpolationMode(this, BitmapInterpolationMode.None);
    }

    private void ReloadBitmap()
    {
        _skinBitmap?.Dispose();
        _skinBitmap = null;

        if (SkinBytes is { Length: > 24 })
        {
            try
            {
                using var ms = new MemoryStream(SkinBytes);
                _skinBitmap = new Bitmap(ms);
            }
            catch
            {
                _skinBitmap = null;
            }
        }

        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _skinBitmap?.Dispose();
        _skinBitmap = null;
    }

    public override void Render(DrawingContext context)
    {
        var bounds = Bounds;
        if (bounds.Width <= 4 || bounds.Height <= 4) return;

        // Subtle cosmic glow pedestal under the character
        var pedestalBrush = new RadialGradientBrush
        {
            Center = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            GradientOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative),
            RadiusX = new RelativeScalar(0.5, RelativeUnit.Relative),
            RadiusY = new RelativeScalar(0.5, RelativeUnit.Relative),
            GradientStops =
            [
                new GradientStop(Color.Parse("#5538E1FF"), 0.0),
                new GradientStop(Color.Parse("#227B5CFF"), 0.55),
                new GradientStop(Color.Parse("#00000000"), 1.0)
            ]
        };

        var cx = bounds.Width / 2.0;
        var pedY = bounds.Height - 12;
        context.DrawEllipse(pedestalBrush, null, new Point(cx, pedY), bounds.Width * 0.36, 10);

        if (_skinBitmap is null) return;

        var texW = _skinBitmap.PixelSize.Width;
        var texH = _skinBitmap.PixelSize.Height;
        if (texW < 64 || texH < 32) return;

        var isModern64 = texH >= 64;
        var isSlim = string.Equals(SkinModel, "slim", StringComparison.OrdinalIgnoreCase);
        var armPx = isSlim ? 3 : 4;

        // Character total virtual pixels: width = 16 (or 14 slim), height = 32 (Head 8 + Torso 12 + Legs 12)
        var unit = Math.Floor(Math.Min((bounds.Width - 16) / 16.0, (bounds.Height - 24) / 32.0));
        if (unit < 1) unit = 1;

        var totalHeight = 32 * unit;
        var startY = (bounds.Height - totalHeight) / 2.0 - 4;
        var centerX = bounds.Width / 2.0;

        void DrawPart(int srcX, int srcY, int srcW, int srcH, double destX, double destY, double destW, double destH, bool flipX = false)
        {
            var srcRect = new Rect(srcX, srcY, srcW, srcH);
            var dstRect = new Rect(destX, destY, destW, destH);
            if (!flipX)
            {
                context.DrawImage(_skinBitmap, srcRect, dstRect);
            }
            else
            {
                var mx = destX + destW / 2.0;
                var m = Matrix.CreateTranslation(-mx, 0) * Matrix.CreateScale(-1, 1) * Matrix.CreateTranslation(mx, 0);
                using (context.PushTransform(m))
                {
                    context.DrawImage(_skinBitmap, srcRect, dstRect);
                }
            }
        }

        // Coordinates relative to centerX
        var headX = centerX - 4 * unit;
        var headY = startY;
        var bodyX = centerX - 4 * unit;
        var bodyY = startY + 8 * unit;
        var legY = startY + 20 * unit;
        var leftSideArmX = bodyX - armPx * unit;
        var rightSideArmX = bodyX + 8 * unit;

        if (!ShowBack)
        {
            // FRONT VIEW
            // Head + Hat overlay
            DrawPart(8, 8, 8, 8, headX, headY, 8 * unit, 8 * unit);
            DrawPart(40, 8, 8, 8, headX - unit * 0.3, headY - unit * 0.3, 8.6 * unit, 8.6 * unit);

            // Body + Jacket
            DrawPart(20, 20, 8, 12, bodyX, bodyY, 8 * unit, 12 * unit);
            if (isModern64) DrawPart(20, 36, 8, 12, bodyX, bodyY, 8 * unit, 12 * unit);

            // Right Arm (viewer's left) + Sleeve
            DrawPart(44, 20, armPx, 12, leftSideArmX, bodyY, armPx * unit, 12 * unit);
            if (isModern64) DrawPart(44, 36, armPx, 12, leftSideArmX, bodyY, armPx * unit, 12 * unit);

            // Left Arm (viewer's right) + Sleeve
            if (isModern64)
            {
                DrawPart(36, 52, armPx, 12, rightSideArmX, bodyY, armPx * unit, 12 * unit);
                DrawPart(52, 52, armPx, 12, rightSideArmX, bodyY, armPx * unit, 12 * unit);
            }
            else
            {
                DrawPart(44, 20, armPx, 12, rightSideArmX, bodyY, armPx * unit, 12 * unit, flipX: true);
            }

            // Right Leg (viewer's left) + Pants
            DrawPart(4, 20, 4, 12, bodyX, legY, 4 * unit, 12 * unit);
            if (isModern64) DrawPart(4, 36, 4, 12, bodyX, legY, 4 * unit, 12 * unit);

            // Left Leg (viewer's right) + Pants
            if (isModern64)
            {
                DrawPart(20, 52, 4, 12, bodyX + 4 * unit, legY, 4 * unit, 12 * unit);
                DrawPart(4, 52, 4, 12, bodyX + 4 * unit, legY, 4 * unit, 12 * unit);
            }
            else
            {
                DrawPart(4, 20, 4, 12, bodyX + 4 * unit, legY, 4 * unit, 12 * unit, flipX: true);
            }
        }
        else
        {
            // BACK VIEW
            DrawPart(24, 8, 8, 8, headX, headY, 8 * unit, 8 * unit);
            DrawPart(56, 8, 8, 8, headX - unit * 0.3, headY - unit * 0.3, 8.6 * unit, 8.6 * unit);

            DrawPart(32, 20, 8, 12, bodyX, bodyY, 8 * unit, 12 * unit);
            if (isModern64) DrawPart(32, 36, 8, 12, bodyX, bodyY, 8 * unit, 12 * unit);

            // Back Left Arm (viewer's left)
            var backArmSrcX = isSlim ? 43 : 44;
            if (isModern64)
            {
                DrawPart(backArmSrcX, 52, armPx, 12, leftSideArmX, bodyY, armPx * unit, 12 * unit);
                DrawPart(backArmSrcX + 16, 52, armPx, 12, leftSideArmX, bodyY, armPx * unit, 12 * unit);
            }
            else
            {
                DrawPart(52, 20, armPx, 12, leftSideArmX, bodyY, armPx * unit, 12 * unit, flipX: true);
            }

            // Back Right Arm (viewer's right)
            var rightBackX = isSlim ? 51 : 52;
            DrawPart(rightBackX, 20, armPx, 12, rightSideArmX, bodyY, armPx * unit, 12 * unit);
            if (isModern64) DrawPart(rightBackX, 36, armPx, 12, rightSideArmX, bodyY, armPx * unit, 12 * unit);

            // Back Legs
            if (isModern64)
            {
                DrawPart(28, 52, 4, 12, bodyX, legY, 4 * unit, 12 * unit);
                DrawPart(12, 52, 4, 12, bodyX, legY, 4 * unit, 12 * unit);
            }
            else
            {
                DrawPart(12, 20, 4, 12, bodyX, legY, 4 * unit, 12 * unit, flipX: true);
            }

            DrawPart(12, 20, 4, 12, bodyX + 4 * unit, legY, 4 * unit, 12 * unit);
            if (isModern64) DrawPart(12, 36, 4, 12, bodyX + 4 * unit, legY, 4 * unit, 12 * unit);
        }
    }
}
