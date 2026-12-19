using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Broadside.Diagnostics;
using Broadside.Layout.Flow;
using Broadside.Rendering;
using Broadside.Rendering.Tests;
using Broadside.Structure;
using static Broadside.Html.Tests.HtmlTestSupport;

namespace Broadside.Html.Tests;

/// <summary>
/// The template gallery (issue #980): ten representative HTML templates under <c>Gallery/</c> (invoice, receipt, statement, letter,
/// report, quotation, purchase order, packing slip, certificate, timesheet), each converted to tagged PDF/UA-2 and checked against two
/// snapshots: a text one (pages, structure, extracted text and diagnostics) and the golden image of every page through the software
/// rasterizer, compared by decoded pixels.
/// </summary>
public sealed class HtmlTemplateGalleryTests
{
    // The snapshots run Verify; its paths are configured before the first test of the class.
    static HtmlTemplateGalleryTests() => Broadside.TestSupport.VerifyConfiguration.Initialize();

    public static TheoryData<string> Templates { get; } =
        ["certificate", "invoice", "letter", "packing-slip", "purchase-order", "quote", "receipt", "report", "statement", "timesheet"];

    private static string GalleryDirectory([CallerFilePath] string path = "") => Path.Combine(Path.GetDirectoryName(path)!, "Gallery");

    private static PdfDocument Convert(string name) =>
        HtmlConverter.Create(File.ReadAllText(Path.Combine(GalleryDirectory(), name + ".html")), configure: doc => doc.WithPdfUAConformance(PdfUAConformance.PdfUA2));

    [Fact]
    public void The_gallery_holds_every_template_and_nothing_else()
    {
        string[] files = [.. Directory.GetFiles(GalleryDirectory(), "*.html").Select(Path.GetFileNameWithoutExtension).Order(StringComparer.Ordinal)!];

        Assert.Equal(Templates.Select(t => t.Data).Order(StringComparer.Ordinal), files);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public void A_template_saves_as_PDF_UA_2_with_nothing_non_conformant(string name)
    {
        using PdfDocument document = Convert(name);

        byte[] saved = Save(document);

        Assert.DoesNotContain(document.Diagnostics, d => d.Severity != DiagnosticSeverity.Information);
        Assert.DoesNotContain(document.Diagnostics, d => d.Kind == SavingDiagnostics.PdfUANonConformant);
        using PdfDocument reopened = PdfDocument.Open(saved);
        Assert.Equal(2, reopened.Metadata!.Packet!.PdfUAPart);
    }

    [Theory]
    [MemberData(nameof(Templates))]
    public async Task A_template_renders_like_its_snapshots(string name)
    {
        using PdfDocument document = Convert(name);
        using PdfDocument reopened = await PdfDocument.OpenAsync(Save(document), TestContext.Current.CancellationToken);

        var targets = new List<Target> { new("txt", Describe(document, reopened)) };
        using var rasterizer = new SoftwareRasterizer();
        foreach (PdfPage page in reopened.Pages)
        {
            using Bitmap bitmap = rasterizer.Render(page, new RenderOptions());
            targets.Add(new Target("png", PngSnapshots.Encode(bitmap)));
        }

        await Verify(targets).UseParameters(name);
    }

    /// <summary>The text snapshot: each page's size and text, the structure tree, the metadata and the diagnostics.</summary>
    private static string Describe(PdfDocument document, PdfDocument reopened)
    {
        var text = new StringBuilder();
        text.Append("Title: ").Append(reopened.Properties.Title).Append('\n');
        text.Append("Language: ").Append(reopened.Language).Append('\n');
        text.Append("Structure: ").Append(Shape(reopened)).Append('\n');
        text.Append("Diagnostics:\n");
        foreach (Diagnostic diagnostic in document.Diagnostics.OrderBy(d => d.Kind.ToString(), StringComparer.Ordinal))
        {
            text.Append("  ").Append(diagnostic.Severity).Append(' ').Append(diagnostic.Kind).Append(": ").Append(diagnostic.Message).Append('\n');
        }

        int number = 0;
        foreach (PdfPage page in reopened.Pages)
        {
            PdfRectangle box = page.MediaBox;
            text.Append(CultureInfo.InvariantCulture, $"\nPage {++number} ({box.Width:0.##} x {box.Height:0.##} pt)\n");
            text.Append(page.ExtractText().PlainText.ReplaceLineEndings("\n").TrimEnd()).Append('\n');
        }

        return text.ToString();
    }
}
