using System.Buffers.Binary;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Broadside.Objects;
using Broadside.Signatures;
using Broadside.Tests.Signatures;
using Broadside.TestSupport;
using Broadside.Writing;

namespace Broadside.Tests.Writing;

/// <summary>
/// The PDF/A rules issue #533 took from veraPDF into the check step: each is reported by its veraPDF rule identifier, the PDF/A-2
/// profile's and, where PDF/A-4 has the rule, the PDF/A-4 profile's (ISO 19005-4 renumbers clauses). The rules were implemented from
/// the public veraPDF validation profiles (<c>PDFA-2B.xml</c>, <c>PDFA-4.xml</c>), not from the ISO text, which is not in the
/// repository; files Broadside writes under them are validated by veraPDF in <see cref="PdfARulesFromVeraPdfVeraPdfTests"/>.
/// </summary>
public sealed class PdfARulesFromVeraPdfTests
{
    public static TheoryData<string, string, string?> Violations => new()
    {
        // Streams (6.1.7; PDF/A-4 6.1.6): every stream, reachable or not.
        { "unreferenced stream with external data", "6.1.7.1-3", "6.1.6.1-2" },
        { "unreferenced LZW stream", "6.1.7.2-1", "6.1.6.2-1" },
        { "unreferenced stream with a Crypt filter other than Identity", "6.1.7.2-1", "6.1.6.2-1" },

        // Inline images (6.1.10; PDF/A-4 6.1.9).
        { "inline image with an LZW filter", "6.1.10-1", "6.1.9-1" },
        { "inline image with a filter inline images may not use", "6.1.10-1", "6.1.9-1" },

        // Content streams (6.2.2): undefined operators, names of color space and pattern resources.
        { "undefined operator", "6.2.2-1", "6.2.2-1" },
        { "undefined operator between BX and EX", "6.2.2-1", "6.2.2-1" },
        { "color space resource a form takes from its page", "6.2.2-2", "6.2.2-2" },
        { "pattern resource a form takes from its page", "6.2.2-2", "6.2.2-2" },

        // Halftones (6.2.5).
        { "halftone with a HalftoneName", "6.2.5-5", "6.2.5-5" },

        // Rendering intents (6.2.6; PDF/A-4 6.2.4.6).
        { "graphics state with a custom rendering intent", "6.2.6-1", "6.2.4.6-1" },
        { "ri operator with a custom rendering intent", "6.2.6-1", "6.2.4.6-1" },
        { "halftone with a transfer function for every colorant", "6.2.5-6", null },
        { "type 5 halftone with a spot colorant without a transfer function", "6.2.5-6", null },

        // Images (6.2.8; PDF/A-4 6.2.7).
        { "image of 3 bits per component", "6.2.8-4", "6.2.7.1-4" },
        { "image mask of 2 bits per component", "6.2.8-5", "6.2.7.1-5" },
        { "JPEG 2000 image of 2 channels", "6.2.8.3-1", "6.2.7.3-1" },
        { "JPEG 2000 image with two color specifications of best fidelity", "6.2.8.3-2", "6.2.7.3-2" },
        { "JPEG 2000 image with color specification method 4", "6.2.8.3-3", "6.2.7.3-3" },
        { "JPEG 2000 image in CIEJab", "6.2.8.3-4", "6.2.7.3-4" },
        { "JPEG 2000 image with a Bits Per Component box", "6.2.8.3-5", "6.2.7.3-5" },

        // XObjects (6.2.9; PDF/A-4 6.2.8).
        { "form XObject with an OPI entry", "6.2.9-1", "6.2.8.1-1" },
        { "form XObject with a PS entry", "6.2.9-1", null },
        { "reference XObject", "6.2.9-2", "6.2.8.2-1" },
        { "PostScript XObject", "6.2.9-3", null },

        // Font dictionaries (6.2.11.2; PDF/A-4 6.2.10.2).
        { "font without Type Font", "6.2.11.2-1", "6.2.10.2-1" },
        { "font of an undefined Subtype", "6.2.11.2-2", "6.2.10.2-2" },
        { "font without BaseFont", "6.2.11.2-3", "6.2.10.2-3" },
        { "simple font without FirstChar", "6.2.11.2-4", "6.2.10.2-4" },
        { "simple font without LastChar", "6.2.11.2-5", "6.2.10.2-5" },
        { "simple font whose Widths has the wrong size", "6.2.11.2-6", "6.2.10.2-6" },
        { "FontFile3 of an undefined Subtype", "6.2.11.2-7", "6.2.10.2-7" },

        // TrueType fonts (6.2.11.6; PDF/A-4 6.2.10.6).
        { "non-symbolic TrueType font with only a (3, 0) cmap subtable", "6.2.11.6-1", "6.2.10.6-1" },
        { "non-symbolic TrueType font with StandardEncoding", "6.2.11.6-2", "6.2.10.6-2" },
        { "non-symbolic TrueType font whose Differences name a glyph outside the Adobe Glyph List", "6.2.11.6-2", "6.2.10.6-2" },
        { "symbolic TrueType font with two cmap subtables but (3, 0) or (1, 0)", "6.2.11.6-4", "6.2.10.6-4" },

        // Embedded files (6.8; PDF/A-4 6.9).
        { "embedded file that is not a PDF file", "6.8-5", "6.9-3" },
        { "embedded file without UF", "6.8-2", "6.9-2" },

        // Optional content (6.9; PDF/A-4 6.10).
        { "optional content configuration without Name", "6.9-1", "6.10-1" },
        { "two optional content configurations of the same Name", "6.9-2", "6.10-2" },
        { "optional content configuration whose Order misses a group", "6.9-3", "6.10-3" },
        { "optional content configuration with AS", "6.9-4", null },
    };

