using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Broadside.Diagnostics;
using Broadside.Fonts;
using Broadside.Forms;
using Broadside.Graphics;
using Broadside.Images;
using Broadside.Layout;
using Broadside.Layout.Flow;
using Broadside.Layout.Flow.Units;
using Broadside.Rendering;
using Broadside.Text;

namespace Broadside.Viewer.Blazor.Sample;

/// <summary>What a Labs recipe works on.</summary>
public enum LabsSource
{
    /// <summary>The document open in the viewer, with its edits.</summary>
    OpenDocument,

    /// <summary>A document the recipe builds itself.</summary>
    Generated,
}

/// <summary>A one-tap Labs recipe: a 1.1 library feature run in the browser.</summary>
/// <param name="Id">A stable name (the panel's <c>data-recipe</c> attribute).</param>
/// <param name="Group">The group the panel lists it under.</param>
/// <param name="Title">What the panel shows.</param>
/// <param name="Description">One line on what it does.</param>
/// <param name="Source">What it works on.</param>
/// <param name="Run">Runs it.</param>
public sealed record LabsRecipe(string Id, string Group, string Title, string Description, LabsSource Source, Func<LabsInput, Task<LabsOutput>> Run);

/// <summary>What a recipe gets.</summary>
/// <param name="Bytes">The open document saved with its edits, or null for a recipe that builds its own.</param>
/// <param name="Name">The open document's file name.</param>
/// <param name="Page">The page at the center of the viewer.</param>
/// <param name="Engine">The engine documents are opened with (the bundled Standard 14 fonts).</param>
/// <param name="Http">Reads files bundled with the app.</param>
public sealed record LabsInput(byte[]? Bytes, string Name, int Page, PdfEngine Engine, HttpClient Http);

/// <summary>A file a recipe produced.</summary>
/// <param name="Name">Its file name.</param>
/// <param name="Bytes">Its contents.</param>
public sealed record LabsFile(string Name, byte[] Bytes);

/// <summary>What a recipe produced.</summary>
public sealed class LabsOutput
{
    /// <summary>Gets the one-line result.</summary>
    public required string Summary { get; init; }

    /// <summary>Gets the PDF the panel opens in the viewer (downloadable with ⤓), or null.</summary>
    public LabsFile? Pdf { get; init; }

    /// <summary>Gets the other files, offered as downloads.</summary>
    public IReadOnlyList<LabsFile> Files { get; init; } = [];

    /// <summary>Gets the lines of detail (rules, matches, fields, changes).</summary>
    public IReadOnlyList<string> Details { get; init; } = [];

    /// <summary>Gets an image to show (a data URL), or null.</summary>
    public string? Image { get; init; }

    /// <summary>Gets text to show (the start of an exported file), or null.</summary>
    public string? Text { get; init; }

    /// <summary>Gets HTML to show in a sandboxed frame, or null.</summary>
    public string? Html { get; init; }
}

/// <summary>
/// The Labs panel's recipes: one-tap runs of the 1.1 library features (CHANGELOG.md, 1.1.0-rc.1) on the open document or on one they
/// build, all in WebAssembly with no server. Each returns a PDF to open in the viewer and, where the feature makes something else
/// (SVG, TIFF, HTML, CSV, JSON, XML), that file to show or download.
/// </summary>
public static class LabsRecipes
{
    private const int PreviewCharacters = 4000;
    private const int WholeDocumentPages = 30;

    /// <summary>Gets the recipes in the order the panel lists them.</summary>
    public static IReadOnlyList<LabsRecipe> All { get; } =
    [
        Generated("markdown", "Create", "Markdown to tagged PDF", "CommonMark with GitHub tables, built by the document builder and saved as PDF/UA-2.", Markdown),
        Generated("barcodes", "Create", "Barcodes and QR codes", "QR, Code 128, EAN-13, Data Matrix and PDF417, each drawn as vector rectangles.", Barcodes),
        Generated("charts", "Create", "Accessible charts", "Column, line and donut charts drawn as vectors, each a Figure whose alternate text is written from its data.", Charts),
        Generated("flow", "Create", "Footnotes and hyphenation", "Justified columns hyphenated from a word list, with numbered footnotes at the foot of the page.", FootnotesAndHyphenation),
        Generated("pdfa1b", "Create", "Write PDF/A-1b", "A report saved as PDF/A-1b (PDF 1.4 rules), then validated from its bytes.", report => WritePdfA(PdfAConformance.PdfA1b, report)),
        Generated("pdfa2a", "Create", "Write PDF/A-2a (level A)", "A tagged report saved as PDF/A-2a with the level A rules, then validated from its bytes.", report => WritePdfA(PdfAConformance.PdfA2a, report)),
        Generated("einvoice", "Create", "Factur-X e-invoice", "An invoice saved as PDF/A-3b with its CII XML attached (EN 16931 profile), then extracted again.", EInvoice),
        Generated("portfolio", "Create", "PDF portfolio", "A cover page and attached files in folders, with Details view columns.", Portfolio),

        Open("nup", "Pages", "4-up handout", "Four pages on each sheet, in reading order, with cell frames.", NUp),
        Open("booklet", "Pages", "Booklet", "Pages imposed for a saddle-stitched booklet: print double-sided, fold, staple.", Booklet),
        Open("tiles", "Pages", "Poster tiles", "The current page enlarged and split over four sheets with an overlap to glue.", Tiles),
        Open("resize", "Pages", "Resize to A4 with a margin", "Every page scaled to A4, then a 36-point binding margin added on the left.", Resize),
        Open("stamp", "Pages", "Watermark and page numbers", "A rotated CONFIDENTIAL text stamp and a “Page n of N” footer, both as artifacts.", Stamp),
        Open("bates", "Pages", "Bates numbers", "A sequential DEMO000001 identifier at the foot of every page, for a legal production.", Bates),
        Open("svg", "Pages", "Stamp an SVG badge", "An SVG imported as a form XObject (vector, with real text) and stamped in each page's corner.", SvgStamp),

        Generated("redact", "Edit", "Search and redact PII", "Email, phone, card, SSN and URL presets plus a regex, removed from a letter's content.", Redact),
        Generated("replace", "Edit", "Replace and delete text", "Words replaced in the same font and a phrase deleted, in existing page content.", ReplaceText),
        Open("gray", "Edit", "Convert colors to gray", "Every color operator, image and shading converted to DeviceGray.", (document, input) => ConvertColors(document, input, DeviceColorModel.Gray)),
        Open("cmyk", "Edit", "Convert colors to CMYK", "Every color operator, image and shading converted to DeviceCMYK, for print.", (document, input) => ConvertColors(document, input, DeviceColorModel.Cmyk)),
        Open("sanitize", "Edit", "Sanitize", "JavaScript, launch and submit actions, embedded files, metadata and hidden content removed.", Sanitize),
        Open("images", "Edit", "Downsample images", "Images resampled to 96 dpi where painted largest and recompressed as JPEG when saving.", DownsampleImages),

        Open("pdfa", "Check", "PDF/A validation report", "The PDF/A rules checked on the file as it is, without saving it.", ValidatePdfA),
        Open("pdfua", "Check", "PDF/UA validation report", "The PDF/UA rules (Matterhorn checkpoints) checked on the file as it is.", ValidatePdfUA),

        Open("page-svg", "Export", "Page to SVG", "The current page drawn by the vector SVG backend, with selectable text.", PageToSvg),
        Open("tiff", "Export", "Multipage TIFF", "Up to four pages from the current one rendered at 100 dpi into one grayscale TIFF.", Tiff),
        Open("html", "Export", "Reflowable HTML", "The layout tree as semantic HTML: headings, lists, tables and figures a browser reflows.", Html),
        Open("markdown-json", "Export", "Markdown and JSON", "The layout tree as Markdown for language models and as JSON with bounds for pipelines.", MarkdownAndJson),
        Open("csv", "Export", "Tables to CSV", "Each logical table (joined across pages) as CSV. Try the Tables document.", TablesToCsv),
        Generated("key-value", "Export", "Key-value extraction", "Invoice number, dates, total and line items read from an invoice by a template.", KeyValue),
        Open("xfdf", "Export", "Form data to XFDF", "Field values and annotations exported as XFDF. Try the Form fields document.", Xfdf),

        Generated("compare", "Compare", "Compare two versions", "A contract and its revision compared by words (marked up) and by pixels (overlay).", Compare),
    ];

