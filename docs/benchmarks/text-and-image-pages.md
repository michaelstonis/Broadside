# Text- and image-heavy pages: where tile rendering repeats work

The contour-map work (`huge-vector-page.md`) found that every tile redid the whole page's path work. It fixed that with four tactics:

- culling per tile before the expensive work;
- building once and reusing across tiles and zooms;
- level of detail chosen from device size;
- bounded, block-wise memory.

This report profiles text- and image-heavy pages the same way, per stage, per tile, at the placeholder, fit, 1x, 4x and 16x. It asks which of those tactics carry over. It proposes fixes and implements none; the owner chooses.

**Short answer.**

- **The biggest problem is a cache that thrashes, not missing culling.** On the photo-heavy catalogue page, Skia's image cache and CoreGraphics' image cache stay within the 64 MiB image budget by evicting images the same viewport needs a moment later. Every tile then converts them again.
  - Skia's warm 4x viewport takes 1.4 to 1.9 s; with a 512 MiB budget it takes 5.9 ms.
  - CoreGraphics' warm 4x viewport takes 18 s; with a 512 MiB budget it takes 40 ms.
  - The software rasterizer's takes 25 ms.
- **Text is next: CoreGraphics and WebGL do not cull glyphs per tile.** Skia does, and the software rasterizer's glyph cache makes text cheap at every zoom.
  - CoreGraphics draws every glyph of each run the tile reaches, at a flat 5.5 ms per tile on tracemonkey at any zoom: 280 to 540 ms per viewport, against 6 to 11 ms with the software rasterizer.
  - The WebGL recorder tessellates every glyph of each run it reaches: 675,000 vertices per tile at 16x, and 218 ms of CPU per viewport.
- **The software rasterizer resamples every image for every tile.** On scans, photos and brochures this costs 11 to 35 ms per warm viewport, where Skia, which keeps the resampled image per transform, takes 1 to 18 ms.
- **A desktop tile pool builds the same glyph masks 2 to 5 times,** because each rasterizer has its own glyph cache.
- **Two decode paths cost more than the result needs:**
  - CMYK and ICC images cannot reduce past 1/2, so the placeholder converts 725 x 725 samples to draw 40 x 40.
  - The bi-level scans become 32 MiB of BGRA pixels.

## The pages

The pages come from `samples/documents/pdf` and the pdf.js corpus (`corpus/pdfjs`, fetched by `tools/CorpusFetcher`). Each was chosen for one property, from a census of every page (`--census`).

| Page | Why | Content |
|---|---|---|
| `tracemonkey.pdf#3` (pdf.js corpus) | Dense two-column paper set in Type 1 fonts, which no native text API draws | 6,282 glyphs, 89 runs, 7 programs |
| `dictionary.pdf#7` | The densest text page in the samples: small type, many runs | 7,728 glyphs, 107 runs, 8 programs |
| `textbook.pdf#3` | Textbook body text with figures in groups | 2,088 glyphs, 11 groups |
| `paper.pdf#1` | Academic paper, CFF fonts | 4,539 glyphs |
| `leaflet-multilingual.pdf#1` | Many scripts, CJK among them: many distinct glyphs, few repeats | 2,063 glyphs, 8 programs |
| `rashomon-vertical.pdf#1` | Vertical CJK, large glyph set | 582 glyphs in 2 runs |
| `textbook.pdf#6` | Text and one photo | 1,760 glyphs, one 2049² DCT image |
| `catalogue.pdf#9` | Photo-heavy: nine images, three of them CMYK, soft masks, groups | 27.5 MP of samples |
| `catalogue.pdf#4` | One full-page photo | 2049² DCT |
| `brochure.pdf#2` | ICC-based photo plus an image with a soft mask | 4.8 MP |
| `newsletter.pdf#0` | Text and ICC photos inside a transparency group | 2,308 glyphs, 2 images |
| `scan-memo-g4.pdf#6`, `scan-memo-jbig2.pdf#6` | Bi-level scans (CCITT G4, JBIG2) with an invisible text layer | 2550 x 3296, 1 bit |
| `scan-moon-memo-jpx.pdf#0` | JPEG 2000 color scan | 2550 x 3339 |
| `issue5567.pdf#0` (pdf.js corpus) | A single JPX image larger than the page: upscaled at every zoom from fit | 1500 x 1125 |
| `personwithdog.pdf#0` (pdf.js corpus) | Shadings inside soft-masked groups, a contrast case | 10 shadings, 9 groups |

## Method

