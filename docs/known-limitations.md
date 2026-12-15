# Known limitations of v1

This is the one list of what Broadside v1 does not do, for the release notes and for anyone deciding whether to depend on it. Each item names the open issue that tracks it, where there is one (the viewer and browser items without a link have none yet). The clause-by-clause detail is in the [conformance map](conformance/README.md): every row there that is neither `done` nor `n/a` names one of the issues below (`Tracked by #N`), and `tools/ConformanceCheck` fails a row that names none.

What v1 leaves out on purpose is not listed as a limitation: JavaScript execution, XFA rendering, 3D, rich media and multimedia playback, printing and OCR are out of scope. Broadside reads those objects as data where the specification defines them and keeps them unchanged when it saves (the conformance map marks them `n/a`, each with a round-trip test). Viewer and printer behavior (page transitions, halftones, separations, trapping) is `n/a` for the same reason: it is not file content. How fast Broadside is next to PDFium and pdf.js is in the [performance comparison](https://michaelstonis.github.io/Broadside/articles/performance/).

## Reading and the document model

- **Typed views of preserved data.** Articles and threads, thumbnails, measurement and geospatial dictionaries, page-piece dictionaries, web capture and document parts are kept as stored but have no typed view; some output intent entries are not read and output intents are written only by PDF/A saves; stream data in external files (`F`, `FFilter`) is not read. [#531](https://github.com/michaelstonis/Broadside/issues/531)
- **Forms.** The page's annotation tab order (`Tabs`) is not exposed; rich text field values appear as plain text, and an existing field appearance is replaced rather than updated. [#532](https://github.com/michaelstonis/Broadside/issues/532)
- **Linearization.** Thumbnail, generic, extended generic and embedded file hint tables are neither read nor written (the outline table is written), part ordering is not validated, and an updated linearized file is read as an ordinary one. [#530](https://github.com/michaelstonis/Broadside/issues/530)
- **Remote reading of a missing page tree.** When the catalog's `Pages` entry is missing or names an object the cross-reference information does not list, a local read rebuilds the cross-reference information by scanning the whole file for a catalog with a page tree; a remote read through range requests does not, so it can find different pages, or none, in such a damaged file. [#620](https://github.com/michaelstonis/Broadside/issues/620)

## Images and fonts

- **JBIG2.** Generic regions with extended templates (ITU-T T.88 Amendment 2) are not decoded; the image is declined with a diagnostic. No real-world file in the corpus uses them. [#260](https://github.com/michaelstonis/Broadside/issues/260)
- **Damaged image data that passes through.** JPEG files, and the CCITT and single-strip JPEG data of TIFF files, are stored as they are, without decoding them at import, so damage in that data is not found then: the image is made at its declared size, and decoding it for rendering stops at the damage with a diagnostic. Damage before the first row, such as a JPEG strip whose quantization table is missing or whose every scan is unusable, leaves nothing to decode: `PdfImage.Decode` returns `null` with an error diagnostic and the image is not drawn. Decode the image after import (`PdfImage.Decode`) to check it. [#620](https://github.com/michaelstonis/Broadside/issues/620)
- **Multiple master fonts.** Instances are drawn from the default design unless the program carries a matching weight vector. [#524](https://github.com/michaelstonis/Broadside/issues/524)
- **Complex scripts.** Text layout does not shape Indic, Southeast Asian and other complex scripts. [#230](https://github.com/michaelstonis/Broadside/issues/230)
- **The CFF `random` operator.** Its value is drawn from the glyph id, so a CFF glyph that uses it can draw otherwise in a subset, which renumbers the glyphs. The Type 2 charstring format leaves the value unspecified. [#620](https://github.com/michaelstonis/Broadside/issues/620)
- **Merging font subsets.** In a simple font, a code whose glyph draws nothing, whose width is 0 and which has no ToUnicode entry is taken as a code the subset left out. A merge can then give it the glyph, width and text of another subset of the same font. In a Type 0 font, the same holds for a CID whose glyph draws nothing and which neither the `W` array nor the ToUnicode CMap lists, even when text extraction reads text for it from the program's own `cmap`; when no other subset shows that CID, the merge keeps that text. [#620](https://github.com/michaelstonis/Broadside/issues/620)

## Rendering

- **Color management.** ICC version 4 profiles convert through their AToB/BToA or matrix/TRC tags; DToB/BToD (floating-point) tags are not read. [#522](https://github.com/michaelstonis/Broadside/issues/522)
- **Transparency.** CIE-based RGB and gray group color spaces blend as the device space; alpha is shape is not carried; a page without a transparency group is not composited as an isolated group; text knockout is not applied; overprint preview does not cover groups and soft masks in colorant space; transfer functions apply per paint, before compositing. [#523](https://github.com/michaelstonis/Broadside/issues/523)
- **Other rendering cases.** A stencil mask painted with a pattern color is not drawn; reference XObjects draw their proxy, not the referenced page; with anti-aliasing off a zero-area shape paints nothing. [#524](https://github.com/michaelstonis/Broadside/issues/524)
- **Slow hostile inputs.** A crafted file can keep rendering or opening busy for a few seconds without breaking any resource limit. Strokes far larger than the page are now drawn in time proportional to what lands on it, but a form XObject runs again at every `Do`, so a form drawn many times from another form multiplies the content a page runs (a 222 KB file whose two 220 KB forms run 42 times interprets about 9 MB of content per display list), and one JBIG2 region or symbol dictionary near `PdfOptions.MaxImagePixels` (2^28 pixels by default) still takes one to two seconds to decode, and a stream decode is not cancelable. Lower `MaxImagePixels` and `MaxDecodedLength` when opening untrusted files, and use a deadline (a `CancellationToken`) when rendering them. [#620](https://github.com/michaelstonis/Broadside/issues/620)

## Text extraction and tagged PDF

- **Tagged PDF reading.** Words divided by a soft hyphen are not joined; annotations are not placed in the logical reading order and `ReversedChars` is not applied; implicit table headers and continued lists are not linked; `Lang`, `Alt` and `E` on marked content (rather than on structure elements) are not applied; pronunciation hints are not read. [#529](https://github.com/michaelstonis/Broadside/issues/529)
- **Structure validation.** The nesting rules of the standard structure elements (Annex L) and the structure namespace rules of ISO/TS 32005 are not checked. [#528](https://github.com/michaelstonis/Broadside/issues/528)

## Conformance output

- **PDF/UA and Well-Tagged PDF.** A PDF/UA-1, PDF/UA-2 or WTPDF save checks what a flow document can get wrong; requirements a read and edited document can break elsewhere (optional content, embedded files, signatures, navigation, actions, XObjects, mathematical expressions) are left to a validator. [#527](https://github.com/michaelstonis/Broadside/issues/527)
- **PDF/A.** A PDF/A-2, -3 or -4 save checks the rules listed in the conformance map; a few font, color (ICC profile internals) and metadata (XMP extension schemas) rules are left to veraPDF, and the rules taken from veraPDF's public validation profiles were not checked against the ISO 19005 text. [#533](https://github.com/michaelstonis/Broadside/issues/533)

## Signatures

- **Algorithms.** EdDSA (Ed25519, Ed448), SHAKE256 and brainpool curves for signing are not supported. [#525](https://github.com/michaelstonis/Broadside/issues/525)
- **Signature features.** Seed value dictionaries have no typed view; `Changes`, `Prop_Build` and `Cert` are not written; usage rights signatures and PKCS #1 (`adbe.x509.rsa_sha1`) signatures are not validated; signing embeds no revocation data in the CMS; CAdES signature policies and signer location are not handled; validation does not restrict a signature to its VRI entries; DocMDP is enforced at validation but other edits of a certified document are not refused; legal content attestations are not read. [#526](https://github.com/michaelstonis/Broadside/issues/526)
- **Windows Forms next to WPF.** The Windows Forms shell has what the WPF shell has (the view, the toolbar, the side panels, the file flows, the reading mode, signing, redaction, data exchange, the compare view, the page organizer and the form designer's property pane), with these differences. Its accessible objects have no scroll pattern (Windows Forms gives a control's accessible object no public way to add a UI Automation pattern). In the reading mode a block is one link label, so a run in bold or italic shows so only when the whole block is, and a heading says its level in its accessible description rather than as a UI Automation heading level. Toolbar items take no XAML-style templates (an `ItemFactory` replaces an item instead), and the theme colors are applied to the toolbar and panels directly rather than published as resources. [#833](https://github.com/michaelstonis/Broadside/issues/833)
- **Signatures in the browser.** .NET on WebAssembly has no X.509 support, so signatures are listed but not validated there.

## Viewers

The viewer packages (`Broadside.Viewer` and its Blazor, MAUI, Avalonia, Uno, WinUI and WPF controls) are part of 1.0; the Windows Forms control is new in 1.1. What they do not do:

- **Actions.** A viewer never performs an action itself: links and form widgets raise `ActionRequested` for the app to act on, and JavaScript actions are reported but never run. An annotation's additional actions (`AA`: the pointer entering, leaving, pressing or releasing it, or the field gaining or losing focus) are not raised.
- **XFA forms.** A form that carries XFA shows and fills only its AcroForm fields; the viewer raises an event so the app can explain why. The XFA data can be read and written without rendering: `PdfXfaForm.Data` sets values in the `datasets` packet, and `PdfAcroForm.SynchronizeXfaData` copies AcroForm values into it for fields bound by name or by a simple `dataRef` path (other bindings, rich text values and multi-value list boxes are skipped with a diagnostic). `PdfXfaForm.RemoveFromDocument` removes XFA from a hybrid form on request. XFA layout, scripts and template changes are not supported.
- **WebGL 2 in the browser.** The WebGL backend is opt-in, and pages or regions its GPU path does not draw (and every tile in smart dark mode) fall back to the software rasterizer, tile by tile, with a diagnostic.
- **SkiaSharp next to Avalonia and Uno.** Avalonia and Uno bring SkiaSharp 3.x, and `Broadside.Rendering.Skia` is built on SkiaSharp 4.x, so an app that uses one of those frameworks' Skia renderers cannot also use the Skia backend: an app loads one `SkiaSharp.dll`. The Avalonia viewer draws its tiles with the software rasterizer for this reason.
- **Signatures in the browser.** The Blazor viewer lists signatures without validating them (see Signatures above).

## Conversion

- **Other formats.** Broadside converts PDF to and from the formats listed in the roadmap's [formats section](https://michaelstonis.github.io/Broadside/articles/roadmap/#formats), which also says what to use for the formats it does not convert (PostScript, PCL, Excel and PowerPoint to PDF, CAD, DICOM and others). HTML, Word and EPUB conversions are planned there; XPS is a candidate if users ask for it. [#842](https://github.com/michaelstonis/Broadside/issues/842)
- **Table rows longer than a page.** A row that splits across pages has its cells laid out again for each page it lands on, so layout time grows with the row's length times its page count: a single cell of a few thousand lines (from Markdown as much as from the document builder) takes about a tenth of a second to lay out. Header rows taller than half of a page are no longer repeated (`TableHeaderNotRepeated`), which kept such rows from splitting into a page per line.

## Packaging

- **Reproducible builds.** Every package is byte-for-byte reproducible from its commit except `Broadside.Viewer.WinUI`: the CsWinRT source generator orders its output differently from build to build. [#618](https://github.com/michaelstonis/Broadside/issues/618)