    [Theory]
    [MemberData(nameof(Violations))]
    public void Each_rule_is_reported_by_the_identifier_of_each_level_s_profile(string violation, string pdfA2Rule, string? pdfA4Rule)
    {
        AssertReported(violation, PdfAConformance.PdfA2b, pdfA2Rule, pdfA2Rule);
        AssertReported(violation, PdfAConformance.PdfA3b, pdfA2Rule == "6.8-5" ? null : pdfA2Rule, pdfA2Rule); // PDF/A-3 allows any embedded file.
        AssertReported(violation, PdfAConformance.PdfA4, pdfA4Rule, pdfA2Rule);
    }

    private static void AssertReported(string violation, PdfAConformance conformance, string? rule, string pdfA2Rule)
    {
        using PdfDocument clean = PdfDocument.Create();
        IReadOnlyList<string> before = Rules(clean, conformance);

        using PdfDocument created = PdfDocument.Create();
        Break(created, violation);

        // A stream nothing references is in a read file only: the check reads every object of the file's cross-reference table.
        using PdfDocument? reopened = violation.StartsWith("unreferenced", StringComparison.Ordinal) ? Reopen(created) : null;
        IReadOnlyList<string> after = Rules(reopened ?? created, conformance);

        if (rule is null)
        {
            Assert.DoesNotContain(pdfA2Rule, after);
            return;
        }

        Assert.DoesNotContain(rule, before);
        Assert.Contains(rule, after);
    }

    [Fact]
    public void An_inline_image_whose_l_entry_is_not_its_data_s_length_is_reported_in_pdf_a_4_only()
    {
        using PdfDocument document = PdfDocument.Create();
        SetContent(document, "q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /G /L 5 ID x EI Q");

        Assert.Contains("6.1.9-2", Rules(document, PdfAConformance.PdfA4));
        Assert.DoesNotContain("6.1.9-2", Rules(document, PdfAConformance.PdfA2b));
    }

    [Fact]
    public void An_inline_image_whose_l_entry_is_its_data_s_length_is_not_reported()
    {
        using PdfDocument document = PdfDocument.Create();
        SetContent(document, "q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /G /L 1 /F /AHx ID 7F> EI Q".Replace("/L 1", "/L 3", StringComparison.Ordinal));

        Assert.DoesNotContain("6.1.9-2", Rules(document, PdfAConformance.PdfA4));
        Assert.DoesNotContain("6.1.9-1", Rules(document, PdfAConformance.PdfA4));
    }

    [Fact]
    public void A_custom_rendering_intent_is_reported_under_pdf_a_1_s_rule_6_2_9_1()
    {
        using PdfDocument document = PdfDocument.Create();
        Break(document, "ri operator with a custom rendering intent");

        IReadOnlyList<string> rules = Rules(document, PdfAConformance.PdfA1b);

        Assert.Contains("6.2.9-1", rules);
        Assert.DoesNotContain("6.2.6-1", rules);
    }

    [Fact]
    public void A_color_space_name_no_resource_dictionary_defines_is_reported_in_pdf_a_4_only()
    {
        using PdfDocument document = PdfDocument.Create();
        SetContent(document, "/CS0 cs 0.5 sc 0 0 10 10 re f");

        Assert.DoesNotContain("6.2.2-2", Rules(document, PdfAConformance.PdfA2b));
        Assert.Contains("6.2.2-3", Rules(document, PdfAConformance.PdfA4));
    }

    [Fact]
    public void A_file_specification_with_an_embedded_file_in_the_structure_tree_is_checked_wherever_it_stands()
    {
        // Issue #966: a pronunciation lexicon (ISO 32000-2 §14.9.6) and an associated file outside the EmbeddedFiles tree.
        using PdfDocument document = PdfDocument.Create();
        var stream = new CosStream(new CosDictionary { [KnownNames.Type] = new CosName("EmbeddedFile"), [new CosName("Subtype")] = new CosName("application/pls+xml") }, "<lexicon/>"u8.ToArray());
        var specification = new CosDictionary
        {
            [KnownNames.Type] = new CosName("Filespec"),
            [new CosName("F")] = new CosString("lexicon.pls"u8.ToArray()),
            [new CosName("UF")] = new CosString("lexicon.pls"u8.ToArray()),
            [new CosName("EF")] = new CosDictionary { [new CosName("F")] = document.AddObject(stream) },
        };
        CosReference reference = document.AddObject(specification);
        document.Catalog[new CosName("StructTreeRoot")] = document.AddObject(new CosDictionary
        {
            [KnownNames.Type] = new CosName("StructTreeRoot"),
            [new CosName("PronunciationLexicon")] = new CosArray([reference]),
        });

        IReadOnlyList<string> withoutAf = Rules(document, PdfAConformance.PdfA3b);
        Assert.Contains("6.8-3", withoutAf);
        Assert.Contains("6.8-4", withoutAf);
        Assert.Contains("6.9-4", Rules(document, PdfAConformance.PdfA4));
        Assert.Contains("6.8-5", Rules(document, PdfAConformance.PdfA2b));

        // Found by the catalog's AF array and by the lexicon: reported once.
        document.Catalog[new CosName("AF")] = new CosArray([reference]);
        IReadOnlyList<string> withAf = Rules(document, PdfAConformance.PdfA3b);
        Assert.Single(withAf, rule => rule == "6.8-3");
        Assert.DoesNotContain("6.8-4", withAf);
    }

