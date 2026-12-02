using Newtonsoft.Json.Linq;
using HudhudNestApi.Infrastructure.Media;

namespace HudhudNestApi.Infrastructure.Tests;

/// <summary>
/// The shapes below are written from Cloudinary's documented resource details. They are NOT captured from a real
/// account: the field names must still be confirmed against a real upload on Staging (see the video report).
/// What these tests do guarantee is that a missing field is never guessed, so the policy refuses the file.
/// </summary>
public sealed class CloudinaryVideoJsonTests
{
    [Fact]
    public void FullResponse_IsParsed()
    {
        var json = JObject.Parse("""
            { "public_id":"hudhudnest/properties/p/video/abc", "format":"mp4", "bytes":12345678, "duration":93.4,
              "secure_url":"https://res.cloudinary.com/x/video/upload/v1/abc.mp4", "width":1280, "height":720,
              "video":{"codec":"h264","pix_format":"yuv420p"}, "audio":{"codec":"aac","frequency":44100} }
            """);

        var info = CloudinaryVideoJson.Parse("fallback", json);

        Assert.Equal("hudhudnest/properties/p/video/abc", info.PublicId);
        Assert.Equal(12345678, info.Bytes);
        Assert.Equal(93.4, info.DurationSeconds);
        Assert.Equal("mp4", info.Format);
        Assert.Equal("h264", info.VideoCodec);
        Assert.Equal("aac", info.AudioCodec);
        Assert.Equal(1280, info.Width);
    }

    [Fact]
    public void SilentVideo_AudioNoneString_IsKept()
    {
        var json = JObject.Parse("""{ "public_id":"a", "format":"mp4", "bytes":1, "duration":1.0, "video":{"codec":"h264"}, "audio":"none" }""");
        Assert.Equal("none", CloudinaryVideoJson.Parse("a", json).AudioCodec);
    }

    [Fact]
    public void SilentVideo_NoAudioField_IsNull()
    {
        var json = JObject.Parse("""{ "public_id":"a", "format":"mp4", "bytes":1, "duration":1.0, "video":{"codec":"h264"} }""");
        Assert.Null(CloudinaryVideoJson.Parse("a", json).AudioCodec);
    }

    [Fact]
    public void MissingFacts_StayNull_NothingIsGuessed()
    {
        var info = CloudinaryVideoJson.Parse("requested", JObject.Parse("""{ "public_id":"requested" }"""));
        Assert.Null(info.Bytes);
        Assert.Null(info.DurationSeconds);
        Assert.Null(info.Format);
        Assert.Null(info.VideoCodec);
        Assert.Equal(
            HudhudNestApi.Application.Listings.Videos.PropertyVideoPolicy.Unreadable,
            HudhudNestApi.Application.Listings.Videos.PropertyVideoPolicy.Validate(info));
    }

    [Fact]
    public void NullJson_GivesAnEmptyInfo_WithTheRequestedId()
    {
        var info = CloudinaryVideoJson.Parse("requested", null);
        Assert.Equal("requested", info.PublicId);
        Assert.Null(info.Bytes);
    }

    [Fact]
    public void WrongTypedFields_AreIgnored_NotThrown()
    {
        var json = JObject.Parse("""{ "public_id":"a", "bytes":"big", "duration":"long", "format":5 }""");
        var info = CloudinaryVideoJson.Parse("a", json);
        Assert.Null(info.Bytes);
        Assert.Null(info.DurationSeconds);
        Assert.Null(info.Format);
    }
}