- **Machine and build.**
  - Apple M4 Max (Arm64, 16 logical processors), macOS 27, .NET 10.0.13 (`/usr/local/share/dotnet/dotnet`), Release, JIT.
  - The load average was 14 to 22 throughout (shared with build agents), so treat times as indicative to about 20 %.
  - Medians of 3 runs.
- **Tiles.** The same as the huge-vector-page harness and the viewer:
  - 256-pixel tiles covering a 2560 x 1800 device-pixel viewport, centered on the page;
  - placeholder 0.25 px/pt, fit, 1x = 2.67 px/pt, 4x and 16x;
  - the backends configured as the viewer configures them: `SoftwareTileBackend` and `SkiaTileBackend` use `ScaledImageDecode`, k = 2 and `ShareConvertedImages`, and `WebGLTileBackend` uses `ScaledImageDecode`.
- **Harness.** `bench/Broadside.HugeVectorPage --pages file.pdf#page ...`:
  - `PageTiles.cs` runs any backend. `TextImagePages.cs` holds the probes.
  - The CoreGraphics app links `PageTiles.cs` (`--text-image-pages`).
  - The browser test takes `#page` in `BROADSIDE_TILE_BENCH_FILES`.
- **Three timings per zoom:**
  - **Open:** a freshly opened document and a new backend, the list built but not timed, then the viewport. This is the first view of a page.
  - **Zoom-in:** one document and backend through every zoom from the placeholder to 16x, the first viewport at each. This is a user zooming in.
  - **Redraw:** the same viewport again, with everything cached. This is scrolling back, or the steady state.
- **Stages.** A forwarding backend, `StageTimer`, times each paint kind inside the real backend: text, images, paths, clips, shadings and groups. A group's content counts under groups. CoreGraphics is timed whole.
- **Probes on the desktop:**
  - `GlyphProbe` mirrors the software rasterizer's glyph cache key: quantized position, matrix and rule. It counts glyph paints, distinct masks and glyphs too large to cache, times flattening against the sweep with the real `ScanlineRasterizer`, and simulates a pool of N rasterizers drawing tiles round robin.
  - `ImageProbe` reports, for each image and zoom, the reduction `DisplayImage.GetReduction` picks, the decoded size against the drawn size, and the tiles the image reaches.
  - A decode table times `GetSamplesAt` and conversion to BGRA once per image and reduction.
- **WebGL on the desktop** runs the real `Recorder` on the CPU into a `CommandList`, counting vertices. Images, groups and soft masks are counted but skipped there, because their texture uploads need the browser. The browser rows give WebGL's real totals.
- No profiler was used. `dotnet-trace` and `dotnet-counters` are not installed, and installing tools was out of scope. Allocation numbers come from `GC.GetAllocatedBytesForCurrentThread`.

## Where the time goes

### Content and build (once per page)

| Page | Ops | Glyphs | Images (at build / deferred) | Image MP | Groups | Build, fresh document (ms) | Allocated (MiB) |
|---|---:|---:|---|---:|---:|---:|---:|
| tracemonkey#3 | 89 | 6,282 | 0 | 0 | 0 | 17.4 | 1.5 |
| dictionary#7 | 157 | 7,728 | 0 | 0 | 0 | 34.0 | 1.7 |
| textbook#3 | 380 | 2,088 | 0 | 0 | 11 | 10.9 | 1.0 |
| leaflet-multilingual#1 | 77 | 2,063 | 0 | 0 | 0 | 11.9 | 1.7 |
| rashomon-vertical#1 | 2 | 582 | 0 | 0 | 0 | 14.9 | 1.2 |
| textbook#6 | 81 | 1,760 | 1 (0 / 1) | 4.2 | 0 | 11.2 | 0.9 |
| catalogue#9 | 395 | 466 | 9 (1 / 8) | 27.5 | 10 | 30.5 | 3.0 |
| brochure#2 | 124 | 436 | 2 (1 / 1) | 4.8 | 0 | 21.6 | 3.5 |
| scan-memo-g4#6 | 5 | 2,086 | 1 (1 / 0) | 8.4 | 0 | 12.4 | 2.5 |
| scan-memo-jbig2#6 | 5 | 2,086 | 1 (1 / 0) | 8.4 | 0 | 20.2 | 2.9 |
| scan-moon-memo-jpx#0 | 5 | 1,007 | 1 (0 / 1) | 8.5 | 0 | 2.3 | 0.4 |

The build is 2 to 34 ms per page, once per page. `DocumentSession` already reuses it across tiles and zooms. Font parsing and outline interning dominate it on text pages, and the build is not where tiles lose time. The CCITT and JBIG2 scans are decoded at build, because those filters have no scaled decode. DCT and JPX images are deferred and decoded at the reduction a zoom needs.

