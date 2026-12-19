using System.Text;

namespace Broadside.Html.Tests.Conformance;

/// <summary>
/// The cases of a vendored conformance suite that the HTML print subset is known to fail, each with the reason, read from a text file
/// next to the data: one <c>id&#9;reason</c> line per case, <c>#</c> comments. <see cref="Check"/> fails a run when a case outside the
/// list fails (a regression) and when a listed case passes or no longer exists (the list went stale and must shrink), so the list stays
/// exactly the set of failures. Set <c>BROADSIDE_RECORD_EXPECTED_FAILURES=1</c> to rewrite the list from a run instead: listed cases
/// keep their reasons, new ones get the reason the suite's classifier gives, how each case failed goes to a <c>.received.txt</c> file
/// beside the list, and the diff is reviewed before it is committed.
/// </summary>
internal sealed class ExpectedFailures
{
    private readonly string _path;
    private readonly string _header;
    private readonly IReadOnlyDictionary<string, string> _reasons;
    private readonly Dictionary<string, string> _entries;

    private ExpectedFailures(string path, string header, IReadOnlyDictionary<string, string> reasons, Dictionary<string, string> entries)
    {
        _path = path;
        _header = header;
        _reasons = reasons;
        _entries = entries;
    }

    /// <summary>Gets the root of the vendored suites, <c>tests/Broadside.Html.Tests/Conformance</c>.</summary>
    public static string Root { get; } = SourceDirectory();

    private static string SourceDirectory([System.Runtime.CompilerServices.CallerFilePath] string path = "") => Path.GetDirectoryName(path)!;

    /// <summary>Gets the listed cases and their reasons.</summary>
    public IReadOnlyDictionary<string, string> Entries => _entries;

    /// <summary>Loads the list at <paramref name="fileName"/> under <see cref="Root"/>.</summary>
    /// <param name="fileName">The list's file name.</param>
    /// <param name="header">The comment written at the top of the list when it is recorded.</param>
    /// <param name="reasons">The reason codes the list may use, each with its explanation.</param>
    public static ExpectedFailures Load(string fileName, string header, IReadOnlyDictionary<string, string> reasons)
    {
        string path = Path.Combine(Root, fileName);
        var entries = new Dictionary<string, string>(StringComparer.Ordinal);
        if (File.Exists(path))
        {
            foreach (string line in File.ReadAllLines(path))
            {
                if (line.Length == 0 || line[0] == '#')
                {
                    continue;
                }

                int tab = line.IndexOf('\t', StringComparison.Ordinal);
                Assert.True(tab > 0, $"{fileName}: '{line}' is not 'id<TAB>reason'.");
                string reason = line[(tab + 1)..];
                Assert.True(reasons.ContainsKey(reason), $"{fileName}: '{line}' names the unknown reason '{reason}'.");
                Assert.True(entries.TryAdd(line[..tab], reason), $"{fileName}: '{line[..tab]}' is listed twice.");
            }
        }

        return new ExpectedFailures(path, header, reasons, entries);
    }

    /// <summary>Checks a run against the list, or records the list from it.</summary>
    /// <param name="cases">Every case the run covered.</param>
    /// <param name="failures">Each failing case with a description of how it failed.</param>
    /// <param name="classify">The reason code for a failing case that is not listed yet; used only when recording.</param>
    /// <returns>The number of cases that passed and the number that failed as expected.</returns>
    public (int Passed, int ExpectedFailures) Check(IReadOnlyCollection<string> cases, IReadOnlyDictionary<string, string> failures, Func<string, string> classify)
    {
        if (Environment.GetEnvironmentVariable("BROADSIDE_RECORD_EXPECTED_FAILURES") == "1")
        {
            Record(failures, classify);
            return (cases.Count - failures.Count, failures.Count);
        }

        var known = new HashSet<string>(cases, StringComparer.Ordinal);
        string[] regressions = [.. failures.Keys.Where(id => !_entries.ContainsKey(id)).Order(StringComparer.Ordinal)];
        string[] nowPassing = [.. _entries.Keys.Where(id => known.Contains(id) && !failures.ContainsKey(id)).Order(StringComparer.Ordinal)];
        string[] missing = [.. _entries.Keys.Where(id => !known.Contains(id)).Order(StringComparer.Ordinal)];
        if (regressions.Length > 0 || nowPassing.Length > 0 || missing.Length > 0)
        {
            var message = new StringBuilder();
            message.Append(Path.GetFileName(_path)).Append(" no longer matches the run. ");
            message.Append("Fix a regression; remove a case that now passes from the list; or, after review, rerun with BROADSIDE_RECORD_EXPECTED_FAILURES=1.\n");
            Describe(message, "Failing but not listed", regressions, id => failures[id]);
            Describe(message, "Listed but passing", nowPassing, id => _entries[id]);
            Describe(message, "Listed but not in the suite", missing, id => _entries[id]);
            Assert.Fail(message.ToString());
        }

        return (cases.Count - failures.Count, failures.Count);
    }

    private static void Describe(StringBuilder message, string title, string[] ids, Func<string, string> detail)
    {
        if (ids.Length == 0)
        {
            return;
        }

        message.Append('\n').Append(title).Append(" (").Append(ids.Length).Append("):\n");
        foreach (string id in ids.Take(40))
        {
            message.Append("  ").Append(id).Append(": ").Append(detail(id)).Append('\n');
        }

        if (ids.Length > 40)
        {
            message.Append("  ... and ").Append(ids.Length - 40).Append(" more\n");
        }
    }

    private void Record(IReadOnlyDictionary<string, string> failures, Func<string, string> classify)
    {
        var text = new StringBuilder();
        foreach (string line in _header.ReplaceLineEndings("\n").Split('\n'))
        {
            text.Append("# ").Append(line).Append('\n');
        }

        text.Append("#\n# Reasons:\n");
        foreach ((string code, string explanation) in _reasons.OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            text.Append("#   ").Append(code).Append(": ").Append(explanation).Append('\n');
        }

        text.Append('\n');
        foreach (string id in failures.Keys.Order(StringComparer.Ordinal))
        {
            string reason = _entries.TryGetValue(id, out string? listed) ? listed : classify(id);
            text.Append(id).Append('\t').Append(reason).Append('\n');
        }

        File.WriteAllText(_path, text.ToString());

        // How each case failed, for the review; *.received.* files are ignored by git.
        File.WriteAllLines(
            Path.ChangeExtension(_path, ".received.txt"),
            failures.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => f.Key + "\t" + (_entries.TryGetValue(f.Key, out string? r) ? r : classify(f.Key)) + "\t" + f.Value));
    }
}
