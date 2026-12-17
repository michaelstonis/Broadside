---
title: "Migrating from iText"
---

# Migrating from iText

This guide maps the common tasks of iText Core for .NET to Broadside, task by task. The iText side was checked against [iText Core 9.8.1](https://www.nuget.org/packages/itext/9.8.1) (the `itext` package) with its [knowledge base](https://kb.itextpdf.com/itext/) and [API reference](https://api.itextpdf.com/iText/dotnet/); see those for iText's own code. The tables name the iText types a task uses, so that you can find the place in your code; they do not describe iText's behavior beyond that. iText's add-ons are mentioned only where a task needs one.

Every piece of Broadside code on this page comes from the [`Migration`](https://github.com/michaelstonis/Broadside/tree/main/samples/guides/Migration) sample, which CI builds and runs on every change, so it compiles against the current API. The other guides go further into each task; the links in each section lead there.

## Packages and platforms

| iText | Broadside |
|---|---|
| `itext` (kernel, layout, forms, signatures) | `Broadside`: reading, writing, editing, forms, signatures and text extraction; `Broadside.Layout` for the [document builder](building-documents.md) |
| `itext.bouncy-castle-adapter` (signing and encryption) | Included in `Broadside`, on .NET's own cryptography |
| None in iText Core (pages are not rendered) | `Broadside.Rendering`, and one package per platform backend |

Broadside targets `net10.0` only. An application that runs on .NET Framework has to move to .NET 10 first. [Getting started](getting-started.md) lists the packages and how to install them.

## Concepts that differ

| Concept | iText | Broadside |
|---|---|---|
| Opening and writing | A `PdfDocument` over a `PdfReader`, a `PdfWriter` or both (stamping); the output is written when the document is closed | `PdfDocument.Open` or `PdfDocument.Create`. Every document can be read and changed; `Save` writes it, as many times and to as many places as you like, and `Dispose` releases it. |
| Incremental updates | `StampingProperties.UseAppendMode()` | `PdfSaveOptions.WithIncrementalUpdate(true)`, chosen at save time |
| The document model | `PdfDictionary`, `PdfArray` and the other `PdfObject` types, with `PdfPage` and others over them | The same split in two layers: `Cos*` types for the file's objects, and `Pdf*` types that are live views over them. |
| Damaged files | Handled by the reader | Repaired as the file is read, each repair recorded as a `Diagnostic` on `document.Diagnostics`; strict mode throws instead. |
| Page numbers | `GetPage(1)` is the first page; `GetNumberOfPages()` | `document.Pages[0]` is the first page; `document.Pages.Count`. Ranges are C# ranges: `Split(0..3, 3..)`. |
| Rectangles | `Rectangle(x, y, width, height)` | `PdfRectangle(left, bottom, right, top)`: two corners |
| Coordinates | PDF's own: origin at the bottom left | The same |
| Canvas | `iText.Kernel.Pdf.Canvas.PdfCanvas` | `Broadside.Graphics.PdfCanvas`, from `page.CreateCanvas()`, with the same PDF operators |
| Type names | `PdfDocument`, `PdfPage`, `PdfCanvas`, `PdfReader`, `PdfWriter` | `PdfDocument`, `PdfPage` and `PdfCanvas` exist in Broadside too. While both libraries are referenced, use a namespace alias for one of them. |

## Tasks

| Task | iText | Broadside | Section |
|---|---|---|---|
| Open a file | `new PdfDocument(new PdfReader(path))` | `PdfDocument.Open` | [Open a file](#open-a-file) |
| Open an encrypted file | `ReaderProperties.SetPassword` | `PdfOptions.WithPassword` | [Open an encrypted file](#open-an-encrypted-file) |
| Extract text | `PdfTextExtractor.GetTextFromPage`, with a strategy such as `LocationTextExtractionStrategy` | `page.ExtractText()` | [Extract text](#extract-text) |
| Lay out a document | `Document`, `Paragraph`, `Table` in `iText.Layout` | The document builder (`Broadside.Layout`) | [Lay out a document](#lay-out-a-document) |
| Draw on a page | `PdfCanvas`, `BeginText`, `ShowText`, `MoveTo`, `LineTo`, `Stroke` | `PdfCanvas`, the same operators | [Draw on a page](#draw-on-a-page) |
| Add, move, remove and rotate pages | `AddNewPage`, `MovePage`, `RemovePage`, `page.SetRotation` | `Pages.Add`, `Pages.Insert`, `Pages.Move`, `Pages.RemoveAt`, `page.Rotation` | [Edit pages](#edit-pages) |
| Merge and split | `PdfMerger`, `CopyPagesTo`, `PdfSplitter` | `PdfDocument.Merge`, `AppendPages`, `Split`, `ExtractPages` | [Merge and split](#merge-and-split) |
| Fill and flatten a form | `PdfAcroForm.GetAcroForm`, `GetField`, `SetValue`, `FlattenFields` | `document.AcroForm`, `FindField`, `SetValue`, `Flatten` | [Forms](#forms) |
| Sign | `PdfSigner`, `SignDetached`, `IExternalSignature` | `document.Sign`, `PdfCertificateSigner`, `IPdfSigner` | [Sign](#sign) |
| Encrypt | `WriterProperties.SetStandardEncryption` | `PdfEncryptionOptions`, `PdfSaveOptions.WithEncryption` | [Encrypt](#encrypt) |
| Read and write metadata | `GetDocumentInfo()` | `document.Properties` | [Metadata](#metadata) |
| Save, in full or as an incremental update | `PdfWriter`, `StampingProperties.UseAppendMode()`, `Close()` | `document.Save`, with `PdfSaveOptions` | [Save](#save) |

These tasks were chosen from the chapters of iText's knowledge base that cover iText Core (opening and stamping, text extraction, layout, the canvas, page operations, merging, forms, signatures, encryption and metadata). The add-ons, such as HTML conversion and OCR, are separate products; [What Broadside does not do](#what-broadside-does-not-do) says where Broadside stands on them.

## Open a file

`PdfDocument.Open` takes a path, a stream or the file's bytes. There is no reader-writer pair: the document is read lazily (pages and objects load when they are first used, so a stream has to stay open until the document is disposed), and it can be changed and saved without being opened differently.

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

Reading is lenient. A damaged file is repaired as it is read, and every repair is recorded in `Diagnostics`. Strict mode throws at the first repair instead:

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

A password goes in `PdfOptions`, as a string. Broadside opens with the user password or the owner password and reports which one matched in `document.Security.Access`; the permissions the file grants are in `document.Permissions`.

<!-- snippet: samples/guides/Migration/Program.cs#password -->
```csharp
using PdfDocument document = PdfDocument.Open("report-protected.pdf", new PdfOptions().WithPassword("user-secret"));
Console.WriteLine($"Opened as {document.Security?.Access}; permissions: {document.Permissions}");
```
<!-- endsnippet -->

Files encrypted for certificates, and custom security handlers, are in the [reading guide](reading.md#passwords-and-certificates).

## Extract text

There are no extraction strategies to choose from. `ExtractText` returns a `TextPage`: its plain text, and every word and glyph with its position, font and size. A tagged page reads in the order of its structure tree; an untagged one in the order its content draws, and the [layout tree](extracting-text.md#the-layout-tree) finds its reading order.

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

<!-- snippet: samples/guides/Migration/Program.cs#words -->
```csharp
using PdfDocument document = PdfDocument.Open("text-standard14.pdf");
TextPage text = document.Pages[0].ExtractText();
foreach (TextWord word in text.Words)
{
    PdfRectangle box = word.Quad.Bounds;                                     // page space: points, origin at the bottom left
    Console.WriteLine($"'{text.GetWordText(word)}' at ({box.Left:0.#}, {box.Bottom:0.#}), {box.Width:0.#} x {box.Height:0.#}");
}

TextGlyph first = text.Glyphs[0];                                            // one glyph per character drawn, with its font and size
Console.WriteLine($"The first glyph is {text.GetGlyphText(first)} in {first.Font.BaseFont} at {first.FontSize} points");
```
<!-- endsnippet -->

The [extracting text guide](extracting-text.md) covers reading order, the layout tree, tables, search, and Markdown, JSON and HTML output.

## Lay out a document

The role of `iText.Layout`, a document described as paragraphs, lists and tables and laid out into pages, is taken by the document builder in `Broadside.Layout`. Its output is tagged, with its fonts embedded, and it is an ordinary `PdfDocument` that can be edited, signed or saved as PDF/A afterward.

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

The [building documents guide](building-documents.md) covers headers and footers, page numbers, images, charts, barcodes, forms, Markdown and templates.

## Draw on a page

A page's canvas has the PDF operators you know from iText's `PdfCanvas`, in the same coordinates. Fonts and images are document resources: `GetStandard14Font`, `EmbedFont` (subset when the document is saved), `CreateImageFromPng` and `CreateImageFromJpeg`.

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

The [writing guide](writing.md) covers paths, text, fonts, images, transparency and SVG import. To draw a page onto another, as with `PdfPage.CopyAsFormXObject`, use `CreateFormXObject` and `DrawForm` ([Drawing a page onto another page](editing.md#drawing-a-page-onto-another-page)).

## Edit pages

`document.Pages` is a list with zero-based indexes: `Add` and `Insert` take the new page's media box, and `Move` reorders without copying. Rotation is in degrees, clockwise.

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

Resizing pages, stamps, imposition and booklets are in the [editing guide](editing.md#reshaping-pages).

## Merge and split

`PdfDocument.Merge` makes a new document from several, `AppendPages` copies pages into an open document, and `Split` and `ExtractPages` take C# ranges. Fonts, images, links, outlines and form fields are copied with their pages.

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

`document.AcroForm` is `null` when the file has no form. `FindField` takes the field's fully qualified name; `AllFields` lists every field, children of groups included. Setting a value regenerates the field's appearance, and `Flatten` draws every field into its page and removes the form.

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

## Sign

`document.Sign` writes the document and its signature to a stream as an incremental update; there is no separate signer object that owns the reader and the output. The signer is a `PdfCertificateSigner` over an `X509Certificate2` with its private key, or your own `IPdfSigner` for a hardware token or a remote service (the counterpart of `IExternalSignature`). There is no estimated signature size to pass.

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

Timestamps, long-term validation data (PAdES B-LT and B-LTA), external and deferred signing, remote signing services and validation against EU trusted lists are in the [signatures guide](signatures.md).

## Encrypt

Encryption is a save option rather than a writer property. AES-256 is the default algorithm; the permissions are a flags enum.

<!-- snippet: samples/guides/Migration/Program.cs#encrypt -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
var encryption = new PdfEncryptionOptions(userPassword: "user-secret", ownerPassword: "owner-secret")
    .WithAlgorithm(PdfEncryptionAlgorithm.Aes256)
    .WithPermissions(PdfPermissions.Print | PdfPermissions.Extract);
document.Save("report-encrypted.pdf", new PdfSaveOptions().WithEncryption(encryption));
```
<!-- endsnippet -->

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

`Save` takes a path or a stream. Whether the save is complete or an incremental update (the changes appended to the original bytes, which keeps existing signatures valid) is a `PdfSaveOptions` choice made when saving, not when opening, and so are cross-reference streams with object streams and the removal of objects nothing refers to.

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

Rendering pages to images has no counterpart in iText Core. `Broadside.Rendering` draws pages with a managed rasterizer, or with SkiaSharp, CoreGraphics, Direct2D or Android's canvas:

<!-- snippet: samples/guides/Migration/Program.cs#render -->
```csharp
PdfOptions options = new PdfOptions().UseStandard14Fonts();                  // glyphs for fonts a file uses without embedding them
using PdfDocument document = PdfDocument.Open("report.pdf", options);
using var rasterizer = new SoftwareRasterizer();
using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(150));
bitmap.SavePng("report-page1.png");
```
<!-- endsnippet -->

The [rendering guide](rendering.md) covers the backends and options, and the [viewers guide](viewers.md) the viewer controls.

## What Broadside does not do

- **.NET Framework.** Broadside targets `net10.0` only.
- **HTML to PDF.** Planned as a managed engine in its own package ([#635](https://github.com/michaelstonis/Broadside/issues/635)); the [roadmap](roadmap.md#formats) says what it will cover.
- **XFA.** XFA forms are not rendered or flattened. Their data can be read and written, and XFA can be removed from a hybrid form, as the known limitations describe.
- **OCR.** Out of scope. Broadside adds a text layer from OCR output you produce elsewhere (hOCR, ALTO or word boxes); see [Searchable scans with your own OCR](writing.md#searchable-scans-with-your-own-ocr).
- **Complex scripts.** Text layout does not shape Indic, Southeast Asian and other complex scripts ([#230](https://github.com/michaelstonis/Broadside/issues/230)).
- **Signature algorithms and features.** Signing with EdDSA, SHAKE256 and brainpool curves is not supported; Ed25519 and Ed448 signatures with SHAKE256 digests are validated ([#525](https://github.com/michaelstonis/Broadside/issues/525)). Seed value dictionaries are read but not applied when signing, and a signature policy is reported but not enforced ([#526](https://github.com/michaelstonis/Broadside/issues/526)).

Everything else Broadside does not do yet is in the [known limitations](https://github.com/michaelstonis/Broadside/blob/main/docs/known-limitations.md), each item with the issue that tracks it.
