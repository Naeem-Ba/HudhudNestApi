using HudhudNestApi.Application.Common.Images;

namespace HudhudNestApi.Application.Tests.Common;

/// <summary>Header-only size checks that guard decompression bombs and fake images (watermark design A').</summary>
public sealed class ImageHeaderReaderTests
{
    public static byte[] Png(int w, int h)
    {
        var b = new List<byte> { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R' };
        b.AddRange(new[] { (byte)(w >> 24), (byte)(w >> 16), (byte)(w >> 8), (byte)w, (byte)(h >> 24), (byte)(h >> 16), (byte)(h >> 8), (byte)h });
        b.AddRange(new byte[] { 8, 2, 0, 0, 0 });
        return b.ToArray();
    }

    public static byte[] Jpeg(int w, int h)
    {
        var b = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0 }; // SOI + a tiny APP0
        b.AddRange(new byte[] { 0xFF, 0xC0, 0, 11, 8, (byte)(h >> 8), (byte)h, (byte)(w >> 8), (byte)w, 1, 1, 0x11, 0 });
        return b.ToArray();
    }

    public static byte[] WebpLossy(int w, int h)
    {
        var b = new byte[30];
        "RIFF"u8.CopyTo(b); "WEBPVP8 "u8.CopyTo(b.AsSpan(8));
        b[23] = 0x9D; b[24] = 0x01; b[25] = 0x2A;
        b[26] = (byte)w; b[27] = (byte)(w >> 8); b[28] = (byte)h; b[29] = (byte)(h >> 8);
        return b;
    }

    public static byte[] WebpLossless(int w, int h)
    {
        var b = new byte[30];
        "RIFF"u8.CopyTo(b); "WEBPVP8L"u8.CopyTo(b.AsSpan(8));
        b[20] = 0x2F;
        long bits = (long)(w - 1) | ((long)(h - 1) << 14);
        b[21] = (byte)bits; b[22] = (byte)(bits >> 8); b[23] = (byte)(bits >> 16); b[24] = (byte)(bits >> 24);
        return b;
    }

    public static byte[] WebpExtended(int w, int h)
    {
        var b = new byte[30];
        "RIFF"u8.CopyTo(b); "WEBPVP8X"u8.CopyTo(b.AsSpan(8));
        var cw = w - 1; var ch = h - 1;
        b[24] = (byte)cw; b[25] = (byte)(cw >> 8); b[26] = (byte)(cw >> 16);
        b[27] = (byte)ch; b[28] = (byte)(ch >> 8); b[29] = (byte)(ch >> 16);
        return b;
    }

    private static (int, int)? Read(byte[] bytes, string type) => ImageHeaderReader.TryRead(new MemoryStream(bytes), type);

    [Fact] public void Png_size() => Assert.Equal((1600, 1067), Read(Png(1600, 1067), "image/png"));
    [Fact] public void Jpeg_size() => Assert.Equal((1067, 1600), Read(Jpeg(1067, 1600), "image/jpeg"));
    [Fact] public void Webp_lossy_size() => Assert.Equal((1200, 800), Read(WebpLossy(1200, 800), "image/webp"));
    [Fact] public void Webp_lossless_size() => Assert.Equal((1200, 800), Read(WebpLossless(1200, 800), "image/webp"));
    [Fact] public void Webp_extended_size() => Assert.Equal((1200, 800), Read(WebpExtended(1200, 800), "image/webp"));

    [Fact]
    public void The_stream_position_is_restored()
    {
        var ms = new MemoryStream(Png(800, 600));
        ImageHeaderReader.TryRead(ms, "image/png");
        Assert.Equal(0, ms.Position);
    }

    [Fact]
    public void A_truncated_or_wrong_type_header_is_unreadable()
    {
        Assert.Null(Read(new byte[] { 0xFF, 0xD8, 0xFF }, "image/jpeg"));
        Assert.Null(Read(Png(100, 100), "image/jpeg"));
        Assert.Null(Read(new byte[40], "image/webp"));
        Assert.Null(Read(Png(100, 100), "image/gif"));
    }

    [Theory]
    [InlineData(800, 600, null)]
    [InlineData(100, 100, null)]
    [InlineData(99, 800, "too small")]
    [InlineData(800, 50, "too small")]
    [InlineData(12001, 800, "too large")]
    [InlineData(8000, 8000, "too many pixels")]
    [InlineData(6000, 6000, null)]
    public void Limits(int w, int h, string? expected)
        => Assert.Equal(expected, ImageHeaderReader.CheckLimits((w, h)));

    [Fact] public void Unreadable_is_refused() => Assert.Equal("unreadable", ImageHeaderReader.CheckLimits(null));
}
