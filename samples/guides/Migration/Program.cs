using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Broadside;
using Broadside.Diagnostics;
using Broadside.Fonts;
using Broadside.Forms;
using Broadside.Graphics;
using Broadside.Images;
using Broadside.Layout.Flow;
using Broadside.Rendering;
using Broadside.Samples;
using Broadside.Signatures;
using Broadside.Text;

Sample.Start("Migration");

using X509Certificate2 certificate = SelfSigned("CN=Migration sample signer");
WriteInputs();

Open();
OpenStrictly();
OpenWithAPassword();
ExtractText();
ExtractWords();
ExtractImages();
ReadAndWriteMetadata();
DrawOnACanvas();
BuildWithLayout();
EditPages();
MergeAndSplit();
ReadFormFields();
FillAndFlattenAForm();
CreateAForm();
Sign(certificate);
Encrypt();
SaveInEveryWay();
Render();

// run-samples.sh checks the files a sample leaves with qpdf, which cannot open these two without their user password.
File.Delete("report-protected.pdf");
File.Delete("report-encrypted.pdf");
Sample.Finish();

static void Open()
{
    #region open
    using PdfDocument fromPath = PdfDocument.Open("report.pdf");                  // pages and objects load when first used
    using PdfDocument fromBytes = PdfDocument.Open(File.ReadAllBytes("report.pdf"));
    using FileStream stream = File.OpenRead("report.pdf");
    using PdfDocument fromStream = PdfDocument.Open(stream);                     // the stream stays open until the document is disposed

    Console.WriteLine($"{fromPath.Pages.Count} page(s), PDF {fromPath.Version}");
    foreach (Diagnostic diagnostic in fromPath.Diagnostics)                      // repairs made while reading; none for a sound file
    {
        Console.WriteLine($"{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
    }
    #endregion

    Sample.Expect(fromPath.Pages.Count == 3 && fromBytes.Pages.Count == 3 && fromStream.Pages.Count == 3, "three pages from every source");
    Sample.Expect(fromPath.Diagnostics.Count == 0, "no repairs");
}

static void OpenStrictly()
{
    #region strict
    // Reading is lenient by default: damage is repaired and recorded. Strict mode throws at the first repair instead.
    try
    {
        using PdfDocument document = PdfDocument.Open("damaged.pdf", new PdfOptions().UseStrict());
    }
    catch (DiagnosticException ex)
    {
        Console.WriteLine($"Rejected: {ex.Diagnostic.Code}");
    }

    using PdfDocument repaired = PdfDocument.Open("damaged.pdf");                 // the same file, read leniently
    Console.WriteLine($"Opened with {repaired.Diagnostics.Count} repair(s)");
    #endregion

    Sample.Expect(repaired.Diagnostics.Count > 0, "the damaged file opens with repairs");
}

static void OpenWithAPassword()
{
    #region password
    using PdfDocument document = PdfDocument.Open("report-protected.pdf", new PdfOptions().WithPassword("user-secret"));
    Console.WriteLine($"Opened as {document.Security?.Access}; permissions: {document.Permissions}");
    #endregion

    Sample.Expect(document.Security?.Access == PdfAccessLevel.User && document.Pages.Count == 3, "opened with the user password");
}

static void ExtractText()
{
    #region text
    using PdfDocument document = PdfDocument.Open("report.pdf");
    for (int i = 0; i < document.Pages.Count; i++)                               // page indexes start at 0
    {
        TextPage text = document.Pages[i].ExtractText();
        Console.WriteLine($"Page {i + 1}: {text.PlainText}");
    }
    #endregion

    Sample.Expect(document.Pages[1].ExtractText().PlainText.Contains("Report, page 2", StringComparison.Ordinal), "the second page's text");
}

static void ExtractWords()
{
    #region words
    using PdfDocument document = PdfDocument.Open("text-standard14.pdf");
    TextPage text = document.Pages[0].ExtractText();
    foreach (TextWord word in text.Words)
    {
        PdfRectangle box = word.Quad.Bounds;                                     // page space: points, origin at the bottom left
        Console.WriteLine($"'{text.GetWordText(word)}' at ({box.Left:0.#}, {box.Bottom:0.#}), {box.Width:0.#} x {box.Height:0.#}");
    }

    TextGlyph first = text.Glyphs[0];                                            // one glyph per character drawn, with its font and size
    Console.WriteLine($"The first glyph is {text.GetGlyphText(first)} in {first.Font.BaseFont} at {first.FontSize} points");
    #endregion

    Sample.Expect(text.Words.Count == 2 && text.GetWordText(text.Words[1]).SequenceEqual("Broadside"), "two words");
}

static void ExtractImages()
{
    #region images
    using PdfDocument document = PdfDocument.Open("report.pdf");
    foreach (ExtractedImage placed in document.Pages[0].ExtractImages())
    {
        PdfImage image = placed.Image;                                           // the image object; placed.Bounds is where it is drawn
        Console.WriteLine($"{image.Width} x {image.Height} pixels, drawn at {placed.Bounds}");
        DecodedImage? pixels = image.Decode();                                   // the samples, every filter undone
        Console.WriteLine($"Decoded: {pixels is not null}");
    }
    #endregion

    Sample.Expect(document.Pages[0].ExtractImages().Count == 1, "one image on the first page");
}

static void ReadAndWriteMetadata()
{
    #region metadata
    using PdfDocument document = PdfDocument.Open("report.pdf");
    Console.WriteLine($"Title: {document.Properties.Title}, author: {document.Properties.Author}");
    document.Properties.Title = "Quarterly report";                               // the information dictionary and XMP, kept in step
    document.Properties.Author = "Acme Analytics";
    document.Save("report-titled.pdf");
    #endregion

    using PdfDocument saved = PdfDocument.Open("report-titled.pdf");
    Sample.Expect(saved.Properties.Title == "Quarterly report" && saved.Properties.Author == "Acme Analytics", "the saved properties");
}

static void DrawOnACanvas()
{
    #region canvas
    using PdfDocument document = PdfDocument.Create();                            // one empty US Letter page, 612 x 792 points
    PdfPage page = document.Pages[0];
    PdfCanvasFont helvetica = document.GetStandard14Font(Standard14Font.Helvetica);
    PdfImage logo = document.CreateImageFromPng(File.ReadAllBytes("logo.png"));

    using (PdfCanvas canvas = page.CreateCanvas())
    {
        // PDF's coordinates: the origin is the page's bottom-left corner and y grows upward.
        double top = page.MediaBox.Height - 72;

        canvas.BeginText();
        canvas.SetFont(helvetica, 18);
        canvas.MoveText(72, top - 18);                                          // the text's baseline
        canvas.ShowText("Quarterly report");
        canvas.EndText();

        canvas.SetStrokeColor(PdfColor.FromRgb(0, 0.3f, 0.7f));
        canvas.SetLineWidth(1);
        canvas.MoveTo(72, top - 30);
        canvas.LineTo(540, top - 30);
        canvas.Stroke();

        canvas.DrawImage(logo, 72, top - 140, 96, 96 * logo.Height / logo.Width);  // x, y of the bottom-left corner, width, height
    }

    document.Save("canvas.pdf");
    #endregion

    using PdfDocument saved = PdfDocument.Open("canvas.pdf");
    Sample.Expect(saved.Pages[0].ExtractText().PlainText == "Quarterly report", "the drawn text");
    Sample.Expect(saved.Pages[0].ExtractImages().Count == 1, "the drawn image");
}

static void BuildWithLayout()
{
    #region layout
    // Broadside.Layout: paragraphs wrap and break across pages, tables repeat their header rows.
    using PdfDocument document = PdfDocument.Create(doc => doc
        .WithTitle("Quarterly report")
        .WithLanguage("en-US")
        .Content(c =>
        {
            c.Heading(1, "Quarterly report");
            c.Paragraph("Sales rose in every region. The table lists units shipped.").Justify();
            c.Table(t =>
            {
                t.Columns(ColumnWidth.Proportional(2), ColumnWidth.Proportional(1));
                t.Header(h =>
                {
                    h.Cell("Region");
                    h.Cell("Units").AlignRight();
                });
                t.Row(r =>
                {
                    r.Cell("North");
                    r.Cell("1,250").AlignRight();
                });
                t.Row(r =>
                {
                    r.Cell("South");
                    r.Cell("980").AlignRight();
                });
            });
        }));

    document.Save("layout.pdf");
    #endregion

    using PdfDocument saved = PdfDocument.Open("layout.pdf");
    Sample.Expect(saved.StructureTree is not null, "the built document is tagged");
    Sample.Expect(saved.Pages[0].ExtractText().PlainText.Contains("North", StringComparison.Ordinal), "the table reads back");
}

static void EditPages()
{
    #region pages
    using PdfDocument document = PdfDocument.Open("report.pdf");
    document.Pages.Insert(0, new PdfRectangle(0, 0, 595, 842));                   // a new, empty A4 first page
    document.Pages.Move(3, 1);                                                    // the last page becomes the second
    document.Pages[1].Rotation = 90;                                              // a quarter turn clockwise
    document.Pages.RemoveAt(0);                                                   // and the new page goes again
    document.Save("report-reordered.pdf");
    #endregion

    using PdfDocument saved = PdfDocument.Open("report-reordered.pdf");
    Sample.Expect(saved.Pages.Count == 3 && saved.Pages[0].Rotation == 90, "three pages, the first rotated");
    Sample.Expect(saved.Pages[0].ExtractText().PlainText.Contains("Report, page 3", StringComparison.Ordinal), "the pages moved");
}

static void MergeAndSplit()
{
    #region merge
    using PdfDocument report = PdfDocument.Open("report.pdf");
    using PdfDocument appendix = PdfDocument.Open("appendix.pdf");

    using (PdfDocument merged = PdfDocument.Merge(report, appendix))              // a new document: pages, fonts, links, outlines, fields
    {
        merged.Save("report-with-appendix.pdf");
    }

    report.AppendPages(appendix, 0..1);                                           // or copy pages into an open document
    report.Save("report-plus-one.pdf");

    using PdfDocument whole = PdfDocument.Open("report-with-appendix.pdf");
    IReadOnlyList<PdfDocument> parts = whole.Split(0..3, 3..);                    // one new document per range
    for (int i = 0; i < parts.Count; i++)
    {
        using PdfDocument part = parts[i];
        part.Save($"part{i + 1}.pdf");
    }

    using PdfDocument lastPage = whole.ExtractPages(^1..);
    lastPage.Save("last-page.pdf");
    #endregion

    Sample.Expect(whole.Pages.Count == 5, "five pages merged");
    using PdfDocument plusOne = PdfDocument.Open("report-plus-one.pdf");
    Sample.Expect(plusOne.Pages.Count == 4, "one page appended");
    using PdfDocument part2 = PdfDocument.Open("part2.pdf");
    Sample.Expect(part2.Pages.Count == 2, "the appendix split off");
}

static void ReadFormFields()
{
    #region form-read
    using PdfDocument document = PdfDocument.Open("application.pdf");
    if (document.AcroForm is PdfAcroForm form)
    {
        foreach (PdfField field in form.AllFields)                               // every field, children of groups included
        {
            string value = field switch
            {
                PdfTextField text => text.Value ?? "",
                PdfCheckBoxField box => box.IsChecked ? "checked" : "not checked",
                _ => field.Kind.ToString(),
            };
            Console.WriteLine($"{field.FullyQualifiedName} ({field.FieldType}): {value}");
        }
    }
    #endregion

    Sample.Expect(document.AcroForm!.AllFields.Count == 2, "two fields");
}

static void FillAndFlattenAForm()
{
    #region form-fill
    using PdfDocument document = PdfDocument.Open("application.pdf");
    PdfAcroForm form = document.AcroForm!;
    ((PdfTextField)form.FindField("name")!).SetValue("Ada Lovelace");               // regenerates the field's appearance
    ((PdfCheckBoxField)form.FindField("agree")!).SetChecked(true);
    document.Save("application-filled.pdf");

    document.Flatten();                                                           // the appearances become page content
    document.Save("application-flattened.pdf");
    #endregion

    using PdfDocument filled = PdfDocument.Open("application-filled.pdf");
    Sample.Expect(((PdfTextField)filled.AcroForm!.FindField("name")!).Value == "Ada Lovelace", "the filled value");
    using PdfDocument flat = PdfDocument.Open("application-flattened.pdf");
    Sample.Expect(flat.Pages[0].ExtractText().PlainText.Contains("Ada Lovelace", StringComparison.Ordinal), "the flattened value");
}

static void CreateAForm()
{
    #region form-create
    using PdfDocument document = PdfDocument.Create();
    PdfPage page = document.Pages[0];
    PdfAcroForm form = document.CreateAcroForm();
    form.AddTextField("name", page, new PdfRectangle(72, 700, 372, 724));          // left, bottom, right, top in points
    form.AddCheckBox("agree", page, new PdfRectangle(72, 660, 90, 678));
    document.Save("new-form.pdf");
    #endregion

    using PdfDocument saved = PdfDocument.Open("new-form.pdf");
    Sample.Expect(saved.AcroForm!.AllFields.Count == 2, "two fields created");
}

static void Sign(X509Certificate2 certificate)
{
    #region sign
    using PdfDocument document = PdfDocument.Open("report.pdf");
    var signer = new PdfCertificateSigner(certificate);                          // an X509Certificate2 with its private key
    PdfSignatureOptions options = new PdfSignatureOptions()
        .WithSubFilter(PdfSignatureSubFilter.EtsiCadesDetached)                  // PAdES
        .WithReason("Approved")
        .WithAppearance(new PdfSignatureAppearance(pageIndex: 0, new PdfRectangle(72, 72, 272, 122)).WithText("Approved"));

    using (FileStream output = File.Create("report-signed.pdf"))
    {
        document.Sign(output, signer, options);                                   // written as an incremental update
    }

    using PdfDocument signed = PdfDocument.Open("report-signed.pdf");
    foreach (PdfSignatureValidation result in signed.ValidateSignatures(new PdfSignatureValidationOptions().WithTrustAnchors(certificate)))
    {
        Console.WriteLine($"{result.Status}, covers the whole file: {result.CoversWholeFile}");
    }
    #endregion

    Sample.Expect(signed.ValidateSignatures(new PdfSignatureValidationOptions().WithTrustAnchors(certificate))[0].Status == PdfSignatureStatus.Valid, "the signature is valid");
}

static void Encrypt()
{
    #region encrypt
    using PdfDocument document = PdfDocument.Open("report.pdf");
    var encryption = new PdfEncryptionOptions(userPassword: "user-secret", ownerPassword: "owner-secret")
        .WithAlgorithm(PdfEncryptionAlgorithm.Aes256)
        .WithPermissions(PdfPermissions.Print | PdfPermissions.Extract);
    document.Save("report-encrypted.pdf", new PdfSaveOptions().WithEncryption(encryption));
    #endregion

    using PdfDocument saved = PdfDocument.Open("report-encrypted.pdf", new PdfOptions().WithPassword("user-secret"));
    Sample.Expect(saved.IsEncrypted && !saved.Permissions.HasFlag(PdfPermissions.Modify), "encrypted, without the right to modify");
}

static void SaveInEveryWay()
{
    #region save
    using PdfDocument document = PdfDocument.Open("report.pdf");
    document.Properties.Subject = "Sales";

    document.Save("report-full.pdf");                                                       // a complete new file
    document.Save("report-appended.pdf", new PdfSaveOptions().WithIncrementalUpdate(true));  // the changes appended to the original bytes
    document.Save("report-compact.pdf", new PdfSaveOptions()
        .WithCrossReferenceLayout(PdfCrossReferenceLayout.StreamWithObjectStreams)
        .WithRemoveUnreachableObjects(true));

    using var memory = new MemoryStream();
    document.Save(memory);                                                                  // any writable stream
    #endregion

    using PdfDocument appended = PdfDocument.Open("report-appended.pdf");
    Sample.Expect(appended.Revisions.Count == 2 && appended.Properties.Subject == "Sales", "the incremental save adds a revision");
    Sample.Expect(memory.Length > 0, "the stream save");
}

static void Render()
{
    #region render
    PdfOptions options = new PdfOptions().UseStandard14Fonts();                  // glyphs for fonts a file uses without embedding them
    using PdfDocument document = PdfDocument.Open("report.pdf", options);
    using var rasterizer = new SoftwareRasterizer();
    using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(150));
    bitmap.SavePng("report-page1.png");
    #endregion

    Sample.Expect(new FileInfo("report-page1.png").Length > 0, "the rendered page");
}

