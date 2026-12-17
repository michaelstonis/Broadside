namespace Broadside.Office;

/// <summary>
/// The codes of the diagnostics the Word and Excel export reports when it cannot carry content over faithfully (ADR 0021). Each kind
/// that occurs is reported once per export, with a count and the first pages affected, through
/// <see cref="PdfDocument.ReportDiagnostic"/> on the document the tree was built from, after the file is written; a document opened
/// in strict mode then throws it.
/// </summary>
/// <remarks>
/// ISO 32000-2 §7.5 (repairs are recorded, ADR 0005). The codes are outside the core's catalog, so a diagnostic's
/// <see cref="Diagnostics.Diagnostic.Kind"/> has no area.
/// </remarks>
public static class OfficeDiagnostics
{
    /// <summary>The <c>OfficeFigureNotExported</c> code: a figure's image could not be passed through (it is not one upright baseline JPEG), so its alternate description, when it has one, was written in its place.</summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.5 and §14.9.3.</remarks>
    public const string FigureNotExported = "OfficeFigureNotExported";

    /// <summary>The <c>OfficeLinkNotExported</c> code: a link's URI was not an absolute <c>http</c>, <c>https</c> or <c>mailto</c> URI, so its text was written without the link.</summary>
    /// <remarks>ISO 32000-2 §12.6.4.8 (URI actions).</remarks>
    public const string LinkNotExported = "OfficeLinkNotExported";

    /// <summary>The <c>OfficeContentDropped</c> code: a table cell overlapped a cell before it in reading order and had no place in the grid, so its content was not written.</summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.3 and §14.8.5.7 (<c>RowSpan</c>, <c>ColSpan</c>).</remarks>
    public const string ContentDropped = "OfficeContentDropped";

    /// <summary>
    /// The <c>OfficeLimitExceeded</c> code: a bound of the export cut the output: content nested too deeply was flattened to plain
    /// paragraphs, a table too wide for Word was written as paragraphs, worksheet rows or columns past Excel's limits or cell text past
    /// 32,767 characters was dropped, worksheets past the cap were not written, or images past the byte budget were not embedded.
    /// </summary>
    public const string LimitExceeded = "OfficeLimitExceeded";

    /// <summary>The <c>OfficeCharacterReplaced</c> code: characters XML 1.0 cannot carry (control characters, unpaired surrogates, U+FFFE, U+FFFF) were replaced with U+FFFD.</summary>
    /// <remarks>ISO 32000-2 §9.10 (the Unicode text of extraction).</remarks>
    public const string CharacterReplaced = "OfficeCharacterReplaced";
}
