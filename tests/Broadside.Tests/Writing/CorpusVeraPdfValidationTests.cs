using System.Globalization;
using System.Text;
using Broadside.TestSupport;
using Broadside.Writing;

namespace Broadside.Tests.Writing;

/// <summary>
/// veraPDF run over every file of the hand-written corpus in <c>tests/Corpus/</c> (issue #805), compared rule by rule with
/// <see cref="PdfDocument.ValidatePdfA"/> and <see cref="PdfDocument.ValidatePdfUA"/>. Each well-formed and deliberately broken file
/// is validated against PDF/A-2B, PDF/A-4, PDF/UA-1 and PDF/UA-2 whatever it claims, and against the PDF/A level it claims when that is
/// another one; the password-protected files are left out, as veraPDF cannot open them. A rule is compared only where Broadside gives a
/// verdict on it: for PDF/A, a veraPDF rule not under <see cref="PdfConformanceValidation{TViolation}.RulesNotChecked"/> (the rules
/// Broadside reports beyond veraPDF's profile, cited as <c>ISO 32000-2 ...</c>, have no veraPDF verdict and are left out); for PDF/UA,
/// a rule in <c>PdfUAChecker.RulesReported</c>. Every disagreement is a line of the snapshot, so a regression or an improvement of
/// either validator shows as a snapshot diff; each one is triaged in the pull request that changes it (fixed, or an issue filed in
/// the Feature parity milestone). Runs in CI's <c>verapdf</c> job; skips locally when veraPDF is not installed.
/// <para>
/// The snapshots hold the rule lines only. The per-profile counts (files, files validated or written, rules compared, disagreements)
/// go to the test output: they changed with every corpus file a pull request added, and failed it even when the new file had no
/// disagreement (issue #839). A new, changed or vanished line still fails.
/// </para>
/// </summary>
/// <remarks>ISO 19005-1, ISO 19005-2, ISO 19005-4, ISO 14289-1 and ISO 14289-2, by veraPDF validation-profile rule identifier.</remarks>
[Trait("Category", "VeraPdf")]
public sealed class CorpusVeraPdfValidationTests(ITestOutputHelper output)
{
    /// <summary>The levels every corpus file is validated against.</summary>
    private static readonly PdfAConformance[] PdfALevels = [PdfAConformance.PdfA2b, PdfAConformance.PdfA4];

    /// <summary>
    /// The corpus files veraPDF reads differently from Broadside, qpdf and poppler, so that its PDF/UA verdicts on them are not
    /// Broadside's to match (issue #821): the profile prefix each reason holds for, and the reason.
    /// </summary>
    private static readonly Dictionary<string, (string Profile, string Reason)[]> VeraPdfReadsDifferently = new(StringComparer.Ordinal)
    {
        ["encrypted-aes-gcm.pdf"] = [("PDF/UA", "justified: veraPDF does not decrypt AES-256-GCM (ISO/TS 32003), so it sees no page content to be untagged")],
        ["encrypted-crypt-filters.pdf"] = [("PDF/UA", "justified: veraPDF does not read the plaintext metadata stream of an EncryptMetadata false file, which has dc:title as x-default")],
        ["runlength-stream.pdf"] = [("PDF/UA", "justified: veraPDF finds no content in the RunLengthDecode stream that qpdf and poppler decode, so none to be untagged")],
    };

    /// <summary>The same font rule in PDF/A-2 (and 3), PDF/A-4, PDF/UA-1 and PDF/UA-2: the font program embedded.</summary>
    private static readonly string[] FontEmbedded = ["6.2.11.4.1-1", "6.2.10.4.1-1", "7.21.4.1-1", "8.4.5.5.1-1"];

    /// <summary>Glyph widths consistent with the font program.</summary>
    private static readonly string[] GlyphWidth = ["6.2.11.5-1", "6.2.10.5-1", "7.21.5-1", "8.4.5.6-1"];

    /// <summary>Every glyph shown mapped to Unicode.</summary>
    private static readonly string[] GlyphUnicode = ["6.2.11.7.2-1", "6.2.10.7-1", "7.21.7-1", "8.4.5.8-1"];

