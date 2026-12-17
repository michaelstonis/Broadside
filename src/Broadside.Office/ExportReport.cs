using System.Globalization;
using System.Text;
using Broadside.Diagnostics;
using Broadside.Layout;

namespace Broadside.Office;

/// <summary>
/// The content one export could not carry over, counted by kind while it writes and reported once the package is complete (ADR 0021):
/// one diagnostic per kind, with its count and the first pages affected, on the document the tree was built from.
/// </summary>
/// <remarks>ISO 32000-2 §7.5 (ADR 0005: a repair is recorded, never swallowed). Not thread-safe: one instance per export.</remarks>
internal sealed class ExportReport
{
    private const int PagesListed = 5;
    private readonly SortedDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>Counts one occurrence of <paramref name="code"/>.</summary>
    /// <param name="code">One of the <see cref="OfficeDiagnostics"/> codes.</param>
    /// <param name="what">What was lost or changed, in the plural, for the message (such as <c>figures written as their alternate description</c>).</param>
    /// <param name="pageIndex">The page the content is on, from 0, or -1 when unknown.</param>
    /// <param name="count">How many occurrences to count.</param>
    public void Add(string code, string what, int pageIndex, int count = 1)
    {
        if (!_entries.TryGetValue(code, out Entry? entry))
        {
            entry = new Entry(what);
            _entries.Add(code, entry);
        }

        entry.Count += count;
        if (pageIndex >= 0 && entry.Pages.Count < PagesListed && !entry.Pages.Contains(pageIndex))
        {
            entry.Pages.Add(pageIndex);
        }
    }

    /// <summary>Gets the page of a node's first extent, or -1.</summary>
    public static int PageOf(LayoutNode node) => node.Extents.Count > 0 ? node.Extents[0].Page.PageIndex : -1;

    /// <summary>Reports each kind counted, in code order, on the document of the tree's first page; nothing when the tree has no pages.</summary>
    /// <exception cref="DiagnosticException">The document is in strict mode.</exception>
    public void Report(LayoutTree tree)
    {
        if (_entries.Count == 0 || tree.Pages.Count == 0)
        {
            return;
        }

        PdfDocument document = tree.Pages[0].Page.Document;
        foreach ((string code, Entry entry) in _entries)
        {
            var message = new StringBuilder();
            message.Append(CultureInfo.InvariantCulture, $"The Office export changed content: {entry.Count} {entry.What}");
            if (entry.Pages.Count > 0)
            {
                entry.Pages.Sort();
                message.Append(" (page");
                message.Append(entry.Pages.Count > 1 ? "s " : " ");
                message.AppendJoin(", ", entry.Pages.Select(static page => (page + 1).ToString(CultureInfo.InvariantCulture)));
                message.Append(')');
            }

            message.Append('.');
            document.ReportDiagnostic(new Diagnostic(code, DiagnosticSeverity.Warning, message.ToString()));
        }
    }

    private sealed class Entry(string what)
    {
        public string What { get; } = what;

        public int Count { get; set; }

        public List<int> Pages { get; } = [];
    }
}