    [Fact]
    public void An_associated_file_of_a_read_file_s_page_is_checked_as_an_embedded_file()
    {
        // Issue #966: found by the walk over every object of a read file.
        using PdfDocument created = PdfDocument.Create();
        var stream = new CosStream(new CosDictionary { [KnownNames.Type] = new CosName("EmbeddedFile"), [new CosName("Subtype")] = new CosName("text/plain") }, "data"u8.ToArray());
        var specification = new CosDictionary
        {
            [KnownNames.Type] = new CosName("Filespec"),
            [new CosName("F")] = new CosString("data.txt"u8.ToArray()),
            [new CosName("UF")] = new CosString("data.txt"u8.ToArray()),
            [new CosName("EF")] = new CosDictionary { [new CosName("F")] = created.AddObject(stream) },
        };
        created.Pages[0].Dictionary[new CosName("AF")] = new CosArray([created.AddObject(specification)]);
        using PdfDocument document = Reopen(created);

        // The page's AF array and the walk over every object find the same specification: it is reported once.
        IReadOnlyList<string> pdfA4 = Rules(document, PdfAConformance.PdfA4);
        Assert.Single(pdfA4, rule => rule == "6.9-4");
        Assert.Single(pdfA4, rule => rule == "6.9-3");
        Assert.Single(Rules(document, PdfAConformance.PdfA3b), rule => rule == "6.8-3");
        Assert.Single(Rules(document, PdfAConformance.PdfA2b), rule => rule == "6.8-5");
    }

