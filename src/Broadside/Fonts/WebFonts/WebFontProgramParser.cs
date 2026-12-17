using Broadside.Diagnostics;

namespace Broadside.Fonts.WebFonts;

/// <summary>
/// The managed default parser for a font program wrapped in WOFF or WOFF2: decodes it to its sfnt (<see cref="WebFont.Decode"/>) and
/// hands that to the TrueType or CFF parser. PDF never declares a web font, so a font file stream holding one is recorded as a
/// format mismatch and read anyway.
/// </summary>
/// <remarks>
/// ISO 32000-2 §9.9, Table 124 (the formats a font file stream may hold: none is a web font); WOFF File Format 1.0 and WOFF File
/// Format 2.0 for the wrapper.
/// </remarks>
internal sealed class WebFontProgramParser : IFontProgramParser
{
    private readonly IFontProgramParser[] _inner;

    /// <summary>Initializes a new instance of the <see cref="WebFontProgramParser"/> class over the sfnt parsers it hands decoded programs to.</summary>
    /// <param name="inner">The parsers, tried in order by <see cref="IFontProgramParser.CanParse"/>.</param>
    public WebFontProgramParser(params IFontProgramParser[] inner) => _inner = inner;

    /// <inheritdoc/>
    public IReadOnlyList<FontProgramFormat> Formats { get; } = [FontProgramFormat.TrueType, FontProgramFormat.OpenType];

    /// <inheritdoc/>
    public bool CanParse(ReadOnlySpan<byte> data) => WebFont.Detect(data) is not null;

    /// <inheritdoc/>
    public FontProgram? Parse(ReadOnlyMemory<byte> data, FontProgramContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        WebFontFormat? format = WebFont.Detect(data.Span);
        if (context.Source != FontProgramSource.Unspecified)
        {
            context.Report(
                FontDiagnostics.FontProgramFormatMismatch,
                DiagnosticSeverity.Warning,
                $"The font file stream holds a {(format == WebFontFormat.Woff2 ? "WOFF2" : "WOFF")} web font, which ISO 32000-2 §9.9 (Table 124) does not allow; it is decoded to the sfnt program it wraps and read as such.");
        }

        if (WebFont.Decode(data.Span, context) is not { } sfnt)
        {
            return null;
        }

        foreach (IFontProgramParser parser in _inner)
        {
            if (parser.CanParse(sfnt))
            {
                return parser.Parse(sfnt, context);
            }
        }

        context.Report(
            FontDiagnostics.FontProgramUnsupported,
            DiagnosticSeverity.Information,
            "The web font decodes to an sfnt program no font program parser reads (ISO 32000-2 §9.9); the font's glyphs are not available.");
        return null;
    }
}
