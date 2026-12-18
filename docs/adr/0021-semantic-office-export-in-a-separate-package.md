# Semantic Office export in a separate package

Issue #674: users want "convert to Word" and "convert to Excel". The layout tree already recovers headings, paragraphs, lists, tables and figures, which is the hard part of a reflowable export; what is missing is OOXML writing and a decision on how far to go. The owner chose a semantic export on 2026-12-02. This record states its scope, what it does not do, and how content it cannot carry over is reported.

## Decision

A new package, `Broadside.Office`, writes a layout tree (`LayoutTree`, built by `PdfDocument.ExtractLayout`) as a Word document (DOCX, WordprocessingML) and its tables as an Excel workbook (XLSX, SpreadsheetML), both in the Office Open XML packaging of ISO/IEC 29500. Its types live in the `Broadside.Office` namespace, matching the package; Office joins the areas the public namespaces may use.

- **Semantic, not fixed layout.** Headings become heading styles, paragraphs paragraphs, lists numbered or bulleted lists, tables real tables, and figures inline pictures. Page geometry is not kept: no positioned text boxes, no columns, no page size. Each table of the tree becomes a worksheet, or a block on its page's worksheet.
- **Reads the public tree only.** The writers read `LayoutTree`, `LayoutNode` and its subclasses, the pages' `TextPage` glyphs and fonts, `LayoutTable.ToGrid` and `LayoutTree.Tables`, and `PdfPage.ExtractImages`. They add no layout or table heuristics of their own, and they see no internals of the core (`src/Directory.Build.props` grants internals to tests only).
- **BCL only.** `System.IO.Compression.ZipArchive` and `System.Xml.XmlWriter`, which ship with .NET and have no native component (ADR 0001). No Open XML SDK, in the package or in its tests: tests read the parts back with `ZipArchive` and `System.Xml.Linq`. `System.Xml` stays out of the core (#545) because only this package references it.
- **Streaming.** Each part is written with an `XmlWriter` straight into its ZIP entry; no part is built as a DOM.
- **Deterministic.** The same tree and options give the same bytes: parts in a fixed order, every entry dated 1980-01-01, identifiers numbered in reading order, nothing taken from the clock, the culture or a hash order. The output stream is written forward only, so a seekable and a non-seekable stream receive the same bytes.
- **Untrusted input.** The tree comes from an untrusted file, so the writers bound their work: tree depth, list levels, table columns, worksheet rows and columns, cell text length, worksheets, and image bytes each have a fixed cap. Text is filtered so a character XML 1.0 cannot carry (a control character, an unpaired surrogate, U+FFFE, U+FFFF) is replaced with U+FFFD rather than corrupting the part. Spreadsheet cells are written as inline strings or numbers, never as formulas: no `<f>` element is ever written, so a cell reading `=HYPERLINK(...)` stays text.

## Lost content is a diagnostic

Leniency (ADR 0005) says a repair is recorded, never swallowed. An export that drops or changes content is the writer's equivalent. Each kind of loss has a code, listed on `OfficeDiagnostics`:

| Code | When |
| --- | --- |
| `OfficeFigureNotExported` | A figure's image could not be carried over (it is not one upright baseline JPEG the writer can pass through). Its alternate description, else its text, is written as a paragraph in its place. A caller who turns images off has chosen the loss, and nothing is reported. |
| `OfficeLinkNotExported` | A link's URI is not an absolute `http`, `https` or `mailto` URI (a `javascript:` or `file:` link from a hostile file), so its text is written without the link. |
| `OfficeContentDropped` | A table cell overlaps a cell before it in reading order and has no place in the grid. |
| `OfficeLimitExceeded` | A bound above cut the output: content past the depth limit flattened to plain paragraphs, a table too wide for Word written as paragraphs, rows or columns past a worksheet's limits dropped, cell text truncated, worksheets past the cap not written, images past the byte budget not embedded. |
| `OfficeCharacterReplaced` | Characters XML cannot carry were replaced with U+FFFD. |

The writer counts each kind while it writes, then, once the package is complete, reports one `Diagnostic` per kind that occurred, with the count and the first pages affected, through `PdfDocument.ReportDiagnostic` on the document the tree was built from. They appear in `PdfDocument.Diagnostics` next to the diagnostics of reading, and are recorded once per code like those. A document opened in strict mode throws the first one as a `DiagnosticException`, after the output has been written in full, so strict callers learn that the export was not faithful. A tree with no pages has nothing to lose and reports nothing.

The codes are plain strings outside the core's catalog (`Diagnostic.Kind.Area` is `None`): the catalog and its areas belong to the core, and `DiagnosticCode.Create` reserves the `Broadside` owner.

## Non-goals

- Fixed-layout DOCX (positioned text boxes per page) and the hybrid tier that adds page geometry to reconstructed paragraphs.
- PPTX, RTF, ODT and the legacy binary formats.
- Columns as Word sections with columns, form fields as content controls, comments and tracked changes.
- Dates in worksheets: milestone 1 leaves them as text.
- Reading Office files. The reverse direction (DOCX to PDF) is a separate package with its own record (ADR 0020).

## Consequences

- Users judge a DOCX by how it looks in Word. Without the Open XML SDK the tests check the parts' structure and content, not schema validity; outputs should be opened by hand in Word and LibreOffice before a release.
- A figure the writer cannot pass through as JPEG is reported, not rasterized. Rasterizing vector figures needs `Broadside.Rendering` and is left for a later milestone.
- A second package versioned with the core. Its diagnostics are not in the published catalog until the owner decides to move them there.

## Considered Options

- Non-goal, pointing at the Markdown, HTML and CSV exports: no answer to "give me a Word file".
- Fixed-layout export: looks like the PDF and is miserable to edit; L to XL on top of the semantic export.
- The Open XML SDK: a third-party dependency for the package (ADR 0001); its validator as a test-only reference was considered and declined for the same reason.
- Recording nothing (the issue's first draft): silent loss contradicts ADR 0005. A result object returned from the save methods was considered; reporting through the document keeps one list of diagnostics and makes strict mode mean the same thing for export as for reading.
