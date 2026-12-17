namespace Broadside.Office;

/// <summary>
/// Options for writing a layout tree as a Word document (<c>SaveDocx</c>). Immutable: each <c>With*</c> member returns a changed copy,
/// so one instance is safe to share between threads.
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4 (the standard structure types the Word paragraphs, lists and tables stand for) and ISO/IEC 29500-1 §17
/// (WordprocessingML). The export is semantic: page geometry is not kept (ADR 0021).
/// </remarks>
public sealed class DocxSaveOptions
{
    /// <summary>Initializes a new instance of the <see cref="DocxSaveOptions"/> class with the defaults: images included, no page breaks.</summary>
    public DocxSaveOptions()
    {
    }

    private DocxSaveOptions(DocxSaveOptions other)
    {
        IncludeImages = other.IncludeImages;
        PageBreaks = other.PageBreaks;
    }

    /// <summary>
    /// Gets a value indicating whether figures are written as inline pictures. Default <see langword="true"/>. A figure whose image
    /// cannot be passed through is written as its alternate description and reported (<see cref="OfficeDiagnostics.FigureNotExported"/>);
    /// when images are turned off, figures are written as their alternate descriptions and nothing is reported.
    /// </summary>
    /// <remarks>ISO 32000-2 §14.8.4.8.5 (<c>Figure</c>) and §14.9.3 (<c>Alt</c>).</remarks>
    public bool IncludeImages { get; private init; } = true;

    /// <summary>
    /// Gets a value indicating whether a page break is written where the content of a new PDF page starts. Default <see langword="false"/>:
    /// the text flows freely.
    /// </summary>
    public bool PageBreaks { get; private init; }

    /// <summary>Returns a copy that writes, or does not write, figures as pictures.</summary>
    /// <param name="include">Whether to write pictures.</param>
    /// <returns>The changed copy.</returns>
    /// <remarks>ISO 32000-2 §14.8.4.8.5.</remarks>
    public DocxSaveOptions WithImages(bool include) => new(this) { IncludeImages = include };

    /// <summary>Returns a copy that writes, or does not write, a page break where each PDF page's content starts.</summary>
    /// <param name="keep">Whether to keep page breaks.</param>
    /// <returns>The changed copy.</returns>
    public DocxSaveOptions WithPageBreaks(bool keep) => new(this) { PageBreaks = keep };
}
