using System.IO.Compression;
using System.Xml;
using Broadside.Layout;
using Broadside.Office;

namespace Broadside.Fuzz;

/// <summary>
/// The <c>office-export</c> target (issue #674): the input opened as a whole file in lenient mode, laid out (structure tree, else
/// detection on every page), and written as a Word document and an Excel workbook (ADR 0021).
/// </summary>
/// <remarks>
/// ISO 32000-2 §14.8.4 and §14.8.4.8.3; ISO/IEC 29500-2 (packages). Invariants: neither export throws; each output is a ZIP archive
/// whose XML parts parse as well-formed XML (so no extracted character corrupts a part) and whose worksheets hold no formula; and a
/// second export of the same tree gives the same bytes (the export is deterministic).
/// </remarks>
internal static class OfficeExportTarget
{
    private const int MaxPages = 8;

    private static readonly XmlReaderSettings Strict = new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    public static void Target(ReadOnlySpan<byte> data)
    {
        using PdfDocument? document = FuzzTargets.OpenOrNull(data);
        if (document is null || document.Pages.Count is 0 or > MaxPages)
        {
            return;
        }

        LayoutTree tree = document.ExtractLayout(new LayoutOptions().WithDetection(LayoutDetection.UntaggedPages));
        Check(Export(stream => tree.SaveDocx(stream)), Export(stream => tree.SaveDocx(stream)));
        Check(Export(stream => tree.SaveXlsx(stream)), Export(stream => tree.SaveXlsx(stream)));
        Check(Export(stream => tree.SaveXlsx(stream, new XlsxSaveOptions().WithOneSheetPerTable(false))), null);
    }

    private static byte[] Export(Action<Stream> save)
    {
        using var stream = new MemoryStream();
        save(stream);
        return stream.ToArray();
    }

    private static void Check(byte[] package, byte[]? again)
    {
        if (again is not null && !package.AsSpan().SequenceEqual(again))
        {
            throw new InvalidOperationException("Exporting the same tree twice gave different bytes.");
        }

        using var archive = new ZipArchive(new MemoryStream(package), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            if (!entry.FullName.EndsWith(".xml", StringComparison.Ordinal) && !entry.FullName.EndsWith(".rels", StringComparison.Ordinal))
            {
                continue;
            }

            using Stream part = entry.Open();
            using var reader = XmlReader.Create(part, Strict);
            bool worksheet = entry.FullName.StartsWith("xl/worksheets/", StringComparison.Ordinal);
            while (reader.Read())
            {
                if (worksheet && reader.NodeType == XmlNodeType.Element && reader.LocalName == "f")
                {
                    throw new InvalidOperationException($"{entry.FullName} holds a formula.");
                }
            }
        }
    }
}
