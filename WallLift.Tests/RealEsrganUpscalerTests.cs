using System;
using System.Linq;
using WallLift.Services;
using Xunit;

namespace WallLift.Tests;

/// <summary>
/// Тесты тайловой математики встроенного апскейлера (Этап 2) — без моделей
/// и без GPU: сетка тайлов, replicate-пад и кроп валидной области.
/// </summary>
public class RealEsrganUpscalerTests
{
    [Theory]
    [InlineData(0, 200)]      // 0 = auto -> ncnn's big-heap policy
    [InlineData(-5, 200)]
    [InlineData(10, 32)]      // below the minimum
    [InlineData(128, 128)]
    [InlineData(512, 512)]
    [InlineData(9999, 512)]   // above the maximum
    public void NormalizeTile_clamps_into_range(int input, int expected)
    {
        Assert.Equal(expected, RealEsrganUpscaler.NormalizeTile(input));
    }

    [Theory]
    [InlineData(100, 50, 32)]
    [InlineData(320, 320, 512)]   // one tile covers everything
    [InlineData(1, 1, 32)]        // tiny image
    [InlineData(1000, 37, 200)]   // ragged last column/row
    [InlineData(64, 64, 0)]       // auto tile
    public void EnumerateTiles_covers_the_image_exactly(int w, int h, int tile)
    {
        var tiles = RealEsrganUpscaler.EnumerateTiles(w, h, tile).ToList();

        Assert.NotEmpty(tiles);
        Assert.Equal((long)w * h, tiles.Sum(t => (long)t.W * t.H));

        // Grid alignment: no overlap and no gap follow from the layout —
        // verify explicitly with a per-pixel counter on a compact grid.
        var hits = new int[w, h];
        foreach (var (x, y, tw, th) in tiles)
        {
            Assert.True(x >= 0 && y >= 0 && x + tw <= w && y + th <= h);
            for (var yy = y; yy < y + th; yy++)
            for (var xx = x; xx < x + tw; xx++)
                hits[xx, yy]++;
        }

        Assert.All(hits.Cast<int>(), hit => Assert.Equal(1, hit));
    }

    [Fact]
    public void BuildTile_replicates_edges_and_lays_out_chw()
    {
        // 4x3 source: R = y*4+x, G = 100, B = 200, A = 255
        const int w = 4, h = 3;
        var rgba = new byte[w * h * 4];
        for (var y = 0; y < h; y++)
        for (var x = 0; x < w; x++)
        {
            var i = (y * w + x) * 4;
            rgba[i] = (byte)(y * w + x);
            rgba[i + 1] = 100;
            rgba[i + 2] = 200;
            rgba[i + 3] = 255;
        }

        const int x0 = 1, y0 = 1, tw = 2, th = 1;
        var tile = RealEsrganUpscaler.BuildTile(rgba, w, h, x0, y0, tw, th);

        var pw = tw + RealEsrganUpscaler.TilePad * 2;   // 22
        var ph = th + RealEsrganUpscaler.TilePad * 2;   // 21
        var plane = pw * ph;
        Assert.Equal(3 * plane, tile.Length);

        float At(int cx, int cy) => tile[cy * pw + cx];

        // The tile's centre lands on (x0, y0): pad ring of 10 on each side.
        Assert.Equal(5f / 255f, At(10, 10), 5);             // R(1,1) = 5
        Assert.Equal(100f / 255f, tile[plane + 10 * pw + 10], 5);
        Assert.Equal(200f / 255f, tile[2 * plane + 10 * pw + 10], 5);

        // Replicate: outside the image the edge pixels repeat.
        Assert.Equal(4f / 255f, At(0, 10), 5);              // left of x0 -> x=0
        Assert.Equal(1f / 255f, At(10, 0), 5);              // above y0   -> y=0
        Assert.Equal(11f / 255f, At(21, 20), 5);            // beyond bottom-right -> (3,2)
    }

    [Fact]
    public void CopyTile_writes_only_the_valid_region()
    {
        // A rendered (pad-cropped) ×4 tile: 22x21 pad -> 88x84 output.
        const int padW = 22, padH = 21, tw = 2, th = 1;
        const int outPw = padW * RealEsrganUpscaler.NativeScale;   // 88
        const int outPh = padH * RealEsrganUpscaler.NativeScale;   // 84
        var plane = outPw * outPh;
        var rendered = new float[3 * plane];
        for (var i = 0; i < rendered.Length; i++)
            rendered[i] = (i % 251) / 255f;

        const int dstWidth = 16, dstX = 4, dstY = 2;
        var dst = new byte[10 * dstWidth * 4];
        Array.Fill(dst, (byte)0xCD);

        RealEsrganUpscaler.CopyTile(rendered, padW, padH, dst,
            dstWidth, dstX, dstY, tw, th);

        static byte Ref(float v)
        {
            var i = (int)(v * 255f + 0.5f);
            return (byte)(i < 0 ? 0 : i > 255 ? 255 : i);
        }

        const int valid = RealEsrganUpscaler.TilePad * RealEsrganUpscaler.NativeScale; // 40
        for (var y = 0; y < th * RealEsrganUpscaler.NativeScale; y++)
        for (var x = 0; x < tw * RealEsrganUpscaler.NativeScale; x++)
        {
            var src = (valid + y) * outPw + valid + x;
            var d = ((dstY + y) * dstWidth + dstX + x) * 4;
            Assert.Equal(Ref(rendered[src]), dst[d]);
            Assert.Equal(Ref(rendered[plane + src]), dst[d + 1]);
            Assert.Equal(Ref(rendered[2 * plane + src]), dst[d + 2]);
            Assert.Equal(255, dst[d + 3]);
        }

        // Everything outside the region stays untouched (0xCD), including
        // the rows above dstY and the columns right of the region.
        Assert.Equal(0xCD, dst[0]);
        Assert.Equal(0xCD, dst[1]);
        Assert.Equal(0xCD, dst[2]);
        Assert.Equal(0xCD, dst[3]);
        var afterRegion = ((dstY + th * RealEsrganUpscaler.NativeScale) * dstWidth + dstX) * 4;
        Assert.Equal(0xCD, dst[afterRegion]);
    }
}
