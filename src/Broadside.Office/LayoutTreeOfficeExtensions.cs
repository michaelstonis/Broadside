using System.Diagnostics.CodeAnalysis;
using Broadside.Diagnostics;
using Broadside.Layout;

namespace Broadside.Office;

/// <summary>
/// Writes a layout tree, or a document through its layout tree, as a Word document (<c>SaveDocx</c>) or its tables as an Excel workbook
/// (<c>SaveXlsx</c>). Visible once <c>Broadside.Office</c> is imported.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §14.8.4 (the structure types the Word content stands for), §14.8.4.8.3 (tables) and §9.10 (the Unicode text written);
/// ISO/IEC 29500 (Office Open XML). The export is semantic (ADR 0021): headings, paragraphs, lists, tables and figures become their
/// Word equivalents and page geometry is not kept. Fixed-layout output and PowerPoint are not goals.
/// </para>
/// <para>
/// The same tree and options always give the same bytes. The tree is only read, so several exports of one tree may run at once. Content
/// the export cannot carry over faithfully is reported once the file is written, one <see cref="Diagnostic"/> per kind
/// (<see cref="OfficeDiagnostics"/>), through <see cref="PdfDocument.ReportDiagnostic"/> on the document the tree was built from.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
[SuppressMessage("Naming", "CA1708:Identifiers should differ by more than case", Justification = "C# 14 extension blocks, which the analyzer sees as members named alike.")]
public static class LayoutTreeOfficeExtensions
{
    /// <summary>The exports of a layout tree.</summary>
    extension(LayoutTree tree)
    {
        /// <summary>
        /// Writes the tree as a Word document (DOCX): headings as heading styles (<c>Title</c>, <c>Heading1</c> to <c>Heading6</c>),
        /// paragraphs, lists as numbered or bulleted lists, tables as tables with their spans and header rows, figures as pictures,
        /// links as hyperlinks, and runs with the font family, size, bold and italic of their glyphs.
        /// </summary>
        /// <param name="stream">Where to write; written forward only and left open.</param>
        /// <param name="options">How to write; <see langword="null"/> for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="stream"/> cannot be written.</exception>
        /// <exception cref="DiagnosticException">The document is in strict mode and content was not carried over faithfully; the file is written first.</exception>
        /// <remarks>
        /// ISO 32000-2 §14.8.4, §9.8 (fonts), §12.6.4.8 (URI actions), §14.9.2 and §14.9.3; ISO/IEC 29500-1 §17. A list whose
        /// <c>ListNumbering</c> names no numbering keeps its labels as text. A figure is written as its picture when it is one upright
        /// baseline JPEG, which is passed through; otherwise as its alternate description, else its text. A table split over pages is
        /// written once, its repeated header rows left out. Only <c>http</c>, <c>https</c> and <c>mailto</c> links are kept.
        /// </remarks>
        public void SaveDocx(Stream stream, DocxSaveOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(tree);
            Check(stream);
            var report = new ExportReport();
            new DocxWriter(options ?? new DocxSaveOptions(), report).Write(tree, stream);
            report.Report(tree);
        }

        /// <summary>
        /// Writes the tree's tables (<see cref="LayoutTree.Tables"/>) as an Excel workbook (XLSX): each table a worksheet, or a block on
        /// its page's worksheet, its header rows bold and frozen, its spanning cells merged, and numbers detected. A tree with no tables
        /// gives a workbook with one empty worksheet.
        /// </summary>
        /// <param name="stream">Where to write; written forward only and left open.</param>
        /// <param name="options">How to write; <see langword="null"/> for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="stream"/> cannot be written.</exception>
        /// <exception cref="DiagnosticException">The document is in strict mode and content was not carried over faithfully; the file is written first.</exception>
        /// <remarks>
        /// ISO 32000-2 §14.8.4.8.3 and §14.8.5.7; ISO/IEC 29500-1 §18. Each table's grid is <see cref="LayoutTable.ToGrid"/>'s, so a table
        /// split over pages is one block. Cells are written as text or numbers, never as formulas. Spans are merged for the table's first
        /// part.
        /// </remarks>
        public void SaveXlsx(Stream stream, XlsxSaveOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(tree);
            Check(stream);
            var report = new ExportReport();
            options ??= new XlsxSaveOptions();
            new XlsxWriter(tree, options, report).Write(tree, stream);
            report.Report(tree);
        }
    }

    /// <summary>The exports of a document.</summary>
    extension(PdfDocument document)
    {
        /// <summary>Writes the document as a Word document: its layout tree (<see cref="PdfDocument.ExtractLayout()"/>) through <c>LayoutTree.SaveDocx</c>.</summary>
        /// <param name="stream">Where to write; written forward only and left open.</param>
        /// <param name="options">How to write; <see langword="null"/> for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="stream"/> cannot be written.</exception>
        /// <exception cref="DiagnosticException">The document is in strict mode and content was not carried over faithfully; the file is written first.</exception>
        /// <remarks>ISO 32000-2 §14.8.4; see <c>LayoutTree.SaveDocx</c>.</remarks>
        public void SaveDocx(Stream stream, DocxSaveOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(document);
            Check(stream);
            document.ExtractLayout().SaveDocx(stream, options);
        }

        /// <summary>Writes the document's tables as an Excel workbook: its layout tree (<see cref="PdfDocument.ExtractLayout()"/>) through <c>LayoutTree.SaveXlsx</c>.</summary>
        /// <param name="stream">Where to write; written forward only and left open.</param>
        /// <param name="options">How to write; <see langword="null"/> for the defaults.</param>
        /// <exception cref="ArgumentNullException"><paramref name="stream"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="stream"/> cannot be written.</exception>
        /// <exception cref="DiagnosticException">The document is in strict mode and content was not carried over faithfully; the file is written first.</exception>
        /// <remarks>ISO 32000-2 §14.8.4.8.3; see <c>LayoutTree.SaveXlsx</c>.</remarks>
        public void SaveXlsx(Stream stream, XlsxSaveOptions? options = null)
        {
            ArgumentNullException.ThrowIfNull(document);
            Check(stream);
            document.ExtractLayout().SaveXlsx(stream, options);
        }
    }

    private static void Check(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanWrite)
        {
            throw new ArgumentException("The stream cannot be written.", nameof(stream));
        }
    }
}
