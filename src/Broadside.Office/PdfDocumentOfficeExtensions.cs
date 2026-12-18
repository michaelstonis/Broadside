using System.Diagnostics.CodeAnalysis;
using Broadside.Diagnostics;

namespace Broadside.Office;

/// <summary>
/// Writes a document as a Word document (<c>SaveDocx</c>) or its tables as an Excel workbook (<c>SaveXlsx</c>), through its layout tree
/// (<see cref="PdfDocument.ExtractLayout()"/>) and <see cref="LayoutTreeOfficeExtensions"/>. Visible once <c>Broadside.Office</c> is imported.
/// </summary>
/// <remarks>ISO 32000-2 §14.8.4 and §14.8.4.8.3; ISO/IEC 29500 (Office Open XML). See <see cref="LayoutTreeOfficeExtensions"/>.</remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
public static class PdfDocumentOfficeExtensions
{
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
            LayoutTreeOfficeExtensions.Check(stream);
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
            LayoutTreeOfficeExtensions.Check(stream);
            document.ExtractLayout().SaveXlsx(stream, options);
        }
    }
}