    /// <summary>Gets the group names in the order the panel shows them.</summary>
    public static IReadOnlyList<string> Groups { get; } = ["Create", "Pages", "Edit", "Check", "Export", "Compare"];

    /// <summary>
    /// What the demo leaves out of Labs, and why: features that need native code, network keys, a certificate store or the file
    /// system, which a static WebAssembly site does not have.
    /// </summary>
    public static IReadOnlyList<(string Feature, string Reason)> Skipped { get; } =
    [
        ("Hyphenation patterns package", "Broadside.Layout.Hyphenation embeds 1.7 MB of patterns for 80 languages, more than the demo's size budget allows; the Footnotes and hyphenation recipe uses the same hyphenator with its own word list."),
        ("AI summaries, questions and embeddings", "Broadside.AI calls a model through Microsoft.Extensions.AI, which needs a service endpoint and keys."),
        ("Signature validation against EU trusted lists", ".NET on WebAssembly has no X.509 support, and the lists are downloaded from the network."),
        ("Signing with a digital ID", "Needs X.509 and a private key, which .NET on WebAssembly cannot use."),
        ("Invisible text from OCR output", "Needs an external OCR engine's output (native code or a service)."),
    ];

    private static LabsRecipe Open(string id, string group, string title, string description, Func<PdfDocument, LabsInput, LabsOutput> run) =>
        new(id, group, title, description, LabsSource.OpenDocument, async input =>
        {
            using PdfDocument document = await input.Engine.OpenAsync(input.Bytes ?? throw new InvalidOperationException("Open a document first.")).ConfigureAwait(true);
            return run(document, input);
        });

    private static LabsRecipe Open(string id, string group, string title, string description, Func<PdfDocument, LabsOutput> run) =>
        Open(id, group, title, description, (document, _) => run(document));

    private static LabsRecipe Generated(string id, string group, string title, string description, Func<LabsInput, Task<LabsOutput>> run) =>
        new(id, group, title, description, LabsSource.Generated, run);

    private static LabsRecipe Generated(string id, string group, string title, string description, Func<LabsOutput> run) =>
        Generated(id, group, title, description, _ => Task.FromResult(run()));

    private static LabsRecipe Generated(string id, string group, string title, string description, Func<string, LabsOutput> run) =>
        Generated(id, group, title, description, () => run(title));

    // ---- Create ----

    private const string MarkdownSource = """
        # Release notes

        Broadside 1.1 reads **Markdown** and writes it as a tagged PDF, in your browser.

        ## What is new

        - Headings, lists and tables are tagged `H1`, `L` and `Table`.
        - Links such as [the documentation](https://michaelstonis.github.io/Broadside/) keep their target.
        - [x] CommonMark 0.31
        - [x] GitHub tables, ~~strikethrough~~ and task lists

        | Area      | Change                 |
        |-----------|------------------------|
        | Layout    | Markdown to PDF        |
        | Layout    | Barcodes and QR codes  |
        | Redaction | Search with PII presets |

        > Every string converts: what cannot be shown becomes a diagnostic.

        ```
        PdfDocument.CreateFromMarkdown(text)
        ```
        """;

    private static LabsOutput Markdown()
    {
        using PdfDocument document = PdfDocument.CreateFromMarkdown(MarkdownSource, configure: doc => doc
            .WithLanguage("en-US")
            .WithPdfUAConformance(PdfUAConformance.PdfUA2));
        byte[] bytes = Save(document);
        return new LabsOutput
        {
            Summary = $"{document.Pages.Count} page(s) from {MarkdownSource.Length} characters of Markdown, saved as PDF/UA-2 ({Size(bytes)}).",
            Pdf = new LabsFile("release-notes.pdf", bytes),
            Text = MarkdownSource,
            Details = Conformance(document),
        };
    }

    private static LabsOutput Barcodes()
    {
        using PdfDocument document = PdfDocument.Create(doc => doc
            .WithTitle("Barcodes")
            .WithLanguage("en-US")
            .Content(c =>
            {
                c.Heading(1, "Barcodes");
                c.Paragraph("Each symbol is vector rectangles, sharp at any print resolution, and a Figure with alternate text.");
                c.Heading(2, "QR code");
                c.Barcode(Barcode.QrCode("https://michaelstonis.github.io/Broadside/demo/"), 35.Mm, 35.Mm);
                c.Heading(2, "Code 128");
                c.Barcode(Barcode.Code128("INV-2026-0042"), 80.Mm, 22.Mm);
                c.Heading(2, "EAN-13");
                c.Barcode(Barcode.Ean13("590123412345"), 45.Mm, 25.Mm);
                c.Heading(2, "Data Matrix");
                c.Barcode(Barcode.DataMatrix("PO 4500012345"), 20.Mm, 20.Mm);
                c.Heading(2, "PDF417");
                c.Barcode(Barcode.Pdf417("M1DOE/JANE EABC123 LAXJFKAA 0123 330Y012A0042 100", errorCorrectionLevel: 4), 80.Mm, 28.Mm);
            }));
        byte[] bytes = Save(document);
        return new LabsOutput
        {
            Summary = $"Five symbologies on {document.Pages.Count} page(s), {Size(bytes)}, no images.",
            Pdf = new LabsFile("barcodes.pdf", bytes),
        };
    }

