using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>
/// Converts Word documents (DOCX, WordprocessingML) to PDF through the document builder: styles, paragraphs and runs, lists, tables,
/// pictures, sections with headers and footers, laid out and tagged like content described in C#.
/// </summary>
/// <remarks>
/// <para>
/// ISO/IEC 29500-1 §17 (WordprocessingML) read from an ISO/IEC 29500-2 package; the output is tagged (ISO 32000-2 §14.8) with headings,
/// lists, tables and figures with alternate text (§14.9.3), and the document's title and language; ISO 14289-2 §8.2. Pagination follows Broadside's
/// layout, so page breaks do not always fall where Word puts them.
/// </para>
/// <para>
/// The input is untrusted: reading is bounded by <see cref="DocxOptions"/>, DTDs are refused, and nothing outside the package is
/// fetched. Content the conversion does not support, and every repair, is recorded on the output's
/// <see cref="PdfDocument.Diagnostics"/> (the <c>Docx</c> area); with <see cref="PdfOptions.UseStrict"/> in
/// <see cref="DocxOptions.PdfOptions"/>, the first one that is not Information throws. Each call is independent and may run on its own
/// thread.
/// </para>
/// </remarks>
public static class DocxConverter
{
    /// <summary>Converts the Word document held by <paramref name="docx"/>, from its current position, to a new PDF document with default options.</summary>
    /// <param name="docx">The package. It is read, not disposed.</param>
    /// <returns>The PDF document. Dispose it when done.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="docx"/> is null.</exception>
    /// <exception cref="InvalidDataException">
    /// The input is larger than <see cref="DocxOptions.MaxPackageSize"/>, is not a ZIP package, or has no readable main document part.
    /// </exception>
    /// <exception cref="NotSupportedException">The input is a legacy Word document (.doc) or an encrypted package (both OLE compound files).</exception>
    public static PdfDocument Create(Stream docx) => Create(docx, DocxOptions.Default);

    /// <summary>Converts the Word document held by <paramref name="docx"/>, from its current position, to a new PDF document.</summary>
    /// <param name="docx">The package. It is read, not disposed.</param>
    /// <param name="options">The options.</param>
    /// <returns>The PDF document. Dispose it when done.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="docx"/> or <paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidDataException">
    /// The input is larger than <see cref="DocxOptions.MaxPackageSize"/>, is not a ZIP package, or has no readable main document part.
    /// </exception>
    /// <exception cref="NotSupportedException">The input is a legacy Word document (.doc) or an encrypted package (both OLE compound files).</exception>
    /// <exception cref="Broadside.Diagnostics.DiagnosticException">Strict mode is on and the conversion or the layout recorded a diagnostic that is not Information.</exception>
    public static PdfDocument Create(Stream docx, DocxOptions options)
    {
        ArgumentNullException.ThrowIfNull(docx);
        ArgumentNullException.ThrowIfNull(options);
        var report = new DocxReport();
        DocxDocument document;
        DocxStyles styles;
        DocxNumbering numbering;
        using (DocxPackage package = DocxPackage.Open(docx, options, report))
        {
            (document, styles, numbering) = Read(package, report);
        }

        var emitter = new DocxEmitter(document, styles, numbering, options, report);
        return PdfDocument.Create(options.PdfOptions ?? new PdfOptions(), emitter.Build);
    }

    /// <summary>Converts the Word document at <paramref name="path"/> to a new PDF document with default options.</summary>
    /// <param name="path">The file path.</param>
    /// <returns>The PDF document. Dispose it when done.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is null or empty.</exception>
    /// <exception cref="InvalidDataException">
    /// The file is larger than <see cref="DocxOptions.MaxPackageSize"/>, is not a ZIP package, or has no readable main document part.
    /// </exception>
    /// <exception cref="NotSupportedException">The file is a legacy Word document (.doc) or an encrypted package (both OLE compound files).</exception>
    public static PdfDocument Create(string path) => Create(path, DocxOptions.Default);