    [Fact]
    public void An_undefined_operator_in_a_form_nothing_paints_is_not_reported()
    {
        using PdfDocument document = PdfDocument.Create();
        AddXObject(document, new CosStream(
            new CosDictionary
            {
                [KnownNames.Type] = new CosName("XObject"),
                [new CosName("Subtype")] = new CosName("Form"),
                [new CosName("BBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(10), new CosInteger(10)]),
                [new CosName("Resources")] = new CosDictionary(),
            },
            "frobnicate"u8.ToArray()));

        Assert.DoesNotContain("6.2.2-1", Rules(document, PdfAConformance.PdfA2b));
    }

    [Fact]
    public void A_crypt_filter_naming_identity_is_allowed()
    {
        using PdfDocument document = PdfDocument.Create();
        document.AddObject(new CosStream(
            new CosDictionary { [new CosName("Filter")] = new CosName("Crypt"), [new CosName("DecodeParms")] = new CosDictionary { [new CosName("Name")] = new CosName("Identity") } },
            "data"u8.ToArray()));

        Assert.DoesNotContain("6.1.7.2-1", Rules(document, PdfAConformance.PdfA2b));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_conversion_removes_a_crypt_filter_that_is_identity_by_default(bool chained)
    {
        using PdfDocument created = PdfDocument.Create();
        CosObject filter = chained ? new CosArray([new CosName("Crypt"), new CosName("ASCIIHexDecode")]) : new CosName("Crypt");
        CosReference reference = created.AddObject(new CosStream(new CosDictionary { [new CosName("Filter")] = filter }, (chained ? "64617461>"u8 : "data"u8).ToArray()));
        created.Catalog[new CosName("Kept")] = reference;
        using PdfDocument document = Reopen(created);
        Assert.Contains("6.1.7.2-1", Rules(document, PdfAConformance.PdfA2b));

        PdfAConversion conversion = document.ConvertToPdfA(PdfAConformance.PdfA2b);

        Assert.DoesNotContain(conversion.Violations, violation => violation.Rule == "6.1.7.2-1");
        Assert.Contains(conversion.Changes, item => item.Contains("Identity Crypt filters", StringComparison.Ordinal));
        var stream = (CosStream)document.Resolve(document.Catalog[new CosName("Kept")]);
        CosObject? kept = stream.Dictionary.GetValueOrDefault(new CosName("Filter"));
        if (chained)
        {
            Assert.Equal(["ASCIIHexDecode"], ((CosArray)kept!).Select(item => ((CosName)item).Value));
        }
        else
        {
            Assert.Null(kept);
        }

        Assert.Equal("data"u8.ToArray(), document.DecodeStream(stream).ToArray());
    }

    [Fact]
    public void A_non_symbolic_true_type_font_whose_differences_name_notdef_is_allowed()
    {
        using PdfDocument document = PdfDocument.Create();
        AddTrueTypeFont(document, symbolic: false, new CosDictionary
        {
            [new CosName("BaseEncoding")] = new CosName("WinAnsiEncoding"),
            [new CosName("Differences")] = new CosArray([new CosInteger(65), new CosName(".notdef"), new CosName("A")]),
        }, (3, 1));

        Assert.DoesNotContain("6.2.11.6-2", Rules(document, PdfAConformance.PdfA2b));
    }

    [Fact]
    public void A_type_5_halftone_with_a_default_component_and_primary_components_without_transfer_functions_is_allowed()
    {
        using PdfDocument document = PdfDocument.Create();
        AddHalftone(document, new CosDictionary
        {
            [new CosName("HalftoneType")] = new CosInteger(5),
            [new CosName("Default")] = Halftone(transfer: true),
            [new CosName("Cyan")] = Halftone(transfer: false),
            [new CosName("Spot1")] = Halftone(transfer: true),
        });

        IReadOnlyList<string> rules = Rules(document, PdfAConformance.PdfA2b);

        Assert.DoesNotContain("6.2.5-6", rules);
        Assert.DoesNotContain("6.2.5-5", rules);
    }

    [Fact]
    public void A_jpeg_2000_image_of_three_channels_one_color_specification_and_one_depth_is_allowed()
    {
        using PdfDocument document = PdfDocument.Create();
        AddImage(document, Jp2(components: 3, depth: 8, bitDepthBox: false, (1, 0, 16)), jpx: true);

        IReadOnlyList<string> rules = Rules(document, PdfAConformance.PdfA2b);

        Assert.DoesNotContain(rules, rule => rule.StartsWith("6.2.8", StringComparison.Ordinal));
    }

    [Fact]
    public void A_standard_14_font_without_widths_is_not_reported_under_6_2_11_2()
    {
        using PdfDocument document = PdfDocument.Create();
        AddFont(document, new CosDictionary
        {
            [KnownNames.Type] = new CosName("Font"),
            [new CosName("Subtype")] = new CosName("Type1"),
            [new CosName("BaseFont")] = new CosName("Helvetica"),
        });

        IReadOnlyList<string> rules = Rules(document, PdfAConformance.PdfA2b);

        Assert.DoesNotContain(rules, rule => rule.StartsWith("6.2.11.2", StringComparison.Ordinal));
        Assert.Contains("6.2.11.4.1-1", rules);
    }

    [Fact]
    public void A_non_symbolic_true_type_font_with_win_ansi_encoding_and_a_3_1_subtable_is_allowed()
    {
        using PdfDocument document = PdfDocument.Create();
        AddTrueTypeFont(document, symbolic: false, new CosName("WinAnsiEncoding"), (3, 1));

        foreach (PdfAConformance conformance in new[] { PdfAConformance.PdfA2b, PdfAConformance.PdfA4 })
        {
            IReadOnlyList<string> rules = Rules(document, conformance);
            Assert.DoesNotContain(rules, rule => rule.StartsWith("6.2.11.6", StringComparison.Ordinal) || rule.StartsWith("6.2.10.6", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void A_symbolic_true_type_font_with_one_subtable_is_allowed_in_pdf_a_2_but_needs_3_0_or_1_0_in_pdf_a_4()
    {
        using PdfDocument document = PdfDocument.Create();
        AddTrueTypeFont(document, symbolic: true, encoding: null, (3, 1));

        Assert.DoesNotContain("6.2.11.6-4", Rules(document, PdfAConformance.PdfA2b));
        Assert.Contains("6.2.10.6-4", Rules(document, PdfAConformance.PdfA4));
    }

    [Fact]
    public void An_embedded_pdf_a_2b_file_is_allowed_in_pdf_a_2_and_pdf_a_4_and_one_claiming_pdf_a_3_is_not_in_pdf_a_2()
    {
        using PdfDocument pdfA2 = PdfDocument.Create();
        AddEmbeddedFile(pdfA2, "inner.pdf", ConformantFile(PdfAConformance.PdfA2b));
        Assert.DoesNotContain("6.8-5", Rules(pdfA2, PdfAConformance.PdfA2b));
        Assert.DoesNotContain("6.9-3", Rules(pdfA2, PdfAConformance.PdfA4));

        using PdfDocument pdfA3 = PdfDocument.Create();
        AddEmbeddedFile(pdfA3, "inner.pdf", ConformantFile(PdfAConformance.PdfA3b));
        PdfAViolation violation = Assert.Single(PdfAChecker.Check(pdfA3, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b)), item => item.Rule == "6.8-5");
        Assert.Contains("claims PDF/A-3b", violation.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_embedded_pdf_file_that_claims_pdf_a_2b_but_breaks_one_of_its_rules_is_reported()
    {
        byte[] inner;
        using (PdfDocument broken = PdfDocument.Open(ConformantFile(PdfAConformance.PdfA2b)))
        {
            broken.Catalog[new CosName("AA")] = new CosDictionary();
            using var output = new MemoryStream();
            broken.Save(output);
            inner = output.ToArray();
        }

        using PdfDocument document = PdfDocument.Create();
        AddEmbeddedFile(document, "inner.pdf", inner);

        PdfAViolation violation = Assert.Single(PdfAChecker.Check(document, new PdfSaveOptions().WithPdfAConformance(PdfAConformance.PdfA2b)), item => item.Rule == "6.8-5");
        Assert.Contains("breaks veraPDF rule", violation.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_file_signed_by_an_incremental_update_meets_the_signature_rules_and_a_full_save_of_it_does_not()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PDF/A signer");
        byte[] signed;
        using (PdfDocument document = PdfDocument.Open(ConformantFile(PdfAConformance.PdfA2b)))
        {
            signed = SignatureValidationTests.Sign(document, new PdfCertificateSigner(certificate));
        }

        using PdfDocument reopened = PdfDocument.Open(signed);
        PdfAValidation validation = reopened.ValidatePdfA(PdfAConformance.PdfA2b);
        Assert.DoesNotContain(validation.Violations, violation => violation.Rule.StartsWith("6.4.3", StringComparison.Ordinal));
        Assert.DoesNotContain(validation.RulesNotChecked, rule => rule.StartsWith("6.4.3", StringComparison.Ordinal));

        Assert.DoesNotContain(Rules(reopened, PdfAConformance.PdfA2b, incremental: true), rule => rule.StartsWith("6.4.3", StringComparison.Ordinal));
        Assert.Contains("6.4.3-1", Rules(reopened, PdfAConformance.PdfA2b));
        Assert.DoesNotContain(Rules(reopened, PdfAConformance.PdfA4), rule => rule.StartsWith("6.4.3", StringComparison.Ordinal));
    }

    [Fact]
    public void A_signature_whose_byte_range_misses_the_end_of_the_file_or_whose_contents_is_not_cms_is_reported()
    {
        using X509Certificate2 certificate = TestCertificates.SelfSigned("CN=Broadside PDF/A signer");
        byte[] signed;
        using (PdfDocument document = PdfDocument.Open(ConformantFile(PdfAConformance.PdfA2b)))
        {
            signed = SignatureValidationTests.Sign(document, new PdfCertificateSigner(certificate));
        }

        using PdfDocument reopened = PdfDocument.Open(signed);
        CosDictionary signature = ((Broadside.Forms.PdfSignatureField)reopened.AcroForm!.TerminalFields.Single(field => field is Broadside.Forms.PdfSignatureField)).SignatureDictionary!;
        var range = (CosArray)reopened.Resolve(signature[new CosName("ByteRange")]);
        range[3] = new CosInteger(((CosInteger)reopened.Resolve(range[3])).Value - 10);
        signature[KnownNames.Contents] = new CosString(new byte[64]);

        IReadOnlyList<string> rules = Rules(reopened, PdfAConformance.PdfA2b, incremental: true);

        Assert.Contains("6.4.3-1", rules);
        Assert.Contains("6.4.3-2", rules);
        Assert.Contains("6.4.3-3", rules);
    }

    [Fact]
    public void The_rules_issue_533_checks_are_no_longer_listed_as_left_to_verapdf()
    {
        IReadOnlyList<string> part2 = PdfARules.NotChecked(PdfAConformance.PdfA2b);
        IReadOnlyList<string> part4 = PdfARules.NotChecked(PdfAConformance.PdfA4);

        Assert.DoesNotContain(part2, rule => rule is "6.1.7.1-3" or "6.1.7.2-1" or "6.2.2-2" or "6.2.5-5" or "6.2.5-6" or "6.2.8-4" or "6.2.8-5" or "6.2.8.3" or "6.2.11.2" or "6.2.11.6-1" or "6.2.11.6-2" or "6.2.11.6-4" or "6.4.3" or "6.8-5");
        Assert.DoesNotContain(part4, rule => rule is "6.1.6" or "6.1.9" or "6.2.5-5" or "6.2.7.1-4" or "6.2.7.1-5" or "6.2.7.3" or "6.2.8" or "6.2.10.2" or "6.2.10.6-1" or "6.2.10.6-2" or "6.2.10.6-4" or "6.4" or "6.10" or "6.9-3");
    }

    internal static byte[] ConformantFile(PdfAConformance conformance)
    {
        using PdfDocument document = PdfDocument.Create();
        document.Properties.Title = "Inner";
        using (Broadside.Graphics.PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            canvas.SetFillColor(Broadside.Graphics.PdfColor.FromRgb(0.2f, 0.4f, 0.8f));
            canvas.Rectangle(72, 600, 100, 100);
            canvas.Fill();
        }

        using var output = new MemoryStream();
        document.Save(output, new PdfSaveOptions().WithPdfAConformance(conformance));
        return output.ToArray();
    }

    internal static void AddEmbeddedFile(PdfDocument document, string name, byte[] data)
    {
        var stream = new CosStream(new CosDictionary { [KnownNames.Type] = new CosName("EmbeddedFile"), [new CosName("Subtype")] = new CosName("application/pdf") }, data);
        var specification = new CosDictionary
        {
            [KnownNames.Type] = new CosName("Filespec"),
            [new CosName("F")] = new CosString(Encoding.ASCII.GetBytes(name)),
            [new CosName("UF")] = new CosString(Encoding.ASCII.GetBytes(name)),
            [new CosName("AFRelationship")] = new CosName("Source"),
            [new CosName("EF")] = new CosDictionary { [new CosName("F")] = document.AddObject(stream) },
        };
        CosReference reference = document.AddObject(specification);
        document.Catalog[new CosName("Names")] = new CosDictionary
        {
            [new CosName("EmbeddedFiles")] = new CosDictionary { [new CosName("Names")] = new CosArray([new CosString(Encoding.ASCII.GetBytes(name)), reference]) },
        };
        document.Catalog[new CosName("AF")] = new CosArray([reference]);
    }

    private static PdfDocument Reopen(PdfDocument document)
    {
        using var output = new MemoryStream();
        document.Save(output);
        return PdfDocument.Open(output.ToArray());
    }

    private static IReadOnlyList<string> Rules(PdfDocument document, PdfAConformance conformance, bool incremental = false) =>
        [.. PdfAChecker.Check(document, new PdfSaveOptions().WithPdfAConformance(conformance).WithIncrementalUpdate(incremental)).Select(violation => violation.Rule)];

    private static void Break(PdfDocument document, string violation)
    {
        switch (violation)
        {
            case "unreferenced stream with external data":
                document.AddObject(new CosStream(new CosDictionary { [new CosName("F")] = new CosString("data.bin"u8.ToArray()) }, Array.Empty<byte>()));
                break;
            case "unreferenced LZW stream":
                document.AddObject(new CosStream(new CosDictionary { [new CosName("Filter")] = new CosName("LZWDecode") }, new byte[] { 0x80, 0x0B, 0x60, 0x50, 0x22, 0x0C, 0x0C, 0x85, 0x01 }));
                break;
            case "unreferenced stream with a Crypt filter other than Identity":
                document.AddObject(new CosStream(
                    new CosDictionary { [new CosName("Filter")] = new CosName("Crypt"), [new CosName("DecodeParms")] = new CosDictionary { [new CosName("Name")] = new CosName("StdCF") } },
                    "data"u8.ToArray()));
                break;
            case "inline image with an LZW filter":
                SetContent(document, "q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /G /F /LZW ID x EI Q");
                break;
            case "inline image with a filter inline images may not use":
                SetContent(document, "q 10 0 0 10 0 0 cm BI /W 1 /H 1 /BPC 8 /CS /G /F /JBIG2Decode ID x EI Q");
                break;
            case "undefined operator":
                SetContent(document, "0 0 m 10 10 l frobnicate S");
                break;
            case "undefined operator between BX and EX":
                SetContent(document, "BX 1 frobnicate EX 0 0 m 10 10 l S");
                break;
            case "color space resource a form takes from its page":
                AddResource(document, "ColorSpace", "CS0", new CosName("DeviceGray"));
                AddFormWithoutResources(document, "/CS0 cs 0.5 sc 0 0 10 10 re f");
                break;
            case "pattern resource a form takes from its page":
                AddResource(document, "Pattern", "P0", document.AddObject(new CosDictionary { [new CosName("PatternType")] = new CosInteger(2) }));
                AddFormWithoutResources(document, "/Pattern cs /P0 scn 0 0 10 10 re f");
                break;
            case "graphics state with a custom rendering intent":
                AddResource(document, "ExtGState", "GS0", new CosDictionary { [new CosName("RI")] = new CosName("Custom") });
                break;
            case "ri operator with a custom rendering intent":
                SetContent(document, "/Custom ri 0 0 m 10 10 l S");
                break;
            case "halftone with a HalftoneName":
                CosDictionary named = Halftone(transfer: false);
                named[new CosName("HalftoneName")] = new CosString("Round"u8.ToArray());
                AddHalftone(document, named);
                break;
            case "halftone with a transfer function for every colorant":
                AddHalftone(document, Halftone(transfer: true));
                break;
            case "type 5 halftone with a spot colorant without a transfer function":
                AddHalftone(document, new CosDictionary
                {
                    [new CosName("HalftoneType")] = new CosInteger(5),
                    [new CosName("Default")] = Halftone(transfer: false),
                    [new CosName("Spot1")] = Halftone(transfer: false),
                });
                break;
            case "image of 3 bits per component":
                AddImage(document, new byte[3], jpx: false, depth: 3);
                break;
            case "image mask of 2 bits per component":
                AddImage(document, new byte[1], jpx: false, depth: 2, mask: true);
                break;
            case "JPEG 2000 image of 2 channels":
                AddImage(document, Jp2(components: 2, depth: 8, bitDepthBox: false, (1, 0, 17)), jpx: true);
                break;
            case "JPEG 2000 image with two color specifications of best fidelity":
                AddImage(document, Jp2(components: 3, depth: 8, bitDepthBox: false, (1, 1, 16), (1, 1, 16)), jpx: true);
                break;
            case "JPEG 2000 image with color specification method 4":
                AddImage(document, Jp2(components: 3, depth: 8, bitDepthBox: false, (4, 0, 0)), jpx: true);
                break;
            case "JPEG 2000 image in CIEJab":
                AddImage(document, Jp2(components: 3, depth: 8, bitDepthBox: false, (1, 0, 19)), jpx: true);
                break;
            case "JPEG 2000 image with a Bits Per Component box":
                AddImage(document, Jp2(components: 3, depth: 255, bitDepthBox: true, (1, 0, 16)), jpx: true);
                break;
            case "form XObject with an OPI entry":
                AddForm(document, new CosName("OPI"), new CosDictionary());
                break;
            case "form XObject with a PS entry":
                AddForm(document, new CosName("PS"), document.AddObject(new CosStream(new CosDictionary(), "0 0 moveto"u8.ToArray())));
                break;
            case "reference XObject":
                AddForm(document, new CosName("Ref"), new CosDictionary { [new CosName("F")] = new CosString("other.pdf"u8.ToArray()), [new CosName("Page")] = new CosInteger(0) });
                break;
            case "PostScript XObject":
                AddXObject(document, new CosStream(new CosDictionary { [KnownNames.Type] = new CosName("XObject"), [new CosName("Subtype")] = new CosName("PS") }, "0 0 moveto"u8.ToArray()));
                break;
            case "font without Type Font":
                CosDictionary untyped = SimpleType1Font();
                untyped.Remove(KnownNames.Type);
                AddFont(document, untyped);
                break;
            case "font of an undefined Subtype":
                CosDictionary undefined = SimpleType1Font();
                undefined[new CosName("Subtype")] = new CosName("Type9");
                AddFont(document, undefined);
                break;
            case "font without BaseFont":
                CosDictionary unnamed = SimpleType1Font();
                unnamed.Remove(new CosName("BaseFont"));
                AddFont(document, unnamed);
                break;
            case "simple font without FirstChar":
                CosDictionary noFirst = SimpleType1Font();
                noFirst.Remove(new CosName("FirstChar"));
                AddFont(document, noFirst);
                break;
            case "simple font without LastChar":
                CosDictionary noLast = SimpleType1Font();
                noLast.Remove(new CosName("LastChar"));
                AddFont(document, noLast);
                break;
            case "simple font whose Widths has the wrong size":
                CosDictionary wrongWidths = SimpleType1Font();
                wrongWidths[new CosName("Widths")] = new CosArray([new CosInteger(500)]);
                AddFont(document, wrongWidths);
                break;
            case "FontFile3 of an undefined Subtype":
                CosDictionary fontFile3 = SimpleType1Font();
                ((CosDictionary)fontFile3[new CosName("FontDescriptor")])[new CosName("FontFile3")] =
                    document.AddObject(new CosStream(new CosDictionary { [new CosName("Subtype")] = new CosName("Type42") }, new byte[] { 0 }));
                AddFont(document, fontFile3);
                break;
            case "non-symbolic TrueType font with only a (3, 0) cmap subtable":
                AddTrueTypeFont(document, symbolic: false, new CosName("WinAnsiEncoding"), (3, 0));
                break;
            case "non-symbolic TrueType font with StandardEncoding":
                AddTrueTypeFont(document, symbolic: false, new CosName("StandardEncoding"), (3, 1));
                break;
            case "non-symbolic TrueType font whose Differences name a glyph outside the Adobe Glyph List":
                AddTrueTypeFont(document, symbolic: false, new CosDictionary
                {
                    [new CosName("BaseEncoding")] = new CosName("WinAnsiEncoding"),
                    [new CosName("Differences")] = new CosArray([new CosInteger(65), new CosName("notAnAdobeGlyphName")]),
                }, (3, 1));
                break;
            case "symbolic TrueType font with two cmap subtables but (3, 0) or (1, 0)":
                AddTrueTypeFont(document, symbolic: true, encoding: null, (3, 1), (0, 3));
                break;
            case "embedded file that is not a PDF file":
                AddEmbeddedFile(document, "notes.txt", "notes"u8.ToArray());
                break;
            case "embedded file without UF":
                AddEmbeddedFile(document, "inner.pdf", ConformantFile(PdfAConformance.PdfA2b));
                var specification = (CosDictionary)document.Resolve(((CosArray)document.Catalog[new CosName("AF")])[0]);
                specification.Remove(new CosName("UF"));
                break;
            case "optional content configuration without Name":
                AddOptionalContent(document, configuration => configuration.Remove(new CosName("Name")));
                break;
            case "two optional content configurations of the same Name":
                AddOptionalContent(document, _ => { }, secondName: "View");
                break;
            case "optional content configuration whose Order misses a group":
                AddOptionalContent(document, configuration => configuration[new CosName("Order")] = new CosArray());
                break;
            case "optional content configuration with AS":
                AddOptionalContent(document, configuration => configuration[new CosName("AS")] = new CosArray());
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(violation), violation, null);
        }
    }

    private static CosDictionary Resources(PdfDocument document)
    {
        CosDictionary page = document.Pages[0].Dictionary;
        if (document.Resolve(page.GetValueOrDefault(KnownNames.Resources)) is not CosDictionary resources)
        {
            resources = [];
            page[KnownNames.Resources] = resources;
        }

        return resources;
    }

    private static void AddResource(PdfDocument document, string category, string name, CosObject value)
    {
        CosDictionary resources = Resources(document);
        if (document.Resolve(resources.GetValueOrDefault(new CosName(category))) is not CosDictionary entries)
        {
            entries = [];
            resources[new CosName(category)] = entries;
        }

        entries[new CosName(name)] = value;
    }

    private static void SetContent(PdfDocument document, string content) =>
        document.Pages[0].Dictionary[KnownNames.Contents] = document.AddObject(new CosStream(new CosDictionary(), Encoding.ASCII.GetBytes(content)));

    private static CosDictionary Halftone(bool transfer)
    {
        var halftone = new CosDictionary
        {
            [KnownNames.Type] = new CosName("Halftone"),
            [new CosName("HalftoneType")] = new CosInteger(1),
            [new CosName("Frequency")] = new CosInteger(60),
            [new CosName("Angle")] = new CosInteger(45),
            [new CosName("SpotFunction")] = new CosName("Round"),
        };
        if (transfer)
        {
            halftone[new CosName("TransferFunction")] = new CosName("Identity");
        }

        return halftone;
    }

    private static void AddHalftone(PdfDocument document, CosDictionary halftone) =>
        AddResource(document, "ExtGState", "GS0", new CosDictionary { [new CosName("HT")] = halftone });

    private static void AddXObject(PdfDocument document, CosStream xobject) => AddResource(document, "XObject", "X0", document.AddObject(xobject));

    private static void AddFormWithoutResources(PdfDocument document, string content)
    {
        AddXObject(document, new CosStream(
            new CosDictionary
            {
                [KnownNames.Type] = new CosName("XObject"),
                [new CosName("Subtype")] = new CosName("Form"),
                [new CosName("BBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(10), new CosInteger(10)]),
            },
            Encoding.ASCII.GetBytes(content)));
        SetContent(document, "/X0 Do");
    }

    private static void AddForm(PdfDocument document, CosName key, CosObject value) =>
        AddXObject(document, new CosStream(
            new CosDictionary
            {
                [KnownNames.Type] = new CosName("XObject"),
                [new CosName("Subtype")] = new CosName("Form"),
                [new CosName("BBox")] = new CosArray([new CosInteger(0), new CosInteger(0), new CosInteger(10), new CosInteger(10)]),
                [new CosName("Resources")] = new CosDictionary(),
                [key] = value,
            },
            "0 0 10 10 re S"u8.ToArray()));

    private static void AddImage(PdfDocument document, byte[] data, bool jpx, int depth = 8, bool mask = false)
    {
        var image = new CosDictionary
        {
            [KnownNames.Type] = new CosName("XObject"),
            [new CosName("Subtype")] = new CosName("Image"),
            [new CosName("Width")] = new CosInteger(1),
            [new CosName("Height")] = new CosInteger(1),
        };
        if (jpx)
        {
            image[new CosName("Filter")] = new CosName("JPXDecode");
        }
        else
        {
            image[new CosName("BitsPerComponent")] = new CosInteger(depth);
            if (mask)
            {
                image[new CosName("ImageMask")] = CosBoolean.True;
            }
            else
            {
                image[new CosName("ColorSpace")] = new CosName("DeviceRGB");
            }
        }

        AddXObject(document, new CosStream(image, data));
    }

    /// <summary>A JP2 file (ITU-T T.800 Annex I) of the given Image Header and Color Specification boxes and a stub codestream.</summary>
    private static byte[] Jp2(int components, int depth, bool bitDepthBox, params (int Method, int Approximation, int Enumerated)[] colors)
    {
        var header = new List<byte>();
        byte[] imageHeader = new byte[14];
        BinaryPrimitives.WriteUInt32BigEndian(imageHeader, 1);
        BinaryPrimitives.WriteUInt32BigEndian(imageHeader.AsSpan(4), 1);
        BinaryPrimitives.WriteUInt16BigEndian(imageHeader.AsSpan(8), (ushort)components);
        imageHeader[10] = (byte)(depth == 255 ? 255 : depth - 1);
        imageHeader[11] = 7;
        header.AddRange(Box("ihdr", imageHeader));
        if (bitDepthBox)
        {
            header.AddRange(Box("bpcc", [.. Enumerable.Repeat((byte)7, components)]));
        }

        foreach ((int method, int approximation, int enumerated) in colors)
        {
            byte[] color = new byte[7];
            color[0] = (byte)method;
            color[2] = (byte)approximation;
            BinaryPrimitives.WriteUInt32BigEndian(color.AsSpan(3), (uint)enumerated);
            header.AddRange(Box("colr", color));
        }

        return
        [
            0, 0, 0, 12, (byte)'j', (byte)'P', (byte)' ', (byte)' ', 0x0D, 0x0A, 0x87, 0x0A,
            .. Box("ftyp", [.. "jp2 "u8, 0, 0, 0, 0, .. "jp2 "u8]),
            .. Box("jp2h", [.. header]),
            .. Box("jp2c", [0xFF, 0x4F, 0xFF, 0xD9]),
        ];
    }

    private static byte[] Box(string type, byte[] body)
    {
        byte[] box = new byte[8 + body.Length];
        BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
        Encoding.ASCII.GetBytes(type, box.AsSpan(4));
        body.CopyTo(box, 8);
        return box;
    }

    private static CosDictionary SimpleType1Font() => new()
    {
        [KnownNames.Type] = new CosName("Font"),
        [new CosName("Subtype")] = new CosName("Type1"),
        [new CosName("BaseFont")] = new CosName("Custom"),
        [new CosName("FirstChar")] = new CosInteger(65),
        [new CosName("LastChar")] = new CosInteger(66),
        [new CosName("Widths")] = new CosArray([new CosInteger(500), new CosInteger(500)]),
        [new CosName("FontDescriptor")] = new CosDictionary
        {
            [KnownNames.Type] = new CosName("FontDescriptor"),
            [new CosName("FontName")] = new CosName("Custom"),
            [new CosName("Flags")] = new CosInteger(32),
        },
    };

    private static void AddFont(PdfDocument document, CosDictionary font) => AddResource(document, "Font", "F0", document.AddObject(font));

    private static void AddTrueTypeFont(PdfDocument document, bool symbolic, CosObject? encoding, params (int Platform, int Encoding)[] subtables)
    {
        var builder = new TrueTypeBuilder
        {
            Cmap = TrueTypeBuilder.CmapTable([.. subtables.Select(subtable => (subtable.Platform, subtable.Encoding, TrueTypeBuilder.Format4((65, 66, -64))))]),
        };
        builder.Glyphs.AddRange([TrueTypeBuilder.Rectangle(0, 0, 500, 700), TrueTypeBuilder.Rectangle(0, 0, 500, 700), TrueTypeBuilder.Rectangle(0, 0, 500, 700)]);
        byte[] program = builder.Build();
        var font = new CosDictionary
        {
            [KnownNames.Type] = new CosName("Font"),
            [new CosName("Subtype")] = new CosName("TrueType"),
            [new CosName("BaseFont")] = new CosName("ABCDEF+BroadsideTest"),
            [new CosName("FirstChar")] = new CosInteger(65),
            [new CosName("LastChar")] = new CosInteger(66),
            [new CosName("Widths")] = new CosArray([new CosInteger(500), new CosInteger(500)]),
            [new CosName("FontDescriptor")] = new CosDictionary
            {
                [KnownNames.Type] = new CosName("FontDescriptor"),
                [new CosName("FontName")] = new CosName("ABCDEF+BroadsideTest"),
                [new CosName("Flags")] = new CosInteger(symbolic ? 4 : 32),
                [new CosName("FontFile2")] = document.AddObject(new CosStream(new CosDictionary { [new CosName("Length1")] = new CosInteger(program.Length) }, program)),
            },
        };
        if (encoding is not null)
        {
            font[new CosName("Encoding")] = encoding;
        }

        AddFont(document, font);
    }

    private static void AddOptionalContent(PdfDocument document, Action<CosDictionary> change, string? secondName = null)
    {
        CosReference group = document.AddObject(new CosDictionary { [KnownNames.Type] = new CosName("OCG"), [new CosName("Name")] = new CosString("Layer"u8.ToArray()) });
        var configuration = new CosDictionary { [new CosName("Name")] = new CosString("View"u8.ToArray()), [new CosName("Order")] = new CosArray([group]) };
        change(configuration);
        var properties = new CosDictionary { [new CosName("OCGs")] = new CosArray([group]), [new CosName("D")] = configuration };
        if (secondName is not null)
        {
            properties[new CosName("Configs")] = new CosArray([new CosDictionary { [new CosName("Name")] = new CosString(Encoding.ASCII.GetBytes(secondName)), [new CosName("Order")] = new CosArray([group]) }]);
        }

        document.Catalog[new CosName("OCProperties")] = properties;
    }
}
