namespace Broadside.Office;

/// <summary>The raster formats a picture part may hold that the converter embeds, recognized by their signatures.</summary>
/// <remarks>ISO/IEC 29500-1 §20.2.2.5 (<c>pic:pic</c>): the picture part's bytes, whatever its content type says.</remarks>
internal static class DocxImages
{
    /// <summary>The format of <paramref name="bytes"/>: <c>png</c>, <c>jpeg</c>, <c>gif</c>, <c>bmp</c> or <c>tiff</c>, or null for anything else.</summary>
    public static string? FormatOf(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0x89, (byte)'P', (byte)'N', (byte)'G', ..] => "png",
        [0xFF, 0xD8, 0xFF, ..] => "jpeg",
        [(byte)'G', (byte)'I', (byte)'F', (byte)'8', ..] => "gif",
        [(byte)'B', (byte)'M', ..] when bytes.Length > 26 => "bmp",
        [(byte)'I', (byte)'I', 42, 0, ..] or [(byte)'M', (byte)'M', 0, 42, ..] => "tiff",
        _ => null,
    };
}
