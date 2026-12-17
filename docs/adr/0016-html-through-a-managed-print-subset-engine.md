# HTML through a managed print-subset engine

Issue #635: HTML and CSS templates (invoices, receipts, statements, letters, simple reports) are the most requested way to produce PDF in .NET, because the developers who write them already know HTML. Engines that render arbitrary web pages embed a browser. ADR 0001 keeps the core and `Broadside.Layout` free of third-party and native dependencies; it does not forbid a separate package that drives an external browser, but it never contemplated one, so the route has to be chosen on purpose.

We convert HTML with a managed engine of our own that implements a print subset of HTML and CSS over `Broadside.Layout`, in a new package, `Broadside.Html`, that depends on `Broadside.Layout` and nothing else. It never executes script and never fetches anything unless the caller hands it a resolver. Anything outside the subset is printed from a browser by the caller, and the documentation gives the recipe: print the page to PDF with a headless browser (for example through Playwright), then open the bytes with Broadside to merge, stamp, auto-tag, convert to PDF/A or sign. Broadside ships no browser and no package that drives one. That option is rejected for now: it would hand output quality (tagging, PDF/UA, PDF/A, font subsetting), platform reach (browser builds, iOS, Android) and a security surface (requests and file reads made by the page) to a program Broadside does not control. It can be revisited with a new decision if demand proves it; this record would then define an adapter category, outside the core, that neither the core nor `Broadside.Layout` references.

Owner decision (2026-12-16): option 3 of issue #635, the managed engine, plus the browser recipe; no browser adapter, no script execution, no third-party dependencies.

## The engine

