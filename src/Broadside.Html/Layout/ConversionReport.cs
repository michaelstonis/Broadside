using Broadside.Diagnostics;

namespace Broadside.Html.Layout;

/// <summary>
/// Collects what a conversion could not do, by diagnostic code, and reports each code once at the end with every subject it applied
/// to, so a template with a hundred unsupported declarations yields one readable diagnostic per kind rather than a hundred.
/// </summary>
internal sealed class ConversionReport
{
    /// <summary>The most subjects a message lists; the rest are counted.</summary>
    private const int MaxListed = 20;

    private static readonly DiagnosticCode[] Order =
    [
        LayoutDiagnostics.EpubInputLimitExceeded, LayoutDiagnostics.EpubPackageRepaired, LayoutDiagnostics.EpubFixedLayoutUnsupported,
        LayoutDiagnostics.EpubScriptedContentIgnored, LayoutDiagnostics.HtmlInputLimitExceeded, LayoutDiagnostics.HtmlResourceNotLoaded, LayoutDiagnostics.HtmlLayoutFallback,
        LayoutDiagnostics.HtmlElementIgnored, LayoutDiagnostics.HtmlCssRuleUnsupported, LayoutDiagnostics.HtmlCssPropertyUnsupported,
    ];

    /// <summary>The most diagnostics of other components (the web font decoder) a conversion passes on.</summary>
    private const int MaxForwarded = 100;

    private readonly Dictionary<DiagnosticCode, SortedSet<string>> _subjects = [];
    private readonly List<Diagnostic> _forwarded = [];

    /// <summary>Records <paramref name="subject"/> under <paramref name="code"/>.</summary>
    public void Add(DiagnosticCode code, string subject)
    {
        if (!_subjects.TryGetValue(code, out SortedSet<string>? set))
        {
            _subjects[code] = set = new SortedSet<string>(StringComparer.Ordinal);
        }

        // A hostile page could name endless distinct properties; past a bound only the count matters.
        if (set.Count < 1000)
        {
            _ = set.Add(subject.Length > 80 ? subject[..80] + "..." : subject);
        }
    }

    /// <summary>Passes on a diagnostic another component reported, such as a repair the web font decoder made, as it is.</summary>
    public void Forward(Diagnostic diagnostic)
    {
        if (_forwarded.Count < MaxForwarded)
        {
            _forwarded.Add(diagnostic);
        }
    }

    /// <summary>Gets the diagnostics passed on through <see cref="Forward"/>, for tests.</summary>
    public IReadOnlyList<Diagnostic> Forwarded => _forwarded;

    /// <summary>Gets the subjects recorded under <paramref name="code"/>, for tests.</summary>
    public IReadOnlyCollection<string> SubjectsOf(DiagnosticCode code) => _subjects.TryGetValue(code, out SortedSet<string>? set) ? set : [];

    /// <summary>Reports one diagnostic per code on <paramref name="document"/>.</summary>
    public void Flush(PdfDocument document)
    {
        foreach (Diagnostic diagnostic in _forwarded)
        {
            document.ReportDiagnostic(diagnostic);
        }

        _forwarded.Clear();
        foreach (DiagnosticCode code in Order)
        {
            if (!_subjects.Remove(code, out SortedSet<string>? set))
            {
                continue;
            }

            string listed = string.Join(", ", set.Take(MaxListed));
            string more = set.Count > MaxListed ? $" and {set.Count - MaxListed} more" : string.Empty;
            document.ReportDiagnostic(new Diagnostic(code.Name, code.DefaultSeverity, Message(code) + listed + more + "."));
        }
    }

    private static string Message(DiagnosticCode code) => code.Name switch
    {
        nameof(LayoutDiagnostics.HtmlCssPropertyUnsupported) => "CSS properties outside the supported subset were ignored: ",
        nameof(LayoutDiagnostics.HtmlCssRuleUnsupported) => "CSS rules using unsupported features were dropped: ",
        nameof(LayoutDiagnostics.HtmlElementIgnored) => "HTML elements with no print rendering in the subset were left out: ",
        nameof(LayoutDiagnostics.HtmlLayoutFallback) => "Layout fell back to a simpler arrangement for: ",
        nameof(LayoutDiagnostics.HtmlResourceNotLoaded) => "Resources were not loaded (no resolver, refused, or unreadable): ",
        nameof(LayoutDiagnostics.EpubPackageRepaired) => "The EPUB container or package document was repaired: ",
        nameof(LayoutDiagnostics.EpubFixedLayoutUnsupported) => "Fixed-layout content documents were laid out as reflowable content: ",
        nameof(LayoutDiagnostics.EpubScriptedContentIgnored) => "Scripted content documents were converted without running their scripts: ",
        nameof(LayoutDiagnostics.EpubInputLimitExceeded) => "EPUB container limits were reached, and what is past them was not read: ",
        _ => "Input limits were reached, and content past them was left out: ",
    };
}
