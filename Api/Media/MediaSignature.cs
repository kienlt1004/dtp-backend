using System.Text;
using Application.Dtos;

namespace Api.Media;

/// <summary>
/// Recognises a file by its first bytes. The name and content type come from the client and prove nothing.
/// </summary>
public static class MediaSignature
{
    private const int HeaderLength = 12;

    private static readonly string[] ImageBrands = ["heic", "heix", "mif1", "avif"];
    private static readonly string[] VideoBrands =
        ["isom", "iso2", "iso4", "iso5", "iso6", "mp41", "mp42", "avc1", "dash", "MSNV", "M4V ", "M4VH", "qt  "];

    /// <summary>Returns null when the content is not an allowed image or video.</summary>
    public static async Task<(ResourceType Type, string Extension)?> DetectAsync(IFormFile file)
    {
        var header = new byte[HeaderLength];
        await using var stream = file.OpenReadStream();
        var length = await stream.ReadAtLeastAsync(header, HeaderLength, throwOnEndOfStream: false);
        return length < HeaderLength ? null : Detect(header);
    }

    private static (ResourceType, string)? Detect(ReadOnlySpan<byte> header)
    {
        if (header.StartsWith((byte[])[0xFF, 0xD8, 0xFF])) return (ResourceType.Image, ".jpg");
        if (header.StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A])) return (ResourceType.Image, ".png");
        if (header.StartsWith("GIF87a"u8) || header.StartsWith("GIF89a"u8)) return (ResourceType.Image, ".gif");
        if (header.StartsWith("RIFF"u8) && header[8..].StartsWith("WEBP"u8)) return (ResourceType.Image, ".webp");
        if (header.StartsWith((byte[])[0x1A, 0x45, 0xDF, 0xA3])) return (ResourceType.Video, ".webm");

        if (!header[4..].StartsWith("ftyp"u8)) return null;

        var brand = Encoding.ASCII.GetString(header[8..12]);
        if (brand == "avif") return (ResourceType.Image, ".avif");
        if (ImageBrands.Contains(brand)) return (ResourceType.Image, ".heic");
        if (brand == "qt  ") return (ResourceType.Video, ".mov");
        return VideoBrands.Contains(brand) || brand.StartsWith("3gp") ? (ResourceType.Video, ".mp4") : null;
    }
}