    /// <summary>Converts the Word document at <paramref name="path"/> to a new PDF document.</summary>
    /// <param name="path">The file path.</param>
    /// <param name="options">The options.</param>
    /// <returns>The PDF document. Dispose it when done.</returns>
    /// <exception cref="ArgumentException"><paramref name="path"/> is null or empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is null.</exception>
    /// <exception cref="InvalidDataException">
    /// The file is larger than <see cref="DocxOptions.MaxPackageSize"/>, is not a ZIP package, or has no readable main document part.
    /// </exception>
    /// <exception cref="NotSupportedException">The file is a legacy Word document (.doc) or an encrypted package (both OLE compound files).</exception>
    /// <exception cref="Broadside.Diagnostics.DiagnosticException">Strict mode is on and the conversion or the layout recorded a diagnostic that is not Information.</exception>
    public static PdfDocument Create(string path, DocxOptions options)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(options);
        using FileStream stream = File.OpenRead(path);
        return Create(stream, options);
    }

    /// <summary>Reads the package's parts: properties, theme, settings, styles, numbering, then the main document and its headers and footers.</summary>
    internal static (DocxDocument Document, DocxStyles Styles, DocxNumbering Numbering) Read(DocxPackage package, DocxReport report)
    {
        Dictionary<string, DocxRelationship> root = package.Relationships(string.Empty);
        string? main = Target(root, "/officeDocument");
        if (main is null || !package.Has(main))
        {
            if (!package.Has("word/document.xml"))
            {
                throw new InvalidDataException("The package has no main document part, so it is not a Word document.");
            }

            report.Add(Broadside.Diagnostics.DocxDiagnostics.DocxPartMissing, "The package relationships do not name the main document part; /word/document.xml is used.");
            main = "word/document.xml";
        }

        var document = new DocxDocument();
        var styles = new DocxStyles(report);
        var numbering = new DocxNumbering(report);
        if ((Target(root, "/metadata/core-properties") ?? (package.Has("docProps/core.xml") ? "docProps/core.xml" : null)) is { } core)
        {
            ReadCore(package, core, document);
        }

        Dictionary<string, DocxRelationship> relationships = package.Relationships(main);
        if (Target(relationships, "/theme") is { } theme)
        {
            ReadTheme(package, theme, styles);
        }

        if (Target(relationships, "/settings") is { } settings)
        {
            ReadSettings(package, settings, document);
        }

        if (Target(relationships, "/styles") is { } stylesPart)
        {
            using DocxXml? xml = package.OpenXml(stylesPart);
            if (xml is not null)
            {
                styles.Read(xml);
            }
        }

        if (Target(relationships, "/numbering") is { } numberingPart)
        {
            using DocxXml? xml = package.OpenXml(numberingPart);
            if (xml is not null)
            {
                numbering.Read(xml);
            }
        }

        var images = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        DocxReader.ReadMain(package, main, styles, document, relationships, images);
        foreach (DocxSection section in document.Sections)
        {
            foreach (string id in section.Props.Headers.Values.Concat(section.Props.Footers.Values))
            {
                if (document.HeaderFooters.ContainsKey(id))
                {
                    continue;
                }

                if (relationships.TryGetValue(id, out DocxRelationship? relationship) && !relationship.External)
                {
                    document.HeaderFooters[id] = DocxReader.ReadHeaderFooter(package, relationship.Target, styles, document, images) ?? [];
                }
                else
                {
                    report.Add(Broadside.Diagnostics.DocxDiagnostics.DocxPartMissing, $"The header or footer relationship '{id}' is missing; it is left out.", "hf:" + id);
                    document.HeaderFooters[id] = [];
                }
            }
        }

        return (document, styles, numbering);
    }

    /// <summary>The internal target of the first relationship whose type ends with <paramref name="typeSuffix"/>.</summary>
    private static string? Target(Dictionary<string, DocxRelationship> relationships, string typeSuffix)
    {
        foreach (DocxRelationship relationship in relationships.Values)
        {
            if (!relationship.External && relationship.Type.EndsWith(typeSuffix, StringComparison.Ordinal))
            {
                return relationship.Target;
            }
        }

        return null;
    }

    private static void ReadCore(DocxPackage package, string part, DocxDocument document)
    {
        const string DublinCore = "http://purl.org/dc/elements/1.1/";
        using DocxXml? xml = package.OpenXml(part, optional: true);
        xml?.Run(() =>
        {
            while (xml.Next())
            {
                if (xml.Reader.NodeType == System.Xml.XmlNodeType.Element && xml.Reader.NamespaceURI == DublinCore)
                {
                    switch (xml.Reader.LocalName)
                    {
                        case "title":
                            document.Title = Clean(xml.ReadText());
                            break;
                        case "language":
                            document.Language = Clean(xml.ReadText());
                            break;
                    }
                }
            }
        });
    }

    private static void ReadTheme(DocxPackage package, string part, DocxStyles styles)
    {
        using DocxXml? xml = package.OpenXml(part, optional: true);
        xml?.Run(() =>
        {
            int group = 0;
            while (xml.Next())
            {
                if (xml.Reader.NodeType != System.Xml.XmlNodeType.Element || xml.Reader.NamespaceURI != DocxPackage.A)
                {
                    continue;
                }

                switch (xml.Reader.LocalName)
                {
                    case "majorFont":
                        group = 1;
                        break;
                    case "minorFont":
                        group = 2;
                        break;
                    case "latin" when group == 1:
                        styles.MajorFont ??= Clean(xml.Reader.GetAttribute("typeface"));
                        break;
                    case "latin" when group == 2:
                        styles.MinorFont ??= Clean(xml.Reader.GetAttribute("typeface"));
                        break;
                }
            }
        });
    }

    private static void ReadSettings(DocxPackage package, string part, DocxDocument document)
    {
        using DocxXml? xml = package.OpenXml(part, optional: true);
        xml?.Run(() =>
        {
            while (xml.Next())
            {
                if (xml.Reader.NodeType == System.Xml.XmlNodeType.Element && xml.IsW("evenAndOddHeaders"))
                {
                    document.EvenAndOddHeaders = DocxValues.OnOff(xml.Attr("val"));
                }
            }
        });
    }

    private static string? Clean(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
}
