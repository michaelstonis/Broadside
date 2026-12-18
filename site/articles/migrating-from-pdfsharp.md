---
title: "Migrating from PDFsharp"
---

# Migrating from PDFsharp

This guide maps the common tasks of PDFsharp to Broadside, task by task. The PDFsharp side was checked against [PDFsharp 6.5.1](https://www.nuget.org/packages/PDFsharp/6.5.1) and its [documentation](https://docs.pdfsharp.net/); see that documentation for PDFsharp's own code. The tables name the PDFsharp types a task uses, so that you can find the place in your code; they do not describe PDFsharp's behavior beyond that. MigraDoc, PDFsharp's companion layout library, is mapped where a task uses it.

Every piece of Broadside code on this page comes from the [`Migration`](https://github.com/michaelstonis/Broadside/tree/main/samples/guides/Migration) sample, which CI builds and runs on every change, so it compiles against the current API. The other guides go further into each task; the links in each section lead there.

## Packages and platforms

| PDFsharp | Broadside |
|---|---|
| `PDFsharp` (or the GDI+ or WPF build) | `Broadside`: reading, writing, editing, forms, signatures and text extraction |
| `PdfSharp.Cryptography` (signing) | Included in `Broadside` |
| `MigraDoc` (document layout) | `Broadside.Layout`: the [document builder](building-documents.md) and [flow layout](writing.md#flow-layout) |
| A font resolver for the Core build | Fonts are embedded from their bytes (`EmbedFont`); `Broadside.Fonts.Standard14` supplies metric twins of the Standard 14 fonts |
| None (pages cannot be rendered) | `Broadside.Rendering`, and one package per platform backend |

Broadside targets `net10.0` only. An application that runs on .NET Framework or .NET Standard 2.0 has to move to .NET 10 first. [Getting started](getting-started.md) lists the packages and how to install them.

## Concepts that differ

| Concept | PDFsharp | Broadside |
|---|---|---|
| Opening | `PdfReader.Open` with a `PdfDocumentOpenMode` (`Modify`, `Import`, `ReadOnly`) | `PdfDocument.Open`. There is no mode: every document can be read, changed and saved, and pages can be copied from any open document. |
| The document model | Objects read from the file | Live views over the file's objects: `PdfPage`, a form field or `Properties` reads and writes the underlying dictionaries, and the next save writes the change. |
| Damaged files | Handled by the parser | Repaired as the file is read, each repair recorded as a `Diagnostic` on `document.Diagnostics`; strict mode throws instead. |
| Coordinates | `XGraphics`: origin at the top left, y grows downward | PDF's own: origin at the bottom left, y grows upward. A `PdfRectangle` is two corners, `(left, bottom, right, top)`. |
| Units | `XUnit` (points, with conversions) | `double`, in points (1/72 inch) |
| Page indexes | `document.Pages[0]` is the first page | The same: `document.Pages[0]` is the first page |
| Drawing | `XGraphics.FromPdfPage`, with `XFont`, `XPen` and `XBrush` | `page.CreateCanvas()`, a `PdfCanvas` with PDF's operators: text objects, paths, colors and images |
| Type names | `PdfDocument`, `PdfPage` in `PdfSharp.Pdf` | `PdfDocument`, `PdfPage` in `Broadside`. While both libraries are referenced, use a namespace alias for one of them. |

## Tasks

| Task | PDFsharp | Broadside | Section |
|---|---|---|---|
| Open a file | `PdfReader.Open` | `PdfDocument.Open` | [Open a file](#open-a-file) |
| Open an encrypted file | `PdfReader.Open(path, password)` | `PdfOptions.WithPassword` | [Open an encrypted file](#open-an-encrypted-file) |
| Draw text and graphics | `XGraphics`, `DrawString`, `DrawLine` | `PdfCanvas`, `ShowText`, `MoveTo`, `LineTo`, `Stroke` | [Draw on a page](#draw-on-a-page) |
| Draw an image | `XImage.FromFile`, `DrawImage` | `CreateImageFromPng`, `CreateImageFromJpeg`, `DrawImage` | [Draw on a page](#draw-on-a-page) |
| Lay out a document | MigraDoc `Document`, `Section`, `Paragraph`, `Table` | The document builder (`Broadside.Layout`) | [Lay out a document](#lay-out-a-document) |
| Add, insert, remove and rotate pages | `AddPage`, `InsertPage`, `Pages.RemoveAt`, `page.Rotate` | `Pages.Add`, `Pages.Insert`, `Pages.Move`, `Pages.RemoveAt`, `page.Rotation` | [Edit pages](#edit-pages) |
| Merge and split | `PdfDocumentOpenMode.Import`, then `AddPage(importedPage)` | `PdfDocument.Merge`, `AppendPages`, `Split`, `ExtractPages` | [Merge and split](#merge-and-split) |
| Fill a form | `document.AcroForm.Fields` | `document.AcroForm`, `FindField`, `SetValue` | [Forms](#forms) |
| Encrypt | `SecuritySettings`, `SecurityHandler` | `PdfEncryptionOptions`, `PdfSaveOptions.WithEncryption` | [Encrypt](#encrypt) |
| Sign | `DigitalSignatureHandler.ForDocument`, `PdfSharpDefaultSigner` | `document.Sign`, `PdfCertificateSigner` | [Sign](#sign) |
| Read and write metadata | `document.Info` | `document.Properties` | [Metadata](#metadata) |
| Save | `document.Save` | `document.Save`, with `PdfSaveOptions` | [Save](#save) |

These tasks were chosen from the topics of PDFsharp's documentation (drawing, images, fonts, file input and output, encryption and signatures) and MigraDoc's, together with page operations, merging and forms, which applications built on PDFsharp do most often. Text extraction and rendering are not PDFsharp tasks; they are at the end of this page, under [What Broadside adds](#what-broadside-adds).

## Open a file

`PdfDocument.Open` takes a path, a stream or the file's bytes. The document reads lazily: pages and objects load when they are first used, so a stream has to stay open until the document is disposed. There is no open mode to choose: the same document can be read, changed and saved, and its pages can be copied into another document.

<!-- snippet: samples/guides/Migration/Program.cs#open -->
```csharp
using PdfDocument fromPath = PdfDocument.Open("report.pdf");                  // pages and objects load when first used
using PdfDocument fromBytes = PdfDocument.Open(File.ReadAllBytes("report.pdf"));
using FileStream stream = File.OpenRead("report.pdf");
using PdfDocument fromStream = PdfDocument.Open(stream);                     // the stream stays open until the document is disposed

Console.WriteLine($"{fromPath.Pages.Count} page(s), PDF {fromPath.Version}");
foreach (Diagnostic diagnostic in fromPath.Diagnostics)                      // repairs made while reading; none for a sound file
{
    Console.WriteLine($"{diagnostic.Severity} {diagnostic.Code}: {diagnostic.Message}");
}
```
<!-- endsnippet -->

Reading is lenient. A damaged file is repaired as it is read, and every repair is recorded in `Diagnostics`, so you can log what was wrong with a file. Strict mode throws at the first repair instead, for pipelines that should reject damaged input:

<!-- snippet: samples/guides/Migration/Program.cs#strict -->
```csharp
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
```
<!-- endsnippet -->

The [reading guide](reading.md#diagnostics-and-strict-mode) lists the diagnostics and the other options.

## Open an encrypted file

A password goes in `PdfOptions`. Broadside opens with the user password or the owner password and reports which one matched in `document.Security.Access`; the permissions the file grants the user are in `document.Permissions`.

<!-- snippet: samples/guides/Migration/Program.cs#password -->
```csharp
using PdfDocument document = PdfDocument.Open("report-protected.pdf", new PdfOptions().WithPassword("user-secret"));
Console.WriteLine($"Opened as {document.Security?.Access}; permissions: {document.Permissions}");
```
<!-- endsnippet -->

Files encrypted for certificates, and custom security handlers, are in the [reading guide](reading.md#passwords-and-certificates).

## Draw on a page

A page's canvas draws in PDF's terms rather than through a `System.Drawing`-style graphics object. The main differences for code that used `XGraphics`:

- The origin is the bottom-left corner of the page, and y grows upward. Code that measured from the top subtracts from `page.MediaBox.Height`.
- Text is drawn inside `BeginText` and `EndText`, from a baseline set with `MoveText`, rather than into a layout rectangle. For wrapped and aligned text, use the [document builder](#lay-out-a-document) or flow layout.
- A path is built with `MoveTo` and `LineTo` (or `Rectangle`, `CurveTo`), then painted with `Stroke` or `Fill`; colors and line width are canvas state rather than pen and brush objects.
- Fonts are document resources: a Standard 14 font from `GetStandard14Font`, or a TrueType or OpenType font from its bytes with `EmbedFont`, subset when the document is saved. No font resolver is involved.

<!-- snippet: samples/guides/Migration/Program.cs#canvas -->
```csharp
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
```
<!-- endsnippet -->

The [writing guide](writing.md) covers paths, text, fonts, images, transparency and SVG import. To draw an existing page onto another, as with `XPdfForm`, use `CreateFormXObject` and `DrawForm` ([Drawing a page onto another page](editing.md#drawing-a-page-onto-another-page)).

## Lay out a document

MigraDoc's role, documents described as sections, paragraphs and tables and then laid out into pages, is taken by the document builder in `Broadside.Layout`. Its output is tagged, with its fonts embedded, and it is an ordinary `PdfDocument` that can be edited, signed or saved as PDF/A afterward.

<!-- snippet: samples/guides/Migration/Program.cs#layout -->
```csharp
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
```
<!-- endsnippet -->

The [building documents guide](building-documents.md) covers headers and footers, page numbers, images, charts, barcodes, forms, Markdown and templates. Broadside does not write RTF.

## Edit pages

`document.Pages` is a list: `Add` and `Insert` take the new page's media box, and `Move` reorders without copying. Rotation is in degrees, clockwise.

<!-- snippet: samples/guides/Migration/Program.cs#pages -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
document.Pages.Insert(0, new PdfRectangle(0, 0, 595, 842));                   // a new, empty A4 first page
document.Pages.Move(3, 1);                                                    // the last page becomes the second
document.Pages[1].Rotation = 90;                                              // a quarter turn clockwise
document.Pages.RemoveAt(0);                                                   // and the new page goes again
document.Save("report-reordered.pdf");
```
<!-- endsnippet -->

Resizing pages, imposition and booklets are in the [editing guide](editing.md#reshaping-pages).

## Merge and split

There is no import mode. `PdfDocument.Merge` makes a new document from several, `AppendPages` copies pages into an open document, and `Split` and `ExtractPages` take C# ranges. Fonts, images, links, outlines and form fields are copied with their pages.

<!-- snippet: samples/guides/Migration/Program.cs#merge -->
```csharp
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
```
<!-- endsnippet -->

The [editing guide](editing.md#merging-and-splitting) shows how to write each shared resource once when merging.

## Forms

`document.AcroForm` is `null` when the file has no form. `FindField` takes the field's fully qualified name; `AllFields` lists every field, children of groups included. Setting a value regenerates the field's appearance, so the value shows in every viewer without relying on `NeedAppearances`.

<!-- snippet: samples/guides/Migration/Program.cs#form-read -->
```csharp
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
```
<!-- endsnippet -->

<!-- snippet: samples/guides/Migration/Program.cs#form-fill -->
```csharp
using PdfDocument document = PdfDocument.Open("application.pdf");
PdfAcroForm form = document.AcroForm!;
((PdfTextField)form.FindField("name")!).SetValue("Ada Lovelace");               // regenerates the field's appearance
((PdfCheckBoxField)form.FindField("agree")!).SetChecked(true);
document.Save("application-filled.pdf");

document.Flatten();                                                           // the appearances become page content
document.Save("application-flattened.pdf");
```
<!-- endsnippet -->

New fields are added through `CreateAcroForm`:

<!-- snippet: samples/guides/Migration/Program.cs#form-create -->
```csharp
using PdfDocument document = PdfDocument.Create();
PdfPage page = document.Pages[0];
PdfAcroForm form = document.CreateAcroForm();
form.AddTextField("name", page, new PdfRectangle(72, 700, 372, 724));          // left, bottom, right, top in points
form.AddCheckBox("agree", page, new PdfRectangle(72, 660, 90, 678));
document.Save("new-form.pdf");
```
<!-- endsnippet -->

The [editing guide](editing.md#forms) covers every field type, FDF and XFDF data, and form scripts.

## Encrypt

Encryption is a save option. AES-256 is the default algorithm; the permissions are a flags enum rather than one property per permission.

<!-- snippet: samples/guides/Migration/Program.cs#encrypt -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
var encryption = new PdfEncryptionOptions(userPassword: "user-secret", ownerPassword: "owner-secret")
    .WithAlgorithm(PdfEncryptionAlgorithm.Aes256)
    .WithPermissions(PdfPermissions.Print | PdfPermissions.Extract);
document.Save("report-encrypted.pdf", new PdfSaveOptions().WithEncryption(encryption));
```
<!-- endsnippet -->

## Sign

`document.Sign` writes the document and its signature to a stream as an incremental update. The signer is a `PdfCertificateSigner` over an `X509Certificate2` with its private key, or your own `IPdfSigner` for a hardware token or a remote service. Validation is built in:

<!-- snippet: samples/guides/Migration/Program.cs#sign -->
```csharp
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
```
<!-- endsnippet -->

Timestamps, long-term validation data, external and deferred signing are in the [signatures guide](signatures.md).

## Metadata

`document.Properties` reads and writes the title, author, subject, keywords and dates. Setting a property updates the XMP metadata and the document information dictionary together, so the two agree.

<!-- snippet: samples/guides/Migration/Program.cs#metadata -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
Console.WriteLine($"Title: {document.Properties.Title}, author: {document.Properties.Author}");
document.Properties.Title = "Quarterly report";                               // the information dictionary and XMP, kept in step
document.Properties.Author = "Acme Analytics";
document.Save("report-titled.pdf");
```
<!-- endsnippet -->

## Save

`Save` takes a path or a stream and writes a complete new file. `PdfSaveOptions` selects an incremental update instead (the changes appended to the original bytes, which keeps existing signatures valid), cross-reference streams with object streams for smaller files, and the removal of objects nothing refers to.

<!-- snippet: samples/guides/Migration/Program.cs#save -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
document.Properties.Subject = "Sales";

document.Save("report-full.pdf");                                                       // a complete new file
document.Save("report-appended.pdf", new PdfSaveOptions().WithIncrementalUpdate(true));  // the changes appended to the original bytes
document.Save("report-compact.pdf", new PdfSaveOptions()
    .WithCrossReferenceLayout(PdfCrossReferenceLayout.StreamWithObjectStreams)
    .WithRemoveUnreachableObjects(true));

using var memory = new MemoryStream();
document.Save(memory);                                                                  // any writable stream
```
<!-- endsnippet -->

A save raises the file's PDF version to what its features need, with a `VersionRaised` diagnostic. The [editing guide](editing.md#incremental-and-full-saves) explains incremental and full saves.

## What Broadside adds

Two tasks have no PDFsharp counterpart. Text extraction returns each page's text with the position of every word and glyph:

<!-- snippet: samples/guides/Migration/Program.cs#text -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
for (int i = 0; i < document.Pages.Count; i++)                               // page indexes start at 0
{
    TextPage text = document.Pages[i].ExtractText();
    Console.WriteLine($"Page {i + 1}: {text.PlainText}");
}
```
<!-- endsnippet -->

And `Broadside.Rendering` draws pages to images:

<!-- snippet: samples/guides/Migration/Program.cs#render -->
```csharp
PdfOptions options = new PdfOptions().UseStandard14Fonts();                  // glyphs for fonts a file uses without embedding them
using PdfDocument document = PdfDocument.Open("report.pdf", options);
using var rasterizer = new SoftwareRasterizer();
using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(150));
bitmap.SavePng("report-page1.png");
```
<!-- endsnippet -->

The [extracting text](extracting-text.md) and [rendering](rendering.md) guides cover both.

## What Broadside does not do

- **.NET Framework and .NET Standard.** Broadside targets `net10.0` only.
- **One drawing model for screen, printer and PDF.** Broadside has no `System.Drawing`-style graphics object shared with a window or a printer. It renders PDF pages to bitmaps instead, and its viewer controls display them.
- **RTF output.** MigraDoc's RTF renderer has no Broadside equivalent; Broadside writes PDF.
- **Complex scripts.** Text layout does not shape Indic, Southeast Asian and other complex scripts ([#230](https://github.com/michaelstonis/Broadside/issues/230)).

Everything else Broadside does not do yet is in the [known limitations](https://github.com/michaelstonis/Broadside/blob/main/docs/known-limitations.md), each item with the issue that tracks it.
