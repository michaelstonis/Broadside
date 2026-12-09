using Broadside.TestSupport;

namespace Broadside.Tests.Writing;

/// <summary>
/// The font rules of <see cref="PdfDocument.ValidatePdfA"/> and <see cref="PdfDocument.ValidatePdfUA"/> where they disagreed with
/// veraPDF on the hand-written corpus and Broadside was wrong (issue #822, found by <see cref="CorpusVeraPdfValidationTests"/>).
/// </summary>
/// <remarks>ISO 19005-2 §6.2.11, ISO 19005-4 §6.2.10, ISO 14289-1 §7.21, ISO 14289-2 §8.4.5.</remarks>
public sealed class FontRuleVeraPdfAlignmentTests
{
    [Theory]
    [InlineData("text-type1-pfb.pdf")]
    [InlineData("text-type1-hex-eexec.pdf")]
    public void A_type1_program_embedded_as_a_pfb_file_or_with_hexadecimal_eexec_is_not_embedded_as_iso_32000_defines(string file)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));

        Assert.Contains(document.ValidatePdfA(PdfAConformance.PdfA2b).Violations, violation => violation.Rule == "6.2.11.4.1-1");
        Assert.Contains(document.ValidatePdfA(PdfAConformance.PdfA4).Violations, violation => violation.Rule == "6.2.10.4.1-1");
        Assert.Contains(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.4.1-1");
        Assert.Contains(document.ValidatePdfUA(PdfUAConformance.PdfUA2).Violations, violation => violation.Rule == "8.4.5.5.1-1");
    }

    [Fact]
    public void A_type1_program_in_the_layout_of_iso_32000_is_embedded()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-type1-embedded.pdf"));

        Assert.DoesNotContain(document.ValidatePdfA(PdfAConformance.PdfA2b).Violations, violation => violation.Rule == "6.2.11.4.1-1");
    }

    [Theory]
    [InlineData("acroform-fields.pdf")]
    [InlineData("acroform-filling.pdf")]
    public void PDF_UA_checks_the_fonts_of_annotation_appearance_streams(string file)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));
        IReadOnlyList<PdfUARuleViolation> violations = document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations;

        Assert.Contains(violations, violation => violation.Rule == "7.21.4.1-1" && violation.Message.Contains("ZapfDingbats", StringComparison.Ordinal));

        // The check mark's ZapfDingbats name (a20) is not in the Adobe Glyph List.
        Assert.Contains(violations, violation => violation.Rule == "7.21.7-1" && violation.Message.Contains("ZaDb", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("text-cid-identity-h.pdf", "6.2.11.4.1-2")]
    [InlineData("text-cid-identity-h.pdf", "6.2.11.5-1")]
    [InlineData("text-cid-identity-v.pdf", "6.2.11.5-1")]
    [InlineData("text-tounicode-bf.pdf", "6.2.11.4.1-2")]
    [InlineData("text-cid-embedded-cmap.pdf", "6.2.11.5-1")]
    [InlineData("text-truetype-composite.pdf", "6.2.11.4.1-2")]
    [InlineData("text-truetype-loca-long.pdf", "6.2.11.4.1-2")]
    [InlineData("text-truetype-symbolic.pdf", "6.2.11.4.1-2")]
    [InlineData("text-standard14-macroman.pdf", "6.2.11.8-1")]
    public void A_shown_glyph_the_program_lacks_or_whose_width_differs_or_that_is_notdef_is_reported(string file, string rule)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));

        Assert.Contains(document.ValidatePdfA(PdfAConformance.PdfA2b).Violations, violation => violation.Rule == rule);
    }

    [Fact]
    public void A_type3_glyph_without_d0_or_d1_has_no_width_to_match_the_widths_entry()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-type3-recursive.pdf"));

        PdfARuleViolation violation = Assert.Single(document.ValidatePdfA(PdfAConformance.PdfA2b).Violations, violation => violation.Rule == "6.2.11.5-1");
        Assert.Contains("code 110", violation.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_predefined_cmap_without_its_mappings_does_not_make_every_glyph_notdef()
    {
        // Broadside.Tests does not reference Broadside.Fonts.Cmaps, so 90ms-RKSJ-H has only its codespace here.
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-cidcff-predefined-cmap.pdf"));

        Assert.DoesNotContain(document.ValidatePdfA(PdfAConformance.PdfA2b).Violations, violation => violation.Rule == "6.2.11.8-1");
    }

    [Fact]
    public void A_notdef_code_is_a_notdef_reference_rather_than_a_glyph_without_unicode()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-standard14-macroman.pdf"));

        Assert.DoesNotContain(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.7-1");
    }

    [Fact]
    public void Only_glyph_names_the_adobe_glyph_list_lists_map_to_unicode()
    {
        // Differences [1 /H.sc /uni0049 /f_i /u1F600 /uni00410042 /Lcommaaccent]: only the last is a name the list holds.
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-glyph-names.pdf"));
        string[] messages = [.. document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations.Where(violation => violation.Rule == "7.21.7-1").Select(violation => violation.Message)];

        Assert.Equal(5, messages.Length);
        Assert.DoesNotContain(messages, message => message.Contains("code 6 ", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("text-standard14-zapfdingbats.pdf", true)]
    [InlineData("text-type1-symbolic-noencoding.pdf", true)]
    [InlineData("text-truetype-symbolic.pdf", true)]
    [InlineData("text-standard14-symbol.pdf", false)]
    public void Zapf_dingbats_names_and_a_guessed_encoding_do_not_map_to_unicode_but_symbol_names_do(string file, bool reported)
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));

        Assert.Equal(reported, document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations.Any(violation => violation.Rule == "7.21.7-1"));
    }

    [Fact]
    public void A_nonsymbolic_truetype_font_may_not_name_a_glyph_outside_the_adobe_glyph_list_in_differences()
    {
        using PdfDocument document = PdfDocument.Open(Corpus.Bytes("text-truetype-macroman.pdf"));

        PdfUARuleViolation violation = Assert.Single(document.ValidatePdfUA(PdfUAConformance.PdfUA1).Violations, violation => violation.Rule == "7.21.6-2");
        Assert.Equal("31-022", violation.Checkpoint);
    }
}
