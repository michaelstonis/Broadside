using Broadside.Diagnostics;
using Broadside.Fonts;
using Broadside.Fonts.Standard14;
using Broadside.Graphics;
using Broadside.Layout.Flow;
using Broadside.Structure;
using Broadside.Tests.Writing;
using Broadside.Text;

namespace Broadside.Layout.Charts.Tests;

/// <summary>
/// Charts in tagged flow output (issue #689): a <c>Figure</c> whose alternate text comes from the data (ISO 32000-2 §14.8.4.8.5, §14.9.3),
/// an optional <c>Table</c> of the data with header cells (§14.8.4.8.3), and a PDF/UA-2 save with nothing to report (ISO 14289-2 §8.2).
/// </summary>
public sealed class ChartFlowTests
{
    private static readonly string[] Quarters = ["Q1", "Q2", "Q3", "Q4"];

    private static ChartData Revenue() => new ChartData(Quarters) { CategoryTitle = "Quarter" }
        .AddSeries("North", [120, 135, 150, 170])
        .AddSeries("South", [80, -20, 95, 110]);

    [Fact]
    public void A_chart_is_a_figure_whose_alternate_text_lists_its_data()
    {
        using PdfDocument pdf = Build(c => c.Chart(ChartKind.Column, Revenue(), 300, 180, "Revenue by quarter"));
        using PdfDocument reopened = Reopen(pdf);

        PdfStructureElement figure = Assert.Single(Elements(reopened), static element => element.StructureType?.Value == "Figure");
        Assert.Equal(
            "Column chart, Revenue by quarter: North: Q1 120, Q2 135, Q3 150, Q4 170; South: Q1 80, Q2 -20, Q3 95, Q4 110.",
            figure.AlternateDescription);
        Assert.DoesNotContain(Elements(reopened), static element => element.StructureType?.Value == "Table");
    }

    [Fact]
    public void A_chart_with_its_data_table_is_followed_by_a_table_with_column_and_row_headers()
    {
        using PdfDocument pdf = Build(c => c.Chart(ChartKind.Line, Revenue(), 300, 180, "Revenue by quarter", includeDataTable: true));
        using PdfDocument reopened = Reopen(pdf);

        PdfStructureElement[] elements = [.. Elements(reopened)];
        int figure = Array.FindIndex(elements, static element => element.StructureType?.Value == "Figure");
        int table = Array.FindIndex(elements, static element => element.StructureType?.Value == "Table");
        Assert.True(figure >= 0 && table > figure, "The table follows the figure.");

        TextPage page = reopened.Pages[0].ExtractText();
        PdfStructureElement[] headers = [.. Descendants(elements[table]).Where(static element => element.StructureType?.Value == "TH")];
        Assert.Equal(["Quarter", "North", "South", "Q1", "Q2", "Q3", "Q4"], headers.Select(header => Text(page, header)));
        Assert.Equal(["Column", "Column", "Column", "Row", "Row", "Row", "Row"], headers.Select(static header => Assert.Single(header.Attributes.OfType<PdfTableAttributes>()).Scope));
        PdfStructureElement[] cells = [.. Descendants(elements[table]).Where(static element => element.StructureType?.Value == "TD")];
        Assert.Equal(["120", "80", "135", "-20", "150", "95", "170", "110"], cells.Select(cell => Text(page, cell)));
        // No caption between them: it would belong to the figure (a figure holds at most one Caption, ISO/TS 32005 Table 5).
        Assert.DoesNotContain(elements[(figure + 1)..table], static element => element.StructureType?.Value == "Caption");

    }