Three layers, each usable without the ones after it, because EPUB input (#841) reuses the first two:

1. **Parser.** An HTML tokenizer and tree builder that produce a document tree. It knows nothing of CSS.
2. **Style engine.** A CSS tokenizer and parser, selector matching and the cascade, which compute each element's style from the tree and the style sheets. It knows nothing of layout.
3. **Layout mapping.** Turns the styled tree into document-builder content (`ContainerBuilder`, `SectionBuilder`), which lays it out and tags it. It never reaches into COS (ADR 0004).

A parsed style sheet is immutable once built, so it may be cached and shared between conversions; a conversion itself runs on one thread.

## The supported subset (first milestone)

**HTML** (HTML Standard §13.2). The tokenizer covers the data, RCDATA (`title`, `textarea`), RAWTEXT (`style`, `xmp`, `iframe`, `noembed`, `noframes`), script data and PLAINTEXT states, tags and attributes, comments, the DOCTYPE, and character references (named, decimal and hexadecimal). The tree builder covers the insertion modes templates hit: implied `html`, `head` and `body`; head content; the auto-closing of `p`, `li`, `dt`, `dd`, headings and table parts; implied `tbody` and `tr`; table text moved before the table (foster parenting, simplified); void elements. Scripting is off, so `noscript` content is parsed as markup and shown. It does not implement the adoption agency algorithm: a misnested formatting end tag closes the elements opened inside it. The contents of `script` and `template` are dropped.

**CSS syntax and cascade.** CSS Syntax Module Level 3 tokenization and parsing; `<style>`, `<link rel="stylesheet">` and `@import` through the resolver, `style` attributes, the user style sheet of the options, and a user-agent sheet; `@media` with the media types `all` and `print` (anything else is skipped); Selectors Level 3 (type, universal, attribute, class, ID, the four combinators, the structural pseudo-classes, `:not()`, `:link`, `:lang()`; dynamic pseudo-classes never match in print); specificity, origins and `!important` (CSS 2.1 §6.4); inheritance and `inherit`, `initial`, `unset`; custom properties and `var()` (CSS Custom Properties Level 1); `calc()` for lengths (CSS Values and Units Level 3 §8.1).

**Properties.** `display` (`block`, `inline`, `list-item`, `none`, and the table values), `margin`, `padding` (left and right as indents of block containers, all four on table cells), `color`, `background-color` (table rows and cells), `border` and its longhands (tables and cells), `width` (tables, columns, images), `height` (images), `font-family` (the generic families and the faces of `@font-face`), `font-size`, `font-style`, `font-weight`, `font`, `line-height`, `text-align` (including `justify`), `text-indent`, `text-decoration`, `text-transform`, `white-space`, `list-style-type`, `list-style`, `page-break-before`, `page-break-after`, `page-break-inside` and their `break-*` equivalents. Vertical margins between blocks collapse to the larger.

**Paged media** (CSS Paged Media Module Level 3). `@page` with `size` (lengths, the paper names and `landscape`/`portrait`) and `margin`, the `:first` page, and the margin boxes `@top-left`, `@top-center`, `@top-right`, `@bottom-left`, `@bottom-center` and `@bottom-right`, whose `content` holds strings and `counter(page)` and `counter(pages)`.

**Content.** Paragraphs and headings with styled spans and line breaks; links to URIs and to `#id` destinations; lists, nested, with their numbering; tables with header rows that repeat on every page, column and row spans, and captions; `img` as PNG or JPEG from a `data:` URI or the resolver; `@font-face` TrueType and OpenType fonts from a `data:` URI or the resolver; `hr` as a rule.

**Tagging** (ISO 32000-2 §14.8.4). `h1`–`h6` become `H1`–`H6`, `p` and anonymous blocks of text `P`, lists `L`/`LI`/`Lbl`/`LBody`, tables `Table`/`TR`/`TH`/`TD`, `img` with `alt` a `Figure` with its alternate text (an empty `alt` an artifact), `section` and `article` `Sect`, `aside` `Aside`, other grouping elements (`div`, `main`, `nav`, `header`, `footer`, `blockquote`, `figure`, `address`, `dl`) `Div`; `lang` attributes set the language; `<title>` and `<html lang>` become the document's title and language. Conversion without tagging is an option.

## Non-goals

JavaScript (no script is parsed or run, ever), interactive form fields, transforms, filters, animations and transitions, media queries other than the print media types, `position: fixed` and `absolute`, and rendering arbitrary web pages the way a browser does. Later milestones, each its own issue: the box model on any block (borders, backgrounds, rounded corners and padding drawn by `Broadside.Layout`), `inline-block`, floats and footnotes, inline SVG, `hyphens: auto`, WOFF and WOFF2 fonts, generated content (`::before`, `::after`, counters other than the page counters), flexbox, grid, multi-column, and EPUB input.

## Unsupported input and diagnostics

HTML and CSS define their own error recovery; following it is not a diagnostic. What is recorded is what Broadside drops or approximates, through `PdfDocument.ReportDiagnostic` on the output document, so it appears in `PdfDocument.Diagnostics` and strict mode throws the first Warning (ADR 0005). Each code is reported once per conversion, after the content is built, and its message names every subject it applies to (properties, at-rules, elements, resources), so an author sees everything that was dropped:

- `HtmlCssPropertyUnsupported` (Information): a property outside the subset, or a supported property on an element where this milestone does not draw it, is ignored.
- `HtmlCssRuleUnsupported` (Information): an at-rule outside the subset, a pseudo-element, or a selector feature outside Selectors Level 3 drops its rule.
- `HtmlElementIgnored` (Information): an element whose content is not converted, such as `script`, form controls, `iframe`, `video` or inline `svg`.
- `HtmlLayoutFallback` (Warning): content is laid out differently from what the CSS asks for, such as `flex` or `grid` laid out as `block`, an inline image placed as a block, or an image without `alt` written as an artifact.
- `HtmlResourceNotLoaded` (Warning): a style sheet, image or font was not loaded: no resolver, the resolver returned nothing, or the bytes are not a supported format. Conversion continues without it.
- `HtmlInputLimitExceeded` (Warning): the input passed one of the bounds below; the rest is dropped.

## Untrusted input and resources

HTML is untrusted input, so parsing is bounded:

- **Size.** The HTML and every style sheet together are limited in characters (`HtmlOptions.MaxInputLength`, 16 Mi characters by default).
- **Depth.** Elements nest at most `HtmlOptions.MaxNestingDepth` deep (256 by default); deeper start tags are dropped with their nesting, their text kept. Layout groups nest at most 32 deep; deeper blocks are laid out flat.
- **Work.** At most `HtmlOptions.MaxElements` elements (100,000 by default), at most 10,000 style rules, and a budget of selector-matching steps; `var()` substitution is limited in depth and in the length of the value it produces (the guard CSS Custom Properties Level 1 §3.3 describes); `calc()` nests at most 32 deep; `@import` nests at most 4 deep; at most 256 resources are requested.

Resources load only through `HtmlOptions.ResourceResolver`, a function from an absolute URI to bytes, given URIs resolved against `HtmlOptions.BaseUri`. Without one, nothing is fetched from the network or read from the file system; `data:` URIs are decoded in place because they carry their bytes. Links (`a href`) are written as link annotations and never fetched.

## Consequences

- HTML support is a product of its own: the subset table (`docs/conformance/css-print-subset.md`) is published so support is as visible as PDF conformance, and every unsupported property is a support question answered by a diagnostic.
- Output is tagged and deterministic, saves as PDF/UA-2 and PDF/A when the content allows, and runs wherever Broadside runs, including the browser.
- The CSS parser of the SVG importer stays internal to the core and is not shared: it parses no at-rules, and making it public would freeze an API shaped for SVG. The two may merge later behind an internal seam.

## Considered Options

- **Document a browser recipe only.** Full browser fidelity at no cost, but no product, weakly tagged and non-PDF/A output, and every user re-solves headers, footers and page numbers. Kept as the recipe for what the subset does not cover.
- **A package that drives an installed browser over its debugging protocol.** Near-perfect fidelity for arbitrary pages, but a runtime dependency on a browser Broadside does not ship, no browser, iOS or Android support, the page's network and file access to lock down, and the browser's output quality in place of Broadside's. Rejected for now.
- **Both, the managed engine first and the browser package later.** Possible later, under a new decision; nothing here prevents it.
