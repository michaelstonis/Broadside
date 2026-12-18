namespace Broadside.Office;

/// <summary>
/// Options for writing the tables of a layout tree as an Excel workbook (<c>SaveXlsx</c>). Immutable: each <c>With*</c> member
/// returns a changed copy, so one instance is safe to share between threads.
/// </summary>
/// <remarks>ISO 32000-2 §14.8.4.8.3 (tables) and ISO/IEC 29500-1 §18 (SpreadsheetML).</remarks>
public sealed class XlsxSaveOptions
{
    /// <summary>Initializes a new instance of the <see cref="XlsxSaveOptions"/> class with the defaults: one worksheet per table, numbers detected.</summary>
    public XlsxSaveOptions()
    {
    }

    private XlsxSaveOptions(XlsxSaveOptions other)
    {
        OneSheetPerTable = other.OneSheetPerTable;
        DetectNumbers = other.DetectNumbers;
    }

    /// <summary>
    /// Gets a value indicating whether each table gets a worksheet of its own (<c>Table 1</c>, <c>Table 2</c>, ...). Default
    /// <see langword="true"/>. When <see langword="false"/>, each page that has tables gets one worksheet (<c>Page 1</c>, ...) with its
    /// tables one below the other, an empty row between them.
    /// </summary>
    public bool OneSheetPerTable { get; private init; } = true;

    /// <summary>
    /// Gets a value indicating whether data cells whose whole text is a number, a percentage or a currency amount are written as numbers.
    /// Default <see langword="true"/>. Numbers are read with the decimal and group separators of the tree's language (a built-in table,
    /// the same on every machine), then the invariant culture's; currency amounts with <c>$</c>, <c>€</c>, <c>£</c> or <c>¥</c>. Text
    /// with leading zeros or more than 15 significant digits stays text, as do dates. Header cells are always text.
    /// </summary>
    public bool DetectNumbers { get; private init; } = true;

    /// <summary>Returns a copy that writes a worksheet per table, or one per page.</summary>
    /// <param name="perTable">Whether each table gets its own worksheet.</param>
    /// <returns>The changed copy.</returns>
    public XlsxSaveOptions WithOneSheetPerTable(bool perTable) => new(this) { OneSheetPerTable = perTable };

    /// <summary>Returns a copy that detects, or does not detect, numbers in data cells.</summary>
    /// <param name="detect">Whether to detect numbers.</param>
    /// <returns>The changed copy.</returns>
    public XlsxSaveOptions WithNumberDetection(bool detect) => new(this) { DetectNumbers = detect };
}
