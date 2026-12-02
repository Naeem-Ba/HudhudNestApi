using Newtonsoft.Json.Linq;
using HudhudNestApi.Application.Common.Models;

namespace HudhudNestApi.Infrastructure.Media;

/// <summary>
/// Reads the facts of a stored video from the media store's resource details (<c>bytes</c>, <c>format</c>,
/// <c>duration</c>, <c>video.codec</c>, <c>audio.codec</c>, <c>secure_url</c>). A field the store did not send stays
/// null and the verification then refuses the file; nothing is guessed.
/// </summary>
internal static class CloudinaryVideoJson
{
    public static VideoAssetInfo Parse(string requestedPublicId, JToken? json)
    {
        if (json is null)
            return new VideoAssetInfo(requestedPublicId, null, null, null, null, null, null, null, null);

        string? Text(string name) => json[name]?.Type == JTokenType.String ? json[name]!.Value<string>() : null;
        long? Long(string name) => json[name] is { Type: JTokenType.Integer or JTokenType.Float } t ? (long?)t.Value<double>() : null;
        double? Number(string name) => json[name] is { Type: JTokenType.Integer or JTokenType.Float } t ? t.Value<double>() : null;
        int? Int(string name) => json[name] is { Type: JTokenType.Integer } t ? t.Value<int>() : null;

        // "audio" is the string "none" for a silent video in some responses and an object with a codec otherwise.
        string? AudioCodec()
        {
            var audio = json["audio"];
            if (audio is null || audio.Type == JTokenType.Null) return null;
            if (audio.Type == JTokenType.String) return audio.Value<string>();
            return audio["codec"]?.Value<string>();
        }

        return new VideoAssetInfo(
            Text("public_id") ?? requestedPublicId,
            Text("secure_url"),
            Long("bytes"),
            Number("duration"),
            Text("format"),
            json["video"]?["codec"]?.Value<string>(),
            AudioCodec(),
            Int("width"),
            Int("height"));
    }
}