### Warm viewport (redraw), all backends, desktop (ms)

Software, Skia and CoreGraphics draw pixels on the CPU. "WebGL (CPU)" is the recorder's CPU work only (tessellation and command recording), with images skipped.

| Page | Zoom | Software | Skia | CoreGraphics | WebGL (CPU) | WebGL vertices per tile |
|---|---|---:|---:|---:|---:|---:|
| tracemonkey#3 | fit | 5.6 | 19.7 | 279 | 34 | 182,401 |
| | 4x | 11.2 | 19.9 | 542 | 156 | 398,567 |
| | 16x | 8.3 | 6.0 | 434 | 218 | 674,904 |
| dictionary#7 | fit | 4.1 | 6.8 | 36 | 19 | 128,840 |
| | 4x | 6.4 | 5.9 | 71 | 60 | 170,653 |
| | 16x | 5.4 | 6.8 | 70 | 112 | 333,315 |
| textbook#3 | fit | 2.0 | 2.3 | 15 | 7.7 | 43,776 |
| | 16x | 3.4 | 4.4 | 25 | 88 | 259,635 |
| rashomon-vertical#1 | fit | 1.8 | 8.1 | 43 | 23 | 141,575 |
| | 16x | 4.5 | 4.8 | 77 | 136 | 376,278 |
| textbook#6 | fit | 3.8 | 2.1 | 12 | 6.1 | 34,642 |
| | 16x | 3.4 | 3.9 | 18 | 90 | 254,583 |
| catalogue#9 | fit | 12.3 | 3.2 | 14 | - | - |
| | 4x | 25.3 | **1,408** | **18,334** | - | - |
| | 16x | 39.2 | 20.4 | **21,355** | - | - |
| catalogue#4 | fit | 12.0 | 2.1 | 14 | - | - |
| | 4x | 35.8 | 19.1 | 18 | - | - |
| brochure#2 | fit | 24.4 | 3.3 | 25 | - | - |
| scan-memo-g4#6 | fit | 20.9 | 1.3 | 121 | - | - |
| | 1x | 24.0 | 2.0 | 21 | - | - |
| scan-moon-memo-jpx#0 | fit | 22.9 | 1.5 | 120 | - | - |
| personwithdog#0 | fit | 19.4 | 115 | 972 | - | - |
| | 4x | 53.8 | 220 | 2,263 | - | - |

### Per stage, software rasterizer and Skia (redraw, ms: text / images / groups)

| Page | Zoom | Software | Skia |
|---|---|---|---|
| tracemonkey#3 | fit | 5.5 / 0 / 0 | 19.9 / 0 / 0 |
| tracemonkey#3 | 4x | 10.2 / 0 / 0 | 19.1 / 0 / 0 |
| textbook#6 | fit | 1.3 / 1.9 / 0 | 1.6 / 0.2 / 0 |
| catalogue#9 | 4x | 0.3 / 18.3 / 3.4 | 0.2 / 768.9 / 645.6 |
| catalogue#4 | fit | 0.4 / 11.0 / 0.2 | 0.5 / 0.8 / 0.5 |
| catalogue#4 | 4x | 0 / 35.3 / 0.3 | 0 / 18.0 / 0.9 |
| brochure#2 | fit | 0.3 / 22.0 / 0.5 | 0.5 / 1.2 / 0 |
| scan-memo-g4#6 | fit | 0 / 20.8 / 0 | 0 / 1.2 / 0 |
| newsletter#0 | fit | 0 / 0 / 10.5 | 0 / 0 / 5.4 |
| personwithdog#0 | 4x | 0 / 0 / 53.4 | 0 / 0 / 311.9 |

### Open viewport (fresh document and backend, ms: total, then images and groups)

| Page | Zoom | Software | Skia | CoreGraphics |
|---|---|---|---|---:|
| textbook#6 | fit | 12 (images 7.7) | 27 (images 18.1) | 72 |
| catalogue#9 | placeholder | 145 (images 112, groups 32) | 170 (images 127, groups 40) | 154 |
| catalogue#9 | fit | 172 (images 135, groups 34) | 245 (images 194, groups 42) | 440 |
| catalogue#4 | fit | 31 (images 28) | 80 (images 76) | 259 |
| brochure#2 | fit | 44 (images 41) | 85 (images 81) | 299 |
| scan-memo-g4#6 | fit | 26 (images 26) | 115 (images 119) | 437 |
| scan-moon-memo-jpx#0 | fit | 93 (images 91) | 177 (images 176) | 504 |
| issue5567#0 | fit | 43 (images 43) | 44 (images 44) | - |

