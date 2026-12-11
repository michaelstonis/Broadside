# Huge vector pages: why they render slowly and the plan to fix it

The owner's question: the contour map (`samples/documents/pdf/contour-map.pdf`) takes a long time to render in the Blazor demo with both the CPU and the GPU renderer, but the macOS PDF viewer and Chrome's PDF viewer show the whole page immediately. What would it take to get that performance?

**Short answer.** Most of the gap was not inherent. Every 256-pixel tile stroked all 407,448 contour segments of the page again, because each contour level is one path that spans the whole map, so the existing per-paint culling (`DisplayList.Replay(backend, region)`) never rejected any of them. In the AOT browser build a fit view of 80 tiles took 4.3 s with the software rasterizer and 9.9 s with WebGL. Every backend now culls below the paint through one shared component, `PathCuller`: before it strokes, fills or clips, it drops the subpaths, and for strokes the runs of segments, that cannot reach the tile. In the browser the fit view now takes 0.47 s with the software rasterizer (9x faster) and 0.46 s with WebGL (21x); deeper zooms take 0.18 to 0.30 s with either (19x to 88x). The software rasterizer's output is bit for bit identical; Skia and CoreGraphics change some anti-aliased edge pixels, see "Pixel identity".

## The page

One A1 page (2384 x 1684 pt), 2.9 MiB. Its display list has 197 operations:

- 131 strokes holding 1,667 subpaths and 407,448 line segments, with round joins and round caps, widths 0.3 and 0.7 pt;
- 34 fills;
- 32 glyph runs.

Each contour level is one `S` over all its chained polylines. A subpath has 244 segments on average and runs across much of the map. The contours, grid and labels are optional content groups. The WebGL renderer reported no fallback for this page. Its time is all its own.

## Method

- **Desktop.** Apple M4 Max (Arm64), macOS 27, .NET 10.0.13 (`/usr/local/share/dotnet/dotnet`), Release, JIT, tiered PGO. Harness: `bench/Broadside.HugeVectorPage` (Stopwatch, median of 5 after a warm-up), run as `dotnet run -c Release --project bench/Broadside.HugeVectorPage -- samples/documents/pdf/contour-map.pdf --stages`. It renders tiles exactly as `SoftwareTileBackend` does: `SoftwareRasterizer.Render(list, tile, transform)` on a cached display list, 256-pixel tiles, all tiles a 1280 x 900 CSS-pixel viewport at device pixel ratio 2 (2560 x 1800 device pixels) shows, centered on the page. The zoom levels are:
  - "fit": 1.07 px/pt, the whole page in the viewport;
  - 1x, 4x and 16x: 100 %, 400 % and 1600 % at DPR 2, that is 2.67, 10.67 and 42.67 px/pt;
  - the viewer's placeholder: 0.25 px/pt, the low-resolution page the scheduler draws first.
- **Stages.** `--stages` replays the same tiles through a probe backend (`StageProbe`) that times the software stroke pipeline in separate stages, using the real internal `Stroker` and `ScanlineRasterizer`:
  - mapping every point to the device: the floor of any flattening, since the contours have no curves;
  - building the outline edges: the stroker's offsets, joins and caps, plus the scan converter's clipping and cells;
  - the sweep: sort, union resolution and coverage.

  It also runs the WebGL backend's `Recorder` on the CPU, so it can count the vertices each tile tessellates. The GPU is not involved in that count.