    /// <summary>No glyph mapped to U+0000, U+FEFF or U+FFFE.</summary>
    private static readonly string[] GlyphUnicodeValue = ["6.2.11.7.2-2", "6.2.10.7-2", "7.21.7-2", "8.4.5.8-2"];

    /// <summary>
    /// The font rule disagreements issue #822 found Broadside right on, or both readings defensible, each with its reason (ISO 19005-2
    /// §6.2.11, ISO 19005-4 §6.2.10, ISO 14289-1 §7.21, ISO 14289-2 §8.4.5, and veraPDF 1.28.2's rule and failed checks for each).
    /// </summary>
    private static readonly (string File, string[] Rules, string Reason)[] JustifiedFontDisagreements =
    [
        ("encrypted-aes-gcm.pdf", FontEmbedded,
            "the page shows the unembedded Helvetica in a content stream encrypted with AES-256-GCM (ISO/TS 32003), which veraPDF does not decrypt, so it finds no font used"),
        ("runlength-stream.pdf", FontEmbedded,
            "the page shows the unembedded Helvetica in a RunLengthDecode content stream that decodes (qpdf, Broadside) to BT /F1 24 Tf ... Tj ET; veraPDF finds no font used in it"),
        ("form-xobject-nested.pdf", FontEmbedded,
            "form B omits Resources and shows text in F1, which only the drawing form A defines: Broadside resolves it there as viewers do, veraPDF in the page's resources (ISO 32000-2 7.8.3, last item), which have no F1, so it finds no font used"),
        ("text-truetype-composite.pdf", GlyphWidth,
            "code 57 selects a composite glyph with USE_MY_METRICS, whose advance is its component's, 300 (OpenType glyf); veraPDF compares the hmtx advance, 600, the Widths value"),
        ("text-truetype-symbolic.pdf", GlyphWidth,
            "code 68 has no glyph (rule 4.1-2, both report it); Broadside compares the Widths value with glyph 0, drawn in its place, as veraPDF does for a CID without a glyph; veraPDF compares no width for it"),
        ("text-cidcff-predefined-cmap.pdf", GlyphWidth,
            "veraPDF reads the CID-keyed CFF's widths 391 times too large (195500 for 500); the charstrings give 500 and 1000 (nominalWidthX plus the charstring width, Font DICT FontMatrix 0.001), as W and DW do"),
        ("text-cid-nonembedded.pdf", ["7.21.3.1-1"],
            "the CMap UniJIS-UTF16-H and the CIDFont agree on the Registry and Ordering (Adobe, Japan1), which Broadside compares; it does not compare the Supplement, where veraPDF's PDF/UA-1 rule asks the opposite of the clause, and veraPDF passes the same font under the same words of PDF/UA-2 (8.4.5.3.1-1)"),
        ("text-standard14-symbol.pdf", GlyphUnicode,
            "F1 is the unembedded Symbol without Encoding: its built-in encoding (ISO 32000-2 Annex D.5) names alpha, beta, gamma and Euro, which the Adobe Glyph List lists; veraPDF knows no built-in encoding for it and maps nothing"),
        ("text-standard14-symbol-differences.pdf", GlyphUnicode,
            "the unembedded Symbol's Differences has no BaseEncoding, so 0x61 is alpha from Symbol's built-in encoding (ISO 32000-2 Annex D.5, Table 112), which the Adobe Glyph List lists; veraPDF knows no built-in encoding for it"),
        ("text-type1-pfb.pdf", GlyphUnicode,
            "follows from the embedding rule, which both report: veraPDF reads no program from the PFB-wrapped FontFile, so no built-in encoding; Broadside unwraps it, and its encoding names Adobe Glyph List glyphs"),
        ("text-type1-hex-eexec.pdf", GlyphUnicode,
            "follows from the embedding rule, which both report: veraPDF reads no program from the hexadecimal eexec FontFile, so no built-in encoding; Broadside decodes it, and its encoding names Adobe Glyph List glyphs"),
        ("text-cff-embedded.pdf", GlyphUnicodeValue,
            "0x61 selects A through the CFF encoding's supplement (TN 5176 section 12), so it maps to U+0041; veraPDF ignores the supplement, takes .notdef and maps it to U+0000"),
        ("duplicate-simple-font-subsets.pdf", GlyphUnicodeValue,
            "page 2's CFF subset over minimal_cff() shows 0x61, which selects A through the CFF encoding's supplement (TN 5176 section 12), so it maps to U+0041; veraPDF ignores the supplement, takes .notdef and maps it to U+0000"),
        ("text-standard14-macroman.pdf", GlyphUnicodeValue,
            "0xAD is not in MacRomanEncoding, so it shows .notdef, which both report under the .notdef rule; the font has no ToUnicode CMap (exempt by its encoding) to hold a U+0000, which veraPDF gives .notdef"),
    ];

