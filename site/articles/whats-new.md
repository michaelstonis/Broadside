---
title: "What's new in 1.1"
---

# What's new in 1.1

Broadside 1.1.0 is the first stable 1.x release. It follows the 1.0 release candidate, `1.0.0-rc.1`, and is published first as a
release candidate of its own, `1.1.0-rc.1` (see [Versioning and support](versioning.md)). This page lists what 1.1 adds, grouped by
area, with a link to the guide that covers each feature in full. The complete list, with the API added to each package, is the
`1.1.0-rc.1` section of the [changelog](https://github.com/michaelstonis/Broadside/blob/main/CHANGELOG.md).

The code on this page is included from the guide samples in
[`samples/guides`](https://github.com/michaelstonis/Broadside/tree/main/samples/guides), which CI builds and runs on every change.
To try the viewer features without installing anything, open the [live demo](/demo/).

## Upgrading from 1.0.0-rc.1

1.1 changes no public API: every change since `1.0.0-rc.1` is an addition, and package validation checks every package against
`1.0.0-rc.1`. Every package, the viewers included, ships under the same version, so update them together:

```sh
dotnet add package Broadside --version 1.1.0-rc.1
```

Six packages are new:

| Package | What it contains |
|---|---|
| `Broadside.AI` | Summaries, answers with citations and chunk embeddings through `Microsoft.Extensions.AI`. |
| `Broadside.Layout.Charts` | Bar, column, line, area, pie, donut and scatter charts for the document builder. |
| `Broadside.Layout.Hyphenation` | Hyphenation patterns, one per language, for flow layout. |
| `Broadside.Signatures.TrustedLists` | Validation of signatures against EU trusted lists. |
| `Broadside.Signatures.EuTrust` | The published signing-certificate digests of the EU list of trusted lists. |
| `Broadside.Viewer.WinForms` | The Windows Forms viewer shell. |

## Writing and editing

- **Saving with a maximum PDF version.** `PdfSaveOptions.WithMaximumVersion` caps the version a save writes, for recipients that
  accept only older files. A feature that needs a later version is refused, never silently downgraded.
  See [Coordinates and versions](writing.md#coordinates-and-versions).

<!-- snippet: samples/guides/Writing/Program.cs#max-version -->
```csharp
using PdfDocument document = PdfDocument.Create(); // PDF 2.0
document.Properties.Title = "Price list";
document.Save("for-the-printer.pdf", new PdfSaveOptions().WithMaximumVersion(new PdfVersion(1, 4)));

using PdfDocument saved = PdfDocument.Open("for-the-printer.pdf");
Console.WriteLine($"Saved as PDF {saved.Version}");
```
<!-- endsnippet -->

- **Merging duplicate objects and font subsets.** `WithMergeDuplicateObjects` writes identical streams, fonts and other resources
  once, and `WithMergeFontSubsets` joins the subsets of one font program that merged and stamped documents carry.
  See [Incremental and full saves](editing.md#incremental-and-full-saves).
- **Reducing file size.** `WithImageOptimization` downsamples and recompresses images on a full save, and
  `PdfPage.CompressScannedImages` stores color scans as mixed raster content. See [Reducing file size](editing.md#reducing-file-size).
- **Embedding missing fonts.** `EmbedFonts` embeds the fonts a file names but does not carry, without a PDF/A conversion.
  See [Embedding missing fonts](writing.md#embedding-missing-fonts).
- **Color fonts.** Emoji and other color glyphs (`COLR`, bitmap strikes) are written as Type 3 fonts.
  See [Emoji and color fonts](writing.md#emoji-and-color-fonts).
- **Stamps, page numbers and Bates numbers.** `Stamp` draws text, an image, a form or another page on existing pages,
  `AddHeaderFooter` adds page numbers, and `AddBatesNumbers` numbers pages across one or more documents.
  See [Stamps, watermarks and page numbers](editing.md#stamps-watermarks-and-page-numbers).

<!-- snippet: samples/guides/Editing/Program.cs#bates -->
```csharp
var log = new List<string>();
PdfBatesNumbering? bates = null;
foreach (string path in (string[])["chapter1.pdf", "chapter2.pdf", "contract.pdf"])
{
    using PdfDocument document = PdfDocument.Open(path);
    // A Standard 14 font serves every document; set Font per document for an embedded one.
    bates ??= new PdfBatesNumbering(document.GetStandard14Font(Standard14Font.Courier), 9).WithPrefix("ACME").WithDigits(6);
    PdfBatesRange range = document.AddBatesNumbers(bates);        // bates.NextNumber advances past these pages
    document.Save(Path.ChangeExtension(path, ".bates.pdf"));
    log.Add($"{path}: {range.First} to {range.Last}");
}
```
<!-- endsnippet -->

- **Pages as forms, n-up, booklets and tiles.** `CreateFormXObject(page)` makes a page into a form XObject a canvas draws anywhere.
  `CreateNUp`, `CreateBooklet` and `CreateTiles` impose pages into a new document, and `Resize`, `ScaleContent` and `AddMargins`
  change a page in place. See [Drawing a page onto another page](editing.md#drawing-a-page-onto-another-page) and
  [Reshaping pages](editing.md#reshaping-pages).
- **Converting colors.** `ConvertColors` converts page content to gray, RGB or CMYK. See [Converting colors](editing.md#converting-colors).
- **Portfolios.** `CreateCollection` makes a document a PDF portfolio with columns, sorting and folders.
  See [Portfolios](writing.md#portfolios).
- **PDF/A.** Saves now write PDF/A-1b and PDF/A-1a, level A (PDF/A-2a and PDF/A-3a) and PDF/A-4e.
  See [Writing PDF/A](accessibility-and-conformance.md#writing-pdfa).
- **E-invoices.** `AttachInvoice` and `ExtractInvoice` write and read Factur-X and ZUGFeRD invoices.
  See [E-invoices](accessibility-and-conformance.md#e-invoices-factur-x-and-zugferd).

## Layout

These are part of the document builder and flow layout in `Broadside.Layout`, unless a package is named.

- **Markdown to tagged PDF.** `PdfDocument.CreateFromMarkdown` and `c.Markdown(text)` parse CommonMark 0.31 with the GitHub
  extensions and lay it out as tagged, accessible content. See [Markdown](building-documents.md#markdown).
- **Barcodes and QR codes.** Vector barcodes, QR codes and PDF417 on any canvas and in the flow.
  See [Barcodes](building-documents.md#barcodes).
- **Charts.** The `Broadside.Layout.Charts` package draws vector charts that describe themselves to a screen reader.
  See [Charts](building-documents.md#charts).
- **Hyphenation.** The `Broadside.Layout.Hyphenation` package hyphenates each word by the patterns of its language.
  See [Hyphenation](building-documents.md#hyphenation).
- **Grids, floats and footnotes.** See [Grids, floats and footnotes](building-documents.md#grids-floats-and-footnotes).
- **Vertical CJK text.** Sections in the vertical writing mode, with fonts that have vertical metrics.
  See [Vertical text](building-documents.md#vertical-text).
- **SVG import.** `CreateFormXObjectFromSvg` imports an SVG image as a form XObject that stays vector, and flow layout places one as
  a figure. See [SVG](writing.md#svg).

## Text

- **Search with match quads.** `FindText` takes a literal or regular expression `TextQuery` and returns each match with its quads,
  one per line, ready to highlight or redact. See [Searching text](extracting-text.md#searching-text).

<!-- snippet: samples/guides/ExtractingText/Program.cs#search -->
```csharp
using PdfDocument document = PdfDocument.Open("text-lines-rotated.pdf");
foreach (TextMatch match in document.FindText(new TextQuery("degrees second")))
{
    // A phrase matches across a line break: one quad per line, each along its own baseline.
    Console.WriteLine($"Page {match.PageIndex + 1}: \"{match.Text}\" on {match.Quads.Count} lines, glyphs {match.GlyphStart} to {match.GlyphStart + match.GlyphCount - 1}");
}
```
<!-- endsnippet -->

- **Replacing and deleting text.** `ReplaceText` and `DeleteText` change text in the content stream that shows it.
  See [Editing text](editing.md#editing-text).

<!-- snippet: samples/guides/Editing/Program.cs#text-replace -->
```csharp
using PdfDocument document = PdfDocument.Open("contract.pdf");

// Every match on every page: the glyphs go, the new text takes the first one's place in the same font and size.
PdfTextEditResult result = document.ReplaceText(new TextQuery("Service"), "Support");

// One match, deleted; ShiftLine closes the gap by moving the rest of the line.
PdfPage page = document.Pages[0];
TextMatch below = page.FindText(new TextQuery("below"))[0];
page.DeleteText(below, new PdfTextReplaceOptions().WithFit(PdfTextFit.ShiftLine));

document.Save("contract-edited.pdf", new PdfSaveOptions().WithIncrementalUpdate(false));
```
<!-- endsnippet -->

- **Comparing documents.** `CompareText` compares two documents word by word, and `AddComparisonMarkup` marks the changes on
  both. Pages can also be compared by pixels. See [Comparing documents](extracting-text.md#comparing-documents) and
  [Comparing pages](rendering.md#comparing-pages).
- **Key-value extraction.** `ExtractData` pulls named fields and tables out of documents that share a layout, with rules or a
  template. See [Extracting fields with templates](extracting-text.md#extracting-fields-with-templates).
- **Indexable text.** `ExtractIndexText` yields each page's normalized text and word tokens for a full-text search index, and turns a
  stored hit back into quads. See [Feeding a search index](extracting-text.md#feeding-a-search-index).
- **Export to HTML, Markdown, JSON and CSV.** The layout tree is written as semantic, reflowable HTML, as Markdown or JSON, and its
  tables as CSV. See [Markdown and JSON for LLMs](extracting-text.md#markdown-and-json-for-llms),
  [HTML export](extracting-text.md#html-export) and [Tables to CSV](extracting-text.md#tables-to-csv).
- **A text layer from your own OCR.** hOCR or ALTO output from the OCR engine you use becomes invisible text under a scan, so the
  page can be searched and copied. See [Searchable scans with your own OCR](writing.md#searchable-scans-with-your-own-ocr).

## Redaction

`PdfDocument.Redact` removes the text, images, paths and annotations under each area and clears the form fields under it. It blanks only the covered
pixels of an image an area covers in part. `Redact(TextQuery)` and `AddRedactAnnotations` find what to remove by search, with
presets in `TextPatterns` for email addresses, phone numbers, card numbers, IBANs and other personal data.
See [Redacting content](editing.md#redacting-content).

<!-- snippet: samples/guides/Editing/Program.cs#search-redaction -->
```csharp
// Review first: one Redact annotation per match, a quadrilateral per line; nothing is removed until document.Redact().
using PdfDocument review = PdfDocument.Open("contract.pdf");
IReadOnlyList<PdfRedactAnnotation> marks = review.AddRedactAnnotations(new TextQuery("parties"));

// Or apply at once: the presets and the literal share one extraction per page, and exactly the matched glyphs go.
using PdfDocument document = PdfDocument.Open("contract.pdf");
PdfRedactionResult result = document.Redact(
    [TextPatterns.EmailAddress, TextPatterns.CreditCardNumber, new TextQuery("parties")],
    new PdfRedactionOptions().WithOverlayText("WITHHELD"));
document.Save("contract-search-redacted.pdf", result.CreateSaveOptions());
```
<!-- endsnippet -->

## Signatures

- **Deferred signing.** `PrepareSignature` writes the prepared file and returns the digest to sign; the signature is completed later,
  in another process if need be, when the signing service answers. See [Deferred signing](signatures.md#deferred-signing).
- **Remote signing services.** `PdfCscSigner` signs through services that implement the Cloud Signature Consortium API, and the
  `Signatures` sample has signers for cloud key services and hardware tokens.
  See [Remote signing services](signatures.md#remote-signing-services-csc-api).
- **Self-signed digital IDs.** Create a digital ID for trying out signing and for documents checked within your own organization.
  See [Creating a test digital ID](signatures.md#creating-a-test-digital-id).
- **EU trusted lists.** The `Broadside.Signatures.TrustedLists` package validates signatures against the EU's trusted lists, and
  `Broadside.Signatures.EuTrust` carries the published digests of the list of trusted lists' signing certificates.
  See [EU trusted lists](signatures.md#eu-trusted-lists).

<!-- snippet: samples/guides/Signatures/Program.cs#eu-lotl-anchors -->
```csharp
using var http = new HttpClient();
PdfTrustedList trustedList = await PdfTrustedLists.OpenEuAsync(http, new PdfTrustedListOptions()
    .UseEuLotlAnchors()
    .WithTerritories("BE", "DE", "FR"));
```
<!-- endsnippet -->

- **Removing signatures.** `RemoveSignatures` clears signed fields, or removes them. See [Removing signatures](signatures.md#removing-signatures).

## Security

- **Sanitizing.** `PdfDocument.Sanitize` removes scripts and other active content, attached files, metadata, thumbnails and hidden
  layers before a file is passed on. See [Sanitizing](editing.md#sanitizing) and
  [Processing untrusted files](untrusted-files.md#sanitizing-before-you-pass-a-file-on).

<!-- snippet: samples/guides/Editing/Program.cs#sanitize -->
```csharp
using PdfDocument document = PdfDocument.Open("invoice-scripted.pdf");
PdfSanitization result = document.Sanitize(); // scripts and other active content, attached files, metadata, hidden layers
foreach (string removed in result.Removed)
{
    Console.WriteLine($"Removed: {removed}");
}

// A full save that leaves out every removed object: an incremental update would keep them in the file.
document.Save("invoice-sanitized.pdf", result.CreateSaveOptions());
```
<!-- endsnippet -->

- **Rights-managed files.** The `ReadingEncrypted` sample has a custom security handler for Microsoft's rights management.
  See [Custom security handlers](reading.md#custom-security-handlers).

## Conformance

- **Validating without saving.** `ValidatePdfA` and `ValidatePdfUA` check any file as it is, without converting or changing it.
  See [Validating PDF/A](accessibility-and-conformance.md#validating-pdfa) and
  [Validating PDF/UA](accessibility-and-conformance.md#validating-pdfua).

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#pdfa-validate -->
```csharp
using PdfDocument document = PdfDocument.Open("text-standard14-pdfa2b.pdf");
PdfAValidation validation = document.ValidatePdfA(); // the level the file claims; pass one to check another
Console.WriteLine($"{validation.Conformance}: claimed {validation.IsClaimed}, conformant {validation.IsConformant}");
foreach (PdfARuleViolation violation in validation.Violations)
{
    Console.WriteLine($"Rule {violation.Rule}: {violation.Message} {violation.Reference}");
}

Console.WriteLine($"Left to a full validator: {string.Join(", ", validation.RulesNotChecked)}");
```
<!-- endsnippet -->

## Images and rendering

- **More image formats.** `CreateImagesFromTiff`, `CreateImageFromGif`, `CreateImageFromBmp` and `CreateImageFromWebP` read TIFF,
  GIF, BMP and WebP files, animations included, and `AppendImagePages` turns an image file into pages.
  See [Images from scans](writing.md#images-from-scans-tiff).
- **Replacing and removing images.** `PdfPage.ReplaceImage` and `RemoveImage` change the images in existing page content.
  See [Replacing and removing images](editing.md#replacing-and-removing-images).
- **SVG output.** `SaveSvg` writes a page as SVG through a vector backend, with optional selectable text.
  See [SVG output](rendering.md#svg-output).

<!-- snippet: samples/guides/Rendering/Program.cs#svg-output -->
```csharp
using (PdfDocument document = PdfDocument.Open("text-standard14.pdf"))
{
    PdfPage page = document.Pages[0];
    page.SaveSvg("text-standard14.svg"); // paths, glyph outlines, gradients; images embedded as data: URIs

    SvgOptions options = new SvgOptions()
        .WithText(SvgTextMode.PathsWithSelectableText) // invisible text over the glyphs, for selection and search
        .WithPrecision(2)                              // decimals of a coordinate (default 3)
        .WithEmbeddedImages(false);                    // images as files next to the SVG instead
    page.SaveSvg("text-standard14-selectable.svg", options);
}
```
<!-- endsnippet -->

- **TIFF, BMP and GIF export.** Rendered pages are saved as multipage TIFF, BMP or GIF.
  See [Saving TIFF, BMP and GIF](rendering.md#saving-tiff-bmp-and-gif).
- **Thumbnails.** `CreateThumbnails` renders each page and writes it as the page's embedded thumbnail.
  See [Embedding page thumbnails](rendering.md#embedding-page-thumbnails).

## Forms and annotations

- **FDF and XFDF.** `SaveFormData` and `ImportFormData` exchange form data and markup annotations as FDF or XFDF.
  See [Forms](editing.md#forms) and [Annotations](editing.md#annotations).
- **Form scripts.** `CreateJavaScriptAction`, `SetAction` and `PdfFieldScripts` write the scripts viewers run for formatting,
  validation and calculation. Broadside writes them and never runs them. See [Form scripts](editing.md#form-scripts).
- **Recalculating a filled form.** `Recalculate` computes the recognized calculation and format calls in C#, without a script engine.
  See [Recalculating a filled form](editing.md#recalculating-a-filled-form).
- **XFA data.** The XFA datasets packet of a hybrid form is read and written, so its data matches the AcroForm fields; XFA is still
  not rendered. See [Forms](editing.md#forms).
- **Mail merge.** Fill one form or template per record. See [Templates and mail merge](building-documents.md#templates-and-mail-merge).
- **More annotations.** Caret, file attachment, and image or form stamp annotations. See [Annotations](editing.md#annotations).

## AI

`LayoutTree.Chunk` splits a document into chunks that follow its structure, each with its headings and pages, for retrieval and
models. The new `Broadside.AI` package summarizes a document, answers questions with citations and embeds chunks through any
`IChatClient` and `IEmbeddingGenerator` from `Microsoft.Extensions.AI`. See [Chunking for AI](extracting-text.md#chunking-for-ai).

<!-- snippet: samples/guides/AiPipelines/Program.cs#chunking -->
```csharp
using PdfDocument document = PdfDocument.Open("layout-headings-lists.pdf");
LayoutTree layout = document.ExtractLayout();
ChunkOptions options = new ChunkOptions().WithMaxCharacters(400).WithOverlap(100).WithFormat(ChunkFormat.Markdown);
foreach (LayoutChunk chunk in layout.Chunk(options))
{
    // Store the text with its headings and pages, so an answer built from it can say where it came from.
    string section = string.Join(" > ", chunk.HeadingPath);
    Console.WriteLine($"[{section}] page {chunk.FirstPageIndex + 1}, {chunk.Text.Length} characters");
}
```
<!-- endsnippet -->

## Viewers

Every viewer shell gains the same features, built on models in the shared `Broadside.Viewer` engine. The [live demo](/demo/) shows
most of them in the browser, including the annotation tools, signing, redaction and the compare mode.

- **A Windows Forms shell.** `Broadside.Viewer.WinForms` is the seventh shell, a native control; a WPF view can also be hosted in
  Windows Forms. See [Windows Forms](viewers.md#windows-forms).
- **Toolbar and side panels.** `PdfToolbar` and the thumbnail, outline, search, attachment, layer and comment panels.
  See [Toolbar](viewers.md#toolbar) and [Side panels](viewers.md#side-panels).
- **Annotation tools, comments and undo.** Interactive annotation tools, comment threads with review status, and an undo and
  redo history. See [Annotation tools](viewers.md#annotation-tools), [Comments and review](viewers.md#comments-and-review) and
  [Undo and redo](viewers.md#undo-and-redo).
- **Saving and opening.** Save, a modified state, password prompts and closing guards in each shell.
  See [Saving, opening and passwords](viewers.md#saving-opening-and-passwords).
- **Page organizer.** `PdfPageOrganizer` reorders, rotates, inserts and deletes pages, with undo.
  See [Page organizer](viewers.md#page-organizer).
- **Form designer.** Place, move and resize form fields in the view. See [Form designer](viewers.md#form-designer).
- **Content editing.** Select, move, resize, delete and replace text, images and paths on a page.
  See [Content editing](viewers.md#content-editing).
- **Reading mode.** The document's text as one column that wraps to the view (beta). See [Reading mode](viewers.md#reading-mode-beta).
- **Measurement.** Calibrated distance, perimeter and area tools with a live readout.
  See [Measurement tools](viewers.md#measurement-tools).
- **Redaction mode.** Mark, review and apply redactions. See [Redaction](viewers.md#redaction).
- **Signing.** Capture and place a signature, sign digitally and create a digital ID from the signature dialog.
  See [Signing](viewers.md#signing).
- **Compare view.** `PdfCompareView` shows two versions side by side or overlaid, with the changes highlighted and listed.
  See [Comparing documents](viewers.md#comparing-documents).
- **Localization and theming.** Every string comes from one table, with draft translations for nine languages, and the colors from
  a theme. See [Localization and theming](viewers.md#localization-and-theming).
- **XFDF and FDF.** Import and export annotations and form data from the view.
  See [Annotation and form data](viewers.md#annotation-and-form-data-xfdf-fdf).
- **Live review.** `AnnotationSyncSession` publishes and applies annotation changes through a transport your app provides, and the
  collaboration sample shows it over SignalR. See [Live review](viewers.md#live-review-annotation-sync).

## Known gaps

- The viewer translations are machine-drafted and have not yet been reviewed by native speakers
  ([#806](https://github.com/michaelstonis/Broadside/issues/806)).
- The Factur-X and ZUGFeRD clause citations are still pending ([#809](https://github.com/michaelstonis/Broadside/issues/809)).
- The PDF 2.0 clauses that are partial or not started are listed on the [conformance](conformance.md) page and in the
  [known limitations](https://github.com/michaelstonis/Broadside/blob/main/docs/known-limitations.md).