// The input files: a three-page report with an image on its first page, an encrypted copy of it, a two-page appendix and a form with
// two fields.
static void WriteInputs()
{
    WriteText("report.pdf", withImage: true, "Report, page 1", "Report, page 2", "Report, page 3");
    WriteText("appendix.pdf", withImage: false, "Appendix, page 1", "Appendix, page 2");

    using (PdfDocument report = PdfDocument.Open("report.pdf"))
    {
        report.Save("report-protected.pdf", new PdfSaveOptions().WithEncryption(new PdfEncryptionOptions("user-secret", "owner-secret")));
    }

    using PdfDocument application = PdfDocument.Create();
    PdfAcroForm form = application.CreateAcroForm();
    form.AddTextField("name", application.Pages[0], new PdfRectangle(72, 700, 372, 724));
    form.AddCheckBox("agree", application.Pages[0], new PdfRectangle(72, 660, 90, 678));
    application.Save("application.pdf");
}

static void WriteText(string path, bool withImage, params string[] pages)
{
    using PdfDocument document = PdfDocument.Create();
    PdfCanvasFont font = document.GetStandard14Font(Standard14Font.Helvetica);
    for (int i = 0; i < pages.Length; i++)
    {
        PdfPage page = i == 0 ? document.Pages[0] : document.Pages.Add(new PdfRectangle(0, 0, 612, 792));
        using PdfCanvas canvas = page.CreateCanvas();
        canvas.BeginText();
        canvas.SetFont(font, 14);
        canvas.MoveText(72, 720);
        canvas.ShowText(pages[i]);
        canvas.EndText();
        if (withImage && i == 0)
        {
            PdfImage checker = document.CreateImage([0, 255, 255, 0], new PdfImageLayout(2, 2, PdfDeviceGrayColorSpace.Instance), PdfImageCompression.Flate);
            canvas.DrawImage(checker, 72, 500, 100, 100);
        }
    }

    document.Save(path);
}

static X509Certificate2 SelfSigned(string subject)
{
    using var key = RSA.Create(2048);
    var request = new CertificateRequest(subject, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.NonRepudiation, critical: true));
    return request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
}
