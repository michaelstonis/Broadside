using Broadside.Diagnostics;
using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>One list level as laid out: its number format, the bullet or the text around the number, and its start value.</summary>
internal sealed record DocxListLevel(ListNumbering Format, string Bullet, string Prefix, string Suffix, int Start);

/// <summary>
/// The numbering part: abstract numbering definitions, the numbering instances that refer to them with their overrides, and the
/// counters that number paragraphs in document order (a deeper level restarts when a shallower one advances).
/// </summary>
/// <remarks>
/// ISO/IEC 29500-1 §17.9: §17.9.1 (<c>abstractNum</c>), §17.9.15 (<c>num</c>), §17.9.6 (<c>lvl</c>), §17.9.17 (<c>numFmt</c>),
/// §17.9.11 (<c>lvlText</c>), §17.9.26 (<c>startOverride</c>).
/// </remarks>
internal sealed class DocxNumbering
{
    private const int Levels = 9;

    private readonly Dictionary<int, RawLevel?[]> _abstracts = [];
    private readonly Dictionary<int, (int Abstract, RawLevel?[] Overrides, int?[] Starts)> _instances = [];
    private readonly Dictionary<int, int?[]> _counters = [];
    private readonly DocxReport _report;

    public DocxNumbering(DocxReport report) => _report = report;

    /// <summary>Reads <c>numbering.xml</c>.</summary>
    public void Read(DocxXml xml) => xml.Run(() =>
    {
        if (!xml.MoveToRoot())
        {
            return;
        }

        int root = xml.Begin();
        while (xml.Child(root))
        {
            if (xml.IsW("abstractNum") && DocxValues.Integer(xml.Attr("abstractNumId")) is long abstractId)
            {
                var levels = new RawLevel?[Levels];
                int depth = xml.Begin();
                while (xml.Child(depth))
                {
                    if (xml.IsW("lvl"))
                    {
                        ReadLevel(xml, levels);
                    }
                    else
                    {
                        xml.Skip();
                    }
                }

                _abstracts.TryAdd((int)abstractId, levels);
            }
            else if (xml.IsW("num") && DocxValues.Integer(xml.Attr("numId")) is long numId)
            {
                ReadInstance(xml, (int)numId);
            }
            else
            {
                xml.Skip();
            }
        }
    });

    /// <summary>Returns the level <paramref name="level"/> of the instance <paramref name="numId"/>, or null when it is not defined (or the id is 0, no list).</summary>
    public DocxListLevel? Level(int numId, int level)
    {
        if (numId <= 0 || level is < 0 or >= Levels || !_instances.TryGetValue(numId, out var instance))
        {
            return null;
        }

        RawLevel? raw = instance.Overrides[level] ?? (_abstracts.TryGetValue(instance.Abstract, out RawLevel?[]? levels) ? levels[level] : null);
        if (raw is null)
        {
            return null;
        }

        int start = instance.Starts[level] ?? raw.Start;
        ListNumbering format;
        switch (raw.Format)
        {
            case "bullet":
                return new DocxListLevel(ListNumbering.Bullet, Bullet(raw.Text), string.Empty, string.Empty, start);
            case "decimal" or "decimalZero" or null:
                format = ListNumbering.Decimal;
                break;
            case "lowerLetter":
                format = ListNumbering.LowerAlpha;
                break;
            case "upperLetter":
                format = ListNumbering.UpperAlpha;
                break;
            case "lowerRoman":
                format = ListNumbering.LowerRoman;
                break;
            case "upperRoman":
                format = ListNumbering.UpperRoman;
                break;
            case "none":
                return new DocxListLevel(ListNumbering.Bullet, " ", string.Empty, string.Empty, start);
            default:
                _report.Add(DocxDiagnostics.DocxNumberingSimplified, $"The number format '{raw.Format}' is not supported; the level is numbered in decimal.", "format:" + raw.Format);
                format = ListNumbering.Decimal;
                break;
        }

        (string prefix, string suffix) = Affixes(raw.Text, level, numId);
        return new DocxListLevel(format, string.Empty, prefix, suffix, start);
    }