### Glyphs (software rasterizer)

| Page | Zoom | Glyph paints | Distinct masks | Paints per mask | Masks built by 15 rasterizers | Viewport, 1 rasterizer → 15 (ms) |
|---|---|---:|---:|---:|---:|---|
| tracemonkey#3 | fit | 6,965 | 743 | 9.4 | 3,526 | 11 → 22 |
| tracemonkey#3 | 4x | 1,401 | 357 | 3.9 | 1,203 | 19 → 48 |
| dictionary#7 | fit | 7,296 | 1,014 | 7.2 | 4,132 | 11 → 28 |
| paper#1 | fit | 4,221 | 1,296 | 3.3 | 3,104 | 8 → 13 |
| leaflet-multilingual#1 | fit | 2,062 | 1,191 | 1.7 | 1,686 | 7 → 8 |
| rashomon-vertical#1 | fit | 752 | 426 | 1.8 | 727 | 7 → 11 |
| newsletter#0 | 1x | - | 473 | - | 1,259 | 15 → 24 |

No glyph on these pages exceeded the 512-pixel limit, past which glyphs are filled in place. At 16x the largest glyphs here were about 400 px. Flattening and edge building for all distinct masks of a viewport is 0.5 to 6 ms, and the sweep is 0.1 to 8 ms. Mask storage stays under 1.2 MiB per viewport, well inside the 4 MiB cache.

### Images: decoded against drawn

Selected rows. "Samples per pixel" is decoded samples per drawn device pixel; the target is k = 2 per axis, so about 4.

| Page, image | Filter, color | Zoom | Drawn (px) | Reduction | Decoded (px) | Samples per pixel | Tiles reached |
|---|---|---|---|---:|---|---:|---:|
| catalogue#9, 0 | DCT, RGB | placeholder | 40² | 1/8 | 257² | 42 | 1 |
| catalogue#9, 5 | DCT, CMYK (curved) | placeholder | 40² | **1/2** | 725² | **334** | 1 |
| catalogue#9, 6 | DCT, CMYK (curved) | placeholder | 40 x 27 | **1/2** | 888 x 591 | **482** | 1 |
| catalogue#9, 5 | DCT, CMYK (curved) | 1x | 423² | 1/1 | 1449² | 11.7 | 4 |
| newsletter#0, 0 | at build, soft mask | placeholder | 17² | 1/1 | 360² | 445 | 1 |
| catalogue#4, 0 | DCT, RGB | fit | 1283² | 1/1 | 2049² | 2.5 | 30 |
| catalogue#4, 0 | DCT, RGB | 16x | 26124² | 1/1 | 2049² | 0.0 | 88 |
| scan-memo-g4#6 | CCITT, at build | fit | 1393 x 1800 | 1/1 | 2550 x 3296 | 3.4 | 48 |
| scan-moon-memo-jpx#0 | JPX | placeholder | 153 x 200 | 1/8 | 319 x 418 | 4.4 | 1 |
| issue5567#0 | JPX | fit | 2400 x 1800 | 1/1 | 1500 x 1125 | 0.4 | 80 |

Decode and conversion, once per image and reduction, fresh document (ms):

| Page, image | Reduction | Decode | Convert to BGRA | Converted (MiB) |
|---|---:|---:|---:|---:|
| catalogue#9, 0 (RGB) | 1/2 → 1/8 | 31.8 → 27.6 | 0.5 → 0.1 | 4.0 → 0.25 |
| catalogue#9, 3 (RGB) | 1/1 → 1/2 | 57.8 → 10.1 | 2.5 → 0.3 | 16.0 → 4.0 |
| catalogue#9, 5 (CMYK) | 1/1 → 1/2 | 21.2 → 17.8 | **56.0 → 13.3** | 8.0 → 2.0 |
| catalogue#9, 7 (CMYK) | 1/1 → 1/2 | 23.9 → 20.7 | **52.3 → 11.7** | 6.8 → 1.7 |
| scan-memo-g4#6 (1 bit) | 1/1 → 1/8 | 0 (at build) → 17.4 | **11.2** → 0.1 | **32.1** → 0.5 |
| scan-memo-jbig2#6 (1 bit) | 1/1 → 1/8 | 0 (at build) → 17.5 | **9.6** → 0.1 | **32.1** → 0.5 |
| scan-moon-memo-jpx#0 | 1/1 → 1/8 | **319** → 11.3 | 1.6 → 0 | 32.5 → 0.5 |
| issue5567#0 (JPX) | 1/1 → 1/2 | 59.0 → 16.0 | 0.3 → 0.1 | 6.4 → 1.6 |

