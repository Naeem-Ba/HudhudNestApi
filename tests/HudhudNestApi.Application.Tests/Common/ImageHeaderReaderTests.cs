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
    public void A_stream_that_cannot_seek_is_unreadable()
        => Assert.Null(ImageHeaderReader.TryRead(new NonSeekable(Png(800, 600)), "image/png"));

    [Fact]
    public void Png_with_a_wrong_chunk_name_or_a_zero_size_is_refused()
    {
        var notIhdr = Png(800, 600); notIhdr[12] = (byte)'X';
        Assert.Null(Read(notIhdr, "image/png"));
        Assert.Null(Read(Png(0, 600), "image/png"));
        Assert.Null(Read(Png(800, 0), "image/png"));
    }

    [Fact]
    public void Jpeg_rules_a_wrong_start_a_short_segment_and_a_missing_frame_header_out()
    {
        Assert.Null(Read(new byte[] { 0x00, 0xD8, 0xFF, 0xC0 }, "image/jpeg"));                     // not SOI
        Assert.Null(Read(new byte[] { 0xFF, 0x00, 0xFF, 0xC0 }, "image/jpeg"));                     // SOI second byte wrong
        Assert.Null(Read(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 1 }, "image/jpeg"));               // segment length below 2
        Assert.Null(Read(new byte[] { 0xFF, 0xD8, 0x12, 0x34 }, "image/jpeg"));                     // no marker before the end
        Assert.Null(Read(new byte[] { 0xFF, 0xD8, 0xFF }, "image/jpeg"));                           // ends inside a marker
        Assert.Null(Read(Jpeg(0, 600), "image/jpeg"));                                              // zero width
        Assert.Null(Read(Jpeg(800, 0), "image/jpeg"));                                              // zero height
    }

    [Fact]
    public void Jpeg_skips_standalone_markers_and_non_frame_segments_before_the_frame_header()
    {
        var b = new List<byte> { 0xFF, 0xD8, 0xFF, 0x01, 0xFF, 0xD0 };                             // SOI, TEM, RST0: standalone, no length
        b.AddRange(new byte[] { 0xFF, 0xC4, 0, 4, 0, 0 });                                          // DHT looks like a SOF but is not one
        b.AddRange(new byte[] { 0xFF, 0xFF, 0xDB, 0, 4, 0, 0 });                                    // fill byte, then a quantisation table
        b.AddRange(new byte[] { 0xFF, 0xC2, 0, 11, 8, 2, 88, 3, 32, 1, 1, 0x11, 0 });               // progressive SOF2: 800 x 600
        Assert.Equal((800, 600), Read(b.ToArray(), "image/jpeg"));
    }

    [Fact]
    public void Jpeg_gives_up_after_too_many_segments()
    {
        var b = new List<byte> { 0xFF, 0xD8 };
        for (var i = 0; i < 4100; i++) b.AddRange(new byte[] { 0xFF, 0xE1, 0, 2 });                 // endless empty APP1 segments
        Assert.Null(Read(b.ToArray(), "image/jpeg"));
    }

    [Fact]
    public void Webp_rules_a_wrong_container_a_wrong_codec_and_bad_signatures_out()
    {
        var notRiff = WebpLossy(800, 600); notRiff[0] = (byte)'X';
        var notWebp = WebpLossy(800, 600); notWebp[8] = (byte)'X';
        var notVp8 = WebpLossy(800, 600); notVp8[12] = (byte)'X';
        var badLossySig = WebpLossy(800, 600); badLossySig[24] = 0;
        var badLosslessSig = WebpLossless(800, 600); badLosslessSig[20] = 0;
        var unknownKind = WebpLossy(800, 600); unknownKind[15] = (byte)'Z';
        Assert.Null(Read(notRiff, "image/webp"));
        Assert.Null(Read(notWebp, "image/webp"));
        Assert.Null(Read(notVp8, "image/webp"));
        Assert.Null(Read(badLossySig, "image/webp"));
        Assert.Null(Read(badLosslessSig, "image/webp"));
        Assert.Null(Read(unknownKind, "image/webp"));
    }

    [Fact]
    public void The_content_type_is_matched_without_regard_to_case()
        => Assert.Equal((800, 600), Read(Png(800, 600), "IMAGE/PNG"));

    private sealed class NonSeekable(byte[] bytes) : MemoryStream(bytes)
    {
        public override bool CanSeek => false;
    }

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
