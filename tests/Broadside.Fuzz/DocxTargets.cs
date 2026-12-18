using System.IO.Compression;
using System.Text;
using Broadside.Office;

namespace Broadside.Fuzz;

/// <summary>
/// The DOCX targets (issue #655). <c>docx-package</c> reads its input as a whole package (input that is not a ZIP archive goes in a
/// package as its main document part); <c>docx-document</c> puts its input in a package with styles and numbering as the main document
/// part, so mutations reach the WordprocessingML reader rather than the ZIP reader. Both convert under tight bounds and lay out the
/// result. The converter documents <see cref="InvalidDataException"/> (not a package, no main part, too large) and
/// <see cref="NotSupportedException"/> (an OLE file); any other exception is a finding.
/// </summary>
/// <remarks>ISO/IEC 29500-1 §17 (WordprocessingML), ISO/IEC 29500-2 §9 (packages).</remarks>
internal static class DocxTargets
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    private static readonly DocxOptions Options = new DocxOptions()
        .WithMaxPackageSize(1 << 20)
        .WithMaxExpandedSize(4 << 20)
        .WithMaxPartSize(2 << 20)
        .WithMaxPartCount(64)
        .WithMaxElementCount(50_000)
        .WithMaxXmlDepth(64);

    public static void Package(ReadOnlySpan<byte> data)
    {
        byte[] input = data.Length >= 2 && data[0] == (byte)'P' && data[1] == (byte)'K' ? data.ToArray() : Wrap(data);
        Convert(input);
    }

    public static void Document(ReadOnlySpan<byte> data) => Convert(Wrap(data));

    private static void Convert(byte[] package)
    {
        try
        {
            using PdfDocument document = DocxConverter.Create(new MemoryStream(package, writable: false), Options);
            using var output = new MemoryStream();
            document.Save(output);
        }
        catch (InvalidDataException)
        {
        }
        catch (NotSupportedException)
        {
        }
    }

    /// <summary>A package whose main document part is <paramref name="document"/>, with a styles part and a numbering part.</summary>
    private static byte[] Wrap(ReadOnlySpan<byte> document)
    {
        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Add(zip, "[Content_Types].xml", "<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>"u8);
            Add(zip, "_rels/.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument\" Target=\"word/document.xml\"/></Relationships>"u8);
            Add(zip, "word/_rels/document.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rIdS\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles\" Target=\"styles.xml\"/><Relationship Id=\"rIdN\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/numbering\" Target=\"numbering.xml\"/><Relationship Id=\"rIdL\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink\" Target=\"https://example.com/\" TargetMode=\"External\"/></Relationships>"u8);
            Add(zip, "word/styles.xml", Encoding.UTF8.GetBytes($"<w:styles xmlns:w=\"{W}\"><w:docDefaults><w:rPrDefault><w:rPr><w:sz w:val=\"22\"/></w:rPr></w:rPrDefault></w:docDefaults><w:style w:type=\"paragraph\" w:styleId=\"Heading1\"><w:name w:val=\"heading 1\"/><w:basedOn w:val=\"Normal\"/><w:rPr><w:b/></w:rPr></w:style><w:style w:type=\"paragraph\" w:default=\"1\" w:styleId=\"Normal\"><w:name w:val=\"Normal\"/></w:style></w:styles>"));
            Add(zip, "word/numbering.xml", Encoding.UTF8.GetBytes($"<w:numbering xmlns:w=\"{W}\"><w:abstractNum w:abstractNumId=\"0\"><w:lvl w:ilvl=\"0\"><w:start w:val=\"1\"/><w:numFmt w:val=\"decimal\"/><w:lvlText w:val=\"%1.\"/></w:lvl><w:lvl w:ilvl=\"1\"><w:numFmt w:val=\"lowerRoman\"/><w:lvlText w:val=\"%1.%2\"/></w:lvl></w:abstractNum><w:num w:numId=\"1\"><w:abstractNumId w:val=\"0\"/></w:num></w:numbering>"));
            Add(zip, "word/document.xml", document);
        }

        return stream.ToArray();
    }

    private static void Add(ZipArchive zip, string name, ReadOnlySpan<byte> content)
    {
        using Stream entry = zip.CreateEntry(name, CompressionLevel.Fastest).Open();
        entry.Write(content);
    }
}