    /// <summary>Advances the counter of <paramref name="level"/> of <paramref name="numId"/> and returns its value; deeper levels restart.</summary>
    public int Next(int numId, int level, int start)
    {
        if (!_counters.TryGetValue(numId, out int?[]? counters))
        {
            counters = new int?[Levels];
            _counters[numId] = counters;
        }

        int value = counters[level] is int current ? current + 1 : start;
        counters[level] = value;
        for (int deeper = level + 1; deeper < Levels; deeper++)
        {
            counters[deeper] = null;
        }

        return value;
    }

    /// <summary>The text before and after the level's own number; other levels' numbers are dropped with a diagnostic.</summary>
    private (string Prefix, string Suffix) Affixes(string? text, int level, int numId)
    {
        if (text is null)
        {
            return (string.Empty, ".");
        }

        string own = "%" + (level + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
        int at = text.IndexOf(own, StringComparison.Ordinal);
        if (at < 0)
        {
            _report.Add(DocxDiagnostics.DocxNumberingSimplified, $"The number text '{text}' of list {numId} does not show its own level's number; the level's number is shown with no text around it.", "text:" + text);
            return (string.Empty, string.Empty);
        }

        string prefix = text[..at];
        string suffix = text[(at + own.Length)..];
        if (prefix.Contains('%', StringComparison.Ordinal) || suffix.Contains('%', StringComparison.Ordinal))
        {
            _report.Add(DocxDiagnostics.DocxNumberingSimplified, $"The number text '{text}' of list {numId} includes other levels' numbers; only the level's own number is shown.", "text:" + text);
            prefix = string.Empty;
            int next = suffix.IndexOf('%', StringComparison.Ordinal);
            suffix = next < 0 ? suffix : suffix[..next];
        }

        return (prefix, suffix);
    }

    /// <summary>A bullet character; symbol-font characters in the private use area become a round bullet.</summary>
    private static string Bullet(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return "•";
        }

        foreach (char c in text)
        {
            if (c is >= '' and <= '')
            {
                return c is '' or '' or '' ? "▪" : "•";
            }
        }

        return text;
    }

    private void ReadInstance(DocxXml xml, int numId)
    {
        int abstractId = -1;
        var overrides = new RawLevel?[Levels];
        var starts = new int?[Levels];
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.IsW("abstractNumId"))
            {
                abstractId = (int)(DocxValues.Integer(xml.Attr("val")) ?? -1);
                xml.Skip();
            }
            else if (xml.IsW("lvlOverride") && DocxValues.Integer(xml.Attr("ilvl")) is long level and >= 0 and < Levels)
            {
                int inner = xml.Begin();
                while (xml.Child(inner))
                {
                    if (xml.IsW("startOverride"))
                    {
                        starts[level] = (int?)DocxValues.Integer(xml.Attr("val"));
                        xml.Skip();
                    }
                    else if (xml.IsW("lvl"))
                    {
                        ReadLevel(xml, overrides);
                    }
                    else
                    {
                        xml.Skip();
                    }
                }
            }
            else
            {
                xml.Skip();
            }
        }

        _instances.TryAdd(numId, (abstractId, overrides, starts));
    }

    private static void ReadLevel(DocxXml xml, RawLevel?[] levels)
    {
        long index = DocxValues.Integer(xml.Attr("ilvl")) ?? -1;
        var level = new RawLevel();
        int depth = xml.Begin();
        while (xml.Child(depth))
        {
            if (xml.IsW("start"))
            {
                level.Start = (int)Math.Clamp(DocxValues.Integer(xml.Attr("val")) ?? 1, 0, 32767);
            }
            else if (xml.IsW("numFmt"))
            {
                level.Format = xml.Attr("val");
            }
            else if (xml.IsW("lvlText"))
            {
                level.Text = xml.Attr("val");
            }

            xml.Skip();
        }

        if (index is >= 0 and < Levels)
        {
            levels[index] = level;
        }
    }

    private sealed class RawLevel
    {
        public int Start { get; set; } = 1;

        public string? Format { get; set; }

        public string? Text { get; set; }
    }
}
