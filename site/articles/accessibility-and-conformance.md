---
title: "Accessibility and conformance"
---

# Accessibility and conformance

This guide writes accessible PDF/UA files, tags existing files automatically, validates any file against PDF/UA or PDF/A without saving it, writes and converts PDF/A files for long-term archiving (PDF/A-1 to PDF/A-4, level A and PDF/A-4e included), attaches Factur-X and ZUGFeRD e-invoices, and writes and validates PDF/X-1a and PDF/X-4 files for print. The code comes from the [`AccessibilityConformance`](https://github.com/michaelstonis/Broadside/tree/main/samples/guides/AccessibilityConformance) sample; CI builds and runs it on every change, checks its files with `qpdf --check`, and validates each against its profile with [veraPDF](https://verapdf.org), the PDF Association's reference validator.

A save that claims a profile checks the rules it can before it claims anything. A rule the file breaks is recorded as a `PdfANonConformant` or `PdfUANonConformant` diagnostic, naming the rule, and the file is then saved without the claim, never with a false one. In strict mode the save throws instead.

| Profile | Option | PDF version of the file |
|---|---|---|
| PDF/UA-1 | `WithPdfUAConformance(PdfUAConformance.PdfUA1)` | 1.5 to 1.7 (structure in the PDF 1.7 namespace) |
| PDF/UA-2, Well-Tagged PDF | `WithPdfUAConformance(PdfUAConformance.PdfUA2)`, `WithWellTaggedConformance(...)` | 2.0 |
| PDF/A-2b, 2u, 3b, 3u | `WithPdfAConformance(PdfAConformance.PdfA2b)` and the others | 1.4 to 1.7 |
| PDF/A-4, 4f | `WithPdfAConformance(PdfAConformance.PdfA4)` | 2.0 |

## Accessible output from flow layout

Flow layout tags what it lays out (headings, paragraphs, lists, tables, figures with their alternate text, links) and marks headers, footers and decorations as artifacts. Give the document a language and a title, embed its fonts, and save with a PDF/UA profile:

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#pdfua-flow -->
```csharp
using PdfDocument document = PdfDocument.Create();
document.Pages.RemoveAt(0);
PdfCanvasFont regular = document.EmbedFont(File.ReadAllBytes("LiberationSans-Regular.ttf"));
PdfCanvasFont bold = document.EmbedFont(File.ReadAllBytes("LiberationSans-Bold.ttf"));
var body = new ParagraphStyle(regular, 11);

// Flow layout tags what it lays out: headings, paragraphs, lists, tables and figures, with the page furniture as artifacts.
// PDF/UA-1 is a PDF 1.7 profile, so the structure uses the PDF 1.7 namespace; PDF/UA-2 uses the default, PDF 2.0.
FlowTagging tagging = FlowTagging.Default
    .WithLanguage("en-US")
    .WithTitle("Annual results")
    .WithNamespace(FlowStructureNamespace.Pdf17);
var flow = new FlowDocument(PageSetup.A4) { Tagging = tagging };
flow.Add(new Paragraph("Annual results", new ParagraphStyle(bold, 18)) { StructureType = "H1" });
flow.Add(new Paragraph("Revenue grew in every region.", body));
flow.Add(new ImageBlock(Chart(document), 120, 60) { AlternateText = "Revenue by region, rising in all four." });
flow.Render(document);

document.Save("annual-results-pdfua1.pdf", new PdfSaveOptions().WithPdfUAConformance(PdfUAConformance.PdfUA1));
```
<!-- endsnippet -->

The [document builder](building-documents.md) does the same with less code, and checks the PDF/UA preconditions (language, title, heading levels) before it lays anything out.

### From Markdown

Release notes, READMEs and generated reports written in Markdown convert to PDF/UA-2 in one call. The Markdown maps onto the document builder, so its structure is the builder's: headings `H1` to `H6`, paragraphs with `Em`, `Strong` and `Link` spans, lists, tables with header cells, figures with the image's alternate text, block quotes as `Div`.

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#pdfua-markdown -->
```csharp
// Markdown goes through the document builder, so headings, emphasis, lists, tables, links and images come out tagged.
const string markdown = """
    # Release notes

    Version 1.1 reads **Markdown**. Highlights:

    - Headings, lists and tables are tagged `H1`, `L` and `Table`.
    - Links such as [the guide](https://example.com/guide) keep their target.

    | Area   | Change          |
    |--------|-----------------|
    | Layout | Markdown to PDF |
    """;

// The first level-1 heading becomes the title; the language and the profile come from configure.
using PdfDocument document = PdfDocument.CreateFromMarkdown(markdown, configure: doc => doc
    .WithLanguage("en-US")
    .WithPdfUAConformance(PdfUAConformance.PdfUA2));
document.Save("release-notes-pdfua2.pdf"); // the declared profile is the document's default save options
```
<!-- endsnippet -->

- The first level-1 heading becomes the title unless `configure` sets one. PDF/UA still needs `WithLanguage`.
- An image without alternate text (`![](chart.png)`) is a `Figure` without `Alt`, reported as `FigureWithoutAlternateText`, which PDF/UA-2 does not allow: write the alternate text in the brackets.
- Raw HTML is dropped (`MarkdownHtmlIgnored`), and images are never fetched from the network: they come from `MarkdownOptions.WithImageResolver` or a file under `WithBaseDirectory`. See [Markdown](building-documents.md#markdown) in the builder guide.

Conformance: [ISO 14289-1 (PDF/UA-1)](https://github.com/michaelstonis/Broadside/blob/main/docs/conformance/iso-14289-1.md), [ISO 14289-2 (PDF/UA-2)](https://github.com/michaelstonis/Broadside/blob/main/docs/conformance/iso-14289-2.md), [Well-Tagged PDF 1.0](https://github.com/michaelstonis/Broadside/blob/main/docs/conformance/wtpdf-1.0.md) and [ISO 32000-2 §14.7, §14.8](https://github.com/michaelstonis/Broadside/blob/main/docs/conformance/iso-32000-2.md).

## Tagging an existing file

`AutoTag` gives an untagged document a structure tree built from its [layout tree](extracting-text.md#the-layout-tree): columns, paragraphs, headings, lists, tables and figures, in reading order, with running headers and footers as artifacts. It does not invent what it cannot know: a figure gets placeholder alternate text (`AutoTaggingOptions.WithFigureAlternateText`) and is listed in `AutoTaggingResult.Figures`, so you can write real descriptions before saving. A document that is already tagged is left alone unless `WithForce()` is set.

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#auto-tag -->
```csharp
// An untagged file: the layout tree finds its columns, paragraphs, headings, lists, tables and figures, and tags them.
PdfOptions options = new PdfOptions().UseStandard14Fonts(); // metrics and programs for fonts the file does not embed
using PdfDocument document = PdfDocument.Open("layout-two-column-untagged.pdf", options);
AutoTaggingResult result = document.AutoTag(new AutoTaggingOptions().WithLanguage("en-US"));
document.Properties.Title = "Two columns";
Console.WriteLine($"Tagged: {result.IsTagged}, figures needing alternate text: {result.Figures.Count}");

// PDF/UA needs every font embedded, which the PDF/A conversion does; the file then claims both.
PdfAConversion conversion = document.ConvertToPdfA(PdfAConformance.PdfA2u);
document.Save("two-columns-pdfua1-pdfa2u.pdf", conversion.CreateSaveOptions().WithPdfUAConformance(PdfUAConformance.PdfUA1));
```
<!-- endsnippet -->

Here the file uses fonts it does not embed, which PDF/UA does not allow; the PDF/A conversion embeds them, so the file is saved as both PDF/UA-1 and PDF/A-2u.

## Validating PDF/UA

`ValidatePdfUA` checks a document as it is, without saving it, so an incoming file can be checked before anyone relies on it. It runs the checks a PDF/UA save runs, and checks what a save would write (the `pdfuaid` identification, the metadata stream, `MarkInfo`, `DisplayDocTitle`, page `Tabs`) on the file's own values. It changes nothing. The level comes from the file's claim, or from the argument; a file claiming PDF/UA-1 can be checked as PDF/UA-2, and is then not claimed.

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#pdfua-validate -->
```csharp
// Checks a file as it is, without saving it: the level comes from its pdfuaid claim, or pass one.
using PdfDocument document = PdfDocument.Open("annual-results-pdfua1.pdf");
PdfUAValidation validation = document.ValidatePdfUA();
Console.WriteLine($"{validation.Conformance}: claimed {validation.IsClaimed}, {validation.Violations.Count} violations");
foreach (PdfUARuleViolation violation in validation.Violations)
{
    Console.WriteLine($"  rule {violation.Rule} (Matterhorn {violation.Checkpoint}): {violation.Message}");
}

// Machine checks are necessary, not sufficient: these need a person, and these are not checked yet.
Console.WriteLine($"For manual review: {string.Join(", ", validation.MachineUncheckable)}");
Console.WriteLine($"Not checked yet: {string.Join(", ", validation.RulesNotChecked)}");
```
<!-- endsnippet -->

Each violation names its veraPDF rule. For PDF/UA-1 it also names its [Matterhorn Protocol 1.1](https://pdfa.org/resource/the-matterhorn-protocol/) checkpoint, such as `13-004` for a figure with no alternate text; PDF/UA-2 rules cite ISO 14289-2 clauses. A structure tree repaired on reading is reported under the rule the damage breaks. Well-Tagged PDF levels the file declares are checked with the PDF/UA-2 rules: `WellTaggedConformant` lists the ones that pass.

Passing is necessary for PDF/UA, not sufficient. `IsConformant` means no rule that was checked fails:

- `MachineUncheckable` lists the Matterhorn failure conditions only a person can judge. Examples: whether alternate text describes its figure, whether the reading order is logical, and whether the title identifies the document.
- `RulesNotChecked` lists what software could check and this does not yet: Matterhorn checkpoints for PDF/UA-1, ISO 14289-2 clauses for PDF/UA-2.

A full check still needs a person, or a validator such as veraPDF for the rules not covered.

## Validating the structure tree

`ValidateTaggedPdf` checks the structure tree of any document against the tagged PDF rules of ISO 32000-2, whether or not the file claims PDF/UA. It changes nothing. It reports:

- an element nested where the standard does not allow it, such as a paragraph directly in a list or a second `THead` in a table. The rule names the pair, as in `ISO 32000-2 Annex L L-P`, and `Reference` is the element.
- a structure type that is neither standard nor role mapped to a standard type, a namespace the structure tree root does not list, `H` mixed with numbered headings, and attributes on element types they do not apply to.
- a document that is not marked as tagged, or has no structure tree.

Each violation carries its `Standard` and `Clause`. A file that declares ISO/TS 32005 (`PdfDeclaration.StructureNamespaceInclusion`) is also held to that document's rules for mixing the PDF 1.7 and PDF 2.0 structure namespaces; pass `PdfTaggedPdfConformance.NamespaceInclusion` to apply them to any file. `RulesNotChecked` lists what is left to a full validator.

## Writing PDF/A

A PDF/A save adds what the profile needs (an output intent and XMP metadata with the PDF/A identification) and checks the rest, such as embedded fonts, and identifies the file only when it conforms:

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#pdfa-save -->
```csharp
using PdfDocument document = PdfDocument.Create();
PdfCanvasFont sans = document.EmbedFont(File.ReadAllBytes("LiberationSans-Regular.ttf")); // PDF/A embeds every font
using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
{
    canvas.BeginText();
    canvas.SetFont(sans, 14);
    canvas.MoveText(72, 720);
    canvas.ShowText("Kept for the long term.");
    canvas.EndText();
}

document.Properties.Title = "Archive copy";
document.Save("archive-pdfa2b.pdf", new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b));

foreach (Diagnostic diagnostic in document.Diagnostics.Where(d => d.Code == "PdfANonConformant"))
{
    Console.WriteLine($"Not PDF/A: {diagnostic.Message}"); // the save checks the rules it can and says what fails
}
```
<!-- endsnippet -->

Files of any kind may be attached at PDF/A-3, PDF/A-4f and PDF/A-4e only; PDF/A-2 and PDF/A-4 allow attached PDF/A files.

The levels `PdfAConformance` offers:

| Level | Standard | Adds to the level before it |
|---|---|---|
| `PdfA1b` | ISO 19005-1, level B | The strictest part, on the PDF 1.4 base: a `%PDF-1.4` file with a classic cross-reference table, an ICC version 2 output intent, metadata whose document information dictionary and XMP packet agree, and font subsets that list their glyphs (`CIDSet`). It forbids transparency, JPEG 2000, 16-bit images, LZW, optional content and attached files. |
| `PdfA1a` | ISO 19005-1, level A | Tagged logical structure as for `PdfA2a`, with `Lang` values of letters only and every font mapped to Unicode. |
| `PdfA2b`, `PdfA3b` | ISO 19005-2, -3, level B | Reliable visual reproduction: fonts embedded, an output intent, XMP identification, no encryption, JavaScript or forbidden actions, an appearance for every annotation. PDF/A-3 allows attached files of any kind as associated files. |
| `PdfA2u`, `PdfA3u` | level U | Every glyph shown maps to Unicode, so the text can be searched and extracted. |
| `PdfA2a`, `PdfA3a` | level A | Tagged logical structure: a structure tree with `Marked` true, structure types standard or role-mapped to one, well-formed `Lang` values, and `ActualText` for Private Use Area glyphs. The save also checks, beyond veraPDF's profile, that the content is tagged or an artifact, that its language is known, and that figures, formulas and forms have alternate text. |
| `PdfA4` | ISO 19005-4 | PDF 2.0 based: no document information dictionary, `pdfaid:rev` 2020, no conformance letter. |
| `PdfA4f` | ISO 19005-4, F | Attached files of any kind, in an `EmbeddedFiles` tree. |
| `PdfA4e` | ISO 19005-4, E (Annex B) | 3D and RichMedia annotations, kept as stored (Broadside does not render them), with U3D or PRC 3D streams; attached files of any kind. |

PDF/A-1 is for archives that still require it; PDF/A-2b keeps everything PDF/A-1b does and allows more, so prefer it when the recipient accepts it. A PDF/A-1 save refuses what PDF/A-1 forbids rather than rewriting it: transparency is not flattened, optional content is not removed and JPEG 2000 images are not re-encoded, so such a document reports `PdfANonConformant` with the rule that forbids it, and `ConvertToPdfA(PdfAConformance.PdfA1b)` lists it under `NotConverted`. The rules are those of veraPDF's open PDF/A-1 validation profile, cited by its rule identifiers: ISO 19005-1 itself is not yet in Broadside's specification set.

A flow document with tagging on (the default) is already level A, so it saves as `PdfA2a` or `PdfA3a` once it has a language. `ConvertToPdfA(PdfAConformance.PdfA2a)` tags an untagged document with `AutoTag` first; replace the placeholder alternate text of the figures it finds. Level A is an archival level, not an accessibility claim: veraPDF checks only a few structure rules for it. Use PDF/UA (`WithPdfUAConformance`), which can be combined with PDF/A-2a or -3a, when the file must be accessible.

### E-invoices (Factur-X and ZUGFeRD)

A Factur-X or ZUGFeRD 2.x invoice is a PDF/A-3 file with the CII XML invoice attached to the document and described in its XMP metadata. `AttachInvoice` embeds the XML (`text/xml`, with the relationship the profile calls for: `Data` for Minimum and Basic WL, `Alternative` for the others), lists it under `factur-x.xml` (`xrechnung.xml` for XRechnung), associates it with the document, and writes the `fx` properties with the extension schema PDF/A-3 needs. Save as PDF/A-3b or PDF/A-3u; any other save writes the invoice but records an `InvoiceNotPdfA3` warning. `ExtractInvoice` reads an invoice back:

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#einvoice -->
```csharp
using PdfDocument document = PdfDocument.Create();
PdfCanvasFont sans = document.EmbedFont(File.ReadAllBytes("LiberationSans-Regular.ttf"));
using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
{
    canvas.BeginText();
    canvas.SetFont(sans, 14);
    canvas.MoveText(72, 720);
    canvas.ShowText("Invoice INV-42"); // the human-readable invoice
    canvas.EndText();
}

// The CII XML your invoicing system produced: embedded, associated with the document and described in the XMP packet.
byte[] xml = File.ReadAllBytes("factur-x.xml");
document.AttachInvoice(xml, new PdfInvoiceOptions().WithProfile(PdfInvoiceProfile.EN16931));
document.Properties.Title = "Invoice INV-42";
document.Save("invoice-pdfa3b.pdf", new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA3b));

using PdfDocument received = PdfDocument.Open("invoice-pdfa3b.pdf");
PdfInvoiceAttachment? invoice = received.ExtractInvoice();
Console.WriteLine($"{invoice?.File.Name}: profile {invoice?.Profile}, {invoice?.GetXml().Length} bytes");
```
<!-- endsnippet -->

The XML is checked only to be well-formed, with a `rsm:CrossIndustryInvoice` root. Generating it and validating it against the CII schema or the EN 16931 rules is up to your invoicing system. Attaching again replaces the invoice. ZUGFeRD 1.0 and UBL invoices are not supported.

## Converting to PDF/A

`ConvertToPdfA` changes an existing document so it can conform: it embeds fonts the file only names (from the font resolvers you configure, here the bundled Standard 14 fonts), adds the output intent and metadata, and removes what the profile forbids. It reports each change, and what it could not convert, before anything is saved:

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#pdfa-convert -->
```csharp
using PdfDocument document = PdfDocument.Open("text-standard14.pdf", new PdfOptions().UseStandard14Fonts());
PdfAConversion conversion = document.ConvertToPdfA(PdfAConformance.PdfA2b);
foreach (string change in conversion.Changes)
{
    Console.WriteLine($"Changed: {change}");
}

foreach (string problem in conversion.NotConverted)
{
    Console.WriteLine($"Could not convert: {problem}");
}

if (conversion.IsConformant)
{
    document.Save("text-standard14-pdfa2b.pdf", conversion.CreateSaveOptions());
}
```
<!-- endsnippet -->

`CreateSaveOptions` returns the save options for the profile the conversion targeted.

## Validating PDF/A

`ValidatePdfA` checks any file against PDF/A without converting or changing it, for files you did not create: archive intake, document management, e-filing. With no argument it checks the level the file claims in its XMP metadata (`pdfaid:part` and `pdfaid:conformance`), and throws when the file claims none, or a level Broadside cannot check; pass a level to check another:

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

The rules are those a PDF/A save checks, cited by veraPDF rule identifier, and the file is checked as it is: its header and binary comment, its trailer `ID`, encryption, the bytes after `%%EOF`, its output intents and its XMP identification. Every repair the parser made while reading is a violation, so a damaged file is never reported conformant: a wrong stream `Length` breaks rule 6.1.7.1-1, and a repair without a veraPDF rule of its own (a cross-reference table rebuilt by scanning) is reported under the ISO 32000-2 clause it breaks, as `ISO 32000-2 7.5.5-1`. An encrypted file reports the encryption rule and is still checked. `RulesNotChecked` lists the veraPDF rules left to a full validator such as veraPDF, so you know what the result does not cover. Validation is a read: it never throws for a non-conforming file and may run while other threads render the document.

Conformance: [ISO 19005-2 (PDF/A-2)](https://github.com/michaelstonis/Broadside/blob/main/docs/conformance/iso-19005-2.md), [ISO 19005-3 (PDF/A-3)](https://github.com/michaelstonis/Broadside/blob/main/docs/conformance/iso-19005-3.md) and [ISO 19005-4 (PDF/A-4)](https://github.com/michaelstonis/Broadside/blob/main/docs/conformance/iso-19005-4.md), by veraPDF rule.

## Writing PDF/X

Print production exchanges files as PDF/X. `WithPdfXConformance` takes the level and the printing condition, written as the file's `GTS_PDFX` output intent: PDF/X-1a:2003 for CMYK and spot colour without transparency (PDF 1.4 at most), PDF/X-4 for ICC colour, transparency and layers (PDF 1.6 or 1.7). PDF/X-4 always needs the press's ICC output profile in `DestinationProfile`; PDF/X-1a needs one only for a condition that is not in the ICC registry. Broadside bundles no profile.

<!-- snippet: samples/guides/AccessibilityConformance/Program.cs#pdfx-write -->
```csharp
using PdfDocument document = PdfDocument.Create();
document.Properties.Title = "Spring catalog";
PdfPage page = document.Pages[0];
page.TrimBox = new PdfRectangle(36, 36, 576, 756); // the finished size; printers want a trim (or art) box on every page
page.BleedBox = new PdfRectangle(27, 27, 585, 765);
using (PdfCanvas canvas = page.CreateCanvas())
{
    canvas.SetFillColor(PdfColor.FromCmyk(0, 0.6f, 1, 0)); // PDF/X-1a: CMYK, gray and spot colour only
    canvas.Rectangle(27, 600, 558, 165);
    canvas.Fill();
}

// A registered printing condition needs no profile for PDF/X-1a; PDF/X-4 always needs the press's ICC output profile
// (DestinationProfile = File.ReadAllBytes("press.icc")).
var press = new PdfXOutputIntent { OutputConditionIdentifier = "FOGRA39", OutputCondition = "Coated FOGRA39" };
document.Save("catalog-pdfx1a.pdf", new PdfSaveOptions().WithPdfXConformance(PdfXConformance.PdfX1a2003, press));

using PdfDocument printed = PdfDocument.Open("catalog-pdfx1a.pdf");
PdfXValidation validation = printed.ValidatePdfX(); // the level the file claims (GTS_PDFXVersion)
foreach (PdfXRuleViolation violation in validation.Violations)
{
    Console.WriteLine($"Rule {violation.Rule}: {violation.Message}");
}
```
<!-- endsnippet -->

The save first checks the document and changes nothing: every page has a `TrimBox` or an `ArtBox` (not both) inside its `BleedBox` and `MediaBox`, every font is embedded, nothing is encrypted, there are no PostScript XObjects, no JavaScript and no actions other than navigation, and the version fits the level. PDF/X-1a also forbids DeviceRGB, ICC-based and Lab colour, transparency, JBIG2 and JPEG 2000; PDF/X-4 requires DeviceRGB or DeviceCMYK to match the output profile, or a default colour space. A rule the file breaks is a `PdfXNonConformant` diagnostic, and the file is saved without the output intent and identification (`PdfXNotIdentified`); strict mode throws. Colour is never converted: convert it first with `ConvertColors`.

A conformant save writes the output intent (sharing the profile with a PDF/A output intent of the same save), `GTS_PDFXVersion` and `Trapped` (`True` or `False`, never `Unknown`) in the document information dictionary, and for PDF/X-4 `pdfxid:GTS_PDFXVersion` in the XMP metadata. PDF/X combines with PDF/A-1, PDF/A-2 and PDF/A-3: both checks run and the version is the lower of the two ceilings. PDF/A allows only one output profile, so a PDF/X save of a file that claims PDF/A and keeps an output intent with a different profile is refused (rule output-intent-6) and the file stays valid PDF/A; save it with the same profile. `ValidatePdfX` checks any file without saving it, against the level it claims or the one you pass; `RulesNotChecked` names the rule groups it leaves out, such as annotation placement and halftones.

ISO 15930 (PDF/X) is not in the repository: the rules follow the Ghent Workgroup's public descriptions and are not checked against the ISO text, and there is no open reference validator to test them with.
