using HudhudNestApi.Application.Common.Models;
using HudhudNestApi.Application.Listings.Videos;

namespace HudhudNestApi.Application.Tests.Listings.Videos;

/// <summary>The limits Naeem fixed on 2026-12-02: 180 s, 100,000,000 bytes, MP4, H.264, AAC or no audio.</summary>
public sealed class PropertyVideoPolicyTests
{
    private static VideoAssetInfo Ok(
        double seconds = 60, long bytes = 20_000_000, string format = "mp4", string? video = "h264", string? audio = "aac")
        => new("p", "https://cdn.example/v.mp4", bytes, seconds, format, video, audio, 1280, 720);

    [Fact]
    public void ValidFile_IsAccepted() => Assert.Null(PropertyVideoPolicy.Validate(Ok()));

    [Fact]
    public void Exactly180Seconds_IsAccepted() => Assert.Null(PropertyVideoPolicy.Validate(Ok(seconds: 180)));

    [Fact]
    public void Over180Seconds_IsRefused()
        => Assert.Equal(PropertyVideoPolicy.TooLong, PropertyVideoPolicy.Validate(Ok(seconds: 180.01)));

    [Fact]
    public void Exactly100MB_IsAccepted() => Assert.Null(PropertyVideoPolicy.Validate(Ok(bytes: 100_000_000)));

    [Fact]
    public void OneByteOver100MB_IsRefused()
        => Assert.Equal(PropertyVideoPolicy.TooLarge, PropertyVideoPolicy.Validate(Ok(bytes: 100_000_001)));

    [Theory]
    [InlineData("mov")]
    [InlineData("webm")]
    [InlineData("avi")]
    public void NotMp4_IsRefused(string format)
        => Assert.Equal(PropertyVideoPolicy.BadFormat, PropertyVideoPolicy.Validate(Ok(format: format)));

    [Theory]
    [InlineData("hevc")]
    [InlineData("vp9")]
    [InlineData("av1")]
    public void NotH264_IsRefused(string codec)
        => Assert.Equal(PropertyVideoPolicy.BadCodec, PropertyVideoPolicy.Validate(Ok(video: codec)));

    [Theory]
    [InlineData("H264")]
    [InlineData("h.264")]
    [InlineData("H-264")]
    public void CodecSpellingVariants_AreAccepted(string codec)
        => Assert.Null(PropertyVideoPolicy.Validate(Ok(video: codec)));

    [Theory]
    [InlineData(null)]
    [InlineData("none")]
    [InlineData("")]
    public void SilentVideo_IsAccepted(string? audio) => Assert.Null(PropertyVideoPolicy.Validate(Ok(audio: audio)));

    [Fact]
    public void NonAacAudio_IsRefused()
        => Assert.Equal(PropertyVideoPolicy.BadCodec, PropertyVideoPolicy.Validate(Ok(audio: "mp3")));

    [Fact]
    public void NoAsset_IsRefused_AsNotUploaded()
        => Assert.Equal(PropertyVideoPolicy.NotFound, PropertyVideoPolicy.Validate(null));

    [Theory]
    [InlineData(0, 60, "mp4", "h264")]
    [InlineData(1000, 0, "mp4", "h264")]
    [InlineData(1000, 60, "", "h264")]
    [InlineData(1000, 60, "mp4", null)]
    public void FactsTheStoreCouldNotRead_AreRefused(long bytes, double seconds, string format, string? codec)
    {
        var info = new VideoAssetInfo("p", "u", bytes == 0 ? null : bytes, seconds == 0 ? null : seconds, format, codec, "aac", null, null);
        Assert.Equal(PropertyVideoPolicy.Unreadable, PropertyVideoPolicy.Validate(info));
    }

    [Fact]
    public void LimitsMatchTheDecision()
    {
        Assert.Equal(180d, PropertyVideoPolicy.MaxDurationSeconds);
        Assert.Equal(100_000_000L, PropertyVideoPolicy.MaxBytes);
    }
}