    [Fact]
    public async Task Every_corpus_file_gets_the_same_verdict_from_verapdf_and_broadside_on_each_rule_broadside_checks_or_the_disagreement_matches_the_snapshot()
    {
        (string summary, string snapshot) = Compare();
        output.WriteLine(summary);
        output.WriteLine(snapshot);
        await Verify(snapshot);
    }

    /// <summary>
    /// PDF/A-1 (issue #672): every corpus file Broadside writes as PDF/A-1b or PDF/A-1a, that is, a lenient save that identifies the
    /// level, is validated by veraPDF's PDF/A-1B or PDF/A-1A profile and by Broadside's own validation of the written file. The
    /// snapshot holds every rule either fails on such a file (how many files each level writes goes to the test output), triaged: the font program checks
    /// veraPDF makes and Broadside does not yet (#822, the same files and checks as PDF/A-2B's disagreements) and veraPDF's reading of
    /// an inline image whose data holds <c>EI</c> (#823). A new failure changes the snapshot. ISO 19005-1 clause citations come with
    /// the purchase of the standard (issue #828).
    /// </summary>
    [Fact]
    public async Task Every_corpus_file_broadside_writes_as_pdf_a_1_is_validated_by_verapdf_and_broadside_and_the_failures_match_the_snapshot()
    {
        (string summary, List<string> failures) = ValidateWrittenPdfA1();
        string snapshot = string.Join('\n', failures.Order(StringComparer.Ordinal)) + "\n";
        output.WriteLine(summary);
        output.WriteLine(snapshot);
        await Verify(snapshot);
    }