    [Fact]
    public void A_chart_saved_as_PDF_UA_2_reports_nothing()
    {
        using PdfDocument pdf = PdfDocument.Create(doc => doc
            .WithTitle("Quarterly report")
            .WithLanguage("en-US")
            .WithPdfUAConformance(PdfUAConformance.PdfUA2)
            .Content(Report));

        using PdfDocument reopened = Reopen(pdf);

        // A captioned chart followed by its data table keeps exactly one Caption, its own.
        Assert.All(
            Elements(reopened).Where(static element => element.StructureType?.Value == "Figure"),
            static figure => Assert.True(figure.Children.OfType<PdfStructureElement>().Count(static child => child.StructureType?.Value == "Caption") <= 1));

        Assert.DoesNotContain(pdf.Diagnostics, static diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
    }

    [Fact]
    [Trait("Category", "VeraPdf")]
    public void A_report_with_every_kind_of_chart_passes_verapdf_PDF_UA_2()
    {
        using PdfDocument pdf = PdfDocument.Create(doc => doc
            .WithTitle("Quarterly report")
            .WithLanguage("en-US")
            .WithPdfUAConformance(PdfUAConformance.PdfUA2)
            .Content(Report));

        byte[] saved = Saved(pdf);

        Assert.DoesNotContain(pdf.Diagnostics, static diagnostic => diagnostic.Severity != DiagnosticSeverity.Information);
        Assert.Empty(VeraPdf.FailedRules(saved, "ua2"));
    }

    [Fact]
    public void A_chart_sets_its_text_in_the_theme_body_font_embedded_once()
    {
        using PdfDocument pdf = Build(c =>
        {
            c.Chart(ChartKind.Column, Revenue(), 300, 180, "First");
            c.Chart(ChartKind.Bar, Revenue(), 300, 180, "Second");
        });
        using PdfDocument reopened = Reopen(pdf);

        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Contains("Q3", text.PlainText, StringComparison.Ordinal);
        Assert.Contains("North", text.PlainText, StringComparison.Ordinal);
        Assert.Single(text.Glyphs.Select(static glyph => glyph.Font.BaseFont).Distinct());
    }

    [Fact]
    public void A_chart_on_a_bare_canvas_needs_a_font_and_leaves_the_canvas_as_it_was()
    {
        using PdfDocument document = PdfDocument.Create();
        PdfCanvasFont font = document.EmbedFont(Standard14FontResolver.GetProgram(Standard14Font.Helvetica));
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            var box = new PdfRectangle(50, 500, 350, 700);
            Assert.Throws<ArgumentException>(() => canvas.DrawChart(ChartKind.Pie, Revenue(), box, new ChartStyle()));
            Assert.Throws<ArgumentOutOfRangeException>(() => canvas.DrawChart(ChartKind.Pie, new ChartData(["a"]).AddSeries("A", [1]), new PdfRectangle(0, 0, 0, 10), new ChartStyle().WithFont(font)));

            int depth = canvas.StateDepth;
            canvas.DrawChart(ChartKind.Pie, new ChartData(["Rent", "Staff"]).AddSeries("Costs", [1, 3]), box, new ChartStyle().WithFont(font));
            Assert.Equal(depth, canvas.StateDepth);
            Assert.False(canvas.IsInTextObject);
        }

        using PdfDocument reopened = Reopen(document);
        string text = reopened.Pages[0].ExtractText().PlainText;
        Assert.Contains("75%", text, StringComparison.Ordinal);
        Assert.Contains("Staff", text, StringComparison.Ordinal);
    }

    [Fact]
    public void Invalid_data_throws_when_the_chart_is_added() =>
        Assert.Throws<ArgumentException>(() => Build(c => c.Chart(ChartKind.Pie, Revenue(), 300, 180, "Revenue")));

    [Fact]
    public void A_chart_needs_a_title_for_its_alternate_text() =>
        Assert.Throws<ArgumentException>(() => Build(c => c.Chart(ChartKind.Column, Revenue(), 300, 180, " ")));

    [Theory]
    [InlineData(ChartKind.Column)]
    [InlineData(ChartKind.StackedBar)]
    [InlineData(ChartKind.Line)]
    [InlineData(ChartKind.Area)]
    [InlineData(ChartKind.Pie)]
    [InlineData(ChartKind.Scatter)]
    public void One_category_draws_without_failing(ChartKind kind)
    {
        var data = new ChartData(["Only"]).AddSeries("A", [42]);
        if (kind == ChartKind.Scatter)
        {
            data.AddSeries("B", [7]);
        }

        using PdfDocument pdf = Build(c => c.Chart(kind, data, 200, 120, "One value", new ChartStyle().WithValues(true)));
        using PdfDocument reopened = Reopen(pdf);

        Assert.Contains("Only", Elements(reopened).Single(static element => element.StructureType?.Value == "Figure").AlternateDescription, StringComparison.Ordinal);
        Assert.DoesNotContain(pdf.Diagnostics, static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning);
    }

