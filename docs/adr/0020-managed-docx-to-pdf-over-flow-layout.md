# Managed DOCX to PDF over the flow layout

Issue #655 asked whether Broadside converts Office documents. The owner decided: DOCX to PDF only, managed, in a separate package `Broadside.Office.Docx` that reads WordprocessingML (ISO/IEC 29500-1 clause 17) and lays it out through `Broadside.Layout`'s document builder. XLSX, PPTX, RTF and legacy `.doc` stay out of scope; the documentation gives a recipe for them (convert with LibreOffice headless or Microsoft Graph, then post-process with Broadside). This record fixes what the first milestone reads, what it does not, how it reports what it cannot show, and how it treats its input as untrusted.

## Decision

**Dependencies.** The package references `Broadside.Layout` and the BCL only. The package is read with `System.IO.Compression.ZipArchive` and every part with `System.Xml.XmlReader`, streamed, never loaded as a DOM. `System.IO.Packaging` is a Microsoft package with no native component, so ADR 0001 would allow it, but it is not part of the `net10.0` shared framework, it adds nothing a converter needs over `ZipArchive` (we read three relationship files and a content types part), and its part URI validation throws on input Word itself accepts. The Open XML SDK is a third-party dependency for this purpose and is not used.

**Model.** The converter is a translator, not a second layout engine. It reads the package into a small intermediate model (blocks, runs, resolved properties), then emits document-builder calls: `Heading`, `Paragraph` with spans, `List`, `Table`, `Image`, `Section` with headers and footers. ADR 0004 holds: no COS access. Layout, line breaking, pagination, tagging and font embedding are the builder's. Page breaks will not always fall where Word puts them; we do not promise identical pagination.

**Supported subset (milestone 1).**

- Package: `_rels/.rels` to find the main document part, the main part's relationships, `styles.xml`, `numbering.xml`, the theme's major and minor Latin fonts, `settings.xml` (`evenAndOddHeaders`), `docProps/core.xml` (title, language), header and footer parts, image parts.
- Styles: paragraph and character styles with `basedOn` chains, the default paragraph style and `docDefaults`. Properties resolve in the order document defaults, paragraph style chain, character style chain, direct formatting.
- Paragraphs: alignment, spacing before and after, `auto` line spacing, first-line and hanging indents, keep with next, keep lines together, page break before. Heading levels come from `outlineLvl` (direct or through the style chain) or the built-in `heading 1` to `heading 6` style names.
- Runs: font (direct names and theme fonts), size, bold, italic, underline, strike, double strike (as strike), color, all caps, hidden text (dropped), language; text, tabs (as spaces), line and page breaks, carriage returns, no-break and soft hyphens.
- Hyperlinks to `http`, `https` and `mailto` targets and to bookmarks; bookmarks become anchor ids of their paragraph.
- Lists from `numbering.xml`: bullet, decimal, lower and upper letter, lower and upper Roman, start values and `startOverride`, nested levels.
- Tables: grid column widths, `gridSpan`, `vMerge`, header rows (`tblHeader`), rows that cannot split (`cantSplit`), a table-wide border from `tblBorders`, cell shading, nested tables.
- Images: DrawingML pictures (inline; anchored ones inline at their anchor) in PNG, JPEG, GIF, BMP or TIFF, sized from their extent, with alternate text from `wp:docPr/@descr` and the decorative flag.
- Sections: page size and orientation, margins, header and footer distance, default, first-page (`titlePg`) and even-page headers and footers, `PAGE` and `NUMPAGES` fields in them. Header and footer content is text: the paragraph's alignment, or its tab-separated parts, place it left, center or right.
- Fields: complex and simple fields show their cached result in the body; `PAGE` and `NUMPAGES` in headers and footers are live.
- Tracked changes are shown as if accepted; comments are dropped. Content controls, smart tags and custom XML show their content.
- Tagging (on by default): `H1` to `H6`, `P`, `L`/`LI`, `Table` with `TH` header rows, `Figure` with `Alt`, `Link`, the document title and language.

