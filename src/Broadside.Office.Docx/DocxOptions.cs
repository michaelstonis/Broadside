using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>
/// Options for converting a Word document to PDF (<see cref="DocxConverter"/>). Immutable: each <c>With*</c> member returns a changed
/// copy, so one instance is safe to share between threads.
/// </summary>
/// <remarks>
/// <para>
/// ISO/IEC 29500-1 §17 (WordprocessingML) read from an ISO/IEC 29500-2 package. The input is untrusted: the bounds below stop reading
/// with a <c>DocxLimitExceeded</c> diagnostic when a package reaches them, DTDs are refused, and nothing a relationship points to
/// outside the package is fetched.
/// </para>
/// <para>The output is tagged (ISO 32000-2 §14.8) unless <see cref="Tagged"/> is turned off.</para>
/// </remarks>
public sealed class DocxOptions
{
    /// <summary>The default for <see cref="MaxPackageSize"/>: 64 MiB.</summary>
    public const long DefaultMaxPackageSize = 64L * 1024 * 1024;

    /// <summary>The default for <see cref="MaxExpandedSize"/>: 256 MiB.</summary>
    public const long DefaultMaxExpandedSize = 256L * 1024 * 1024;

    /// <summary>The default for <see cref="MaxPartSize"/>: 64 MiB.</summary>
    public const long DefaultMaxPartSize = 64L * 1024 * 1024;

    /// <summary>The default for <see cref="MaxPartCount"/>: 10,000.</summary>
    public const int DefaultMaxPartCount = 10_000;

    /// <summary>The default for <see cref="MaxXmlDepth"/>: 256.</summary>
    public const int DefaultMaxXmlDepth = 256;

    /// <summary>The default for <see cref="MaxElementCount"/>: 4,000,000.</summary>
    public const long DefaultMaxElementCount = 4_000_000;

    /// <summary>Initializes a new instance of the <see cref="DocxOptions"/> class with the defaults.</summary>
    public DocxOptions()
    {
    }

    private DocxOptions(DocxOptions other)
    {
        FontResolver = other.FontResolver;
        Tagged = other.Tagged;
        PdfOptions = other.PdfOptions;
        PdfUAConformance = other.PdfUAConformance;
        MaxPackageSize = other.MaxPackageSize;
        MaxExpandedSize = other.MaxExpandedSize;
        MaxPartSize = other.MaxPartSize;
        MaxPartCount = other.MaxPartCount;
        MaxXmlDepth = other.MaxXmlDepth;
        MaxElementCount = other.MaxElementCount;
    }

    /// <summary>Gets the default options.</summary>
    internal static DocxOptions Default { get; } = new();

    /// <summary>
    /// Gets the function asked first for the family of a font the document names (directly or through its theme), or null for none.
    /// A null answer falls back to the built-in choice: Arial, Times New Roman and Courier New (and their metric-compatible equivalents)
    /// are set in the embedded Liberation families, and any other name is looked up through the document's font resolvers
    /// (<see cref="Broadside.PdfOptions.UseFontResolver"/> and the system font resolver), falling back to Helvetica with a diagnostic.
    /// </summary>
    public Func<string, FontFamily?>? FontResolver { get; private init; }

    /// <summary>Gets a value indicating whether the PDF is tagged: headings, paragraphs, lists, tables and figures in the structure tree. Default <see langword="true"/>.</summary>
    public bool Tagged { get; private init; } = true;

    /// <summary>
    /// Gets the options of the PDF document created, such as strict mode (<see cref="Broadside.PdfOptions.UseStrict"/>, which makes the
    /// first diagnostic that is not Information throw) or font resolvers, or null for the defaults.
    /// </summary>
    public PdfOptions? PdfOptions { get; private init; }

    /// <summary>Gets the PDF/UA part the output declares and is built for, or <see cref="Broadside.PdfUAConformance.None"/> (the default) to declare none.</summary>
    public PdfUAConformance PdfUAConformance { get; private init; }

    /// <summary>Gets the largest package read, in bytes; a larger one is refused. Default <see cref="DefaultMaxPackageSize"/>.</summary>
    public long MaxPackageSize { get; private init; } = DefaultMaxPackageSize;

    /// <summary>Gets the most bytes inflated from the package across all its parts, counted as they are inflated. Default <see cref="DefaultMaxExpandedSize"/>.</summary>
    public long MaxExpandedSize { get; private init; } = DefaultMaxExpandedSize;

