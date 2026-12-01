using SkiaSharp;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// EXIF orientation handling (FUN-16): all 8 origins must rotate/flip the
/// image exactly once and swap width/height for the 5-8 group.
/// </summary>
public class ExifOrientationTests
{
    [Theory]
    // origin, expect width/height swap, expected top-left pixel after transform
    [InlineData(SKEncodedOrigin.TopLeft, false, "TL")]
    [InlineData(SKEncodedOrigin.TopRight, false, "TR")]
    [InlineData(SKEncodedOrigin.BottomRight, false, "BR")]
    [InlineData(SKEncodedOrigin.BottomLeft, false, "BL")]
    [InlineData(SKEncodedOrigin.LeftTop, true, "TL")]
    [InlineData(SKEncodedOrigin.RightTop, true, "BL")]
    [InlineData(SKEncodedOrigin.RightBottom, true, "BR")]
    [InlineData(SKEncodedOrigin.LeftBottom, true, "TR")]
    public void ApplyOrientation_ProducesExpectedTopLeft(
        SKEncodedOrigin origin, bool expectSwap, string expectedCorner)
    {
        // 200x100 image with a unique colour in each corner.
        using var source = new SKBitmap(new SKImageInfo(200, 100));
        using (var canvas = new SKCanvas(source))
        {
            canvas.Clear(SKColors.Black);
            PaintCorner(canvas, 0, 0, SKColors.Red);        // TL
            PaintCorner(canvas, 180, 0, SKColors.Green);    // TR
            PaintCorner(canvas, 180, 80, SKColors.Blue);    // BR
            PaintCorner(canvas, 0, 80, SKColors.Yellow);    // BL
        }

        // ApplyOrientation disposes the input bitmap.
        using var result = ImageProcessor.ApplyOrientation(source, origin);

        Assert.Equal(expectSwap ? 100 : 200, result.Width);
        Assert.Equal(expectSwap ? 200 : 100, result.Height);

        var expected = expectedCorner switch
        {
            "TL" => SKColors.Red,
            "TR" => SKColors.Green,
            "BR" => SKColors.Blue,
            _ => SKColors.Yellow,
        };
        Assert.Equal(expected, result.GetPixel(1, 1));
    }

    [Fact]
    public void TopLeft_IsIdentity_NoDoubleRotation()
    {
        using var source = new SKBitmap(new SKImageInfo(64, 32));
        using (var canvas = new SKCanvas(source))
            canvas.Clear(SKColors.Orange);

        using var result = ImageProcessor.ApplyOrientation(source, SKEncodedOrigin.TopLeft);

        Assert.Equal(64, result.Width);
        Assert.Equal(32, result.Height);
        Assert.Equal(SKColors.Orange, result.GetPixel(10, 10));
    }

    private static void PaintCorner(SKCanvas canvas, int x, int y, SKColor color)
    {
        using var paint = new SKPaint { Color = color, IsAntialias = false };
        canvas.DrawRect(new SKRect(x, y, x + 20, y + 20), paint);
    }
}
