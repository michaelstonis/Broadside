using Broadside.Diagnostics;
using Broadside.Text;
using static Broadside.Office.Docx.Tests.DocxPackageBuilder;

namespace Broadside.Office.Docx.Tests;

/// <summary>
/// Style resolution (issue #655): document defaults, then the paragraph style's chain from its base up, then the character style, then
/// direct formatting (ISO/IEC 29500-1 §17.7.2); theme fonts (§20.1.4.1); a broken chain is cut and reported (§17.7.4.3).
/// </summary>
public sealed class StyleResolutionTests
{
    [Fact]
    public void Text_takes_the_document_default_font_and_size()
    {
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = P("Body text.") }));

        TextGlyph glyph = FirstGlyph(pdf, "B");
        Assert.Equal(11, glyph.FontSize, 3);
        Assert.Contains("LiberationSans", glyph.Font.BaseFont, StringComparison.Ordinal);
    }

    [Fact]
    public void A_style_based_on_another_inherits_and_overrides_its_properties()
    {
        // Heading2 is based on Heading1 (bold, 16 pt) and sets 14 pt.
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = P("Second level", "Heading2") }));

        TextGlyph glyph = FirstGlyph(pdf, "S");
        Assert.Equal(14, glyph.FontSize, 3);
        Assert.Contains("Bold", glyph.Font.BaseFont, StringComparison.Ordinal);
    }

    [Fact]
    public void Direct_formatting_wins_over_the_character_style_which_wins_over_the_paragraph_style()
    {
        string body = "<w:p><w:pPr><w:pStyle w:val=\"Quote\"/></w:pPr>" +
            R("plain ") +
            R("strong ", "<w:rStyle w:val=\"Strong\"/>") +
            R("big", "<w:rStyle w:val=\"Strong\"/><w:b w:val=\"0\"/><w:sz w:val=\"40\"/><w:rFonts w:ascii=\"Courier New\"/>") + "</w:p>";
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = body }));

        Assert.Contains("Italic", FirstGlyph(pdf, "p").Font.BaseFont, StringComparison.Ordinal);
        Assert.Contains("BoldItalic", FirstGlyph(pdf, "s").Font.BaseFont, StringComparison.Ordinal);
        TextGlyph big = FirstGlyph(pdf, "b");
        Assert.Equal(20, big.FontSize, 3);
        Assert.Contains("LiberationMono-Italic", big.Font.BaseFont, StringComparison.Ordinal);
    }

    [Fact]
    public void Theme_fonts_resolve_through_the_theme_part()
    {
        string styles = DefaultStyles.Replace("<w:rFonts w:ascii=\"Arial\" w:hAnsi=\"Arial\"/>", "<w:rFonts w:asciiTheme=\"minorHAnsi\" w:hAnsiTheme=\"minorHAnsi\"/>", StringComparison.Ordinal);
        var package = new DocxPackageBuilder { Styles = styles, ThemeFonts = ("Times New Roman", "Arial"), Body = P("Themed") };
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(package));

        Assert.Contains("LiberationSerif", FirstGlyph(pdf, "T").Font.BaseFont, StringComparison.Ordinal);
    }

    [Fact]
    public void A_font_resolver_is_asked_first()
    {
        var asked = new List<string>();
        DocxOptions options = new DocxOptions().WithFontResolver(name =>
        {
            asked.Add(name);
            return Layout.Flow.FontFamily.Standard(Layout.Flow.Standard14Family.Courier);
        });
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Body = P("Resolved") }, options));

        Assert.Contains("Arial", asked);
        Assert.Contains("LiberationMono", FirstGlyph(pdf, "R").Font.BaseFont, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_styles_text_is_set_in_ten_point_Times()
    {
        using PdfDocument pdf = Docx.Reopen(Docx.Convert(new DocxPackageBuilder { Styles = null, Body = P("Defaults") }));

        TextGlyph glyph = FirstGlyph(pdf, "D");
        Assert.Equal(10, glyph.FontSize, 3);
        Assert.Contains("LiberationSerif", glyph.Font.BaseFont, StringComparison.Ordinal);
    }

    [Fact]
    public void A_style_chain_that_loops_is_cut_and_reported()
    {
        string styles = DefaultStyles +
            "<w:style w:type=\"paragraph\" w:styleId=\"LoopA\"><w:name w:val=\"Loop A\"/><w:basedOn w:val=\"LoopB\"/><w:rPr><w:sz w:val=\"30\"/></w:rPr></w:style>" +
            "<w:style w:type=\"paragraph\" w:styleId=\"LoopB\"><w:name w:val=\"Loop B\"/><w:basedOn w:val=\"LoopA\"/></w:style>";
        using PdfDocument pdf = Docx.Convert(new DocxPackageBuilder { Styles = styles, Body = P("Looping", "LoopA") });

        Assert.True(Docx.Has(pdf, DocxDiagnostics.DocxStyleChainBroken));
        using PdfDocument reopened = Docx.Reopen(pdf);
        Assert.Equal(15, FirstGlyph(reopened, "L").FontSize, 3);
    }

    [Fact]
    public void A_missing_style_is_reported_and_the_defaults_apply()
    {
        using PdfDocument pdf = Docx.Convert(new DocxPackageBuilder { Body = P("Orphan", "NoSuchStyle") });

        Diagnostic diagnostic = Assert.Single(pdf.Diagnostics, static d => d.Code == "DocxStyleChainBroken");
        Assert.Contains("NoSuchStyle", diagnostic.Message, StringComparison.Ordinal);
        Assert.Equal(DiagnosticArea.Docx, diagnostic.Kind.Area);
    }

    [Fact]
    public void Hidden_text_and_unsupported_formatting_are_handled_and_reported_once()
    {
        string body = "<w:p>" + R("shown ") + R("hidden ", "<w:vanish/>") + R("high", "<w:vertAlign w:val=\"superscript\"/>") + R("er", "<w:vertAlign w:val=\"superscript\"/>") + R(" caps", "<w:caps/>") + "</w:p>";
        using PdfDocument pdf = Docx.Convert(new DocxPackageBuilder { Body = body });
        using PdfDocument reopened = Docx.Reopen(pdf);

        string text = Docx.Text(reopened);
        Assert.Contains("shown", text, StringComparison.Ordinal);
        Assert.DoesNotContain("hidden", text, StringComparison.Ordinal);
        Assert.Contains("CAPS", text, StringComparison.Ordinal);
        Assert.Single(pdf.Diagnostics, static d => d.Code == "DocxFormattingIgnored" && d.Message.Contains("superscript", StringComparison.Ordinal));
    }

    internal static TextGlyph FirstGlyph(PdfDocument pdf, string character)
    {
        foreach (PdfPage page in pdf.Pages)
        {
            TextPage text = page.ExtractText();
            foreach (TextGlyph glyph in text.Glyphs)
            {
                if (text.GetGlyphText(glyph).SequenceEqual(character))
                {
                    return glyph;
                }
            }
        }

        throw new InvalidOperationException($"No glyph shows '{character}'.");
    }
}