### Browser (AOT, the same tile set)

Headless Chromium through Playwright, WebGL on the GPU (ANGLE Metal), `GpuBenchmarkTests.Measure_the_tiles_of_a_huge_vector_page` with `BROADSIDE_TILE_BENCH_FILES` (raw output: `artifacts/huge-vector-page-aot-text-image.md`). "First pass" is the first viewport after the list is built, with images not yet decoded. "Second pass" is the warm viewport. All times are in ms.

| Page | Zoom | Software: first / second pass | WebGL: first / second pass | WebGL vertices per tile | WASM heap (MiB) | WebGL fallbacks |
|---|---|---|---|---:|---:|---|
| tracemonkey#3 | fit | 53 / 20 | 167 / 100 | 182,402 | 80–96 | - |
| | 4x | 84 / 47 | 362 / 337 | 398,568 | 96 | - |
| | 16x | 70 / 42 | 432 / 413 | 674,905 | 115 | - |
| dictionary#7 | fit | 45 / 15 | 84 / 66 | 128,016 | 80 | - |
| | 16x | 57 / 26 | 275 / 252 | 333,315 | 96 | - |
| textbook#3 | 16x | 31 / 16 | 211 / 197 | 259,635 | 80 | - |
| rashomon-vertical#1 | 16x | 39 / 17 | 299 / 283 | 376,278 | 96 | - |
| textbook#6 | 16x | 35 / 15 | 219 / 206 | 254,583 | 96 | - |
| catalogue#9 | fit | 296 / 27 | 570 / 172 | 1,893 | 199 / 166 | transparency group rasterized |
| | 4x | 303 / 48 | 558 / 314 | 655 | 199 / 207 | transparency group rasterized |
| catalogue#4 | fit | 66 / 22 | 222 / 170 | 8,396 | 115 / 138 | transparency group rasterized |
| | 4x | 90 / 54 | 337 / 306 | 84 | 115 / 138 | transparency group rasterized |
| brochure#2 | fit | 102 / 51 | 93 / 32 | 2,324 | 138 / 153 | soft mask, blend mode (some zooms) |
| scan-memo-g4#6 | fit | 62 / 37 | 74 / 25 | 12 | 121 / 160 | - |
| scan-moon-memo-jpx#0 | fit | 287 / 37 | 284 / 24 | 12 | **487** | - |
| personwithdog#0 | 4x | 134 / 110 | 134 / 108 | - | 80 | shading rasterized |

In the browser:

