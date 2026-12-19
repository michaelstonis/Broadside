using System.Text;
using System.Text.RegularExpressions;
using Broadside.Html.Dom;
using Broadside.Html.Parsing;

namespace Broadside.Html.Tests.Conformance;

/// <summary>
/// The html5lib tree-construction tests (HTML Standard §13.2.6), now maintained in web-platform-tests and vendored under
/// <c>Conformance/wpt/html/syntax/parsing/resources</c>: every case parses its input as a document, with scripting off, and compares the
/// tree. The tree builder keeps no comments, processing instructions or DOCTYPE (ADR 0016: they print nothing), so those nodes are
/// removed from the expected tree and the text nodes they separated are joined before the comparison; everything else is compared as
/// the test writes it. The parse errors are not compared. The cases the subset fails are listed with their reasons in
/// <c>html5lib-tree-construction.expected-failures.txt</c>.
/// </summary>
public sealed partial class Html5libTreeConstructionTests
{
    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        ["fragment"] = "a #document-fragment case parses in the context of an element (innerHTML); the converter parses whole documents only",
        ["scripting-on"] = "a #script-on case expects scripting enabled; the converter never runs script, so noscript content is parsed as markup",
        ["foreign-content"] = "foreign content (SVG, MathML) is not implemented: no namespaces, attribute adjustments, integration points or CDATA sections",
        ["frames"] = "frameset and frame are dropped (frames are outside the print subset)",
        ["template"] = "template and its contents are dropped (scripting is off and a template prints nothing)",
        ["script"] = "the contents of script are dropped (no script is ever run)",
        ["adoption-agency"] = "the adoption agency algorithm and the reconstruction of active formatting elements are not implemented: a misnested formatting end tag closes the elements opened inside it",
        ["forms"] = "the insertion modes of select, option and form controls and the form element pointer are simplified",
        ["tables"] = "the table insertion modes are simplified: foster parenting, the in-table text, in-caption, in-column-group and in-select-in-table modes",
        ["preprocessing"] = "input stream preprocessing (HTML Standard §13.2.3.5) is not done: CR is not normalized and U+0000 is dropped from text rather than handled per insertion mode",
        ["references"] = "a named reference written without its semicolon is decoded only for nbsp, amp, lt, gt, quot, copy and reg (see the tokenizer list)",
        ["pre-newline"] = "a line feed right after the start tag of pre, listing or textarea is kept; the standard drops it",
        ["ruby"] = "rb, rt, rtc and rp do not close each other as the in-body rules for ruby say",
        ["noscript-in-head"] = "the in-head-noscript insertion mode is not implemented: noscript in head holds whatever follows it",
        ["quirks"] = "quirks mode is not determined from the DOCTYPE: a table start tag always closes an open p, as in no-quirks mode",
        ["markup"] = "the tokenizer reads malformed markup differently (see the tokenizer list), which changes the tree",
        ["document-structure"] = "the initial, before-html, before-head, in-head, after-head, after-body and after-after-body modes are simplified: misplaced html, head and body tags, text and elements after the body, and head content after the head",
        ["body-misnesting"] = "other in-body repairs are simplified: a </p> with no open p inserts no empty p, a list item closes an li across search, and basefont and bgsound are containers rather than void elements",
    };

    private static readonly HashSet<string> Headers = new(StringComparer.Ordinal)
    {
        "#data", "#errors", "#new-errors", "#document-fragment", "#script-off", "#script-on", "#document",
    };

    private static readonly string Directory = Path.Combine(ExpectedFailures.Root, "wpt", "html", "syntax", "parsing", "resources");

    [Fact]
    public void The_html5lib_tree_construction_suite_passes_except_for_the_listed_cases()
    {
        var cases = new List<string>();
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var tests = new Dictionary<string, DatTest>(StringComparer.Ordinal);
        foreach (string file in System.IO.Directory.GetFiles(Directory, "*.dat").Order(StringComparer.Ordinal))
        {
            int index = 0;
            foreach (DatTest test in ReadDat(File.ReadAllText(file)))
            {
                string id = $"{Path.GetFileName(file)}#{index++}";
                cases.Add(id);
                tests[id] = test;
                string expected = Canonical(test.Document);
                string actual = test.Fragment is not null ? "(fragment parsing is not offered)"
                    : test.ScriptingOn ? "(scripting is never on)"
                    : Serialize(HtmlTreeBuilder.Parse(test.Data, HtmlParseLimits.Default).Root);
                if (actual != expected)
                {
                    failures[id] = $"{Show(test.Data)}\n    gave:     {actual.Replace("\n", "\n              ", StringComparison.Ordinal)}\n    expected: {expected.Replace("\n", "\n              ", StringComparison.Ordinal)}";
                }
            }
        }

        ExpectedFailures list = ExpectedFailures.Load(
            "html5lib-tree-construction.expected-failures.txt",
            "Cases of the html5lib tree-construction tests (wpt/html/syntax/parsing/resources/*.dat) that the HTML print subset fails, with the reason.\nChecked by Html5libTreeConstructionTests: a case that fails and is not listed, or is listed and passes, fails the test.",
            Reasons);
        (int passed, int expectedFailures) = list.Check(cases, failures, id => Classify(tests[id]));
        TestContext.Current.SendDiagnosticMessage($"html5lib tree construction: {cases.Count} cases, {passed} passed, {expectedFailures} expected failures");
    }

    /// <summary>The reason a case fails, judged from what it exercises; used only to record new entries, which are then reviewed.</summary>
    private static string Classify(DatTest test)
    {
        string data = test.Data;
        if (test.Fragment is not null)
        {
            return "fragment";
        }

        if (test.ScriptingOn)
        {
            return "scripting-on";
        }

        if (ForeignContent().IsMatch(data) || test.Document.Contains(" svg ", StringComparison.Ordinal) || test.Document.Contains("<math ", StringComparison.Ordinal))
        {
            return "foreign-content";
        }

        if (Frames().IsMatch(data))
        {
            return "frames";
        }

        if (data.Contains("<template", StringComparison.OrdinalIgnoreCase))
        {
            return "template";
        }

        if (data.Contains("<script", StringComparison.OrdinalIgnoreCase))
        {
            return "script";
        }

        if (data.Contains('\r', StringComparison.Ordinal) || data.Contains('\0', StringComparison.Ordinal))
        {
            return "preprocessing";
        }

        if (PreNewline().IsMatch(data))
        {
            return "pre-newline";
        }

        if (Ruby().IsMatch(data))
        {
            return "ruby";
        }

        if (HeadNoscript().IsMatch(data))
        {
            return "noscript-in-head";
        }

        if (Quirks().IsMatch(data) && !data.StartsWith("<!DOCTYPE html>", StringComparison.OrdinalIgnoreCase))
        {
            return "quirks";
        }

        if (FormattingEndTag().IsMatch(data))
        {
            return "adoption-agency";
        }

        if (Forms().IsMatch(data))
        {
            return "forms";
        }

        if (Tables().IsMatch(data))
        {
            return "tables";
        }

        if (data.Contains('&', StringComparison.Ordinal))
        {
            return "references";
        }

        return DocumentStructure().IsMatch(data) ? "document-structure" : "body-misnesting";
    }

    [GeneratedRegex("<(pre|listing|textarea)[^>]*>(\n|&#x0a;|&#10;)", RegexOptions.IgnoreCase)]
    private static partial Regex PreNewline();

    [GeneratedRegex("<(ruby|rb|rt|rtc|rp)[\\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex Ruby();

    [GeneratedRegex("<head>\\s*<noscript", RegexOptions.IgnoreCase)]
    private static partial Regex HeadNoscript();

    [GeneratedRegex("<p>\\s*<table", RegexOptions.IgnoreCase)]
    private static partial Regex Quirks();

    [GeneratedRegex("<(svg|math)", RegexOptions.IgnoreCase)]
    private static partial Regex ForeignContent();

    [GeneratedRegex("<(frameset|frame)[\\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex Frames();

    [GeneratedRegex("</(a|b|big|code|em|font|i|nobr|s|small|strike|strong|tt|u)[\\s/>]|<(a|nobr)[\\s/>][\\s\\S]*<\\2[\\s/>]|<(b|i|u|font|em|strong)[\\s/>][\\s\\S]*</?p[\\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex FormattingEndTag();

    [GeneratedRegex("<(select|option|optgroup|input|button|form|textarea|keygen|isindex|selectedcontent)[\\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex Forms();

    [GeneratedRegex("<(table|caption|colgroup|col|tbody|thead|tfoot|tr|td|th)[\\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex Tables();

    [GeneratedRegex("<(html|head|body)[\\s/>]|</(html|head|body)[\\s/>]|^\\s*<!doctype|<(base|link|meta|title|style|noscript)[\\s/>]", RegexOptions.IgnoreCase)]
    private static partial Regex DocumentStructure();

    private sealed record DatTest(string Data, string Document, string? Fragment, bool ScriptingOn);

    /// <summary>Splits a <c>.dat</c> file into its cases (the format of html5lib-tests' tree-construction README).</summary>
    private static List<DatTest> ReadDat(string text)
    {
        var tests = new List<DatTest>();
        Dictionary<string, List<string>>? sections = null;
        string section = string.Empty;
        foreach (string line in text.Split('\n'))
        {
            if (line == "#data")
            {
                Add(tests, sections);
                sections = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            }

            if (sections is null)
            {
                continue;
            }

            if (Headers.Contains(line))
            {
                section = line;
                sections[section] = [];
                continue;
            }

            sections[section].Add(line);
        }

        Add(tests, sections);
        return tests;

        static void Add(List<DatTest> tests, Dictionary<string, List<string>>? sections)
        {
            if (sections is null)
            {
                return;
            }

            List<string> document = sections["#document"];
            while (document.Count > 0 && document[^1].Length == 0)
            {
                document.RemoveAt(document.Count - 1);
            }

            tests.Add(new DatTest(
                string.Join("\n", sections["#data"]),
                string.Join("\n", document),
                sections.TryGetValue("#document-fragment", out List<string>? fragment) ? fragment[0] : null,
                sections.ContainsKey("#script-on")));
        }
    }

    /// <summary>A node of the canonical tree: an element (with its attributes and children) or a text node.</summary>
    private sealed class Node(string label)
    {
        public string Label { get; set; } = label;

        public List<string> Attributes { get; } = [];

        public List<Node> Children { get; } = [];

        public bool IsText => Label.StartsWith('"');
    }

    /// <summary>The expected tree, without comments, processing instructions and the DOCTYPE, adjacent text joined, re-serialized.</summary>
    private static string Canonical(string document)
    {
        var items = new List<string>();
        foreach (string line in document.Split('\n'))
        {
            if (line.StartsWith("| ", StringComparison.Ordinal))
            {
                items.Add(line[2..]);
            }
            else
            {
                // A continuation of a text node or comment that holds a line break.
                items[^1] += "\n" + line;
            }
        }

        var root = new Node(string.Empty);
        var stack = new List<Node> { root };
        foreach (string item in items)
        {
            int spaces = item.Length - item.TrimStart(' ').Length;
            int depth = spaces / 2;
            string content = item[spaces..];
            Node parent = stack[Math.Min(depth, stack.Count - 1)];
            if (content.StartsWith("<!DOCTYPE", StringComparison.Ordinal) || content.StartsWith("<!--", StringComparison.Ordinal) || content.StartsWith("<?", StringComparison.Ordinal))
            {
                // Not kept by the tree builder; a placeholder keeps the depth of what follows right.
                stack.RemoveRange(depth + 1, stack.Count - depth - 1);
                stack.Add(new Node("dropped"));
                continue;
            }

            stack.RemoveRange(depth + 1, stack.Count - depth - 1);
            if (content.StartsWith('"') || content.StartsWith('<') || content == "content")
            {
                var node = new Node(content);
                parent.Children.Add(node);
                stack.Add(node);
            }
            else
            {
                // An attribute of the element at the depth above.
                stack[depth].Attributes.Add(content);
                stack.Add(new Node("attribute"));
            }
        }

        return Write(root);
    }

    /// <summary>The parsed tree in the same form as <see cref="Canonical"/>.</summary>
    private static string Serialize(HtmlElement html)
    {
        var root = new Node(string.Empty);
        root.Children.Add(ToNode(html));
        return Write(root);

        static Node ToNode(HtmlElement element)
        {
            var node = new Node("<" + element.Name + ">");
            foreach (HtmlAttribute attribute in element.Attributes)
            {
                node.Attributes.Add($"{attribute.Name}=\"{attribute.Value}\"");
            }

            for (HtmlNode? child = element.FirstChild; child is not null; child = child.NextSibling)
            {
                node.Children.Add(child switch
                {
                    HtmlElement e => ToNode(e),
                    HtmlText t => new Node('"' + t.Text + '"'),
                    _ => throw new InvalidOperationException(),
                });
            }

            return node;
        }
    }

    private static string Write(Node root)
    {
        var lines = new List<string>();
        foreach (Node child in Join(root.Children))
        {
            Write(child, 0, lines);
        }

        return string.Join("\n", lines);

        static void Write(Node node, int depth, List<string> lines)
        {
            string indent = new(' ', depth * 2);
            lines.Add(indent + node.Label);
            foreach (string attribute in node.Attributes.Order(StringComparer.Ordinal))
            {
                lines.Add(indent + "  " + attribute);
            }

            foreach (Node child in Join(node.Children))
            {
                Write(child, depth + 1, lines);
            }
        }

        static List<Node> Join(List<Node> children)
        {
            var joined = new List<Node>();
            foreach (Node child in children)
            {
                if (child.IsText && joined.Count > 0 && joined[^1].IsText)
                {
                    joined[^1] = new Node(joined[^1].Label[..^1] + child.Label[1..]);
                }
                else
                {
                    joined.Add(child);
                }
            }

            return joined;
        }
    }

    private static string Show(string data) => data.Length > 200 ? data[..200] + "..." : data;
}
