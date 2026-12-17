namespace HudhudNestApi.Application.Common.Images;

/// <summary>
/// Reads the pixel size of a JPEG, PNG or WebP from its headers only, without decoding the picture. The API has no
/// imaging library, so this is the cheapest check that a file really is a picture of a sane size (a 5 MB file can
/// still declare 60000 x 60000 pixels and exhaust the provider's decoder).
/// </summary>
public static class ImageHeaderReader
{
    /// <summary>Width and height, or null when the bytes are not a readable header of the named content type.</summary>
    public static (int Width, int Height)? TryRead(Stream content, string contentType)
    {
        if (!content.CanSeek) return null;

        var start = content.Position;
        try
        {
            content.Position = start;
            return contentType.ToLowerInvariant() switch
            {
                "image/jpeg" => ReadJpeg(content),
                "image/png" => ReadPng(content),
                "image/webp" => ReadWebp(content),
                _ => null
            };
        }
        catch (EndOfStreamException) { return null; }
        finally { content.Position = start; }
    }

    /// <summary>Null when acceptable, else a short reason (not shown to users verbatim).</summary>
    public static string? CheckLimits((int Width, int Height)? size)
    {
        if (size is null) return "unreadable";
        var (w, h) = size.Value;
        if (w < ImageDeliveryDefaults.MinSide || h < ImageDeliveryDefaults.MinSide) return "too small";
        if (w > ImageDeliveryDefaults.MaxSide || h > ImageDeliveryDefaults.MaxSide) return "too large";
        if ((long)w * h > ImageDeliveryDefaults.MaxPixels) return "too many pixels";
        return null;
    }

    private static (int, int)? ReadPng(Stream s)
    {
        var b = ReadExactly(s, 24);
        // 8 signature bytes, then IHDR: length(4) "IHDR"(4) width(4) height(4)
        if (b[12] != 'I' || b[13] != 'H' || b[14] != 'D' || b[15] != 'R') return null;
        var w = (b[16] << 24) | (b[17] << 16) | (b[18] << 8) | b[19];
        var h = (b[20] << 24) | (b[21] << 16) | (b[22] << 8) | b[23];
        return w > 0 && h > 0 ? (w, h) : null;
    }

    private static (int, int)? ReadJpeg(Stream s)
    {
        if (s.ReadByte() != 0xFF || s.ReadByte() != 0xD8) return null;
        for (var guard = 0; guard < 4096; guard++)
        {
            int b;
            do { b = s.ReadByte(); if (b < 0) return null; } while (b != 0xFF);
            int marker;
            do { marker = s.ReadByte(); if (marker < 0) return null; } while (marker == 0xFF);

            if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) continue; // standalone markers carry no length
            var len = (s.ReadByte() << 8) | s.ReadByte();
            if (len < 2) return null;

            // SOF0..SOF15 except DHT (C4), JPG (C8), DAC (CC) hold the frame size.
            if (marker is >= 0xC0 and <= 0xCF && marker is not (0xC4 or 0xC8 or 0xCC))
            {
                var f = ReadExactly(s, 5); // precision(1) height(2) width(2)
                var h = (f[1] << 8) | f[2];
                var w = (f[3] << 8) | f[4];
                return w > 0 && h > 0 ? (w, h) : null;
            }
            s.Seek(len - 2, SeekOrigin.Current);
        }
        return null;
    }

    private static (int, int)? ReadWebp(Stream s)
    {
        var h = ReadExactly(s, 30);
        if (h[0] != 'R' || h[1] != 'I' || h[2] != 'F' || h[3] != 'F' || h[8] != 'W' || h[9] != 'E' || h[10] != 'B' || h[11] != 'P')
            return null;
        var kind = (char)h[15];
        if (h[12] != 'V' || h[13] != 'P' || h[14] != '8') return null;
        switch (kind)
        {
            case ' ': // lossy: 3-byte frame tag, 9d 01 2a, then 14-bit width and height
                return h[23] == 0x9D && h[24] == 0x01 && h[25] == 0x2A
                    ? (((h[27] & 0x3F) << 8) | h[26], ((h[29] & 0x3F) << 8) | h[28])
                    : null;
            case 'L': // lossless: signature 0x2F, then 14-bit (width-1) and (height-1)
                if (h[20] != 0x2F) return null;
                var bits = (long)h[21] | ((long)h[22] << 8) | ((long)h[23] << 16) | ((long)h[24] << 24);
                return (((int)(bits & 0x3FFF)) + 1, ((int)((bits >> 14) & 0x3FFF)) + 1);
            case 'X': // extended: 24-bit (width-1) and (height-1)
                return ((h[24] | (h[25] << 8) | (h[26] << 16)) + 1, (h[27] | (h[28] << 8) | (h[29] << 16)) + 1);
            default:
                return null;
        }
    }

    private static byte[] ReadExactly(Stream s, int count)
    {
        var buffer = new byte[count];
        var read = 0;
        while (read < count)
        {
            var n = s.Read(buffer, read, count - read);
            if (n <= 0) throw new EndOfStreamException();
            read += n;
        }
        return buffer;
    }
}
