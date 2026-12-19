---
title: "HTML to PDF"
---

# HTML to PDF

`Broadside.Html` turns HTML and CSS templates into tagged PDF: invoices, receipts, statements, letters, reports. It is a managed print-subset engine over the document builder, so the output is the same tagged PDF the builder writes, and with a language and `WithPdfUAConformance` it saves as PDF/UA-2. It never runs script and loads nothing from the network or the disk unless you give it a resolver. For pages that need the whole web platform, print them from a browser (see [Outside the subset](#outside-the-subset)).

```csharp
using Broadside.Html;

using PdfDocument pdf = HtmlConverter.Create(File.ReadAllText("invoice.html"),
    HtmlOptions.Default
        .WithBaseUri(new Uri("https://templates.example.com/invoices/"))
        .WithResourceResolver(uri => assets.TryGetValue(uri.AbsolutePath, out byte[]? bytes) ? bytes : null),
    doc => doc.WithPdfUAConformance(PdfUAConformance.PdfUA2));   // runs after the HTML's title, lang and meta
pdf.Save("invoice.pdf");

// A fragment inside a document you build: the page and metadata stay yours.
PdfDocument.Create(doc => doc.WithTitle("Report").WithLanguage("en").Content(c =>
{
    c.Heading(1, "Quarterly report");
    c.Html("<p>Revenue grew <strong>12%</strong>.</p><table>...</table>");
}));
```

`HtmlConverter.Create` reads the title from `<title>`, the language from `<html lang>`, and the author, subject and keywords from `<meta>`; `configure` runs after and can override any of them. `HtmlConverter.AppendPages` adds the HTML on new pages after an existing document's last page.

## What is supported

| Area | Supported |
|---|---|
| HTML | The HTML Standard's parser with the repairs browsers make: implied `html`, `head`, `body`, `tbody` and `tr`, auto-closed paragraphs, list items and table cells, character references. `script` and `template` contents are dropped; `noscript` content is shown. |
| Structure | `h1`-`h6` headings, paragraphs, `section` and `article` (`Sect`), `aside` (`Aside`), other blocks (`Div`), `ul`, `ol` and `li` (`L`, `LI`), tables with captions, header rows and `th` cells, images (`Figure` with the `alt` text, as blocks or in the line), inline blocks (`Span`), links. Borders and backgrounds are artifacts. |
| Selectors | Selectors Level 3: type, class, ID, attribute (`=`, `~=`, `\|=`, `^=`, `$=`, `*=`), combinators, structural pseudo-classes, `:not()`, `:lang()`, `:link`. |
| Cascade | User-agent, user (`WithUserStyleSheet`) and author origins, `!important`, specificity, `style` attributes, the presentational attributes e-mail templates use (`align`, `bgcolor`, `width`, `border`, `cellpadding`), inheritance, `inherit`, `initial`, `unset`, custom properties and `var()`, `calc()`. |
| At-rules | `@media print` and `all`, `@import`, `@font-face` (TrueType and OpenType through the resolver), `@page`. |
| Properties | `display` (including `inline-block`), `margin`, `padding`, `border` and its longhands (`solid`, `dashed`, `dotted`, `double`), `border-radius`, `background-color`, `width`, `height`, `min-width`, `max-width`, `min-height`, `max-height`, `box-sizing`, `vertical-align`, `color`, `font` and its longhands, `line-height`, `text-align`, `text-indent`, `text-decoration`, `text-transform`, `white-space`, `list-style-type`, `break-before`, `break-after`, `break-inside` and the `page-break-*` aliases. |
| Pages | `@page` `size` (named sizes, lengths, `landscape`) and `margin`; `@top-left`, `@top-center`, `@top-right`, `@bottom-left`, `@bottom-center` and `@bottom-right` boxes with `content` strings and `counter(page)` and `counter(pages)`; `@page :first` boxes. |
| Fonts | Generic families and their common names map to the embedded standard families (serif to Times, sans-serif to Helvetica, monospace to Courier). System fonts are never used, so the output is the same on every machine. |
| Images | PNG, JPEG, GIF, TIFF, BMP, WebP and SVG, from `data:` URLs or the resolver. |

The [conformance map](conformance.md) lists the CSS 2.1 chapters and what each covers.

## What is reported

Nothing outside the subset throws. Each kind of thing the converter leaves out is reported once per conversion as a diagnostic on the document, naming every case:

| Code | When |
|---|---|
| `HtmlCssPropertyUnsupported` | A property outside the subset (`float`, `position`, `transform`, ...), or a supported one where it is not drawn (a background on a `span`; use `display: inline-block`). |
| `HtmlCssRuleUnsupported` | A rule using an unsupported feature: pseudo-elements, `@keyframes`, `@supports`, media features, named pages. |
| `HtmlElementIgnored` | Elements with no print rendering: `script`, form controls, `iframe`, `video`, `canvas`, inline `svg`. |
| `HtmlLayoutFallback` | A simpler layout than the CSS asks for: `display: flex` and `grid` as blocks, `groove` and `ridge` borders drawn solid, an image without `alt` marked decorative. |
| `HtmlResourceNotLoaded` | A style sheet, image or font that was not loaded: no resolver, the resolver returned null, or an unsupported format. |
| `HtmlInputLimitExceeded` | Input past a bound, left out. |

## Untrusted input

Templates often hold user data, so the converter treats every input as untrusted. It reads at most `MaxInputLength` characters (16 Mi), nests at most `MaxNestingDepth` elements (256) and keeps at most `MaxElements` (100,000); set them with `WithLimits`. The style engine keeps at most 10,000 rules, follows `@import` four deep, bounds `var()` substitution and `calc()` nesting, and stops matching selectors when a work budget proportional to the document runs out. Resources load only through your resolver, at most 256 per conversion. See [Processing untrusted files](untrusted-files.md).

## EPUB

`EpubConverter.Create` converts an EPUB 2 or EPUB 3 publication through the same engine. The content documents of the spine are laid out in reading order, each from a new page; the package metadata gives the title (`dc:title`), author (`dc:creator`), language (`dc:language`), subject (`dc:description`, else `schema:accessibilitySummary`) and keywords (`dc:subject`); the table of contents (the EPUB 3 navigation document, else the EPUB 2 NCX, else the headings) becomes the outline; and links between content documents go to their targets inside the PDF.

```csharp
using Broadside.Html;

using FileStream epub = File.OpenRead("book.epub");
using PdfDocument pdf = EpubConverter.Create(epub, EpubOptions.Default,
    doc => doc.WithPdfUAConformance(PdfUAConformance.PdfUA2));   // the language comes from dc:language
pdf.Save("book.pdf");
```

Style sheets, images and fonts load from the container only, including fonts protected by EPUB font obfuscation; nothing is fetched from outside it. `EpubOptions.Html` carries the HTML options (a user style sheet, a default page, tagging, the HTML bounds); its resolver and base URI are replaced by the container's. The container is untrusted input too: `WithLimits` bounds the entry count (10,000), the bytes one entry may inflate to (64 MiB), the bytes all entries may inflate to (1 GiB) and the path depth (32), and entry names that are not plain relative paths are skipped.

| Diagnostic | When |
|---|---|
| `EpubPackageRepaired` | A broken container or package rule that is worked around: no `mimetype` file, a spine item missing from the manifest or with no XHTML in its fallback chain, an unsafe entry name, a link to a missing fragment, a navigation entry outside the spine. |
| `EpubFixedLayoutUnsupported` | A fixed-layout (`pre-paginated`) publication or content document, laid out as reflowable content. |
| `EpubScriptedContentIgnored` | Scripted content documents; scripts are never run. |
| `EpubInputLimitExceeded` | Container input past a bound, not read. |

Input that is not an EPUB publication throws `InvalidDataException`; an encrypted (DRM) publication throws `NotSupportedException`. SVG content documents, media overlays and fixed layouts are not converted ([#1007](https://github.com/michaelstonis/Broadside/issues/1007)).

## Outside the subset

Pages built for screens, with flexbox or grid layouts, positioned elements, script or web fonts in WOFF, print best from a browser engine. Print them to PDF with a headless browser (for example through Playwright's `page.pdf()`), then open the result with Broadside to add what the browser does not write: tags with auto-tagging, PDF/A conversion, metadata, signatures.

```csharp
// After the browser has written page.pdf:
using PdfDocument printed = PdfDocument.Open("page.pdf");
printed.AutoTag();                                   // structure from the layout
printed.Save("page-tagged.pdf", new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2u));
```
