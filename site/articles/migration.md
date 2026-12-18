---
title: "Migration"
---

# Migration

These guides map the common tasks of three .NET PDF libraries to Broadside, task by task, with the differences in concepts that matter when porting code and what Broadside does not do:

| Guide | Checked against | What it maps |
|---|---|---|
| [Migrating from PDFsharp](migrating-from-pdfsharp.md) | PDFsharp 6.5.1 | Opening, drawing, MigraDoc layout, page operations, merging, forms, encryption, signatures, metadata and saving. |
| [Migrating from iText](migrating-from-itext.md) | iText Core 9.8.1 | Opening and stamping, text extraction, layout, the canvas, page operations, merging, forms, signatures, encryption, metadata and incremental saves. |
| [Migrating from PdfPig](migrating-from-pdfpig.md) | PdfPig 0.1.16 | Opening, text, words and letters with positions, layout analysis, images, metadata, forms, creating and merging documents. |

Each guide names the version of the other library it was checked against and links to that library's documentation; it does not copy code from it. Every piece of Broadside code in them comes from the [`Migration`](https://github.com/michaelstonis/Broadside/tree/main/samples/guides/Migration) sample, which CI builds and runs on every change.

Three differences run through all three guides:

- **Lenient reading with diagnostics.** A damaged file is repaired as it is read, and each repair is recorded on `document.Diagnostics`. Strict mode throws at the first repair instead. See [Diagnostics and strict mode](reading.md#diagnostics-and-strict-mode).
- **A live document model.** `PdfPage`, form fields and `Properties` are views over the file's objects, not copies. A change is made in place and written by the next `Save`, in full or as an incremental update.
- **Zero-based pages and PDF coordinates.** `document.Pages[0]` is the first page, and drawing uses PDF's coordinates: the origin at the bottom left of the page, in points.
