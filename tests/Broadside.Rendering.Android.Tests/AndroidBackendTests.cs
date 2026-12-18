using Broadside.GoldenImages;
using Broadside.Rendering.Android.Device;
using Broadside.TestSupport;

namespace Broadside.Rendering.Android.Tests;

/// <summary>
/// The Android backend (issues #133, #134, #135) against the software rasterizer's golden images: every page of the path corpus files and of
/// the text corpus files rendered through the Android Canvas on a device or emulator at the golden images' 72 DPI, glyphs natively and
/// with forced outlines, and its replay allocating nothing once warm.
/// </summary>
/// <remarks>
/// ISO 32000-2 §8.5.3 (filling and stroking), §8.5.4 (clipping), §8.4.3 (line parameters), §10.7.5 (stroke adjustment), §9.3.6 and
/// §9.4.3 (text), §9.9 (embedded font programs); spec #33 Testing Decisions: a backend is measured against the rasterizer within a
/// perceptual threshold, never by its own snapshots. Thresholds: paths and forced outlines under the golden table's (the default,
/// edges 0.3, flat 0.05, no pixel beyond); native glyphs under <see cref="GoldenThreshold.Text"/> (edges 0.8, flat 0.05, 8 pixels);
/// forced outlines against the device's own path rendering of the same outlines under <see cref="GoldenThreshold.Tight"/> (0.01
/// everywhere, no pixel beyond).
/// </remarks>
public sealed class AndroidBackendTests
{
    /// <summary>The path corpus files of #133: the three path files and the page mapping (rotation, UserUnit, CropBox).</summary>
    internal static readonly string[] PathFiles = ["paths-fill-rules.pdf", "paths-strokes.pdf", "clipping-paths.pdf", "page-rotation.pdf"];

    /// <summary>Every text corpus file (<c>text-*.pdf</c>), issue #135.</summary>
    internal static readonly string[] TextFiles = [.. Corpus.AllFileNames.Where(name => name.StartsWith("text-", StringComparison.Ordinal))];

    /// <summary>The corpus files the device renders, and the synthetic pages it generates (<see cref="DeviceProtocol.Samples"/>, <see cref="DeviceProtocol.TransparencySamples"/>).</summary>
    internal static readonly string[] Files =
        [.. PathFiles, .. TextFiles, .. AndroidPaintTests.PaintFiles, .. DeviceProtocol.Samples, .. AndroidTransparencyTests.TransparencyFiles, .. DeviceProtocol.TransparencySamples];

    /// <summary>The files the device also renders from a document opened with a zero image cache budget.</summary>
    internal static readonly string[] UncachedFiles = AndroidPaintTests.UncachedFiles;

    public static TheoryData<string, int> PathPages() => GoldenCorpus.PagesOf(PathFiles);

    public static TheoryData<string, int> TextPages() => GoldenCorpus.PagesOf(TextFiles);

    public static TheoryData<string, int> AllPages()
    {
        TheoryData<string, int> pages = GoldenCorpus.PagesOf([.. PathFiles, .. TextFiles, .. AndroidPaintTests.PaintFiles]);
        foreach (string sample in DeviceProtocol.Samples)
        {
            pages.Add(sample, 0);
        }

        return pages;
    }

    [Theory]
    [MemberData(nameof(PathPages))]
    public void Page_matches_the_golden_image(string fileName, int page)
    {
        AndroidDevice device = AndroidDevice.Run();

        GoldenImage render = device.Render(fileName, page);

        GoldenCorpus.AssertMatchesReference("android", fileName, page, render);
    }

    [Fact]
    public void A_page_render_runs_no_more_nested_content_than_its_options_allow()
    {
        // ISO 32000-2 §8.10.1 (issue #956): a limit of 10 runs of the form draws the bar at x = 36..38 and not the one at x = 40..42,
        // with one diagnostic; the default draws all 100, in the same document right after.
        AndroidDevice device = AndroidDevice.Run();

        string[] parts = device.NestedLimit().Split('|');

        Assert.Single(parts[0].Split(','), static code => code == "ContentNestedLengthExceeded");
        Assert.Equal(["FF000000", "FFFFFFFF", "FF000000"], parts[1..]);
    }

    [Fact]
    public void The_rendering_guide_sample_matches_the_golden_image()
    {
        // samples/guides/RenderingBackends/AndroidSample.cs (issue #268), run by the device app on the emulator.
        AndroidDevice device = AndroidDevice.Run();

        GoldenImage render = device.Render(DeviceProtocol.GuideFile, 0, DeviceProtocol.Guide);

        GoldenCorpus.AssertMatchesReference("android", DeviceProtocol.GuideFile, 0, render);
    }