    private static LabsOutput Charts()
    {
        ChartData revenue = new ChartData(["Q1", "Q2", "Q3", "Q4"])
            .AddSeries("Hardware", [120, 135, 128, 150])
            .AddSeries("Services", [80, 92, 105, 118]);
        ChartData visitors = new ChartData(["Mon", "Tue", "Wed", "Thu", "Fri"])
            .AddSeries("This week", [310, 420, 380, 460, 520])
            .AddSeries("Last week", [290, 350, 400, 410, 450]);
        ChartData costs = new ChartData(["Staff", "Rent", "Travel", "Software"]).AddSeries("Costs", [52, 21, 9, 18]);
        using PdfDocument document = PdfDocument.Create(doc => doc
            .WithTitle("Charts")
            .WithLanguage("en-US")
            .Content(c =>
            {
                c.Heading(1, "Charts");
                c.Paragraph("Each chart is vector paths and text, a Figure whose alternate text is written from its data. Series differ by hatching, dash pattern and marker shape as well as by color.");
                c.Heading(2, "Revenue by quarter");
                c.Chart(ChartKind.Column, revenue, 150.Mm, 70.Mm, "Revenue by quarter", includeDataTable: true);
                c.Heading(2, "Visitors by day");
                c.Chart(ChartKind.Line, visitors, 150.Mm, 60.Mm, "Visitors by day");
                c.Heading(2, "Costs by kind");
                c.Chart(ChartKind.Donut, costs, 90.Mm, 60.Mm, "Costs by kind", new ChartStyle().WithValues(true));
            }));
        byte[] bytes = Save(document);
        return new LabsOutput
        {
            Summary = $"Three charts in the default palette on {document.Pages.Count} page(s), {Size(bytes)}, no images.",
            Pdf = new LabsFile("charts.pdf", bytes),
        };
    }

    // A word list in the form of a hyph-utf8 exceptions file: the same hyphenator the pattern package feeds, without its 1.7 MB.
    private const string HyphenatedWords = """
        hy-phen-ation hy-phen-ated jus-ti-fied para-graphs col-umns com-pound mea-sure-ments re-ser-va-tion
        ty-pog-ra-phy in-ter-na-tion-al-iza-tion ac-ces-si-bil-ity in-for-ma-tion doc-u-ments pre-sen-ta-tion
        nar-row gen-er-ous con-sis-tent read-able spac-ing pro-por-tional ap-pear-ance un-ex-pect-ed-ly
        """;

    private static LabsOutput FootnotesAndHyphenation()
    {
        Hyphenator words = Hyphenator.FromPatterns("en", new StringReader("% exceptions only"), new StringReader(HyphenatedWords));
        const string text =
            "Justified paragraphs in narrow columns need hyphenation: without it, internationalization and accessibility documents " +
            "show generous gaps between words, and typography looks unexpectedly uneven. Hyphenated words keep the spacing consistent " +
            "and the paragraphs readable, while the presentation of measurements, columns and compound information stays proportional.";
        using PdfDocument document = PdfDocument.Create(doc => doc
            .WithTitle("Footnotes and hyphenation")
            .WithLanguage("en")
            .WithHyphenation(Hyphenation.None.WithHyphenator("en", words))
            .WithFootnotes(FootnoteStyle.Default)
            .Content(c =>
            {
                c.Heading(1, "Footnotes and hyphenation");
                c.Paragraph(t =>
                {
                    t.Text("Revenue grew 12%");
                    t.Footnote("Unaudited figures, as of 30 September.");
                    t.Text(" across every region, and the layout engine placed this note at the foot of the page");
                    t.Footnote(note =>
                    {
                        note.Paragraph("Footnotes are tagged FENote and linked from their markers, as PDF/UA-2 requires.");
                        note.Paragraph("A note too long for the page continues on the next one.");
                    });
                    t.Text(".");
                });
                c.Columns(cols =>
                {
                    cols.Column(col =>
                    {
                        col.Heading(2, "Hyphenated");
                        col.Paragraph(text).Justify();
                    });
                    cols.Column(col =>
                    {
                        col.Heading(2, "Not hyphenated");
                        col.Paragraph(text).Justify().Hyphenate(false);
                    });
                }).Gap(8.Mm);
            }));
        byte[] bytes = Save(document);
        return new LabsOutput
        {
            Summary = $"Two justified columns, one hyphenated, and two footnotes on {document.Pages.Count} page(s) ({Size(bytes)}).",
            Pdf = new LabsFile("footnotes-hyphenation.pdf", bytes),
        };
    }

    private static LabsOutput WritePdfA(PdfAConformance conformance, string title)
    {
        using PdfDocument document = PdfDocument.Create(doc => doc
            .WithTitle(title)
            .WithAuthor("Broadside demo")
            .WithLanguage("en-US")
            .WithPdfAConformance(conformance)
            .WithTagging(conformance != PdfAConformance.PdfA1b) // PDF/A-1 is PDF 1.4: no PDF 2.0 structure namespaces; level B needs no tags
            .Content(c =>
            {
                c.Heading(1, "Kept for the long term");
                c.Paragraph($"This file was laid out in your browser and saved as {Label(conformance)}: every font embedded, colors " +
                    "with an output intent, XMP metadata that matches the document information, nothing that depends on outside resources.");
                c.Heading(2, "Results by region");
                c.Table(t =>
                {
                    t.Columns(ColumnWidth.Proportional(2), ColumnWidth.Proportional(1));
                    t.Header(h =>
                    {
                        h.Cell("Region");
                        h.Cell("Q4");
                    });
                    t.Row("North", "135");
                    t.Row("South", "104");
                });
            }));
        byte[] bytes = Save(document);
        using PdfDocument saved = PdfDocument.Open(bytes);
        PdfAValidation validation = saved.ValidatePdfA(conformance);
        var details = new List<string>
        {
            $"Validation of the saved bytes as {Label(conformance)}: {(validation.IsClaimed ? "claimed" : "not claimed")}, {(validation.IsConformant ? "conformant" : "not conformant")}.",
        };
        details.AddRange(validation.Violations.Take(20).Select(v => $"Rule {v.Rule}: {v.Message}"));
        details.AddRange(Conformance(document));
        return new LabsOutput
        {
            Summary = $"{Label(conformance)}: {(validation.IsConformant ? "validated" : $"{validation.Violations.Count} violation(s)")} ({Size(bytes)}).",
            Pdf = new LabsFile($"report-{Label(conformance).Replace("/", "", StringComparison.Ordinal).ToLowerInvariant()}.pdf", bytes),
            Details = details,
        };
    }

