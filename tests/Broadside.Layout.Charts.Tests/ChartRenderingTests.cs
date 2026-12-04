using System.Text;
using Broadside.GoldenImages;
using Broadside.Layout.Flow;
using Broadside.Objects;
using Broadside.Rendering;

namespace Broadside.Layout.Charts.Tests;

/// <summary>
/// What each kind of chart draws (issue #689): the page's text and content stream as a Verify snapshot, and the page rendered by the
/// software rasterizer against a reviewed golden image.
/// </summary>
public sealed class ChartRenderingTests
{
    public static TheoryData<ChartKind> Kinds => [.. Enum.GetValues<ChartKind>()];

    [Theory]
    [MemberData(nameof(Kinds))]
    public Task Each_kind_of_chart_matches_its_snapshot(ChartKind kind)
    {
        using PdfDocument pdf = Page(kind);
        using PdfDocument reopened = ChartFlowTests.Reopen(pdf);
        return VerifyXunit.Verifier.Verify($"== text ==\n{reopened.Pages[0].ExtractText().Text}\n== content ==\n{PageContent(reopened)}").UseParameters(kind);
    }

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Each_kind_of_chart_renders_like_its_golden_image(ChartKind kind)
    {
        using PdfDocument pdf = Page(kind);
        MatchesGolden(pdf, $"chart-{kind.ToString().ToLowerInvariant()}.png");
    }

    [Fact]
    public void Long_category_labels_turn_and_shorten_like_their_golden_image()
    {
        string[] months = ["January 2026", "February 2026", "March 2026", "April 2026", "May 2026", "June 2026", "July 2026", "August 2026", "September 2026", "October 2026", "November 2026", "A category name far too long to print whole"];
        var data = new ChartData(months).AddSeries("Visits", [.. Enumerable.Range(1, 12).Select(static month => month * 1000.0)]);
        using PdfDocument pdf = Page(data, ChartKind.Column, new ChartStyle());
        MatchesGolden(pdf, "chart-turned-labels.png");
    }

    private static void MatchesGolden(PdfDocument pdf, string name)
    {
        using PdfDocument reopened = ChartFlowTests.Reopen(pdf);
        using var rasterizer = new SoftwareRasterizer();
        using Bitmap bitmap = rasterizer.Render(reopened.Pages[0], new RenderOptions().WithScale(2));
        GoldenImage actual = GoldenImage.FromBitmap(bitmap);
        string path = Path.Combine(SourceDirectory(), "Golden", name);
        if (!File.Exists(path))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            actual.SavePng(path);
            Assert.Fail($"No golden image yet: wrote {path}; review it and run again.");
        }

        GoldenComparison comparison = GoldenComparison.Compare(GoldenImage.LoadPng(path), actual, GoldenThreshold.Text);
        Assert.True(comparison.Matches, $"{comparison.DifferingPixels} pixels differ from the golden image, first at {comparison.FirstDifference}.");
    }

    /// <summary>One small page holding a chart of <paramref name="kind"/> over typical report data, values shown.</summary>
    private static PdfDocument Page(ChartKind kind)
    {
        ChartData data = kind switch
        {
            ChartKind.Pie or ChartKind.Donut => new ChartData(["Rent", "Staff", "Travel", "Equipment", "Other"]).AddSeries("Costs", [500, 1450, 320, 180, 50]),
            ChartKind.Scatter => new ChartData(["Ann", "Bo", "Cy", "Di", "Ed"])
                .AddSeries("Height", [158, 182, 175, 166, 190])
                .AddSeries("Weight", [52, 80, 71, 60, 88])
                .AddSeries("Target", [55, 76, 70, 62, 84]),
            ChartKind.Area => new ChartData(["Q1 2026", "Q2 2026", "Q3 2026", "Q4 2026"])
                .AddSeries("North", [120, 135, 150, 170])
                .AddSeries("South", [80, 40, 95, 110])
                .AddSeries("West", [40, 60, 55, 75]),
            _ => new ChartData(["Q1 2026", "Q2 2026", "Q3 2026", "Q4 2026"])
                .AddSeries("North", [120, 135, 150, 170])
                .AddSeries("South", [80, -20, 95, 110])
                .AddSeries("West", [40, 60, 55, 75]),
        };

        return Page(data, kind, new ChartStyle().WithValues(kind is not ChartKind.StackedBar));
    }

    private static PdfDocument Page(ChartData data, ChartKind kind, ChartStyle style)
    {
        Theme theme = Theme.Default.WithPage(new PageSetup(340, 240, new PageMargins(20)));
        return PdfDocument.Create(
            new PdfOptions().UseTimeProvider(new TestSupport.FixedTimeProvider(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero))),
            doc => doc.WithTitle("Chart").WithLanguage("en-US").WithTheme(theme).Content(c => c.Chart(kind, data, 300, 200, "Test chart", style)));
    }

    /// <summary>The page's content streams, decoded.</summary>
    private static string PageContent(PdfDocument document)
    {
        CosObject contents = document.Resolve(document.Pages[0].Dictionary[new CosName("Contents")]);
        IEnumerable<CosObject> streams = contents is CosArray array ? array.Select(document.Resolve) : [contents];
        var text = new StringBuilder();
        foreach (CosStream stream in streams.OfType<CosStream>())
        {
            text.Append(Encoding.Latin1.GetString(document.DecodeStream(stream).Span));
        }

        return text.ToString().ReplaceLineEndings("\n");
    }

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;
}
