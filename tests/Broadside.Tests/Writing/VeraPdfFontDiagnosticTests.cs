using System.Text;
using Broadside.TestSupport;

namespace Broadside.Tests.Writing;

/// <summary>Temporary: prints veraPDF's failed font checks with their messages and contexts (issue #822).</summary>
[Trait("Category", "VeraPdf")]
public sealed class VeraPdfFontDiagnosticTests
{
    private static readonly string[] Files =
    [
        "acroform-fields.pdf", "acroform-filling.pdf", "acroform-xfa.pdf", "encrypted-aes-gcm.pdf", "form-xobject-nested.pdf",
        "runlength-stream.pdf", "text-cff-embedded.pdf", "text-cid-embedded-cmap.pdf", "text-cid-identity-h.pdf", "text-cid-identity-v.pdf",
        "text-cidcff-predefined-cmap.pdf", "text-glyph-names.pdf", "text-standard14-macroman.pdf", "text-standard14-symbol-differences.pdf",
        "text-standard14-symbol.pdf", "text-standard14-zapfdingbats.pdf", "text-tounicode-bf.pdf", "text-truetype-composite.pdf",
        "text-truetype-loca-long.pdf", "text-truetype-macroman.pdf", "text-truetype-symbolic.pdf", "text-type1-hex-eexec.pdf",
        "text-type1-pfb.pdf", "text-type1-symbolic-noencoding.pdf", "text-type3-recursive.pdf",
    ];

    [Fact]
    public void Print_the_font_checks()
    {
        var text = new StringBuilder();
        foreach (string flavour in new[] { "2b", "ua1" })
        {
            IReadOnlyDictionary<string, IReadOnlyList<string>> results = VeraPdf.FailedRulesByFile([.. Files.Select(file => Path.GetFullPath(Corpus.Path(file)))], flavour);
            foreach ((string path, IReadOnlyList<string> rules) in results.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                foreach (string rule in rules.Where(rule => rule.StartsWith("6.2.11.", StringComparison.Ordinal) || rule.StartsWith("7.21.", StringComparison.Ordinal)))
                {
                    text.Append("DIAG ").Append(flavour).Append(' ').Append(Path.GetFileName(path)).Append(" :: ").AppendLine(rule);
                }
            }
        }

        Assert.Fail(text.ToString());
    }
}