    private const string InvoiceXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
            xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"
            xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100">
          <rsm:ExchangedDocumentContext>
            <ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>urn:cen.eu:en16931:2017</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter>
          </rsm:ExchangedDocumentContext>
          <rsm:ExchangedDocument>
            <ram:ID>INV-2026-0042</ram:ID>
            <ram:TypeCode>380</ram:TypeCode>
            <ram:IssueDateTime><udt:DateTimeString format="102">20261201</udt:DateTimeString></ram:IssueDateTime>
          </rsm:ExchangedDocument>
          <rsm:SupplyChainTradeTransaction>
            <ram:ApplicableHeaderTradeSettlement>
              <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
              <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                <ram:TaxBasisTotalAmount>227.57</ram:TaxBasisTotalAmount>
                <ram:GrandTotalAmount>270.81</ram:GrandTotalAmount>
                <ram:DuePayableAmount>270.81</ram:DuePayableAmount>
              </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
            </ram:ApplicableHeaderTradeSettlement>
          </rsm:SupplyChainTradeTransaction>
        </rsm:CrossIndustryInvoice>
        """;

    private static LabsOutput EInvoice()
    {
        using PdfDocument document = Invoice(PdfAConformance.PdfA3b);
        document.AttachInvoice(Encoding.UTF8.GetBytes(InvoiceXml), new PdfInvoiceOptions().WithProfile(PdfInvoiceProfile.EN16931));
        byte[] bytes = Save(document);

        using PdfDocument received = PdfDocument.Open(bytes);
        PdfInvoiceAttachment invoice = received.ExtractInvoice() ?? throw new InvalidOperationException("The saved file has no e-invoice.");
        byte[] xml = invoice.GetXml().ToArray();
        var details = new List<string>
        {
            $"Extracted {invoice.File.FileName}: profile {invoice.Profile}, version {invoice.Version}, {Size(xml)}.",
        };
        details.AddRange(Conformance(document));
        return new LabsOutput
        {
            Summary = $"A PDF/A-3b invoice with its Factur-X XML attached and read back ({Size(bytes)}).",
            Pdf = new LabsFile("invoice-factur-x.pdf", bytes),
            Files = [new LabsFile(invoice.File.FileName, xml)],
            Text = Encoding.UTF8.GetString(xml),
            Details = details,
        };
    }

    private static LabsOutput Portfolio()
    {
        using PdfDocument document = PdfDocument.Create();
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            Lines(canvas, document.GetStandard14Font(Standard14Font.Helvetica), 14, 72, 720,
                "Claim 1042", "This is a PDF portfolio: open the attachments to see the files.", "Readers without portfolio support show this page.");
        }

        PdfCollection portfolio = document.CreateCollection(PdfCollectionView.Details);
        portfolio.AddField("from", "From", PdfCollectionFieldType.Text);
        portfolio.AddField("received", "Received", PdfCollectionFieldType.Date);
        portfolio.AddField("size", "Size", PdfCollectionFieldType.Size);
        portfolio.SetSort(["received"], ascending: false);

        PdfEmbeddedFileEntry notes = Attach(document, "notes.txt", Encoding.UTF8.GetBytes("Claim 1042: roof damage after the storm of 28 February."), "Adjuster", 1);
        PdfEmbeddedFileEntry figures = Attach(document, "estimate.csv", Encoding.UTF8.GetBytes("Item,Amount\nRoof tiles,1200\nLabor,800\n"), "Contractor", 3);
        byte[] quote;
        using (PdfDocument report = PdfDocument.Create(doc => doc.WithTitle("Repair quote").WithLanguage("en-US").Content(c =>
               {
                   c.Heading(1, "Repair quote");
                   c.Table(t =>
                   {
                       t.Columns(ColumnWidth.Proportional(2), ColumnWidth.Proportional(1));
                       t.Header(h =>
                       {
                           h.Cell("Item");
                           h.Cell("Amount");
                       });
                       t.Row("Roof tiles", "1,200");
                       t.Row("Labor", "800");
                   });
               })))
        {
            quote = Save(report);
        }

        PdfEmbeddedFileEntry costs = Attach(document, "quote.pdf", quote, "Contractor", 4);
        PdfCollectionFolder root = portfolio.CreateRootFolder("Claim 1042"); // folders make the file PDF 2.0
        root.AddFolder("Notes").Add(notes);
        PdfCollectionFolder quotes = root.AddFolder("Quotes");
        quotes.Add(figures);
        quotes.Add(costs);
        byte[] bytes = Save(document);

        using PdfDocument saved = PdfDocument.Open(bytes);
        return new LabsOutput
        {
            Summary = $"A portfolio of {saved.EmbeddedFiles.Count} files in {saved.Collection?.RootFolder?.Children.Count ?? 0} folders ({Size(bytes)}).",
            Pdf = new LabsFile("portfolio-claim-1042.pdf", bytes),
            Files = [new LabsFile("notes.txt", Encoding.UTF8.GetBytes("Claim 1042: roof damage after the storm of 28 February.")), new LabsFile("quote.pdf", quote)],
            Details = [.. saved.EmbeddedFiles.Select(file => $"{file.Name}: {file.FileName}")],
        };

        static PdfEmbeddedFileEntry Attach(PdfDocument document, string name, byte[] contents, string from, int day)
        {
            PdfEmbeddedFileEntry entry = document.AddEmbeddedFile(name, contents);
            entry.SetCollectionValue("from", from);
            entry.SetCollectionValue("received", new DateTimeOffset(2026, 3, day, 9, 30, 0, TimeSpan.Zero));
            return entry;
        }
    }

    // ---- Pages ----

    private static LabsOutput NUp(PdfDocument document, LabsInput input)
    {
        using PdfDocument handout = document.CreateNUp(2, 2, new PdfImpositionOptions().WithMargin(18).WithGutter(12).WithCellFrames());
        return Opened(handout, input, "4-up", $"{document.Pages.Count} page(s) on {handout.Pages.Count} sheet(s), four to a sheet.");
    }

    private static LabsOutput Booklet(PdfDocument document, LabsInput input)
    {
        using PdfDocument booklet = document.CreateBooklet();
        return Opened(booklet, input, "booklet", $"{document.Pages.Count} page(s) imposed on {booklet.Pages.Count} sheet side(s), two to a side, in folding order.");
    }

    private static LabsOutput Tiles(PdfDocument document, LabsInput input)
    {
        int page = Math.Clamp(input.Page, 0, document.Pages.Count - 1);
        using PdfDocument tiles = document.CreateTiles(2, 2, new PdfImpositionOptions().WithOverlap(18).WithCellFrames(), page..(page + 1));
        return Opened(tiles, input, "tiles", $"Page {page + 1} enlarged over {tiles.Pages.Count} sheets with an 18-point overlap.");
    }

    private static LabsOutput Resize(PdfDocument document, LabsInput input)
    {
        foreach (PdfPage page in document.Pages)
        {
            page.Resize(595, 842);
            page.AddMargins(36, 0, 0, 0);
        }

        return Opened(document, input, "a4", $"{document.Pages.Count} page(s) scaled to A4 (595 × 842 points) with a 36-point binding margin.", full: true);
    }

    private static LabsOutput Stamp(PdfDocument document, LabsInput input)
    {
        PdfCanvasFont bold = document.GetStandard14Font(Standard14Font.HelveticaBold);
        document.Stamp(PdfStamp.FromText("CONFIDENTIAL", bold, 60)
            .WithRotation(45)
            .WithOpacity(0.25)
            .WithTextColor(PdfColor.FromRgb(0.8f, 0, 0)));
        document.AddHeaderFooter(new PdfHeaderFooter(document.GetStandard14Font(Standard14Font.Helvetica), 9)
        {
            HeaderLeft = "Broadside demo",
            FooterCenter = "Page {page} of {pages}",
        });
        return Opened(document, input, "stamped", $"A watermark and page numbers on {document.Pages.Count} page(s); both are artifacts, left out of extracted text.");
    }

    private static LabsOutput Bates(PdfDocument document, LabsInput input)
    {
        var numbering = new PdfBatesNumbering(document.GetStandard14Font(Standard14Font.Courier), 9).WithPrefix("DEMO").WithDigits(6);
        PdfBatesRange range = document.AddBatesNumbers(numbering);
        return Opened(document, input, "bates", $"Numbered {range.First} to {range.Last}; the next document would start at {numbering.NextNumber}.");
    }

    private const string Badge = """
        <svg xmlns="http://www.w3.org/2000/svg" width="220" height="80" viewBox="0 0 220 80">
          <defs>
            <linearGradient id="fill" x1="0" y1="0" x2="1" y2="1">
              <stop offset="0" stop-color="#1e5bd6"/>
              <stop offset="1" stop-color="#123a8c"/>
            </linearGradient>
          </defs>
          <rect width="220" height="80" rx="16" fill="url(#fill)"/>
          <rect x="4" y="4" width="212" height="72" rx="13" fill="none" stroke="#20b8a0" stroke-width="3"/>
          <circle cx="42" cy="40" r="24" fill="none" stroke="white" stroke-width="4"/>
          <path d="M30 41 l9 9 l16 -19" fill="none" stroke="white" stroke-width="6" stroke-linecap="round" stroke-linejoin="round"/>
          <text x="140" y="50" font-family="Helvetica, Arial, sans-serif" font-size="28" font-weight="bold" fill="white" text-anchor="middle">Approved</text>
        </svg>
        """;

    private static LabsOutput SvgStamp(PdfDocument document, LabsInput input)
    {
        int before = document.Diagnostics.Count;
        PdfFormXObject badge = document.CreateFormXObjectFromSvg(Encoding.UTF8.GetBytes(Badge));
        document.Stamp(PdfStamp.FromForm(badge)
            .WithScale(0.6)
            .WithHorizontalAlignment(PdfStampAlignment.End)
            .WithVerticalAlignment(PdfStampAlignment.Start));
        LabsOutput output = Opened(document, input, "approved", $"An SVG badge imported once as a form XObject and stamped on {document.Pages.Count} page(s).");
        return new LabsOutput
        {
            Summary = output.Summary,
            Pdf = output.Pdf,
            Text = Badge,
            Details = [.. document.Diagnostics.Skip(before).Select(Describe)],
        };
    }

    // ---- Edit ----

    private static LabsOutput Redact()
    {
        using PdfDocument document = PdfDocument.Create(doc => doc
            .WithTitle("Customer letter")
            .WithLanguage("en-US")
            .Content(c =>
            {
                c.Heading(1, "Your order ORD-2026-00042");
                c.Paragraph("Dear Jane Doe, thank you for your order. We will write to jane.doe@example.com when it ships, " +
                    "or call you at +1 (555) 010-2477.");
                c.Paragraph("The card 4111 1111 1111 1111 was charged. For the tax form we used the number 123-45-6789.");
                c.Paragraph("Track the parcel at https://example.com/track/ORD-2026-00042 or quote ORD-2026-00042 when you call.");
                c.Paragraph("This paragraph has nothing to remove, so it stays exactly as it was.");
            }));

        TextQuery[] queries =
        [
            TextPatterns.EmailAddress, TextPatterns.PhoneNumber, TextPatterns.CreditCardNumber, TextPatterns.UsSocialSecurityNumber,
            TextPatterns.Url, TextQuery.FromRegex(@"ORD-\d{4}-\d{5}"),
        ];
        string before = document.Pages[0].ExtractText().Text;
        PdfRedactionResult result = document.Redact(queries, new PdfRedactionOptions().WithOverlayText("REDACTED"));
        byte[] bytes = Save(document, result.CreateSaveOptions());

        using PdfDocument saved = PdfDocument.Open(bytes);
        string after = saved.Pages[0].ExtractText().Text;
        return new LabsOutput
        {
            Summary = $"{result.GlyphsRemoved} glyphs removed from the content by five PII presets and one regex ({Size(bytes)}).",
            Pdf = new LabsFile("letter-redacted.pdf", bytes),
            Text = $"Before:\n{before}\n\nAfter (text extracted from the saved file):\n{after}",
            Details = [.. result.Diagnostics.Select(Describe)],
        };
    }

    private static LabsOutput ReplaceText()
    {
        using PdfDocument document = PdfDocument.Create();
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            Lines(canvas, document.GetStandard14Font(Standard14Font.Helvetica), 13, 72, 720,
                "Service agreement (draft)",
                "The Service starts on 1 January 2027 and renews every year.",
                "Either party may end the Service with 30 days notice.",
                "Fees for the Service are listed in the schedule below.");
        }

        string before = document.Pages[0].ExtractText().Text;
        PdfTextEditResult replaced = document.ReplaceText(new TextQuery("Service").WithMatchCase(), "Support");
        PdfTextEditResult deleted = document.DeleteText(new TextQuery(" (draft)"), new PdfTextReplaceOptions().WithFit(PdfTextFit.ShiftLine));
        byte[] bytes = Save(document, new PdfSaveOptions().WithIncrementalUpdate(false));

        using PdfDocument saved = PdfDocument.Open(bytes);
        return new LabsOutput
        {
            Summary = $"{replaced.Replaced} “Service” replaced by “Support” in the same font and size, {deleted.Replaced} “(draft)” deleted.",
            Pdf = new LabsFile("agreement-edited.pdf", bytes),
            Text = $"Before:\n{before}\n\nAfter:\n{saved.Pages[0].ExtractText().Text}",
            Details = [.. replaced.Diagnostics.Concat(deleted.Diagnostics).Select(Describe)],
        };
    }

    private static LabsOutput ConvertColors(PdfDocument document, LabsInput input, DeviceColorModel target)
    {
        PdfColorConversionResult result = document.ConvertColors(target, new PdfColorConversionOptions().WithConvertSpotColors(true));
        LabsOutput output = Opened(document, input, target.ToString().ToLowerInvariant(),
            $"{result.OperatorsRewritten} color operator(s), {result.ImagesConverted} image(s) and {result.ShadingsConverted} shading(s) converted to Device{target}.", full: true);
        return new LabsOutput { Summary = output.Summary, Pdf = output.Pdf, Details = [.. result.Diagnostics.Select(Describe)] };
    }

    private static LabsOutput Sanitize(PdfDocument document, LabsInput input)
    {
        PdfSanitization result = document.Sanitize(new PdfSanitizeOptions()
            .WithRemoveMetadata(true)
            .WithRemoveEmbeddedFiles(true)
            .WithRemoveXfa(true)
            .WithOptionalContent(PdfSanitizeOptionalContent.RemoveHidden));
        byte[] bytes = Save(document, result.CreateSaveOptions());
        return new LabsOutput
        {
            Summary = result.Removed.Count == 0
                ? "Nothing to remove: the document has no active content, attachments, metadata or hidden content."
                : $"{result.Removed.Count} kind(s) of content removed before passing the file on ({Size(bytes)}).",
            Pdf = new LabsFile(Rename(input.Name, "sanitized"), bytes),
            Details = [.. result.Removed.Take(100)],
        };
    }

    private static LabsOutput DownsampleImages(PdfDocument document, LabsInput input)
    {
        PdfImageOptimization optimization = new PdfImageOptimization().WithMaxResolution(96).WithJpegQuality(70).WithRecompressLossless();
        IReadOnlyList<PdfImageOptimizationResult> plan = document.PlanImageOptimization(optimization);
        byte[] bytes = Save(document, new PdfSaveOptions().WithIncrementalUpdate(false).WithImageOptimization(optimization).WithRemoveUnreachableObjects(true));
        return new LabsOutput
        {
            Summary = plan.Count == 0
                ? $"The document has no images to optimize ({Size(bytes)})."
                : $"{plan.Count} image(s) planned; the file went from {Size(input.Bytes!)} to {Size(bytes)}.",
            Pdf = new LabsFile(Rename(input.Name, "small"), bytes),
            Details = [.. plan.Take(40).Select(image =>
                $"{image.Image.Width} × {image.Image.Height} at {image.EffectiveResolution?.ToString("0", CultureInfo.InvariantCulture) ?? "?"} dpi ({Size(image.OriginalLength)}): {image.Actions}")],
        };
    }

    // ---- Check ----

    private static LabsOutput ValidatePdfA(PdfDocument document, LabsInput input)
    {
        // The level the file claims in its XMP packet, or PDF/A-2b for a file that claims none.
        bool claimed = document.Metadata?.Packet?.PdfAPart is not null;
        PdfAValidation validation = claimed ? document.ValidatePdfA() : document.ValidatePdfA(PdfAConformance.PdfA2b);

        var details = validation.Violations.Take(200).Select(v => $"Rule {v.Rule} ({v.Clause}): {v.Message}").ToList();
        details.Add($"Left to a full validator: {validation.RulesNotChecked.Count} rule(s).");
        string summary = claimed
            ? $"The file claims {Label(validation.Conformance)}: {Verdict(validation.IsConformant, validation.Violations.Count)}."
            : $"The file claims no PDF/A level; checked as PDF/A-2b: {Verdict(validation.IsConformant, validation.Violations.Count)}.";
        return Report(summary, details, input, "pdfa");
    }

    private static LabsOutput ValidatePdfUA(PdfDocument document, LabsInput input)
    {
        // The level the file claims in its XMP packet, or PDF/UA-1 for a file that claims none.
        bool claimed = document.Metadata?.Packet?.PdfUAPart is not null;
        PdfUAValidation validation = claimed ? document.ValidatePdfUA() : document.ValidatePdfUA(PdfUAConformance.PdfUA1);

        var details = validation.Violations.Take(200).Select(v => $"Rule {v.Rule}{(v.Checkpoint is null ? "" : $" (Matterhorn {v.Checkpoint})")}: {v.Message}").ToList();
        details.Add($"For a person to review: {string.Join(", ", validation.MachineUncheckable)}.");
        string summary = claimed
            ? $"The file claims {Label(validation.Conformance)}: {Verdict(validation.IsConformant, validation.Violations.Count)}."
            : $"The file claims no PDF/UA level; checked as PDF/UA-1: {Verdict(validation.IsConformant, validation.Violations.Count)}.";
        return Report(summary, details, input, "pdfua");
    }

    private static LabsOutput Report(string summary, List<string> details, LabsInput input, string suffix) => new()
    {
        Summary = summary + " Nothing was saved.",
        Details = details,
        Files = [new LabsFile(Path.ChangeExtension(Rename(input.Name, suffix), ".txt"), Encoding.UTF8.GetBytes(summary + "\n\n" + string.Join("\n", details) + "\n"))],
    };

    // ---- Export ----

    private static LabsOutput PageToSvg(PdfDocument document, LabsInput input)
    {
        int index = Math.Clamp(input.Page, 0, document.Pages.Count - 1);
        using var stream = new MemoryStream();
        document.Pages[index].SaveSvg(stream, new SvgOptions().WithText(SvgTextMode.PathsWithSelectableText).WithPrecision(2));
        byte[] svg = stream.ToArray();
        return new LabsOutput
        {
            Summary = $"Page {index + 1} as SVG: paths, glyph outlines and gradients, with invisible text to select ({Size(svg)}).",
            Image = "data:image/svg+xml;base64," + Convert.ToBase64String(svg),
            Files = [new LabsFile(Path.ChangeExtension(Rename(input.Name, $"page-{index + 1}"), ".svg"), svg)],
        };
    }

    private static LabsOutput Tiff(PdfDocument document, LabsInput input)
    {
        int first = Math.Clamp(input.Page, 0, document.Pages.Count - 1);
        int count = Math.Min(4, document.Pages.Count - first);
        using var stream = new MemoryStream();
        using (var writer = new TiffWriter(stream, new TiffOptions().WithColor(TiffColor.Gray).WithCompression(TiffCompression.Deflate).WithDpi(100)))
        using (var rasterizer = new SoftwareRasterizer())
        {
            for (int index = first; index < first + count; index++)
            {
                using Bitmap bitmap = rasterizer.Render(document.Pages[index], new RenderOptions().WithDpi(100));
                writer.AddPage(bitmap);
            }

            writer.Complete();
        }

        byte[] tiff = stream.ToArray();
        return new LabsOutput
        {
            Summary = $"Pages {first + 1} to {first + count} as one multipage grayscale TIFF, Deflate compressed ({Size(tiff)}). Browsers do not show TIFF: download it.",
            Files = [new LabsFile(Path.ChangeExtension(Rename(input.Name, "pages"), ".tif"), tiff)],
        };
    }

    private static LabsOutput Html(PdfDocument document, LabsInput input)
    {
        HtmlSaveOptions options = new HtmlSaveOptions().WithPageAnchors(true);
        (string html, string scope) = document.Pages.Count <= WholeDocumentPages
            ? (document.ExtractHtml(options), $"all {document.Pages.Count} page(s)")
            : (document.Pages[Math.Clamp(input.Page, 0, document.Pages.Count - 1)].ExtractHtml(options), $"page {input.Page + 1} (a long document)");
        byte[] bytes = Encoding.UTF8.GetBytes(html);
        return new LabsOutput
        {
            Summary = $"Semantic HTML of {scope}: {Size(bytes)}, shown below as a browser reflows it.",
            Html = html,
            Files = [new LabsFile(Path.ChangeExtension(input.Name, ".html"), bytes)],
        };
    }

    private static LabsOutput MarkdownAndJson(PdfDocument document, LabsInput input)
    {
        bool whole = document.Pages.Count <= WholeDocumentPages;
        PdfPage page = document.Pages[Math.Clamp(input.Page, 0, document.Pages.Count - 1)];
        MarkdownSaveOptions options = new MarkdownSaveOptions().WithPageBreaks(true);
        string markdown = whole ? document.ExtractMarkdown(options) : page.ExtractMarkdown(options);
        LayoutTree layout = whole ? document.ExtractLayout() : page.ExtractLayout();
        using var json = new MemoryStream();
        layout.SaveJson(json, new LayoutJsonOptions().WithBounds(true).WithIndented(true));
        byte[] md = Encoding.UTF8.GetBytes(markdown);
        return new LabsOutput
        {
            Summary = $"{(whole ? $"All {document.Pages.Count} page(s)" : $"Page {input.Page + 1} (a long document)")}: {Size(md)} of Markdown, {Size(json.Length)} of layout JSON.",
            Text = markdown,
            Files = [new LabsFile(Path.ChangeExtension(input.Name, ".md"), md), new LabsFile(Path.ChangeExtension(input.Name, ".layout.json"), json.ToArray())],
        };
    }

    private static LabsOutput TablesToCsv(PdfDocument document, LabsInput input)
    {
        bool whole = document.Pages.Count <= WholeDocumentPages;
        LayoutTree layout = whole ? document.ExtractLayout() : document.Pages[Math.Clamp(input.Page, 0, document.Pages.Count - 1)].ExtractLayout();
        var files = new List<LabsFile>();
        var details = new List<string>();
        for (int index = 0; index < layout.Tables.Count; index++)
        {
            string csv = layout.Tables[index].ToCsv(new CsvSaveOptions().WithSpans(CsvSpanMode.Repeat));
            IReadOnlyList<IReadOnlyList<string>> grid = layout.Tables[index].ToGrid();
            files.Add(new LabsFile(Path.ChangeExtension(Rename(input.Name, $"table-{index + 1}"), ".csv"), Encoding.UTF8.GetBytes(csv)));
            details.Add($"Table {index + 1}: {grid.Count} row(s) of {(grid.Count == 0 ? 0 : grid[0].Count)} column(s)");
        }

        return new LabsOutput
        {
            Summary = layout.Tables.Count == 0
                ? $"No tables found in {(whole ? "the document" : $"page {input.Page + 1}")}. Open “Tables” from the documents (☰) and try again."
                : $"{layout.Tables.Count} table(s) as CSV; a table continued on the next page is one file, its repeated header dropped.",
            Text = files.Count == 0 ? null : Encoding.UTF8.GetString(files[0].Bytes),
            Files = files,
            Details = details,
        };
    }

    private static LabsOutput KeyValue()
    {
        using PdfDocument document = Invoice(PdfAConformance.None);
        byte[] bytes = Save(document);
        using PdfDocument invoice = PdfDocument.Open(bytes);
        var template = new ExtractionTemplate("Demo invoice",
        [
            new LabelRule("invoiceNumber", "Invoice No.:"),
            new LabelRule("issued", "Issued:"),
            new LabelRule("dueDate", "Due Date:"),
            new LabelRule("total", "Total Due") { ValuePattern = new Regex(@"\d[\d,]*\.\d{2}", RegexOptions.None, TimeSpan.FromSeconds(1)) },
            new TableRule("lines", ["Description", "Qty", "Amount"]),
        ]);
        ExtractionResult result = invoice.ExtractData(template);
        using var json = new MemoryStream();
        result.SaveJson(json);
        var details = result.Fields.Select(field => $"{field.Name} = {field.Value ?? "(missing)"} (page {field.PageIndex + 1}, confidence {field.Confidence.ToString("0.##", CultureInfo.InvariantCulture)})").ToList();
        details.AddRange(result.Tables.SelectMany(table => table.Rows.Select(row => $"{table.Name}: {string.Join(" | ", row)}")));
        return new LabsOutput
        {
            Summary = $"{result.Fields.Count(field => field.Value is not null)} of {result.Fields.Count} fields and {result.Tables.Sum(table => Math.Max(0, table.Rows.Count - 1))} line item(s) read by a template.",
            Pdf = new LabsFile("invoice.pdf", bytes),
            Files = [new LabsFile("invoice.data.json", json.ToArray())],
            Details = details,
        };
    }

    private static LabsOutput Xfdf(PdfDocument document, LabsInput input)
    {
        using var stream = new MemoryStream();
        document.SaveFormData(stream, new PdfFormDataOptions().WithFormat(PdfFormDataFormat.Xfdf).WithAnnotations().WithSourceFile(input.Name));
        byte[] xfdf = stream.ToArray();
        string text = Encoding.UTF8.GetString(xfdf);
        bool empty = !text.Contains("<field", StringComparison.Ordinal) && !text.Contains("<annots", StringComparison.Ordinal);
        return new LabsOutput
        {
            Summary = empty
                ? "The document has no form fields or markup annotations, so the XFDF is empty. Try “Form fields” or “Paper with a referee's annotations” from the documents (☰)."
                : $"Form data and annotations as XFDF ({Size(xfdf)}); another copy of the form imports it with ImportFormData.",
            Text = text,
            Files = [new LabsFile(Path.ChangeExtension(input.Name, ".xfdf"), xfdf)],
        };
    }

    // ---- Compare ----

    private static async Task<LabsOutput> Compare(LabsInput input)
    {
        byte[] original = await input.Http.GetByteArrayAsync(new Uri("documents/compare-original.pdf", UriKind.Relative)).ConfigureAwait(true);
        byte[] revised = await input.Http.GetByteArrayAsync(new Uri("documents/compare-revised.pdf", UriKind.Relative)).ConfigureAwait(true);
        using PdfDocument old = await input.Engine.OpenAsync(original).ConfigureAwait(true);
        using PdfDocument @new = await input.Engine.OpenAsync(revised).ConfigureAwait(true);
        TextComparison comparison = old.CompareText(@new);
        @new.AddComparisonMarkup(comparison, isNewSide: true);
        byte[] bytes = Save(@new);

        string overlay;
        double changed;
        int regions;
        using (VisualComparison visual = VisualComparison.Compare(old.Pages[0], @new.Pages[0], new VisualComparisonOptions().WithDpi(72)))
        using (var png = new MemoryStream())
        {
            visual.Overlay.SavePng(png);
            overlay = "data:image/png;base64," + Convert.ToBase64String(png.ToArray());
            changed = visual.ChangedFraction;
            regions = visual.ChangedRegions.Count;
        }

        return new LabsOutput
        {
            Summary = $"{comparison.Changes.Count} word change(s), highlighted on the revision; {changed.ToString("P1", CultureInfo.InvariantCulture)} of page 1's pixels differ in {regions} region(s). Overlay: old in red, new in cyan.",
            Pdf = new LabsFile("compare-revised-marked-up.pdf", bytes),
            Image = overlay,
            Details = [.. comparison.Changes.Select(change => $"{change.Kind}: “{change.OldText}” → “{change.NewText}”")],
        };
    }

    // ---- Shared ----

    private static PdfDocument Invoice(PdfAConformance conformance) => PdfDocument.Create(doc => doc
        .WithTitle("Invoice INV-2026-0042")
        .WithAuthor("Acme Instruments")
        .WithLanguage("en-US")
        .WithPdfAConformance(conformance)
        .Content(c =>
        {
            c.Heading(1, "Invoice");
            c.Paragraph("Acme Instruments, 1 Harbor Road, Springfield");
            c.Paragraph("Invoice No.: INV-2026-0042");
            c.Paragraph("Issued: 2026-12-01");
            c.Paragraph("Due Date: 2026-12-31");
            c.Table(t =>
            {
                t.Columns(ColumnWidth.Proportional(3), ColumnWidth.Proportional(1), ColumnWidth.Proportional(1));
                t.Header(h =>
                {
                    h.Cell("Description");
                    h.Cell("Qty");
                    h.Cell("Amount");
                });
                t.Row("Calibration service", "1", "150.00");
                t.Row("Probe, type K", "3", "57.57");
                t.Row("Shipping", "1", "20.00");
            });
            c.Paragraph("Total Due 270.81");
        }));

    private static LabsOutput Opened(PdfDocument result, LabsInput input, string suffix, string summary, bool full = false)
    {
        byte[] bytes = Save(result, full ? new PdfSaveOptions().WithIncrementalUpdate(false) : null);
        return new LabsOutput { Summary = $"{summary} ({Size(bytes)})", Pdf = new LabsFile(Rename(input.Name, suffix), bytes) };
    }

    private static byte[] Save(PdfDocument document, PdfSaveOptions? options = null)
    {
        using var stream = new MemoryStream();
        if (options is null)
        {
            document.Save(stream);
        }
        else
        {
            document.Save(stream, options);
        }

        return stream.ToArray();
    }

    private static void Lines(PdfCanvas canvas, PdfCanvasFont font, double size, double x, double y, params string[] lines)
    {
        canvas.BeginText();
        canvas.SetFont(font, size);
        canvas.MoveText(x, y);
        foreach (string line in lines)
        {
            canvas.ShowText(line);
            canvas.MoveText(0, -size * 1.6);
        }

        canvas.EndText();
    }

    private static List<string> Conformance(PdfDocument document) =>
        [.. document.Diagnostics.Where(d => d.Severity != DiagnosticSeverity.Information).Take(30).Select(Describe)];

    private static string Describe(Diagnostic diagnostic) => $"{diagnostic.Code}: {diagnostic.Message}";

    private static string Verdict(bool conformant, int violations) => conformant ? "no violations found" : $"{violations} violation(s)";

    private static string Label(PdfAConformance conformance) =>
        conformance.ToString().Replace("PdfA", "PDF/A-", StringComparison.Ordinal);

    private static string Label(PdfUAConformance conformance) =>
        conformance.ToString().Replace("PdfUA", "PDF/UA-", StringComparison.Ordinal);

    private static string Rename(string name, string suffix)
    {
        string stem = Path.GetFileNameWithoutExtension(name);
        return $"{(stem.Length == 0 ? "document" : stem)}-{suffix}.pdf";
    }

    private static string Size(byte[] bytes) => Size(bytes.LongLength);

    private static string Size(long length) => length < 1024
        ? $"{length} B"
        : length < 1024 * 1024
            ? $"{(length / 1024.0).ToString("0.0", CultureInfo.InvariantCulture)} KB"
            : $"{(length / (1024.0 * 1024)).ToString("0.0", CultureInfo.InvariantCulture)} MB";

    /// <summary>Shortens text for the panel's preview.</summary>
    /// <param name="text">The text.</param>
    /// <returns>At most a few thousand characters of it.</returns>
    public static string Preview(string text) =>
        text.Length <= PreviewCharacters ? text : string.Concat(text.AsSpan(0, PreviewCharacters), "\n…");
}
