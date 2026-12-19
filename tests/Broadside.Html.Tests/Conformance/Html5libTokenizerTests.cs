using System.Globalization;
using System.Text;
using System.Text.Json;
using Broadside.Html.Parsing;

namespace Broadside.Html.Tests.Conformance;

/// <summary>
/// The html5lib tokenizer tests (HTML Standard §13.2.5), vendored under <c>Conformance/html5lib-tests/tokenizer</c>: every case runs
/// the tokenizer from its initial states and compares the tokens (the parse errors are not compared, because the subset reports none).
/// The cases the subset fails are listed with their reasons in <c>html5lib-tokenizer.expected-failures.txt</c>.
/// </summary>
public sealed class Html5libTokenizerTests
{
    private static readonly Dictionary<string, string> Reasons = new(StringComparer.Ordinal)
    {
        ["cdata"] = "the CDATA section state is reached only in foreign content (SVG, MathML), which the subset does not implement",
        ["doctype"] = "a DOCTYPE token keeps its text as one run: its name, public and system identifiers and force-quirks flag are not parsed, because the tree builder drops the DOCTYPE",
        ["newlines"] = "input stream preprocessing (HTML Standard §13.2.3.5) is not done: CR and CR LF are not normalized to LF",
        ["null"] = "U+0000 is passed through as it is written (not replaced by U+FFFD where the standard says so); the tree builder drops it from text",
        ["references"] = "a named reference written without its semicolon is decoded only for nbsp, amp, lt, gt, quot, copy and reg; the standard also decodes the other legacy names (&Ucirc, &not in &notit)",
        ["script-escapes"] = "the script data escape states (<!-- inside script) are not tracked: a script ends at the first </script",
        ["processing-instructions"] = "<?...> is read as a bogus comment, as the standard said before processing instructions were added to HTML; the tree keeps neither",
        ["markup-recovery"] = "error recovery in the tag, attribute, comment or markup declaration states differs from the standard on malformed markup",
    };

    private static readonly JsonSerializerOptions Relaxed = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly string Directory = Path.Combine(ExpectedFailures.Root, "html5lib-tests", "tokenizer");

    [Fact]
    public void The_html5lib_tokenizer_suite_passes_except_for_the_listed_cases()
    {
        var cases = new List<string>();
        var failures = new Dictionary<string, string>(StringComparer.Ordinal);
        var inputs = new Dictionary<string, (string Input, string State, JsonElement Output)>(StringComparer.Ordinal);
        foreach (string file in System.IO.Directory.GetFiles(Directory, "*.test").Order(StringComparer.Ordinal))
        {
            using JsonDocument json = JsonDocument.Parse(File.ReadAllBytes(file));
            if (!json.RootElement.TryGetProperty("tests", out JsonElement tests))
            {
                // xmlViolation.test holds only "xmlViolationTests", for XML-producing tokenizers.
                continue;
            }

            int index = 0;
            foreach (JsonElement test in tests.EnumerateArray())
            {
                bool escaped = test.TryGetProperty("doubleEscaped", out JsonElement d) && d.GetBoolean();
                string input = Unescape(test.GetProperty("input").GetString()!, escaped);
                string? lastStartTag = test.TryGetProperty("lastStartTag", out JsonElement last) ? last.GetString() : null;
                string[] states = test.TryGetProperty("initialStates", out JsonElement s) ? [.. s.EnumerateArray().Select(e => e.GetString()!)] : ["Data state"];
                string expected = Canonical(test.GetProperty("output"), escaped);
                foreach (string state in states)
                {
                    string id = $"{Path.GetFileName(file)}#{index}:{state.Replace(" state", string.Empty, StringComparison.Ordinal).Replace(' ', '-')}";
                    cases.Add(id);
                    inputs[id] = (input, state, test.GetProperty("output").Clone());
                    string actual = state == "CDATA section state" ? "(the subset has no CDATA section state)" : Tokenize(input, state, lastStartTag);
                    if (actual != expected)
                    {
                        failures[id] = $"{Show(input)} gave {Show(actual)}, expected {Show(expected)}";
                    }
                }

                index++;
            }
        }

        ExpectedFailures list = ExpectedFailures.Load(
            "html5lib-tokenizer.expected-failures.txt",
            "Cases of the html5lib tokenizer tests (html5lib-tests/tokenizer) that the HTML print subset fails, with the reason.\nChecked by Html5libTokenizerTests: a case that fails and is not listed, or is listed and passes, fails the test.",
            Reasons);
        (int passed, int expectedFailures) = list.Check(cases, failures, id => Classify(inputs[id].Input, inputs[id].State, inputs[id].Output));
        TestContext.Current.SendDiagnosticMessage($"html5lib tokenizer: {cases.Count} cases, {passed} passed, {expectedFailures} expected failures");
    }

