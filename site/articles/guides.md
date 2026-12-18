---
title: "Guides"
---

# Guides

The guides walk through each part of the library with code you can copy. Every snippet in them is included from a console app in [`samples/guides`](https://github.com/michaelstonis/Broadside/tree/main/samples/guides) that CI builds and runs on every change (the samples of the platform rendering backends run inside those backends' tests, on their platforms), so the code on these pages compiles against the current API and does what the text says. The site's build fails when a page's code differs from its sample. Every PDF file the samples write is checked with `qpdf --check`, the signed ones with poppler's `pdfsig`, and the PDF/A and PDF/UA ones with veraPDF. The viewer snippets are copied from the viewer sample apps, which need their platform's workloads.

| Guide | What it covers | Status |
|---|---|---|
| [What's new in 1.1](whats-new.md) | Everything 1.1 adds, by area, with links to the sections below. | Written |
| [Getting started](getting-started.md) | Installing the packages; opening, inspecting, changing and saving a file; creating a document; rendering a page. | Written |
| [Reading](reading.md) | Paths, streams and bytes; diagnostics and strict mode; passwords and certificates; the objects under the model; concurrency; large files; dependency injection and logging. | Written |
| [Rendering](rendering.md) | Every rendering backend, render options, tiles, layers, hit-testing, color management, determinism and memory budgets; SVG output, TIFF, BMP and GIF export, and thumbnails. | Written |
| [Writing](writing.md) | The page canvas, PDF versions, fonts and subsetting, color fonts, images (TIFF, GIF, BMP, WebP), OCR text layers, transparency, SVG import, flow layout and portfolios. | Written |
| [Building documents](building-documents.md) | The document builder: reports, tables, invoices and forms as nested content, tagged and accessible; barcodes, charts, hyphenation, vertical text, grids, floats and footnotes, Markdown; templates and mail merge. | Written |
| [Editing](editing.md) | Incremental saves, file size, page operations, merging and splitting, stamps, Bates numbers and imposition, forms and form scripts, annotations, redaction, sanitizing, replacing text and images, converting colors, metadata, attachments and encryption. | Written |
| [Extracting text](extracting-text.md) | Text with positions, reading order and the layout tree; search, export to Markdown, JSON, HTML and CSV, chunking for AI, key-value extraction, search indexes and comparison. | Written |
| [Signatures](signatures.md) | Signing, timestamps, long-term validation, external, remote and deferred signers, validation, EU trusted lists and removing signatures. | Written |
| [Accessibility and conformance](accessibility-and-conformance.md) | Automatic tagging, PDF/UA and PDF/A, validating either without saving, and e-invoices. | Written |
| [Viewers](viewers.md) | The viewer controls for Blazor, .NET MAUI, Avalonia, Uno Platform, WinUI 3, WPF and Windows Forms, and their toolbar, panels, tools and modes. | Written |
| [Migration](migration.md) | Moving from PDFsharp, iText and PdfPig: task-by-task mappings, differences in concepts, and what Broadside does not do. | Written |
