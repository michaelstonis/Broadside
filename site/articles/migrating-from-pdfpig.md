---
title: "Migrating from PdfPig"
---

# Migrating from PdfPig

This guide maps the common tasks of PdfPig to Broadside, task by task. The PdfPig side was checked against [PdfPig 0.1.16](https://www.nuget.org/packages/PdfPig/0.1.16), its [README for that release](https://github.com/UglyToad/PdfPig/blob/v0.1.16/README.md) and its [wiki](https://github.com/UglyToad/PdfPig/wiki); see those for PdfPig's own code. The tables name the PdfPig types a task uses, so that you can find the place in your code; they do not describe PdfPig's behavior beyond that.

Every piece of Broadside code on this page comes from the [`Migration`](https://github.com/michaelstonis/Broadside/tree/main/samples/guides/Migration) sample, which CI builds and runs on every change, so it compiles against the current API. The other guides go further into each task; the links in each section lead there.

## Packages and platforms

| PdfPig | Broadside |
|---|---|
| `PdfPig` (reading, text, layout analysis, the document builder) | `Broadside`: reading, writing, editing, forms, signatures and text extraction, layout analysis included |
| `PdfDocumentBuilder` | The page canvas in `Broadside`, and the [document builder](building-documents.md) in `Broadside.Layout` |
| None (pages are not rendered) | `Broadside.Rendering`, and one package per platform backend |

Broadside targets `net10.0` only. An application that runs on .NET Framework or .NET Standard 2.0 has to move to .NET 10 first. [Getting started](getting-started.md) lists the packages and how to install them.

## Concepts that differ

| Concept | PdfPig | Broadside |
|---|---|---|
| Page numbers | `GetPage(1)` is the first page; `NumberOfPages` | `document.Pages[0]` is the first page; `document.Pages.Count` |
| Reading and writing | `PdfDocument` reads; `PdfDocumentBuilder` writes a new file and returns its bytes from `Build()` | One `PdfDocument` reads, changes and saves: `Save` writes a path or a stream. |
| Text | `page.Text`, `page.Letters`, `page.GetWords()` with a word extractor | `page.ExtractText()` returns a `TextPage` with the plain text, the words and the glyphs, each with its position. |
| Layout analysis | Page segmenters, reading order detectors and word extractors chosen by name (`DocstrumBoundingBoxes`, `NearestNeighbourWordExtractor` and others) | One layout tree: columns, paragraphs, headings, lists, tables and figures, from the structure tree when the page is tagged and detected when it is not |
| Damaged files | Handled by the parser | Repaired as the file is read, each repair recorded as a `Diagnostic` on `document.Diagnostics`; strict mode throws instead. |
| Coordinates | PDF's own: origin at the bottom left | The same. A `PdfRectangle` is two corners, `(left, bottom, right, top)`. |
| Type names | `PdfDocument`, `PdfRectangle`, `Standard14Font` and others in the `UglyToad.PdfPig` namespaces | Broadside has types with the same names (`Broadside.PdfDocument`, `Broadside.PdfRectangle`, `Broadside.Fonts.Standard14Font`). While both libraries are referenced, use a namespace alias for one of them. |

## Tasks

| Task | PdfPig | Broadside | Section |
|---|---|---|---|
| Open a file | `PdfDocument.Open` | `PdfDocument.Open` | [Open a file](#open-a-file) |
| Open an encrypted file | `ParsingOptions.Password` | `PdfOptions.WithPassword` | [Open an encrypted file](#open-an-encrypted-file) |
| Read a page's text | `page.Text` | `page.ExtractText().PlainText` | [Read text](#read-text) |
| Read words and letters with positions | `page.GetWords()`, `page.Letters`, `BoundingBox`, `GlyphRectangle` | `TextPage.Words`, `TextPage.Glyphs`, `Quad` | [Words and glyphs](#words-and-glyphs) |
| Analyze the layout | Page segmenters and reading order detectors | The layout tree, `TextExtractionOptions.WithReadingOrder` | [Layout analysis](#layout-analysis) |
| Read images | `page.GetImages()` | `page.ExtractImages()` | [Images](#images) |
| Read metadata | `document.Information` | `document.Properties` | [Metadata](#metadata) |
| Read form fields | `document.TryGetForm` | `document.AcroForm` | [Forms](#forms) |
| Create a document | `PdfDocumentBuilder`, `AddPage`, `AddStandard14Font`, `AddText` | `PdfDocument.Create`, `PdfCanvas`; or the document builder | [Create a document](#create-a-document) |
| Merge documents | `PdfMerger.Merge` | `PdfDocument.Merge`, `AppendPages` | [Merge and split](#merge-and-split) |

These tasks were chosen from the sections of PdfPig's README and wiki for release 0.1.16: opening, text with positions, layout analysis, images, metadata, forms, the document builder and merging. Filling forms, editing pages, signing and encrypting are not among the tasks PdfPig's README and wiki describe; the Broadside code for them is at the end of this page, under [What Broadside adds](#what-broadside-adds).

## Open a file

`PdfDocument.Open` takes a path, a stream or the file's bytes. The document reads lazily: pages and objects load when they are first used, so a stream has to stay open until the document is disposed.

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

Reading is lenient. A damaged file is repaired as it is read, and every repair is recorded in `Diagnostics`, so you can log what was wrong with a file. Strict mode throws at the first repair instead:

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

A password goes in `PdfOptions`. Broadside opens with the user password or the owner password and reports which one matched in `document.Security.Access`; the permissions the file grants are in `document.Permissions`.

<!-- snippet: samples/guides/Migration/Program.cs#password -->
```csharp
using PdfDocument document = PdfDocument.Open("report-protected.pdf", new PdfOptions().WithPassword("user-secret"));
Console.WriteLine($"Opened as {document.Security?.Access}; permissions: {document.Permissions}");
```
<!-- endsnippet -->

## Read text

`ExtractText` returns a `TextPage`. Its `PlainText` separates words with a space and lines with a line feed. A tagged page reads in the order of its structure tree; an untagged one in the order its content draws, and the [layout tree](extracting-text.md#the-layout-tree) finds its reading order.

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

## Words and glyphs

Words and glyphs come from the same `TextPage`, with no word extractor to choose. Each has a `Quad`, four corners in page space, so rotated text keeps its exact outline; `Quad.Bounds` is the enclosing rectangle. A glyph is the counterpart of a PdfPig `Letter`: its text, font and size.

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

The [extracting text guide](extracting-text.md#words-lines-and-positions) covers lines, text direction and search.

## Layout analysis

Broadside has one layout tree in place of the named algorithms. On a tagged page it follows the structure tree; on an untagged page it detects columns, paragraphs, headings, lists, tables and figures. The reading order can also be set to the order the page draws in. The [extracting text guide](extracting-text.md#the-layout-tree) shows the tree, [reading order](extracting-text.md#reading-order) and [tables](extracting-text.md#tables), and the output as Markdown, JSON and HTML. Broadside does not provide the specific algorithms PdfPig names (Docstrum, recursive XY cut and the others), so the blocks it finds can differ from theirs.

## Images

`ExtractImages` returns each image drawn on the page with where it is drawn. `Decode` returns its samples with every filter undone.

<!-- snippet: samples/guides/Migration/Program.cs#images -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
foreach (ExtractedImage placed in document.Pages[0].ExtractImages())
{
    PdfImage image = placed.Image;                                           // the image object; placed.Bounds is where it is drawn
    Console.WriteLine($"{image.Width} x {image.Height} pixels, drawn at {placed.Bounds}");
    DecodedImage? pixels = image.Decode();                                   // the samples, every filter undone
    Console.WriteLine($"Decoded: {pixels is not null}");
}
```
<!-- endsnippet -->

## Metadata

`document.Properties` reads the title, author, subject, keywords and dates, from the document information dictionary or the XMP metadata. Setting a property updates both together, so the two agree.

<!-- snippet: samples/guides/Migration/Program.cs#metadata -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
Console.WriteLine($"Title: {document.Properties.Title}, author: {document.Properties.Author}");
document.Properties.Title = "Quarterly report";                               // the information dictionary and XMP, kept in step
document.Properties.Author = "Acme Analytics";
document.Save("report-titled.pdf");
```
<!-- endsnippet -->

## Forms

`document.AcroForm` is `null` when the file has no form. `AllFields` lists every field, children of groups included, each with its fully qualified name and its value.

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

Filling and creating forms are under [What Broadside adds](#what-broadside-adds).

## Create a document

A page's canvas draws with PDF's operators. `PdfDocument.Create()` starts with one empty US Letter page; fonts and images are document resources (`GetStandard14Font`, `EmbedFont` for a TrueType or OpenType font, subset when the document is saved, `CreateImageFromPng` and `CreateImageFromJpeg`). `Save` writes the file; there is no separate builder whose output is a byte array.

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

For text that wraps, tables and documents of several pages, the document builder in `Broadside.Layout` lays out paragraphs and tables into pages and tags the result:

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

The [writing guide](writing.md) and the [building documents guide](building-documents.md) cover both.

## Merge and split

`PdfDocument.Merge` makes a new document from several open documents, `AppendPages` copies pages into an open document, and `Split` and `ExtractPages` take C# ranges. Fonts, images, links, outlines and form fields are copied with their pages.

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

## What Broadside adds

These tasks are outside what PdfPig does. Each links to its guide.

Fill and flatten a form ([editing guide](editing.md#forms)):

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

Add, move, remove and rotate pages ([editing guide](editing.md#pages)):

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

Sign, and validate signatures ([signatures guide](signatures.md)):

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

Encrypt ([editing guide](editing.md#encryption)):

<!-- snippet: samples/guides/Migration/Program.cs#encrypt -->
```csharp
using PdfDocument document = PdfDocument.Open("report.pdf");
var encryption = new PdfEncryptionOptions(userPassword: "user-secret", ownerPassword: "owner-secret")
    .WithAlgorithm(PdfEncryptionAlgorithm.Aes256)
    .WithPermissions(PdfPermissions.Print | PdfPermissions.Extract);
document.Save("report-encrypted.pdf", new PdfSaveOptions().WithEncryption(encryption));
```
<!-- endsnippet -->

Save in full, as an incremental update, or compacted ([editing guide](editing.md#incremental-and-full-saves)):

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

Render a page to an image ([rendering guide](rendering.md)):

<!-- snippet: samples/guides/Migration/Program.cs#render -->
```csharp
PdfOptions options = new PdfOptions().UseStandard14Fonts();                  // glyphs for fonts a file uses without embedding them
using PdfDocument document = PdfDocument.Open("report.pdf", options);
using var rasterizer = new SoftwareRasterizer();
using Bitmap bitmap = rasterizer.Render(document.Pages[0], new RenderOptions().WithDpi(150));
bitmap.SavePng("report-page1.png");
```
<!-- endsnippet -->

## What Broadside does not do

- **.NET Framework and .NET Standard.** Broadside targets `net10.0` only.
- **The named layout algorithms.** See [Layout analysis](#layout-analysis).
- **Words divided by a soft hyphen** are not joined when reading a tagged page ([#529](https://github.com/michaelstonis/Broadside/issues/529)).
- **Complex scripts.** Text layout, when writing, does not shape Indic, Southeast Asian and other complex scripts ([#230](https://github.com/michaelstonis/Broadside/issues/230)).

Everything else Broadside does not do yet is in the [known limitations](https://github.com/michaelstonis/Broadside/blob/main/docs/known-limitations.md), each item with the issue that tracks it.
