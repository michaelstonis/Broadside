using Broadside.Fonts;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>woff</c> and <c>woff2</c> targets (issue #979): the input is decoded as a WOFF or WOFF2 web font in lenient mode (an input
/// without the signature is given it, so mutations reach the header and directory); a decoded font must be within the decode limit
/// and is read through the default font program parsers, whose glyph outlines and metrics are then asked for.
/// </summary>
/// <remarks>WOFF File Format 1.0 §3 to §6; WOFF File Format 2.0 §3 to §5 (the glyf, loca and hmtx transforms and collections).</remarks>
internal static class WebFontTargets
{
    /// <summary>The decode limit the targets run under, small enough that a hostile file cannot make a run slow.</summary>
    private const long Limit = 8L * 1024 * 1024;

    /// <summary>Decodes the input as WOFF 1.0.</summary>
    public static void Woff(ReadOnlySpan<byte> data) => Run(data, "wOFF"u8);

    /// <summary>Decodes the input as WOFF2.</summary>
    public static void Woff2(ReadOnlySpan<byte> data) => Run(data, "wOF2"u8);

    private static void Run(ReadOnlySpan<byte> data, ReadOnlySpan<byte> signature)
    {
        byte[] input = data.StartsWith(signature) ? data.ToArray() : [.. signature, .. data];
        var context = new FontProgramContext { MaxDecodedWebFontLength = Limit, MaxGlyphPoints = 4096 };
        if (WebFont.Decode(input, context) is not { } sfnt)
        {
            return;
        }

        if (sfnt.Length > Limit)
        {
            throw new InvalidOperationException($"The decoded font is {sfnt.Length} bytes, more than the {Limit}-byte limit it was decoded under.");
        }

        FontProgram? program = null;
        foreach (IFontProgramParser parser in (IFontProgramParser[])[new Fonts.TrueType.TrueTypeFontProgramParser(), new Fonts.Cff.CffFontProgramParser()])
        {
            if (parser.CanParse(sfnt))
            {
                program = parser.Parse(sfnt, new FontProgramContext { MaxGlyphPoints = 4096 });
                break;
            }
        }

        if (program is null)
        {
            return;
        }

        var outline = new GlyphOutline();
        int glyphs = Math.Min(program.GlyphCount, 256);
        for (int glyph = 0; glyph < glyphs; glyph++)
        {
            _ = program.GetOutline(glyph, outline);
            _ = program.GetMetrics(glyph);
        }
    }
}