    [Fact]
    public void Many_long_categories_turn_and_shorten_their_labels()
    {
        string[] months = ["January 2026", "February 2026", "March 2026", "April 2026", "May 2026", "June 2026", "July 2026", "August 2026", "September 2026", "October 2026", "November 2026", "December 2026"];
        var data = new ChartData(months).AddSeries("Visits", [.. Enumerable.Range(1, 12).Select(static month => month * 1000.0)]);

        using PdfDocument pdf = Build(c => c.Chart(ChartKind.Column, data, 240, 160, "Visits"));
        using PdfDocument reopened = Reopen(pdf);

        // Turned labels extract as glyphs whose baseline is not horizontal.
        TextPage text = reopened.Pages[0].ExtractText();
        Assert.Contains(text.Glyphs, static glyph => Math.Abs(Math.Atan2(glyph.TextRenderingMatrix.B, glyph.TextRenderingMatrix.A) * 180 / Math.PI) is > 30 and < 60);
    }

    [Fact]
    public void The_default_palette_keeps_three_to_one_contrast_against_white()
    {
        foreach (PdfColor color in ChartStyle.DefaultPalette)
        {
            double contrast = 1.05 / (Luminance(color) + 0.05);
            Assert.True(contrast >= 3, $"{color}: {contrast:0.00}:1");
        }
    }

    /// <summary>A report with every kind of chart, some with their data tables.</summary>
    internal static void Report(ContainerBuilder c)
    {
        c.Heading(1, "Quarterly report");
        c.Chart(ChartKind.Column, Revenue(), 400, 200, "Revenue by quarter", includeDataTable: true).Caption("Revenue by quarter and region.");
        c.Chart(ChartKind.StackedColumn, Revenue(), 400, 200, "Revenue by quarter, stacked");
        c.Chart(ChartKind.Bar, Revenue(), 400, 200, "Revenue by region", new ChartStyle().WithValues(true));
        c.Chart(ChartKind.StackedBar, Revenue(), 400, 200, "Revenue by region, stacked");
        c.Chart(ChartKind.Line, Revenue(), 400, 200, "Revenue trend", includeDataTable: true);
        c.Chart(ChartKind.Area, Revenue(), 400, 200, "Revenue, stacked areas");
        var costs = new ChartData(["Rent", "Staff", "Travel", "Other"]).AddSeries("Costs", [500, 1450, 120, 50]);
        c.Chart(ChartKind.Pie, costs, 400, 200, "Costs", includeDataTable: true);
        c.Chart(ChartKind.Donut, costs, 400, 200, "Costs");
        var players = new ChartData(["Ann", "Bo", "Cy"]).AddSeries("Height", [160, 182, 175]).AddSeries("Weight", [55, 80, 71]);
        c.Chart(ChartKind.Scatter, players, 400, 200, "Weight by height", new ChartStyle().WithValues(true));
    }

    internal static PdfDocument Build(Action<ContainerBuilder> content) =>
        PdfDocument.Create(doc => doc.WithTitle("Charts").WithLanguage("en-US").Content(content));

    internal static byte[] Saved(PdfDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    internal static PdfDocument Reopen(PdfDocument document) => PdfDocument.Open(Saved(document));

    private static IEnumerable<PdfStructureElement> Elements(PdfDocument document) =>
        document.StructureTree is { } tree ? tree.Children.SelectMany(Descendants) : [];

    private static IEnumerable<PdfStructureElement> Descendants(PdfStructureElement element) =>
        [element, .. element.Children.OfType<PdfStructureElement>().SelectMany(Descendants)];

    /// <summary>The text of the glyphs marked as <paramref name="element"/> or its descendants.</summary>
    private static string Text(TextPage page, PdfStructureElement element)
    {
        HashSet<PdfStructureElement> owners = [.. Descendants(element)];
        return string.Concat(page.Glyphs.Where(glyph => glyph.StructureElement is { } owner && owners.Contains(owner)).Select(glyph => page.Text.Substring(glyph.TextStart, glyph.TextLength))).Trim();
    }

    private static double Luminance(PdfColor color)
    {
        static double Linear(double channel) => channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
        ReadOnlySpan<float> rgb = color.Components;
        return (0.2126 * Linear(rgb[0])) + (0.7152 * Linear(rgb[1])) + (0.0722 * Linear(rgb[2]));
    }
}
