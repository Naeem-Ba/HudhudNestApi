using System.Text.Json;
using System.Text.Json.Serialization;
using HudhudNestApi.Application.Common.Interfaces;

namespace HudhudNestApi.Configuration;

/// <summary>
/// Output guard of the watermark delivery (design A', 2026-12-17). The main listing surfaces already turn a stored
/// photo reference into a watermarked, signed delivery URL when they map their DTOs. This converter is the safety net
/// for everything else (favorites, visits, messages, investments, home cards, map and search cards, and any surface
/// added later): a string that is still the stored reference of an authenticated photo is replaced by its card-size
/// delivery URL on the way out, so the stored reference is never serialized. Anything that is not such a reference is
/// written unchanged, at the cost of one cheap substring test on long strings.
/// </summary>
public sealed class ManagedImageUrlJsonConverter : JsonConverter<string>
{
    private readonly IImageDeliveryService _images;

    public ManagedImageUrlJsonConverter(IImageDeliveryService images)
        => _images = images ?? throw new ArgumentNullException(nameof(images));

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.GetString();

    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options)
    {
        if (value.Length > 40 && value.Contains("/image/authenticated/", StringComparison.Ordinal) && _images.IsManaged(value))
        {
            var delivered = _images.GetUrl(value, null, HudhudNestApi.Application.Common.Images.ImageDeliveryDefaults.CardWidth);
            if (delivered is null) writer.WriteNullValue(); else writer.WriteStringValue(delivered);
            return;
        }

        writer.WriteStringValue(value);
    }
}