    /// <summary>The reason a case fails, judged from what it exercises; used only to record new entries, which are then reviewed.</summary>
    private static string Classify(string input, string state, JsonElement output)
    {
        string tokens = output.GetRawText();
        if (state == "CDATA section state" || input.Contains("<![CDATA[", StringComparison.Ordinal))
        {
            return "cdata";
        }

        if (tokens.Contains("\"DOCTYPE\"", StringComparison.Ordinal))
        {
            return "doctype";
        }

        if (tokens.Contains("\"ProcessingInstruction\"", StringComparison.Ordinal) || input.StartsWith("<?", StringComparison.Ordinal))
        {
            return "processing-instructions";
        }

        if (input.Contains('\r', StringComparison.Ordinal))
        {
            return "newlines";
        }

        if (input.Contains('\0', StringComparison.Ordinal))
        {
            return "null";
        }

        if (state == "Script data state" && input.Contains("<!--", StringComparison.Ordinal))
        {
            return "script-escapes";
        }

        return input.Contains('&', StringComparison.Ordinal) ? "references" : "markup-recovery";
    }

    /// <summary>Runs the tokenizer and writes its tokens in the canonical form <see cref="Canonical"/> gives the expected output.</summary>
    private static string Tokenize(string input, string state, string? lastStartTag)
    {
        var tokenizer = new HtmlTokenizer(input, input.Length);
        tokenizer.StartIn(
            state switch
            {
                "PLAINTEXT state" => HtmlContentModel.PlainText,
                "RCDATA state" => HtmlContentModel.RcData,
                "RAWTEXT state" => HtmlContentModel.RawText,
                "Script data state" => HtmlContentModel.ScriptData,
                _ => HtmlContentModel.Data,
            },
            lastStartTag);

        var tokens = new List<string>();
        var text = new StringBuilder();
        while (true)
        {
            HtmlToken token = tokenizer.Next();
            if (token.Kind == HtmlTokenKind.EndOfFile)
            {
                // An unterminated tag at the end of the input ends the input too.
                break;
            }

            ReadOnlySpan<char> raw = input.AsSpan(token.Start, token.Length);
            if (token.Kind == HtmlTokenKind.Text)
            {
                text.Append(token.HasReferences && !token.Raw ? HtmlCharacterReferences.Decode(raw, inAttribute: false) : raw.ToString());
                continue;
            }

            Flush(tokens, text);
            switch (token.Kind)
            {
                case HtmlTokenKind.StartTag:
                    var attributes = new List<(string Name, string Value)>();
                    for (int i = 0; i < token.AttributeCount; i++)
                    {
                        HtmlAttributeRange range = tokenizer.GetAttribute(i);
                        string name = input.Substring(range.NameStart, range.NameLength).ToLowerInvariant();
                        ReadOnlySpan<char> value = input.AsSpan(range.ValueStart, range.ValueLength);
                        if (!attributes.Exists(a => a.Name == name))
                        {
                            attributes.Add((name, range.HasReferences ? HtmlCharacterReferences.Decode(value, inAttribute: true) : value.ToString()));
                        }
                    }

                    tokens.Add(StartTag(raw.ToString().ToLowerInvariant(), attributes, token.SelfClosing));
                    break;
                case HtmlTokenKind.EndTag:
                    tokens.Add("EndTag " + Quote(raw.ToString().ToLowerInvariant()));
                    break;
                case HtmlTokenKind.Comment:
                    tokens.Add("Comment " + Quote(raw.ToString()));
                    break;
                case HtmlTokenKind.Doctype:
                    // The tokenizer keeps the DOCTYPE's text unparsed; written as it is, it matches no expected DOCTYPE token.
                    tokens.Add("DOCTYPE " + Quote(raw.ToString()));
                    break;
            }
        }

        Flush(tokens, text);
        return string.Join("\n", tokens);
    }