    /// <summary>Writes every corpus file as PDF/A-1b and PDF/A-1a, then validates what is written with veraPDF and Broadside.</summary>
    private static (string Summary, List<string> Failures) ValidateWrittenPdfA1()
    {
        string directory = Path.Combine(Path.GetTempPath(), $"broadside-pdfa1-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        try
        {
            var summary = new StringBuilder();
            var failures = new List<string>();
            foreach (PdfAConformance level in (PdfAConformance[])[PdfAConformance.PdfA1b, PdfAConformance.PdfA1a])
            {
                var written = new Dictionary<string, string>(StringComparer.Ordinal);
                string[] files = [.. Corpus.WellFormedFileNames, .. Corpus.MalformedFileNames];
                foreach (string file in files)
                {
                    if (WriteAsPdfA(file, level) is { } bytes)
                    {
                        string path = Path.GetFullPath(Path.Combine(directory, $"{Flavour(level)}-{file}"));
                        File.WriteAllBytes(path, bytes);
                        written.Add(path, file);
                    }
                }

                IReadOnlyDictionary<string, IReadOnlySet<string>?> veraPdf = VeraPdf.FailedRuleIdsByFile([.. written.Keys.Order(StringComparer.Ordinal)], Flavour(level));
                foreach ((string path, string file) in written.OrderBy(entry => entry.Value, StringComparer.Ordinal))
                {
                    if (!veraPdf.TryGetValue(path, out IReadOnlySet<string>? failed) || failed is null)
                    {
                        failures.Add($"{Profile(level)} | veraPDF could not validate | {file} | #823");
                        continue;
                    }

                    failures.AddRange(failed.Order(StringComparer.Ordinal).Select(rule => $"{Profile(level)} | {rule} | veraPDF fail on a file Broadside wrote | {file} | {(rule.StartsWith("6.3.", StringComparison.Ordinal) ? "#822" : "#823")}"));
                    using PdfDocument reopened = PdfDocument.Open(File.ReadAllBytes(path));
                    failures.AddRange(reopened.ValidatePdfA(level).Violations.Select(violation => $"{Profile(level)} | {violation.Rule} | Broadside fail on a file it wrote | {file} | {violation.Message}"));
                }

                summary.Append(CultureInfo.InvariantCulture, $"{Profile(level)}: {files.Length} files, {written.Count} written as {level.ToString()["PdfA".Length..]}\n");
            }

            return (summary.ToString(), failures);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>
    /// Saves a corpus file as <paramref name="level"/> in lenient mode: the file's bytes when the save identifies the level, or
    /// <see langword="null"/> when the document cannot conform (the save reported why) or cannot be opened or saved.
    /// </summary>
    private static byte[]? WriteAsPdfA(string file, PdfAConformance level)
    {
        try
        {
            using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));
            using var stream = new MemoryStream();
            document.Save(stream, new PdfSaveOptions().WithPdfAConformance(level));
            return document.Diagnostics.Any(diagnostic => diagnostic.Code == Diagnostics.SavingDiagnostics.PdfANotIdentified.Name) ? null : stream.ToArray();
        }
#pragma warning disable CA1031 // A corpus file that cannot be opened or saved is not one Broadside writes as PDF/A-1.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>
    /// Validates every corpus file with veraPDF and Broadside and lists, by profile, where their verdicts on a rule differ: the counts
    /// per profile (for the test output) and the disagreements (the snapshot).
    /// </summary>
    private static (string Summary, string Lines) Compare()
    {
        string[] files = [.. Corpus.WellFormedFileNames, .. Corpus.MalformedFileNames];
        var runs = new List<(string Profile, string Flavour, string File, Func<PdfDocument, Verdict> Validate)>();
        foreach (string file in files)
        {
            PdfAConformance? claimed = ClaimedPdfA(file);
            foreach (PdfAConformance level in PdfALevels.Concat(claimed is { } other && !PdfALevels.Contains(other) ? [other] : []))
            {
                runs.Add((Profile(level), Flavour(level), file, document => PdfA(document, level)));
            }

            runs.Add(("PDF/UA-1", "ua1", file, document => PdfUA(document, 1)));
            runs.Add(("PDF/UA-2", "ua2", file, document => PdfUA(document, 2)));
        }

        var lines = new List<string>();
        var summary = new StringBuilder();
        foreach (IGrouping<(string Profile, string Flavour), (string Profile, string Flavour, string File, Func<PdfDocument, Verdict> Validate)> profile in runs
            .GroupBy(run => (run.Profile, run.Flavour)).OrderBy(group => group.Key.Profile, StringComparer.Ordinal))
        {
            IReadOnlyDictionary<string, IReadOnlySet<string>?> veraPdf = VeraPdf.FailedRuleIdsByFile([.. profile.Select(run => Path.GetFullPath(Corpus.Path(run.File)))], profile.Key.Flavour);
            int validated = 0, compared = 0, disagreements = 0;
            foreach ((string name, _, string file, Func<PdfDocument, Verdict> validate) in profile)
            {
                if (!veraPdf.TryGetValue(Path.GetFullPath(Corpus.Path(file)), out IReadOnlySet<string>? failed) || failed is null)
                {
                    lines.Add($"{name} | veraPDF could not validate | {file}");
                    continue;
                }

                Verdict ours;
                try
                {
                    using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));
                    ours = validate(document);
                }
#pragma warning disable CA1031 // Validation never throws for a non-conforming file: any exception is the finding.
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    lines.Add($"{name} | Broadside threw {exception.GetType().Name} | {file}");
                    continue;
                }

                validated++;
                foreach (string rule in failed.Where(ours.Checks).Union(ours.Reported, StringComparer.Ordinal).Order(StringComparer.Ordinal))
                {
                    compared++;
                    bool veraPdfFails = failed.Contains(rule);
                    if (veraPdfFails != ours.Reported.Contains(rule))
                    {
                        disagreements++;
                        lines.Add($"{name} | {rule} | {(veraPdfFails ? "veraPDF fail, Broadside pass" : "veraPDF pass, Broadside fail")} | {file} | {Triage(name, rule, file)}");
                    }
                }
            }

            summary.Append(CultureInfo.InvariantCulture, $"{profile.Key.Profile}: {profile.Count()} files, {validated} validated by both, {compared} failed rules compared, {disagreements} disagree\n");
        }

        return (summary.ToString(), string.Join('\n', lines.Order(StringComparer.Ordinal)) + "\n");
    }

    /// <summary>
    /// The issue a disagreement is triaged under: the font rules (#822), the other PDF/A rules (#823), the other PDF/UA rules (#821);
    /// or, where Broadside's verdict stands, the reason: a font rule disagreement #822 found justified (<see cref="JustifiedFontDisagreements"/>),
    /// a PDF/A disagreement #823 found justified (<see cref="Justified"/>). A disagreement the snapshot does not hold fails the test
    /// whatever its issue; it is triaged when the snapshot is updated. A PDF/UA disagreement found to be veraPDF's, not Broadside's,
    /// carries its reason instead (<see cref="VeraPdfReadsDifferently"/>).
    /// </summary>
    private static string Triage(string profile, string rule, string file)
    {
        if (VeraPdfReadsDifferently.TryGetValue(file, out (string Profile, string Reason)[]? reasons)
            && reasons.FirstOrDefault(reason => profile.StartsWith(reason.Profile, StringComparison.Ordinal) && !IsFontRule(rule)) is { Reason: { } justified })
        {
            return justified;
        }

        if (IsFontRule(rule))
        {
            return Array.Find(JustifiedFontDisagreements, entry => entry.File == file && entry.Rules.Contains(rule)) is { Reason: { } reason }
                ? $"justified (#822): {reason}"
                : "#822";
        }

        if (profile.StartsWith("PDF/A", StringComparison.Ordinal) && Justified.TryGetValue((rule, file), out string? pdfAReason))
        {
            return pdfAReason;
        }

        return profile.StartsWith("PDF/A", StringComparison.Ordinal) ? "#823" : "#821";
    }

    private static bool IsFontRule(string rule) => rule.StartsWith("6.2.11.", StringComparison.Ordinal) || rule.StartsWith("6.2.10.", StringComparison.Ordinal)
        || rule.StartsWith("7.21.", StringComparison.Ordinal) || rule.StartsWith("8.4.5.", StringComparison.Ordinal);

    /// <summary>
    /// The PDF/A disagreements triaged by issue #823 where Broadside's verdict stands, each with its reason: the rule, the file, and
    /// why. Any other PDF/A disagreement outside the font rules is a bug of the checker, under #823.
    /// </summary>
    private static readonly Dictionary<(string Rule, string File), string> Justified = new()
    {
        [("6.2.2-1", "encrypted-aes-gcm.pdf")] = "justified: veraPDF does not decrypt AES-GCM (ISO/TS 32003) and reads the ciphertext as operators",
        [("6.2.2-1", "inline-image-ei-in-data.pdf")] = "justified: veraPDF ends the unfiltered inline image at the first EI in its data; its length is W x H x BPC / 8 (ISO 32000-2 8.9.7)",
        [("6.2.4.3-2", "pattern-tiling-uncolored.pdf")] = "justified: an uncoloured pattern's colour is in its underlying DeviceRGB space (ISO 32000-2 8.7.3.3), which veraPDF does not check",
        [("6.2.4.3-4", "encrypted-aes-gcm.pdf")] = "justified: the text paints in the initial DeviceGray; veraPDF does not decrypt AES-GCM (ISO/TS 32003) and sees no text",
        [("6.2.4.3-4", "runlength-stream.pdf")] = "justified: the text paints in the initial DeviceGray; veraPDF does not decode this RunLengthDecode content (nor reports its Helvetica, 6.2.11.4.1-1)",
        [("6.3.3-4", "annotations-appearance.pdf")] = "justified: annotation 12, a Square, has a normal appearance dictionary; veraPDF tests N only when AP holds N alone (its test AP != \"N\"), and this AP has D too",
        [("6.2.4.3-4", "text-type3.pdf")] = "justified (conservative): Broadside checks every form XObject of a resource dictionary, painted or not; form 16 paints 0 g and is never painted",
        [("6.2.9-1", "extgstate-params.pdf")] = "justified: BM [/BroadsideUnknown /Screen] names a blend mode ISO 32000-2 does not define; veraPDF's PDF/A-4 model skips the names of a BM array (its PDF/A-2 model fails them, 6.2.10-1)",
        [("6.6.2.1-4", "encrypted-crypt-filters.pdf")] = "justified: EncryptMetadata false leaves the XMP in plain text (ISO 32000-2 7.6.4.3); veraPDF decrypts it anyway",
        [("6.7.2.1-4", "encrypted-crypt-filters.pdf")] = "justified: EncryptMetadata false leaves the XMP in plain text (ISO 32000-2 7.6.4.3); veraPDF decrypts it anyway",
    };

    /// <summary>Broadside's verdict on one file: the veraPDF rules it reports, and whether it checks a rule veraPDF fails.</summary>
    private sealed record Verdict(IReadOnlySet<string> Reported, Func<string, bool> Checks);

    private static Verdict PdfA(PdfDocument document, PdfAConformance level)
    {
        PdfAValidation validation = document.ValidatePdfA(level);
        IReadOnlyList<string> notChecked = validation.RulesNotChecked;
        bool Checks(string rule) => !notChecked.Any(other => Covers(other, rule));

        // A rule Broadside reports beyond veraPDF's profile ("ISO 32000-2 7.5.5-1") has no veraPDF verdict to compare with.
        return new Verdict(
            validation.Violations.Select(violation => violation.Rule).Where(rule => !rule.Contains(' ', StringComparison.Ordinal) && Checks(rule)).ToHashSet(StringComparer.Ordinal),
            Checks);
    }

    private static Verdict PdfUA(PdfDocument document, int part)
    {
        PdfUAValidation validation = document.ValidatePdfUA(part == 2 ? PdfUAConformance.PdfUA2 : PdfUAConformance.PdfUA1);
        IReadOnlySet<string> checkedRules = PdfUAChecker.RulesReported(part);
        return new Verdict(
            validation.Violations.Select(violation => violation.Rule).Where(checkedRules.Contains).ToHashSet(StringComparer.Ordinal),
            checkedRules.Contains);
    }

    /// <summary>
    /// Whether an entry of <see cref="PdfConformanceValidation{TViolation}.RulesNotChecked"/> (a rule, <c>6.2.5-5</c>, or a clause,
    /// <c>6.2.11.2</c>, for every rule under it) covers <paramref name="rule"/>.
    /// </summary>
    private static bool Covers(string notChecked, string rule)
    {
        string clause = rule[..rule.LastIndexOf('-')];
        return notChecked == rule || notChecked == clause || clause.StartsWith(notChecked + ".", StringComparison.Ordinal);
    }

    /// <summary>The PDF/A level the file claims, when Broadside can check it.</summary>
    private static PdfAConformance? ClaimedPdfA(string file)
    {
        try
        {
            using PdfDocument document = PdfDocument.Open(Corpus.Bytes(file));
            return document.ValidatePdfA().Conformance;
        }
#pragma warning disable CA1031 // A file that cannot be opened claims nothing; the comparison reports what Broadside throws on it.
        catch (Exception)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    /// <summary>The veraPDF profile's name: <c>PDF/A-2B</c>, <c>PDF/A-4F</c>, ...</summary>
    private static string Profile(PdfAConformance level) => $"PDF/A-{level.ToString()["PdfA".Length..].ToUpperInvariant()}";

    /// <summary>The veraPDF flavour of a level: <c>2b</c>, <c>4</c>, <c>4f</c>, ...</summary>
    private static string Flavour(PdfAConformance level) => level switch
    {
        PdfAConformance.PdfA1a => "1a",
        PdfAConformance.PdfA1b => "1b",
        PdfAConformance.PdfA2a => "2a",
        PdfAConformance.PdfA2b => "2b",
        PdfAConformance.PdfA2u => "2u",
        PdfAConformance.PdfA3a => "3a",
        PdfAConformance.PdfA3b => "3b",
        PdfAConformance.PdfA3u => "3u",
        PdfAConformance.PdfA4 => "4",
        PdfAConformance.PdfA4e => "4e",
        PdfAConformance.PdfA4f => "4f",
        _ => throw new ArgumentOutOfRangeException(nameof(level), level, "Not a PDF/A level."),
    };
}
