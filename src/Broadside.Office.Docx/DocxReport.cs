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

    /// <summary>Records an ignored formatting property once per conversion.</summary>
    public void Ignored(string property) =>
        Add(DocxDiagnostics.DocxFormattingIgnored, $"The formatting property {property} is not supported and is ignored.", property);
}