    private static void Flush(List<string> tokens, StringBuilder text)
    {
        if (text.Length > 0)
        {
            tokens.Add("Character " + Quote(text.ToString()));
            text.Clear();
        }
    }

    /// <summary>The expected tokens, one per line, with adjacent character tokens merged.</summary>
    private static string Canonical(JsonElement output, bool escaped)
    {
        var tokens = new List<string>();
        var text = new StringBuilder();
        foreach (JsonElement token in output.EnumerateArray())
        {
            string kind = token[0].GetString()!;
            string Get(int i) => token[i].ValueKind == JsonValueKind.Null ? "null" : Quote(Unescape(token[i].GetString()!, escaped));
            if (kind == "Character")
            {
                text.Append(Unescape(token[1].GetString()!, escaped));
                continue;
            }

            Flush(tokens, text);
            switch (kind)
            {
                case "StartTag":
                    var attributes = token[2].EnumerateObject().Select(p => (p.Name, Unescape(p.Value.GetString()!, escaped))).ToList();
                    bool selfClosing = token.GetArrayLength() > 3 && token[3].GetBoolean();
                    tokens.Add(StartTag(Unescape(token[1].GetString()!, escaped), attributes, selfClosing));
                    break;
                case "EndTag":
                    tokens.Add("EndTag " + Get(1));
                    break;
                case "Comment":
                    tokens.Add("Comment " + Get(1));
                    break;
                case "DOCTYPE":
                    tokens.Add($"DOCTYPE {Get(1)} {Get(2)} {Get(3)} {token[4].GetBoolean()}");
                    break;
                case "ProcessingInstruction":
                    tokens.Add($"ProcessingInstruction {Get(1)} {Get(2)}");
                    break;
                default:
                    throw new InvalidDataException($"Unknown token kind '{kind}'.");
            }
        }

        Flush(tokens, text);
        return string.Join("\n", tokens);
    }

    private static string StartTag(string name, List<(string Name, string Value)> attributes, bool selfClosing) =>
        "StartTag " + Quote(name) + string.Concat(attributes.OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => " " + Quote(a.Name) + "=" + Quote(a.Value))) + (selfClosing ? " /" : string.Empty);

    private static string Quote(string value) => JsonSerializer.Serialize(value, Relaxed);

    private static string Show(string value) => value.Length > 160 ? Quote(value[..160]) + "..." : Quote(value);

    /// <summary>Decodes the <c>\uXXXX</c> escapes of a <c>doubleEscaped</c> case, which carry lone surrogates JSON cannot.</summary>
    private static string Unescape(string value, bool escaped)
    {
        if (!escaped)
        {
            return value;
        }

        var builder = new StringBuilder(value.Length);
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && i + 5 < value.Length && value[i + 1] == 'u')
            {
                builder.Append((char)int.Parse(value.AsSpan(i + 2, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                i += 5;
            }
            else
            {
                builder.Append(value[i]);
            }
        }

        return builder.ToString();
    }
}