    /// <summary>Gets the largest part read, in bytes after inflation; a larger part is skipped. Default <see cref="DefaultMaxPartSize"/>.</summary>
    public long MaxPartSize { get; private init; } = DefaultMaxPartSize;

    /// <summary>Gets the most parts (ZIP entries) the package may hold; entries past it are ignored. Default <see cref="DefaultMaxPartCount"/>.</summary>
    public int MaxPartCount { get; private init; } = DefaultMaxPartCount;

    /// <summary>Gets the deepest element nesting read in any XML part; deeper content is skipped. Default <see cref="DefaultMaxXmlDepth"/>.</summary>
    public int MaxXmlDepth { get; private init; } = DefaultMaxXmlDepth;

    /// <summary>Gets the most XML elements read across the conversion; reading stops at that point. Default <see cref="DefaultMaxElementCount"/>.</summary>
    public long MaxElementCount { get; private init; } = DefaultMaxElementCount;

    /// <summary>Returns a copy that asks <paramref name="resolver"/> first for the family of each font name.</summary>
    /// <param name="resolver">Returns the family for a font name, or null to fall back to the built-in choice; null for no resolver.</param>
    /// <returns>The changed copy.</returns>
    public DocxOptions WithFontResolver(Func<string, FontFamily?>? resolver) => new(this) { FontResolver = resolver };

    /// <summary>Returns a copy that tags, or does not tag, the PDF.</summary>
    /// <param name="tagged">Whether to tag.</param>
    /// <returns>The changed copy.</returns>
    public DocxOptions WithTagging(bool tagged) => new(this) { Tagged = tagged };

    /// <summary>Returns a copy that creates the PDF document with <paramref name="options"/>.</summary>
    /// <param name="options">The document options, or null for the defaults.</param>
    /// <returns>The changed copy.</returns>
    public DocxOptions WithPdfOptions(PdfOptions? options) => new(this) { PdfOptions = options };

    /// <summary>Returns a copy whose output declares, and is built for, the PDF/UA part <paramref name="conformance"/>.</summary>
    /// <param name="conformance">The part, or <see cref="Broadside.PdfUAConformance.None"/>.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="conformance"/> is not a defined value.</exception>
    public DocxOptions WithPdfUAConformance(PdfUAConformance conformance) =>
        Enum.IsDefined(conformance) ? new(this) { PdfUAConformance = conformance } : throw new ArgumentOutOfRangeException(nameof(conformance), conformance, "Not a PDF/UA part.");

    /// <summary>Returns a copy that refuses packages larger than <paramref name="bytes"/>.</summary>
    /// <param name="bytes">The bound, positive.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is not positive.</exception>
    public DocxOptions WithMaxPackageSize(long bytes) => new(this) { MaxPackageSize = Positive(bytes) };

    /// <summary>Returns a copy that inflates at most <paramref name="bytes"/> from the package across all its parts.</summary>
    /// <param name="bytes">The bound, positive.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is not positive.</exception>
    public DocxOptions WithMaxExpandedSize(long bytes) => new(this) { MaxExpandedSize = Positive(bytes) };

    /// <summary>Returns a copy that skips parts larger than <paramref name="bytes"/> after inflation.</summary>
    /// <param name="bytes">The bound, positive.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bytes"/> is not positive.</exception>
    public DocxOptions WithMaxPartSize(long bytes) => new(this) { MaxPartSize = Positive(bytes) };

    /// <summary>Returns a copy that reads at most <paramref name="count"/> parts of a package.</summary>
    /// <param name="count">The bound, positive.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    public DocxOptions WithMaxPartCount(int count) => new(this) { MaxPartCount = (int)Positive(count) };

    /// <summary>Returns a copy that skips XML content nested deeper than <paramref name="depth"/> elements.</summary>
    /// <param name="depth">The bound, positive.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="depth"/> is not positive.</exception>
    public DocxOptions WithMaxXmlDepth(int depth) => new(this) { MaxXmlDepth = (int)Positive(depth) };

    /// <summary>Returns a copy that reads at most <paramref name="count"/> XML elements across the conversion.</summary>
    /// <param name="count">The bound, positive.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is not positive.</exception>
    public DocxOptions WithMaxElementCount(long count) => new(this) { MaxElementCount = Positive(count) };

    private static long Positive(long value, [System.Runtime.CompilerServices.CallerArgumentExpression(nameof(value))] string? name = null) =>
        value > 0 ? value : throw new ArgumentOutOfRangeException(name, value, "The bound shall be positive.");
}