    [Theory]
    [MemberData(nameof(TextPages))]
    public void Text_page_drawn_with_native_glyphs_matches_the_golden_image_within_the_text_threshold(string fileName, int page)
    {
        AndroidDevice device = AndroidDevice.Run();

        GoldenImage render = device.Render(fileName, page);

        // A program Android's font engine cannot draw (or reads differently) is drawn from its outlines and reported; nothing else.
        Assert.All(device.Diagnostics(fileName, page), code => Assert.Equal("BackendNativeGlyphsUnavailable", code));
        GoldenCorpus.AssertMatchesReference("android", fileName, page, render, GoldenThreshold.Text);
    }

    [Theory]
    [MemberData(nameof(TextPages))]
    public void Text_page_drawn_from_outlines_matches_the_golden_image(string fileName, int page)
    {
        AndroidDevice device = AndroidDevice.Run();

        GoldenImage render = device.Render(fileName, page, DeviceProtocol.Outlines);

        Assert.Empty(device.Diagnostics(fileName, page, DeviceProtocol.Outlines));
        GoldenCorpus.AssertMatchesReference("android-outlines", fileName, page, render);
    }

    [Theory]
    [MemberData(nameof(TextPages))]
    public void Forced_outlines_match_the_android_path_rendering_of_the_same_outlines_within_the_tight_threshold(string fileName, int page)
    {
        AndroidDevice device = AndroidDevice.Run();
        if (device.PathReference(fileName, page) is { } refused)
        {
            Assert.Skip($"The path reference does not draw this page: {refused}");
        }

        GoldenImage outlines = device.Render(fileName, page, DeviceProtocol.Outlines);
        GoldenImage paths = device.Render(fileName, page, DeviceProtocol.Paths);

        GoldenComparison comparison = GoldenComparison.Compare(paths, outlines, GoldenThreshold.Tight);
        Assert.True(comparison.Matches, comparison.Describe());
    }

    [Theory]
    [InlineData("text-truetype-embedded.pdf")]
    [InlineData("text-truetype-composite.pdf")]
    [InlineData("text-opentype-cff-embedded.pdf")]
    [InlineData("text-cid-identity-h.pdf")]
    public void Glyphs_of_an_embedded_TrueType_or_OpenType_program_are_drawn_by_the_font_engine_unless_outlines_are_forced(string fileName)
    {
        AndroidDevice device = AndroidDevice.Run();

        int native = device.NativeGlyphs(fileName, 0);
        int forced = device.NativeGlyphs(fileName, 0, DeviceProtocol.Outlines);

        Assert.Empty(device.Diagnostics(fileName, 0));
        Assert.True(native > 0, $"{fileName} drew no glyph through Android's font engine.");
        Assert.Equal(0, forced);
    }

    [Theory]
    [InlineData("text-truetype-embedded.pdf", 1)]
    [InlineData("text-truetype-composite.pdf", 1)]
    [InlineData("text-opentype-cff-embedded.pdf", 1)]
    [InlineData("text-cid-identity-h.pdf", 1)]
    [InlineData("text-type1-embedded.pdf", 0)]
    [InlineData("text-cff-embedded.pdf", 0)]
    [InlineData("text-type3.pdf", 0)]
    public void An_android_font_is_built_once_per_TrueType_or_OpenType_program_per_backend(string fileName, int fonts)
    {
        AndroidDevice device = AndroidDevice.Run();

        Assert.Equal(fonts, device.FontsCreated(fileName));
        Assert.Equal(fonts > 0, device.NativeGlyphs(fileName, 0) > 0);
    }

    [Theory]
    [MemberData(nameof(AllPages))]
    public void Replaying_the_page_allocates_nothing_once_warm(string fileName, int page)
    {
        AndroidDevice device = AndroidDevice.Run();
        if (!device.IsOptimizedBuild)
        {
            Assert.Skip("The device app is a Debug build: Mono runs it without JIT optimizations, which allocate in shared generic code; build it with -c Release.");
        }

        Assert.True(device.AllocationProbeBytes() > 0, "The device's runtime reports no allocation for a new array, so a zero would prove nothing.");

        long native = device.ReplayAllocatedBytes(fileName, page);
        long outlines = device.ReplayAllocatedBytes(fileName, page, DeviceProtocol.Outlines);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{fileName} page {page}: native {device.ReplayMicroseconds(fileName, page):F1} us, {native} B; " +
            $"outlines {device.ReplayMicroseconds(fileName, page, DeviceProtocol.Outlines):F1} us, {outlines} B");
        Assert.Equal(0, native);
        Assert.Equal(0, outlines);
    }
}
