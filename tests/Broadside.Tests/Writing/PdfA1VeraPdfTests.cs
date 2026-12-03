using Broadside.Diagnostics;
using Broadside.Fonts;
using Broadside.Graphics;
using Broadside.Images;
using Broadside.TestSupport;

namespace Broadside.Tests.Writing;

/// <summary>
/// Files Broadside saves as PDF/A-1b and PDF/A-1a (issue #672) validated by veraPDF's PDF/A-1B and PDF/A-1A profiles: canvas-drawn
/// documents with and without embedded text, a tagged document at level A, corpus files that can conform, and a converted PDF/A-2b
/// file. A failure lists the veraPDF rules the file breaks; ISO 19005-1 clause citations come with the purchase of the standard
/// (issue #828).
/// </summary>
[Trait("Category", "VeraPdf")]
public sealed class PdfA1VeraPdfTests
{
    [Fact]
    public void A_canvas_drawn_document_with_rgb_gray_and_a_dash_saved_as_pdf_a_1b_passes_verapdf()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Properties.Title = "Shapes";
        document.Properties.Author = "Broadside";
        document.Properties.Keywords = "PDF/A-1";
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.SetFillColor(PdfColor.FromRgb(0.2f, 0.4f, 0.8f));
            canvas.Rectangle(72, 600, 200, 100);
            canvas.Fill();
            canvas.SetFillColor(PdfColor.FromGray(0.3f));
            canvas.Rectangle(150, 550, 200, 100);
            canvas.Fill();
            canvas.SetDashPattern([6, 3], 0);
            canvas.SetStrokeColor(PdfColor.FromRgb(1, 0, 0));
            canvas.MoveTo(72, 500);
            canvas.LineTo(540, 500);
            canvas.Stroke();
        }

        Assert.Empty(VeraPdf.FailedRules(Save(document, PdfAConformance.PdfA1b), "1b"));
    }

    [Fact]
    public void Text_in_an_embedded_font_and_an_image_saved_as_pdf_a_1b_pass_verapdf()
    {
        using PdfDocument document = PdfDocument.Create();
        document.Properties.Title = "Text";
        PdfCanvasFont font = document.EmbedTrueTypeFont(TextSamples.FontProgram);
        PdfImage image = document.CreateImage(Images.ImageOptimizationTests.Noise(64, 64, 3), new PdfImageLayout(64, 64, PdfDeviceRgbColorSpace.Instance), PdfImageCompression.Flate);
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.BeginText();
            canvas.SetFont(font, 18);
            canvas.MoveText(72, 700);
            canvas.ShowText("Archived with Broadside: PDF/A-1b");
            canvas.EndText();
            canvas.DrawImage(image, 72, 500, 144, 144);
        }

        Assert.Empty(VeraPdf.FailedRules(Save(document, PdfAConformance.PdfA1b), "1b"));
    }

    [Fact]
    public void A_tagged_document_saved_as_pdf_a_1a_passes_verapdf()
    {
        using PdfDocument document = PdfALevelAConformanceTests.TaggedDocument();
        PdfALevelAConformanceTests.AddFigure(document, "Figure").AlternateDescription = "A blue square";

        Assert.Empty(VeraPdf.FailedRules(Save(document, PdfAConformance.PdfA1a), "1a"));
    }

    [Theory]
    [InlineData("empty-page.pdf")]
    [InlineData("info-dictionary.pdf")]
    [InlineData("metadata-xmp.pdf")]
    [InlineData("text-truetype-embedded.pdf")]
    public void A_corpus_file_that_can_conform_saved_as_pdf_a_1b_passes_verapdf(string file)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Path(file));

        Assert.Empty(VeraPdf.FailedRules(Save(document, PdfAConformance.PdfA1b), "1b"));
    }

    [Fact]
    public void A_pdf_a_2b_file_converted_to_pdf_a_1b_passes_verapdf()
    {
        using PdfDocument original = PdfDocument.Create();
        PdfA2u3bConformanceTests.DrawRgbSquare(original);
        using PdfDocument document = PdfDocument.Open(PdfA2u3bConformanceTests.Save(original, PdfAConformance.PdfA2b));

        PdfAConversion conversion = document.ConvertToPdfA(PdfAConformance.PdfA1b);
        using var stream = new MemoryStream();
        document.Save(stream, conversion.CreateSaveOptions());

        Assert.True(conversion.IsConformant);
        Assert.Empty(VeraPdf.FailedRules(stream.ToArray(), "1b"));
    }

    private static byte[] Save(PdfDocument document, PdfAConformance conformance)
    {
        byte[] saved = PdfA2u3bConformanceTests.Save(document, conformance);
        Assert.DoesNotContain(document.Diagnostics, diagnostic => diagnostic.Kind == SavingDiagnostics.PdfANonConformant || diagnostic.Kind == SavingDiagnostics.PdfANotIdentified);
        return saved;
    }
}