**Non-goals for milestone 1** (later milestones are separate issues): footnotes and endnotes, floating placement and text wrapping, text boxes, shapes, VML, equations (OMML), charts, SmartArt, embedded objects, embedded fonts, paragraph side indents, tab stops and leaders, run highlighting and shading, superscript and subscript, character spacing, paragraph borders, columns, line numbering, continuous and odd or even section breaks (each starts a new page), per-cell borders, Word's table autofit (grid widths are used), rich content in headers and footers, mixed formatting inside one heading (the heading takes its first run's formatting), table styles beyond their borders, the Strict conformance class of ISO/IEC 29500 (its namespaces are not read; Word writes Transitional). Writing DOCX (PDF to DOCX) belongs to the separate `Broadside.Office` package.

**Reporting.** DOCX is input from other producers, so ADR 0005 applies. A new diagnostic area, `DiagnosticArea.Docx`, with its catalog `DocxDiagnostics` in the core next to the other catalogs, names each repair. The converter collects diagnostics while reading and reports them on the output document through `PdfDocument.ReportDiagnostic`, so they appear in `PdfDocument.Diagnostics` with the layout's own, and a `PdfOptions.UseStrict` conversion throws the first that is not Information. Unsupported content (a text box, an equation, a footnote reference) is a Warning that names the element; an unsupported formatting property is Information, reported once per property per conversion, so a long document does not drown its caller. A document keeps one diagnostic of a code that has no file offset, so the converter merges the cases of each code into one diagnostic whose message lists them (up to 20, then a count). Nothing is dropped without a diagnostic.

Three conditions are not repairable and throw: input that is not a ZIP package (`InvalidDataException`), a package with no main document part (`InvalidDataException`), and an OLE compound file, which is either a legacy `.doc` or an encrypted DOCX (`NotSupportedException`). A package larger than its bound also throws `InvalidDataException`, before any of it is read: nothing could be kept.

**Untrusted input.** Every bound is an option with a default:

- the package size and the total bytes expanded from it (64 MiB and 256 MiB), counted as bytes are actually inflated rather than trusted from the ZIP headers;
- the number of parts (10,000) and the size of any one part (64 MiB);
- XML: DTDs prohibited, no resolver, a maximum element depth (256) beyond which a subtree is skipped, and a maximum number of elements read across the conversion (4,000,000);
- relationships with `TargetMode="External"` are never fetched: an externally linked picture is dropped with a diagnostic, and a hyperlink target is written as a link URI only for the allowed schemes.

A bound that is reached stops reading at that point with an Error diagnostic, `DocxLimitExceeded`; what was read is still laid out. Two bounds skip rather than stop: a part larger than the part bound is left out, and parts past the part count are ignored. Fuzz targets `docx-package` (the input as a package) and `docx-document` (the input as `document.xml` inside a valid package) cover the reader.

## Consequences

- The converter grows by milestone without changing its shape: each feature is a reader for more of clause 17 and, where the builder lacks a primitive (footnotes, floats, rich headers, side indents), a builder feature first.
- Fidelity questions become builder questions. Where the builder has no primitive, the converter reports instead of approximating silently.
- `DiagnosticArea` gains a member, so the core changes in the same PR. Codes outside the core's catalog cannot use the reserved `Broadside` owner, and a separate prefix for a first-party package would be inconsistent with every other first-party area.

## Considered Options

- Recipe only (option 1 of the issue): no answer for teams that cannot run LibreOffice, and it gives up tagged output from Word's own structure.
- An adapter around LibreOffice (option 2): a hard runtime dependency on a large native program, no mobile or WebAssembly, and tagging that is not ours.
- All of Office (option 4): XLSX needs a formula engine and PPTX a fixed-layout shape renderer; each is as large as this.
- Throwing when a bound is reached: simpler, but inconsistent with every other reader in the library, which records and keeps what it could read.