- **Browser.** Both renderers on the AOT build (`publish-static.sh`, wasm-tools workload present), headless Chromium 1208 through Playwright, WebGL on the real GPU (ANGLE Metal). The harness is `GpuBenchmarkTests.Measure_the_tiles_of_a_huge_vector_page` and the new `RenderStats.RenderTilesAsync` in the demo. It runs the same tile set as the desktop harness, outside the viewer, takes the second of two passes, and uses a fresh page per run. Run it as `BROADSIDE_GPU_BENCH_LABEL=aot BROADSIDE_BLAZOR_APP=<site> dotnet test --project tests/Broadside.Viewer.Blazor.BrowserTests -- --filter-method "*Measure_the_tiles_of_a_huge_vector_page" --explicit only`. WebGL reads every tile back into a `Bitmap`, which costs a few ms per tile that the viewer does not pay. The "before" site is the same commit with the new culling switched off.
- **The viewer itself.** `GpuBenchmarkTests.Measure_the_viewer_with_the_software_rasterizer_and_with_WebGL` accepts `BROADSIDE_GPU_BENCH_DOCUMENTS=contour-map.pdf`, `BROADSIDE_GPU_BENCH_DESKTOP_ONLY=1` and `BROADSIDE_GPU_BENCH_QUERY=&worker=0`. With the render worker on (the demo's default), tile times are not visible to the page. With it off, the time to the first sharp page went from 849 to 805 ms and the mean open tile from 72 to 17 ms. That run counts only the few tiles drawn before the first sharp page, so it says less than the tile-set runs below.
- **Load.** The machine is shared with build agents. The first runs saw load averages of 600. The tables below were recorded at a load average of about 9. Times are indicative to 10 to 20 %, and every before/after pair ran back to back.
- **Before and after in one build.** Every backend's culler can be switched off (`CullPaths` on the software rasterizer and on the Skia and CoreGraphics backends, `Recorder.Culler.Enabled` for WebGL; internal, for measuring only). `--backend software|skia` times the tile set with culling off, then on, and compares 518 hashed tiles (12 x 12 blocks around the viewport at each zoom, plus the placeholder) both ways and against the software rasterizer. The CoreGraphics benchmark app does the same for CoreGraphics (`--huge-vector-page <pdf>`), linking the harness's `HugeVectorTiles.cs`. The `--hash` mode still hashes every tile to compare two builds.

## Where the time goes (before path culling)

### Once per page

| Stage | Desktop JIT (ms) | Browser AOT (ms) | Notes |
|---|---:|---:|---|
| Open and parse | 0.04 | - | xref, trailer, page tree |
| Display-list build | 84 | 265 | content stream inflate, lex, interpret, path storage; 16 MiB allocated; cached by `DocumentSession` across tiles and zoom levels |
| Operation bounds (first region replay) | 5 | - | once per list |
| Whole page at fit, one 2549 x 1800 bitmap | 159 | - | one pass over every segment, the way a native viewer draws a view |

### Per tile, software rasterizer, desktop JIT

| Zoom | Tiles in view | Viewport (ms) | Per tile mean / max (ms) | Map points (ms/tile) | Outline edges (ms/tile) | Sweep (ms/tile) | Subpaths reaching the tile's region replay | Of those, wholly outside the tile |
|---|---:|---:|---|---:|---:|---:|---:|---:|
| placeholder (0.25 px/pt) | 6 | 285 | 47.4 / 77.6 | 0.5 | 21.7 | 25.4 | 1,414 | 74 % |
| fit (1.07 px/pt) | 80 | 1,627 | 20.5 / 42.5 | 0.4 | 12.1 | 7.8 | 1,115 | 93 % |
| 1x (2.67 px/pt) | 88 | 2,137 | 24.3 / 29.6 | 0.5 | 16.3 | 7.9 | 1,585 | 96 % |
| 4x (10.67 px/pt) | 88 | 1,864 | 21.2 / 24.9 | 0.5 | 16.3 | 5.1 | 1,630 | 97 % |
| 16x (42.67 px/pt) | 88 | 1,809 | 20.6 / 21.5 | 0.5 | 16.8 | 3.7 | 1,630 | 97 % |

The cost per tile hardly depends on the zoom: every tile strokes almost the whole page. Building outline edges dominates: offsets, round joins and caps for every segment, then clipping each edge against the tile. The sweep is the second cost. Edges left of the tile become vertical edges on its left border, so even an empty tile sweeps thousands of cells there. Flattening is negligible: the contours are straight segments, and mapping 400k points costs 0.5 ms.

### Per tile, WebGL (CPU side measured on the desktop)

| Zoom | Recording on the CPU, desktop (ms/tile) | Vertices per tile | Vertex upload per tile (MiB) |
|---|---:|---:|---:|
| placeholder | 43.5 | 10,533,978 | 161 |
| fit | 34.8 | 8,465,525 | 129 |
| 1x | 49.1 | 11,937,385 | 182 |
| 4x | 51.0 | 12,398,941 | 189 |
| 16x | 75.1 | 18,473,970 | 282 |

The WebGL backend had no culling below the paint either. It tessellates every segment of every stroke for every tile: one quad per segment and, for round joins, a full disk at every vertex (8 to 128 triangles). It then uploads the vertex buffer and stencils all of it. That is 8 to 18 million vertices per 256-pixel tile, more at deep zoom because the disks get finer. In the viewer run the page's WebAssembly heap reached 663 MiB with WebGL, against 166 MiB with the software rasterizer. One run of 16x tiles in a reused page ran out of memory (`Arg_OutOfMemoryException`).

### Browser, AOT build, the same tile set

| Renderer | Zoom | Tiles | Viewport (ms) | Per tile mean / max (ms) |
|---|---|---:|---:|---|
| software | fit | 80 | 4,314 | 53.9 / 129 |
| software | 1x | 88 | 5,448 | 61.9 / 79 |
| software | 4x | 88 | 4,378 | 49.8 / 54 |
| software | 16x | 88 | 4,219 | 48.0 / 50 |
| webgl | fit | 80 | 9,884 | 124 / 203 |
| webgl | 1x | 88 | 15,490 | 176 / 216 |
| webgl | 4x | 88 | 15,510 | 176 / 202 |
| webgl | 16x | 88 | 23,091 | 262 / 322 |

The display-list build is 259 to 283 ms in every browser run. The AOT build runs this page's tiles 2.3x to 2.6x slower than the desktop JIT before path culling and 1.5x to 1.7x after. That is at the low end of the 3x to 5x the sample-document baseline records for text pages (`sample-documents-baseline.md`). The interpreter build, about 17x to 30x the JIT on those pages, would take on the order of 30 s for the fit view before the change. That figure is estimated, not measured.

## Answers to the specific questions

- **Does every tile re-walk all 400k segments?** It did, for strokes. `DisplayList.Replay(backend, region)` culls per paint, by the paint's bounds clipped to the clip's bounds. A contour level's path spans the map, so every tile replays nearly every stroke. Neither the software stroker nor the WebGL tessellator looked at subpaths or segments, and there is no spatial index below the operation level. `PathCuller` now adds the subpath and segment level in every backend.
- **Is stroking expanded to polygons on every tile?** Yes. `Stroker` builds the full outline (offsets, joins, caps) per tile and per zoom. Nothing is cached across tiles. The WebGL `Tessellator` does the same into triangles.
- **Level of detail at low zoom?** None. At the placeholder scale (0.25 px/pt) a grid cell of the map is 0.5 px, so most segments are sub-pixel, and the placeholder still strokes all 407k of them: 274 ms on the desktop before path culling and 119 ms after. The placeholder is one page and its 6 tiles cover all of it, so culling helps it less.
- **Is the display list cached across tiles and zooms?** Yes. `DocumentSession` keeps the list per page and layer set, so the 265 ms browser build happens once. It is not the problem.
- **Do path-bounds checks reject whole paths?** Yes, per paint, but here a paint is a whole contour level. Fills of glyph runs are culled per glyph run already, and filled glyphs outside the clip are skipped.
- **WebGL.** It tessellates strokes on the CPU (`Tessellator.EmitStroke`): quads, plus a disk per round join, every vertex re-uploaded per tile. It draws them with stencil-then-cover in union mode. It does not fall back on this page: there was no diagnostic, and no shading, group or blend mode is involved. It is slow because of the vertex volume. Its fallbacks elsewhere are shadings, tiling patterns, blend modes and soft masks (`viewer-gpu-vs-software.md`).
- **Is WASM SIMD on?** Yes. In .NET 10, `WasmEnableSIMD` defaults to `WasmEnableExceptionHandling` (true) in `BrowserWasmApp.targets`, and the publish runs `wasm-opt ... --enable-simd`. The scanline sweep and the stroker are scalar code, though. SIMD only helps where `Vector128` kernels exist (`simd-kernels.md`: compositing rows, box filter, color conversion).

## What the native viewers do that we did not

The comparison is with what the open-source code and public documentation show (PDFium and Skia for Chrome) and with what can be observed for PDFKit, whose CoreGraphics internals Apple does not publish.

| Technique | Chrome (PDFium, Skia; AGG before) | macOS (PDFKit, CoreGraphics) | Broadside before | Gap |
|---|---|---|---|---|
| Draw a view in one pass over the content | Renders the visible part of each page at the current zoom into one bitmap; each segment is stroked once per view | Tiles too, but each tile's path work is clipped to it inside CoreGraphics | 80 to 88 tiles each stroking the whole page | **Closed** for this page (`PathCuller`); a spatial index next |
| Cull geometry against the clip below the path | Skia clips edges to the clip bounds when it builds the edge list and drops what lies outside; PDFium skips objects outside the clip box | Yes (observable: deep zoom is as fast as fit) | Per paint only | **Closed** (`PathCuller`: strokes, fills and clips in every backend) |
| Hairline fast path for thin strokes | Skia draws strokes under one device pixel as anti-aliased hairlines without building a stroke polygon | Thin lines are drawn directly | Every stroke becomes a polygon, then a union-sampled sweep | **Closable**, with an owner decision (changes pixels) |
| Native code with SIMD | C++ compiled for the CPU; Skia has hand-written NEON/SSE paths | Apple's rasterizer, native and vectorized | Managed code: JIT and Native AOT on the desktop; WASM AOT in the browser, 1.8x to 2.6x slower here; scalar scanline loop | **Mostly inherent** in the browser; `Vector128` kernels close a part |
| Several threads | Chrome draws the PDF in its own process, off the browser's UI thread, and keeps the page responsive while it paints | PDFKit renders tiles on background threads, several at once | The browser build is single-threaded (WebAssembly threads would need cross-origin isolation, which static hosts such as GitHub Pages cannot provide); the opt-in render worker moves tiles off the UI thread but adds no parallelism | **Inherent** for one runtime; more workers cost memory |
| Progressive rendering, low resolution first | PDFium's progressive render API paints in time slices; Chrome shows the previous bitmap, scaled, while it redraws at a new zoom | Shows lower-resolution tiles until sharp ones arrive | Already: a 0.25 px/pt placeholder per page and stretched old tiles (`FramePart`), sliced tile renders. But the placeholder itself stroked every segment (285 ms desktop) | **Closable**: make the placeholder cheap (LOD) |
| Caching rendered pages and tiles | Keeps rendered page bitmaps | Caches tiles per level of detail | Tiles and placeholders are cached by the scheduler | No gap |
| Analytic coverage rasterizer | Skia's analytic anti-aliasing; AGG's cell rasterizer | Yes | Yes (FreeType/AGG cell scheme, exact area) | No gap. The union sampling of strokes (#335) costs extra |

What remains inherent in the browser:

- WebAssembly AOT runs this page 1.8x to 2.6x slower than the desktop JIT, which is itself slower than hand-tuned native C++ with NEON.
- The browser build has one thread per runtime.
- A native viewer drawing the fit view in one pass is bounded by about one whole-page stroke: 155 ms here in .NET on the desktop, a few tens of ms in native code.

So the target for the browser is the fit view in a few hundred ms and deep zoom in well under that. With path culling the browser draws it in 0.47 s at fit and 0.18 s at 16x with the software rasterizer, and 0.46 s and 0.26 s with WebGL.

## Path culling below the paint, in every backend (`PathCuller`)

`src/Broadside.Rendering/PathCuller.cs` is internal to `Broadside.Rendering`. The software rasterizer compiles it in; Skia, CoreGraphics, Direct2D, Android and WebGL link the same file (`<Compile Include="../Broadside.Rendering/PathCuller.cs" Link=... />`, as `SharedImageCache.cs` already is), because no package grants another its internals. Each backend keeps one instance and calls it with the path, the transform to its device pixels and the device rectangle that can show anything. It decides everything in device pixels:

- **Fills** (§8.5.3.3), either rule: a subpath whose device bounds, control points included, miss the rectangle widened by 2 pixels is dropped. A closed subpath winds around nothing outside its bounds, so dropping it changes no winding number inside the rectangle.
- **Clips** (§8.5.4): the same. If every subpath is dropped, the clip becomes the bounding rectangle of the first one, which lies outside too, so the clip is still empty.
- **Strokes** (§8.5.3.2): the reach is the pen's largest device radius (at least half a pixel), plus half a pixel for stroke adjustment, times the miter limit for miter joins or √2 for projecting square caps, plus 2 pixels. Whole subpaths outside are dropped. In an open subpath of an undashed stroke without stroke adjustment, every line or curve whose own widened bounds miss the rectangle is cut out, and the subpath is stroked as the pieces between the cuts. The caps a cut adds and the joins it removes lie outside by more than the reach.
- **Left whole**, where a cut could change pixels:
  - dashed strokes are not culled at all: the dash phase runs along the path, and carrying it across cuts is not worth its risk here;
  - closed subpaths are dropped only whole: their last segment joins the first;
  - strokes with stroke adjustment or of the thinnest line are dropped only whole: snapping looks at neighboring segments.
- **Small paths** (fewer than 32 points) are returned as they came without a look: the backend clips so few edges at least as fast as the culler would bound them. Without this, the culler's fixed cost made a nearly empty 256-pixel tile of `paths-fill-rules.pdf` (two small fills) 1.3x slower in the benchmark gate (`TileRenderingBenchmarks`, 1.8 to 2.3 µs).
- **Allocation:** when nothing is dropped the path is returned as it came. Otherwise the pieces go into buffers the culler keeps, which start empty and grow once, so a warm culler allocates nothing (`PathCullerAllocationTests`, `ContourTileBenchmarks`).

What each backend gives it:

| Backend | Device rectangle | Fills | Strokes | Clips | Not culled |
|---|---|---|---|---|---|
| Software rasterizer | the bitmap | `FillPath`, shading and pattern fills, mesh clip paths | `StrokePath`, shading and pattern strokes | `IntersectClip` (after the rectangle fast path) | glyphs, images, shadings: already culled per paint |
| Skia | `SKCanvas.DeviceClipBounds` through the base matrix | `FillPathCore` | `StrokeOutline` | `IntersectClip`, `ClipToPath` | everything when the base matrix has perspective |
| CoreGraphics | the context's clip bounding box through its CTM | `FillPathCore` | `StrokePathCore`, `ClipToStroke` | `IntersectClip`, `ClipToPath` | everything when the clip is null or infinite |
| Direct2D | the render target's clip bounds | `FillWith` | `StrokeWith` | `IntersectClip` | - |
| Android | `Canvas.GetClipBounds` through the base matrix | `FillPathCore` | `DrawStroke` | `IntersectClip`, shading and pattern clips | everything when the base matrix is not invertible |
| WebGL | the tile | `FillPath` | `StrokePath` | `IntersectClip` | a minimal change at the recorder's entry points; the tessellator is untouched |

### Results, desktop

Apple M4 Max, .NET 10 JIT, median of 5 (CoreGraphics: one run), load average 6 to 13. Viewport times in ms.

| Zoom (tiles) | Software before → after | Skia before → after | CoreGraphics before → after |
|---|---:|---:|---:|
| placeholder (6) | 274 → 119 (2.3x) | 60 → 49 (1.2x) | 75 → 81 (0.9x, noise) |
| fit (80) | 1,506 → 294 (5.1x) | 565 → 111 (5.1x) | 595 → 98 (6.1x) |
| 1x (88) | 1,966 → 194 (10x) | 1,591 → 138 (12x) | 822 → 100 (8.2x) |
| 4x (88) | 1,685 → 121 (14x) | 4,538 → 119 (38x) | 1,867 → 78 (24x) |
| 16x (88) | 1,620 → 109 (15x) | 4,550 → 104 (44x) | 2,000 → 72 (28x) |

WebGL recording on the CPU, per tile, from `--stages`:

| Zoom | Before: ms / vertices / upload | After: ms / vertices / upload |
|---|---|---|
| placeholder | 45.2 / 10,533,978 / 161 MiB | 11.8 / 2,115,721 / 32 MiB |
| fit | 36.1 / 8,465,525 / 129 MiB | 2.1 / 165,078 / 2.5 MiB |
| 1x | 57.2 / 11,937,385 / 182 MiB | 2.4 / 40,028 / 0.6 MiB |
| 4x | 71.1 / 12,398,941 / 189 MiB | 1.9 / 2,989 / 0.05 MiB |
| 16x | 79.4 / 18,473,970 / 282 MiB | 1.9 / 713 / 0.01 MiB |

Per software tile at 16x, the stages are now 0.6 ms mapping points (the probe's own walk), 0.7 ms culling, and 0.04 ms outline and sweep together. The cull is one vectorized search per subpath for the next moveto plus a bounds pass over its points. The spatial index (#3 below) would remove both walks.

### Results, browser (AOT, the same tile set)

| Renderer | Zoom | Before: viewport (ms) | After: viewport (ms) | After: per tile mean / max (ms) | Gain |
|---|---|---:|---:|---|---:|
| software | fit | 4,314 | **473** | 5.9 / 14.3 | 9.1x |
| software | 1x | 5,448 | **291** | 3.3 / 4.5 | 19x |
| software | 4x | 4,378 | **201** | 2.3 / 3.3 | 22x |
| software | 16x | 4,219 | **181** | 2.1 / 2.6 | 23x |
| webgl | fit | 9,884 | **460** | 5.8 / 21.8 | 21x |
| webgl | 1x | 15,490 | **300** | 3.4 / 4.4 | 52x |
| webgl | 4x | 15,510 | **245** | 2.8 / 3.0 | 63x |
| webgl | 16x | 23,091 | **263** | 3.0 / 3.3 | 88x |

The "before" columns are the earlier runs of the same harness with no culling below the paint. WebGL is no longer slower than the software rasterizer on this page.

### Pixel identity

- **Software rasterizer: identical.** All 518 hashed tiles match with culling off and on. `PathCullerTests` renders open polylines (round, butt and square caps; miter, round and bevel joins; widths 0 to 6 pt; a miter spike near a tile edge; a dashed stroke), curves, closed subpaths, fills under both rules and clips, under four transforms, as a 4 x 4 grid of tiles both ways, and compares every pixel.
- **Skia and CoreGraphics: not bit for bit.** Skia is identical at fit and below; at 1x, 4x and 16x, 29, 1 and 10 of 144 hashed tiles match, with up to 17,867 pixels differing by up to 136 levels at 4x. CoreGraphics matches 63 of 80 tiles at fit and 96, 53 and 129 of 144 at 1x, 4x and 16x, with differences of 1 level at 1x and deeper. The mean difference from the software rasterizer is the same with and without culling to the third decimal (Skia 0.865, 0.124 / 0.125, 0.028; CoreGraphics 0.499, 0.020, 0.007): the same geometry reaches the tile, but both libraries choose their anti-aliasing and precision per path, from its bounds and point count, and a path that spans 100,000 device pixels is drawn differently from its piece near the tile. CoreGraphics changes pixels even when only whole subpaths are dropped (no cuts), which shows the effect is the library's, not the cutting. The native backends were never bit-identical to the software rasterizer; their tests compare with tolerances.
- Direct2D and Android build here; their tests run in CI on Windows and in the Android emulator workflow, which now also watches `PathCuller.cs`.

## Ranked plan

Expected gains are for this page. "Both" means desktop and the browser.

| # | Change | Applies to | Expected gain | Cost | Notes |
|---|---|---|---|---|---|
| 1 | **Path culling below the paint** (done, `PathCuller`): skip subpaths and segment runs whose outline cannot reach the tile, for strokes, fills and clips, in every backend | Both, every backend | **Measured: 5x to 44x per viewport on the desktop; 9x to 23x (software) and 21x to 88x (WebGL) in the browser** | Done | Bit-identical in the software rasterizer. |
| 2 | **Cheaper round joins in the WebGL tessellator** (only the outer wedge, and no disk when the device radius is under a pixel); the culling half is done (#1) | WASM | Culling took vertices per tile from 8 to 18 million to 700 to 165,000 and the fit view from 9.9 s to 0.46 s; cheaper joins would cut the placeholder's 2 million vertices | Small to medium | Worked on separately. |
| 3 | **A spatial index of path segments in the display list**: per stroke or fill path, bounds of fixed chunks of about 32 segments (and per subpath), computed with the operation bounds (`ComputeExtents`) and kept with the list | Both | Removes the remaining walk over every point (about 1.2 ms of a 1.3 ms tile at 4x and 16x on the desktop, about 2 ms in the browser, for either renderer): an estimated 5x to 10x more at deep zoom, bringing a 16x view under about 50 ms in the browser; feeds #2 too | Medium. Memory about 0.5 MB here (12,700 chunks of 32 bytes); allocated once per list | Backends get the chunk bounds through a `PathView` extension or an internal side table; per-subpath bounds also drop the culler's bounds pass. |
| 4 | **Level of detail for the placeholder and thumbnails**: below about 0.5 px/pt, decimate the flattened polyline to the pixel grid (merge segments shorter than a quarter pixel) and draw sub-pixel-wide strokes as hairlines | Both | Placeholder 112 ms → an estimated 20 to 40 ms on the desktop, about 3x less in the browser; first visible content well under 100 ms | Small to medium; changes the placeholder's pixels only (it is replaced by sharp tiles) | Thumbnails (`PdfThumbnailExtensions`) benefit the same way. |
| 5 | **Hairline fast path** for strokes under one device pixel without stroke adjustment: anti-aliased lines with coverage scaled by width, instead of a polygon and a union-sampled sweep | Both | At fit the contours are 0.32 and 0.75 px wide: an estimated 2x to 3x on the remaining 3 ms fit tile and on the whole-page render (155 ms) | Medium; **changes pixels**, so it needs an owner decision and re-accepted goldens, like the glyph-cache quantization in `perf-deep-dive.md` | This is what Skia does. |
| 6 | **A fit-view raster drawn in one pass**: when the page fits in the viewport, render it as one bitmap (or 1024-pixel tiles) instead of 80 tiles of 256 | Both | With #1 and #3 the per-tile overhead is small, so a modest gain (≤ 1.5x at fit); without them it would have been 10x | Small, in `TileScheduler` options | Lower priority once #3 lands. Keep it in mind for documents with many small paints. |
| 7 | **`Vector128` in the sweep and coverage loop** | Both, mostly WASM AOT | 1.2x to 1.5x on the sweep only, now 0.03 to 1.7 ms per tile here. More on fill-heavy pages | Medium (scalar and vector paths, and `KernelBenchmarks` rows per `simd-kernels.md`) | SIMD is already enabled in the browser build, so there is no build switch to flip. |
| 8 | **Render worker** (already opt-in, on in the demo) | WASM | No speedup, but keeps the UI thread free (`viewer-render-worker.md`). Several workers rendering tiles in parallel would give about 2x to 4x wall clock | Large in memory: each worker holds its own document and caches, about 70 to 170 MiB here | Do this only after #1 to #3, which cost no memory. |
| 9 | **GPU path rendering that reuses tessellation across tiles**: tessellate a path once per zoom level in page device space, keep the vertex buffer on the GPU, and draw each tile with a translation | WASM | After #2, per-tile CPU cost near zero for vector content; zooming within a level needs no re-tessellation | Large: buffer lifetime, memory budget, invalidation on layer and optional-content changes | Stencil-and-cover stays. A compute or "loop-blinn" curve renderer is out of scope for WebGL 2. |
| 10 | Display-list reuse across zoom levels | Both | Already in place (`DocumentSession`) | - | Build is 84 ms on the desktop and 265 ms in the browser, once per page. A sliced build already keeps it off the UI thread. |

Doing #1 to #3 makes the software rasterizer in the browser draw this page's fit view in about 0.3 to 0.5 s and any deeper zoom in well under 100 ms, after a 0.27 s display-list build. With #4 the first visible content arrives within about 0.1 s of the list. That is the "immediate" feel of the native viewers, within the single-threaded WASM budget. The remaining inherent gap is the constant factor of WASM against native SIMD code (2x to 3x on top of the desktop JIT, which is itself behind native C++), not an algorithmic one.

## Reproducing

```sh
dotnet run -c Release --project bench/Broadside.HugeVectorPage -- samples/documents/pdf/contour-map.pdf --stages
dotnet run -c Release --project bench/Broadside.HugeVectorPage -- samples/documents/pdf/contour-map.pdf --hash before.txt   # compare two builds bit for bit
dotnet run -c Release --project bench/Broadside.HugeVectorPage -- samples/documents/pdf/contour-map.pdf --backend software --backend skia   # culling off and on
dotnet run -c Release --project bench/Broadside.Rendering.CoreGraphics.Benchmarks -- --huge-vector-page "$PWD/samples/documents/pdf/contour-map.pdf" --runs 1
samples/Broadside.Viewer.Blazor.Sample/publish-static.sh artifacts/blazor-sample
BROADSIDE_GPU_BENCH_LABEL=aot BROADSIDE_BLAZOR_APP=artifacts/blazor-sample \
  dotnet test --project tests/Broadside.Viewer.Blazor.BrowserTests -- --filter-method "*Measure_the_tiles_of_a_huge_vector_page" --explicit only
```

On 2026-12-10, restoring the Blazor projects failed with `NU1903` (`Microsoft.Extensions.Validation` 10.0.12 has a high-severity advisory, GHSA-rqwp-67g9-2w53). These measurements were published with `NuGetAudit=false` in the environment. The advisory needs its own fix.
