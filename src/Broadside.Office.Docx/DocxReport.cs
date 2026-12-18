using Broadside.Diagnostics;

namespace Broadside.Office;

/// <summary>
/// The diagnostics one conversion collects while reading, reported on the output document once it exists. A code given a key is
/// recorded once per key, so a property used a thousand times is reported once.
/// </summary>
/// <remarks>ISO/IEC 29500-1 §17; the codes are <see cref="DocxDiagnostics"/>.</remarks>
internal sealed class DocxReport
{
    private readonly List<Diagnostic> _diagnostics = [];
    private readonly HashSet<string> _keys = new(StringComparer.Ordinal);

    /// <summary>Gets the diagnostics in the order they were found.</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>Records <paramref name="code"/> with <paramref name="message"/>, unless <paramref name="onceKey"/> was recorded before.</summary>
    public void Add(DiagnosticCode code, string message, string? onceKey = null)
    {
        if (onceKey is not null && !_keys.Add(string.Concat(code.Name, "|", onceKey)))
        {
            return;
        }

        _diagnostics.Add(new Diagnostic(code.Name, code.DefaultSeverity, message));
    }

    /// <summary>
    /// The diagnostics merged to one per code, in the order each code was first found: a document keeps one diagnostic of a code that
    /// has no offset, so every case of a code is listed in its message (at most <see cref="MaxCasesPerCode"/>, then a count).
    /// </summary>
    public IEnumerable<Diagnostic> Merged()
    {
        var order = new List<string>();
        var byCode = new Dictionary<string, List<Diagnostic>>(StringComparer.Ordinal);
        foreach (Diagnostic diagnostic in _diagnostics)
        {
            if (!byCode.TryGetValue(diagnostic.Code, out List<Diagnostic>? cases))
            {
                byCode[diagnostic.Code] = cases = [];
                order.Add(diagnostic.Code);
            }

            cases.Add(diagnostic);
        }

        foreach (string code in order)
        {
            List<Diagnostic> cases = byCode[code];
            if (cases.Count == 1)
            {
                yield return cases[0];
                continue;
            }

            string message = string.Join(' ', cases.Take(MaxCasesPerCode).Select(static d => d.Message));
            if (cases.Count > MaxCasesPerCode)
            {
                message += $" ({cases.Count - MaxCasesPerCode} more of this kind.)";
            }

            yield return new Diagnostic(code, cases.Max(static d => d.Severity), message);
        }
    }

    /// <summary>The most cases one merged diagnostic lists.</summary>
    internal const int MaxCasesPerCode = 20;

    /// <summary>Records an ignored formatting property once per conversion.</summary>
    public void Ignored(string property) =>
        Add(DocxDiagnostics.DocxFormattingIgnored, $"The formatting property {property} is not supported and is ignored.", property);
}