- **The software rasterizer is 2x to 10x faster than WebGL on every text page,** because of WebGL's glyph tessellation (#3). At 16x, WebGL takes 200 to 410 ms per viewport where the software rasterizer takes 15 to 42 ms.
- **On the catalogue pages, WebGL rasterizes every transparency group on the CPU** (`BackendTransparencyGroupRasterized`), so it takes 170 to 314 ms per warm viewport against 22 to 54 ms with the software rasterizer.
- **The JPX scan holds 487 MiB of WebAssembly heap** with either renderer, against 120 to 160 MiB for the same page as CCITT. The full-resolution JPX decode's working memory stays in the heap, because WebAssembly memory never shrinks.
- **The first viewport of an image page is 3x to 10x the warm one** (catalogue#9: 296 against 27 ms), and image decoding is most of the difference. Decoding is the one stage a single-threaded browser cannot hide.

## Repeated work across tiles and zooms, and how well the existing caches do

| Cache | What it saves | How well it works here |
|---|---|---|
| Display list per page (`DocumentSession`) | Interpretation, font parsing, outline interning: built once per page and reused across tiles and zooms | **Well.** 2 to 34 ms per page, never repeated. |
| Software glyph cache (per rasterizer, LRU 4 MiB, quantized positions) | Mask building: 2 to 10 paints per mask within one rasterizer | **Well within one rasterizer**: text is the cheapest stage at every zoom (2 to 11 ms per viewport). **Poorly across a pool**: 15 rasterizers build 2 to 5 times the masks, and the fit viewport goes from 11 to 22 to 28 ms of CPU. In the browser there is one backend, so this costs nothing there. |
| WebGL glyph geometry cache (static, flattened outlines by size class) | Flattening, but not tessellation or culling | **Partly.** The recorder still tessellates every glyph of every run that reaches a tile: 675,000 vertices per tile on tracemonkey at 16x, where perhaps 1 or 2 glyphs touch each tile. |
| Skia glyph drawing (native typeface, or a cached `SKPath` per glyph, glyphs culled per tile) | Per-glyph culling below the run | **Works**, but Type 1 text (tracemonkey) is filled as paths and costs about 3x the software rasterizer at fit. |
| CoreGraphics glyph drawing (native font or path, **no per-glyph culling**) | Nothing below the run | **Poorly.** 5.5 ms per tile on tracemonkey regardless of zoom. |
| Scaled image decode (`GetReduction`, DCT down to 1/8, JPX by resolution level) | Decoding only what a zoom needs | **Works for RGB and gray**: the placeholder decodes 1/8. **Defeated by curved conversions** (CMYK, ICC with curves), which cap at 1/2, so a 40-pixel thumbnail converts up to 482 samples per pixel. A reduced DCT decode saves less than expected (27.6 ms at 1/8 against 31.8 ms at 1/2): entropy decoding, not the inverse DCT, dominates. |
| `SharedImageCache` (converted pixels shared by a pool's backends) | Conversion once per document | **Works**: conversion is once per image and reduction. |
| Skia and CoreGraphics `ImageCache` (converted, and resampled per transform, within the image budget) | Conversion and resampling across tiles | **Very well while the images fit the 64 MiB budget** (0.2 to 2 ms per warm viewport). **Catastrophic when they do not**: catalogue#9 at 4x evicts in LRU order and reconverts 15 images (52 MP) every pass. The warm viewport takes 1.4 to 1.9 s in Skia and 18 to 21 s in CoreGraphics. With a 512 MiB budget it takes 5.9 ms in Skia and 40 ms in CoreGraphics. |
| Software `ImageSource` (last converted image) and `ImagePainter` | Conversion | **Resampling is redone for every tile**: 11 to 35 ms per warm viewport on image pages, against 1 to 18 ms in Skia. |

## Proposed fixes, ranked

The ranking weighs the measured time a fix would remove, how often the case occurs, and risk. Gains are desktop medians from the tables above unless marked "browser". "Pixel risk" compares output with today's backend, not with the software rasterizer.

| # | Fix | Removes (measured) | Pixel risk | Memory and allocation | Fit with design decisions and extension points |
|---|---|---|---|---|---|
| 1 | **Stop the image cache thrashing (Skia, CoreGraphics).** While a list replays, never evict an entry the same replay has used. When the working set exceeds the budget, draw from a per-replay reduced copy, or keep the device-resolution resampling only, instead of reconverting. Alternatively, size the budget from the viewport's working set and log a `Diagnostic` when it is exceeded. | catalogue#9 at 4x: Skia **1,408–1,932 → 6 ms** per warm viewport (measured with `--image-cache-mib 512`), open 1,528 → 371 ms; CoreGraphics **18.3 s → 40 ms** at 4x and **21.4 s → 20 ms** at 16x (measured the same way). Any page whose visible images exceed 64 MiB converted. | None: the same pixels, kept longer or drawn from the same conversion. | Bounded by the budget plus one replay's working set. A strict bound needs the "draw uncached" path. No per-tile allocation. | Inside the backends' internal `ImageCache`. No API change. Honors the `PdfOptions.ImageCacheBudget` contract. |
| 2 | **Per-glyph tile culling in CoreGraphics**, as Skia's `Misses` does: transform the outline's bounds and skip glyphs wholly outside the clip plus 2 px | tracemonkey **279 / 542 / 434 ms** per viewport at fit / 4x / 16x, expected to fall to near Skia's 20 / 20 / 6 ms; dictionary 36–70 ms, rashomon 43–84 ms | None for glyphs wholly outside the tile. | Nothing new. | Inside the backend. Uses the same rule as Skia; backends may cull below the paint, as `PathCuller` does. |
| 3 | **Per-glyph tile culling in the WebGL recorder**, before tessellation (the glyph's outline bounds through the run's transform, with `PathCuller`'s device-space test) | tracemonkey CPU **34 / 156 / 218 ms** per viewport at fit / 4x / 16x, and 0.18 to 0.67 million vertices per tile. dictionary 19 / 60 / 112 ms, textbook 8 / 43 / 88 ms. Expected to approach the vertex count of the glyphs a tile actually shows (a few thousand at 4x and 16x). In the browser, the WebGL warm viewport takes **100 / 337 / 413 ms** on tracemonkey (the software rasterizer: 20 / 47 / 42) and 197 to 283 ms at 16x on textbook, rashomon and dictionary. | None: culled glyphs cover no pixel of the tile. | Fewer vertices: 3 to 10 MiB of streamed geometry per tile at 16x drops to well under 1 MiB, which also bounds uploads (#911's budget). | Inside `Recorder.DrawGlyphs`. Reuses `PathCuller`. Needs no new design decision. |
| 4 | **Software rasterizer: keep the resampled image per (image, transform, reduction) across the tiles of a zoom**, as Skia does, for minification (fit, 1x, placeholder). Add a fast nearest or bilinear inner loop for magnification. | Warm viewport images stage: scans **21–24 ms**, brochure 22, catalogue#4 11 at fit, catalogue#9 9–16 at fit and 1x. These would fall to 1–3 ms (Skia: 0.8–1.6). At 4x and 16x, 18–35 ms per viewport is per-pixel sampling, so only a faster kernel helps there. Applies in the browser too, where the software rasterizer is the default. | **Medium.** A cached device-resolution image must use the same box-filter phase as per-tile resampling, or tile seams change. Prove it with the hashed-tile comparison from `huge-vector-page.md`. | One device-resolution image per visible image (a fit-view scan: 1393 x 1800 x 4 = 10 MiB), charged to the image budget, so #1's policy applies. | Internal to the software rasterizer, beside `SharedImageCache`, which could share it across a pool. |
| 5 | **One glyph-mask cache per document session**, shared by a pool's rasterizers (the same pattern as `SharedImageCache`) | Masks built at fit: 3,526 → 743 (tracemonkey), 4,132 → 1,014 (dictionary). CPU per viewport: 22 → 11 ms and 28 → 11 ms; 4x 48 → 19 ms. Desktop only: the browser has one backend. Wall-clock gain is smaller, since the pool runs in parallel. | None: identical keys, identical masks. | Saves memory: one 4 MiB cache (or a larger shared budget) instead of up to 15 x 4 MiB. Needs a concurrent read path with no lock per glyph (striped locks, or immutable mask blocks). | Must follow the thread-safety contract (concurrent reads and renders). Internal; no extension point. |
| 6 | **CMYK and curved ICC conversions below 1/2:** convert through a precomputed 3D/4D lookup table with interpolation. Or reduce before converting at the placeholder only, where exactness matters least. | catalogue#9: conversion 13 ms per image at 1/2 and 52–56 ms at 1/1. The placeholder viewport opens in 145 ms (software, images 112 ms) and 170 ms (Skia), of which about 40 ms is CMYK conversion at 1/2. Decoded samples per drawn pixel at the placeholder: 334–482 → about 40. | **A lookup table changes pixels** (interpolation error, typically 1 level). Placeholder-only reduction changes only the placeholder. | Smaller decoded images at the placeholder (2 MiB → 0.13 MiB per image). A lookup table costs 0.1 to 1 MiB per converter, cached per document as converters are. | Belongs in the color-management extension point (managed default), so a native CMS can still override it. The placeholder-only variant is a `GetReduction` policy change. |
| 7 | **Keep bi-level scans as 1-bit masks (or 8-bit gray)** instead of converting to BGRA: draw `DeviceGray` 1-bpc images as stencils | Conversion 9.6–11.2 ms and **32 MiB → 1 MiB** (1 bit) or 8 MiB (gray) per scan page. Open viewport at fit: Skia 115–120 ms against software 26 ms; CoreGraphics 437 ms. | Low for a stencil drawn with the same filtering as today's gray. Needs hashed-tile comparison. | Large saving per scan page: 32 MiB → 1 MiB stays within the budget for many pages at once. | Fits the display list's existing image-mask path. The backends already draw masks. |
| 8 | **Investigate soft-masked groups with shadings in Skia and CoreGraphics** (personwithdog) | Skia **115–312 ms** and CoreGraphics **970–7,300 ms** per warm viewport, against 19–54 ms with the software rasterizer. Not diagnosed further here: the stage split shows all of it under groups. | - | - | Probably a per-tile offscreen layer at page size, or shading rasterization per tile; it needs its own profile. |
| 9 | **Progressive JPX:** show the 1/8 or 1/4 resolution level first, then refine | scan-moon-memo-jpx: a full decode takes 319 ms against 11 ms at 1/8 (decode table). The fit viewport opens in 93 ms software, 177 ms Skia and 504 ms CoreGraphics. | None for the final image; the intermediate frame is a lower level of detail, as the placeholder already is. | One extra small decode. | A scheduler policy (`TileScheduler`) over the existing `JpxDecode` resolution levels. |
| 10 | **WebGL: transparency groups drawn on the GPU** instead of rasterized on the CPU (`BackendTransparencyGroupRasterized`) | Browser, catalogue#4 and catalogue#9: WebGL **170 to 314 ms** per warm viewport against 22 to 54 ms with the software rasterizer | Depends on the GPU compositing path; needs the WebGL conformance comparison | A framebuffer per group level, bounded by tile size | The display list's fallback rules; a known WebGL gap, listed here because these pages hit it on every tile |
| 11 | **Bound the JPX decoder's working memory** (decode by tile or code-block row instead of whole planes) | Browser: the JPX scan holds **487 MiB** of WebAssembly heap, which never shrinks, against 120–160 MiB for the same page as CCITT | None | The point of the fix | Inside `JpxDecode` (filter extension point); `docs/benchmarks/jpx-tier1.md` is the baseline |

What did not show up:

- **Display-list build:** 2 to 34 ms, once per page.
- **Glyph hinting:** there is none, and nothing measured suggests it is needed for speed.
- **Glyphs too large for the software cache:** none at 16x on these pages.
- **Color conversion of RGB and gray images:** under 3 ms even at full resolution.
- **Shadings outside groups.**

The software rasterizer's text path needs nothing beyond #5.

### How the contour-map tactics carry over

- **Cull per tile before expensive work.** Carries over for glyphs: #2 and #3. The software rasterizer and Skia already do it.
- **Build once, reuse across tiles and zooms.** Carries over for resampled images (#4) and glyph masks across a pool (#5). It is already done for display lists and converted images. The image cache needs its eviction fixed so that reuse actually happens (#1).
- **Level of detail from device size.** Already there for RGB DCT and JPX. Missing for curved conversions (#6) and bi-level scans (#7), and as progressive JPX (#9).
- **Bounded memory.** The budget exists, but enforcing it by evicting the current viewport's images costs 1,000x in time (#1). Scans waste 32 MiB each (#7).

## Reproducing

```sh
# Desktop: every table above (software, Skia, WebGL recorder on the CPU)
dotnet run -c Release --project bench/Broadside.HugeVectorPage -- --pages \
  corpus/pdfjs/tracemonkey.pdf#3 samples/documents/pdf/dictionary.pdf#7 samples/documents/pdf/textbook.pdf#3 \
  samples/documents/pdf/paper.pdf#1 samples/documents/pdf/leaflet-multilingual.pdf#1 samples/documents/pdf/rashomon-vertical.pdf#1 \
  samples/documents/pdf/textbook.pdf#6 samples/documents/pdf/catalogue.pdf#9 samples/documents/pdf/catalogue.pdf#4 \
  samples/documents/pdf/brochure.pdf#2 samples/documents/pdf/newsletter.pdf#0 samples/documents/pdf/scan-memo-g4.pdf#6 \
  samples/documents/pdf/scan-memo-jbig2.pdf#6 samples/documents/pdf/scan-moon-memo-jpx.pdf#0 corpus/pdfjs/issue5567.pdf#0 \
  corpus/pdfjs/personwithdog.pdf#0 --runs 3
# The cache-thrash check (#1): the tiles only, with a larger image budget
dotnet run -c Release --project bench/Broadside.HugeVectorPage -- --pages samples/documents/pdf/catalogue.pdf#9 \
  --tiles-only --backend skia --backend software --image-cache-mib 512
# Per-page census, to pick pages
dotnet run -c Release --project bench/Broadside.HugeVectorPage -- --census samples/documents/pdf/catalogue.pdf
# CoreGraphics (absolute paths; this machine's Xcode 27.1 needs -p:ValidateXcodeVersion=false against the 27.0 SDK pack)
dotnet run -c Release --project bench/Broadside.Rendering.CoreGraphics.Benchmarks -p:ValidateXcodeVersion=false -- \
  --text-image-pages "$PWD/samples/documents/pdf/catalogue.pdf#9" ... --runs 3 [--image-cache-mib 512]
# Browser, AOT
samples/Broadside.Viewer.Blazor.Sample/publish-static.sh artifacts/blazor-sample
BROADSIDE_GPU_BENCH_LABEL=aot-text-image BROADSIDE_BLAZOR_APP=artifacts/blazor-sample \
  BROADSIDE_TILE_BENCH_FILES="corpus/pdfjs/tracemonkey.pdf#3,samples/documents/pdf/catalogue.pdf#9,..." \
  dotnet test --project tests/Broadside.Viewer.Blazor.BrowserTests -- --filter-method "*Measure_the_tiles_of_a_huge_vector_page" --explicit only
```

The demo's `RenderStats.RenderTilesAsync` now configures its software rasterizer and WebGL backend as the viewer's tile backends do (`ScaledImageDecode`, `ShareConvertedImages`), so browser image timings match the viewer. The Blazor restore still needs `NuGetAudit=false` (see `huge-vector-page.md`).
