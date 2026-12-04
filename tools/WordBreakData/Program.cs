using System.Globalization;
using System.Security.Cryptography;
using System.Text;

// Generates src/Broadside/Text/WordBreakData.g.cs and tests/Broadside.Tests/Text/Data/WordBreakTest-16.0.0.txt from the Unicode
// Character Database 16.0.0 (issue #856). See README.md.
if (args.Length > 1)
{
    Console.Error.WriteLine("usage: WordBreakData [<directory holding WordBreakProperty.txt, emoji-data.txt and WordBreakTest.txt>]");
    return 2;
}

const string version = "16.0.0";
const int limit = 0x110000;
const int foldedLimit = 0x40000;
const int planeFourteen = 0xE0000;

// SHA-256 of the unmodified files of https://www.unicode.org/Public/16.0.0/ucd/. Bump the version and the hashes together.
var hashes = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["WordBreakProperty.txt"] = "476464e71a4b7b779b8ba7c5671f4338fea77da8e6b6b05fb82b3fdd14603779",
    ["emoji-data.txt"] = "f1365a5173eee18e1f98b240cdc492e84a25f1ce7e0c9d1094eb29c41a22696a",
    ["WordBreakTest.txt"] = "ad985d5721f3fa6b45495663dfe44180f2f68976100dee0ea7451ef1a8f838e8",
};

// The Word_Break values, in the order of the C# enum WordBreakProperty (values 0..). Other is the @missing default.
string[] properties =
[
    "Other", "CR", "LF", "Newline", "Extend", "ZWJ", "Regional_Indicator", "Format", "Katakana", "Hebrew_Letter", "ALetter",
    "Single_Quote", "Double_Quote", "MidNumLet", "MidLetter", "MidNum", "Numeric", "ExtendNumLet", "WSegSpace",
];
const byte pictographic = 0x20;
const byte wordCharacter = 0x40;
const byte southEastAsian = 0x80;

// The blocks of the scripts whose letters have Line_Break SA (UAX #14): Thai, Lao, Myanmar (with Extended-A, -B and -C), Khmer
// (with Khmer Symbols), Tai Le, New Tai Lue, Tai Tham, Tai Viet and Ahom. UAX #29 leaves their letters Other (they need a
// dictionary); the index tailoring groups a run of them into one word.
(int First, int Last)[] southEastAsianBlocks =
[
    (0x0E00, 0x0E7F), (0x0E80, 0x0EFF), (0x1000, 0x109F), (0x1780, 0x17FF), (0x1950, 0x197F), (0x1980, 0x19DF), (0x19E0, 0x19FF),
    (0x1A20, 0x1AAF), (0xA9E0, 0xA9FF), (0xAA60, 0xAA7F), (0xAA80, 0xAADF), (0x116D0, 0x116FF), (0x11700, 0x1174F),
];

string root = FindRepositoryRoot();
string source = Path.GetFullPath(args.Length == 1 ? args[0] : Path.Combine(root, "Specs", "References"));
string wordBreakText = Read("WordBreakProperty.txt");
string emojiText = Read("emoji-data.txt");
string testText = Read("WordBreakTest.txt");

var table = new byte[limit];
foreach ((int first, int last, string value) in Ranges(wordBreakText))
{
    int property = Array.IndexOf(properties, value);
    if (property < 0)
    {
        throw new InvalidDataException($"WordBreakProperty.txt: unknown value '{value}'.");
    }

    for (int c = first; c <= last; c++)
    {
        // The table must describe the characters the runtime knows: a listed character the base class library has no category
        // for means the runtime implements another Unicode version than the data.
        if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.OtherNotAssigned)
        {
            throw new InvalidDataException($"U+{c:X4} is {value} in Unicode {version} but unassigned in this runtime; match the data to the runtime's Unicode version.");
        }

        table[c] = (byte)property;
    }
}

foreach ((int first, int last, string value) in Ranges(emojiText))
{
    if (value == "Extended_Pictographic")
    {
        for (int c = first; c <= last; c++)
        {
            table[c] |= pictographic;
        }
    }
}

for (int c = 0; c < limit; c++)
{
    int property = table[c] & 0x1F;
    UnicodeCategory category = CharUnicodeInfo.GetUnicodeCategory(c);
    bool letterOrDigit = category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
        or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber;
    string name = properties[property];
    if (name is "ALetter" or "Hebrew_Letter" or "Numeric" or "Katakana" || (name == "Other" && letterOrDigit))
    {
        table[c] |= wordCharacter;
    }

    if (name == "Other" && letterOrDigit && Array.Exists(southEastAsianBlocks, block => c >= block.First && c <= block.Last))
    {
        table[c] |= southEastAsian;
    }
}

// Planes 4 to 13 and the rest of planes 14 to 16 (unassigned and private use) are Other, as is U+0000 that stands for them, so
// the table covers planes 0 to 3 and then the first 4,096 code points of plane 14 (tags and variation selectors).
for (int c = 0; c < limit; c++)
{
    if (table[c] != 0 && (c == 0 || (c >= foldedLimit && (c < planeFourteen || c >= planeFourteen + 0x1000))))
    {
        throw new InvalidDataException($"U+{c:X4} is not Other; the folding of the table no longer holds.");
    }
}

byte[] folded = [.. table.AsSpan(0, foldedLimit), .. table.AsSpan(planeFourteen, 0x1000)];

// A two-stage table: the block size that gives the fewest bytes.
(int shift, byte[] blocks, int[] index) = Enumerable.Range(4, 6).Select(shift => Compact(folded, shift)).MinBy(static result => result.Blocks.Length + (result.Index.Length * (result.Index.Max() > 255 ? 2 : 1)));
bool wide = index.Max() > 255;

var code = new StringBuilder();
code.Append($$"""
    // <auto-generated>
    // Generated by tools/WordBreakData from the Unicode Character Database {{version}} (auxiliary/WordBreakProperty.txt,
    // emoji/emoji-data.txt) and the base class library's General_Category. Do not edit; regenerate.
    // Unicode data: Copyright (c) 1991-2024 Unicode, Inc. Unicode License v3, https://www.unicode.org/terms_of_use.html
    // </auto-generated>

    namespace Broadside.Text;

    /// <summary>The values of the Word_Break property of UAX #29 (Unicode {{version}}).</summary>
    internal enum WordBreakProperty : byte
    {

    """);
for (int i = 0; i < properties.Length; i++)
{
    code.Append($"    {properties[i].Replace("_", string.Empty, StringComparison.Ordinal)} = {i},\n");
}

code.Append($$"""
    }

    /// <summary>The Word_Break property and the flags the index tokenizer needs, for every code point, Unicode {{version}}.</summary>
    internal static partial class WordBreakData
    {
        /// <summary>The Unicode version of the data.</summary>
        public const string UnicodeVersion = "{{version}}";

        /// <summary>The mask of the <see cref="WordBreakProperty"/> in a table value.</summary>
        public const byte PropertyMask = 0x1F;

        /// <summary>Set when the code point is Extended_Pictographic (rule WB3c).</summary>
        public const byte Pictographic = 0x{{pictographic:X2}};

        /// <summary>
        /// Set when a segment holding the code point is a word for the index: ALetter, Hebrew_Letter, Numeric and Katakana, and the
        /// letters, decimal digits and letter numbers that are Other (Han, Hiragana, the scripts of Line_Break SA).
        /// </summary>
        public const byte WordCharacter = 0x{{wordCharacter:X2}};

        /// <summary>Set on the Other letters of the scripts of Line_Break SA (Thai, Lao, Myanmar, Khmer, Tai Le, New Tai Lue, Tai Tham, Tai Viet, Ahom).</summary>
        public const byte SouthEastAsian = 0x{{southEastAsian:X2}};

        private const int Shift = {{shift}};

        /// <summary>The property and flags of <paramref name="codePoint"/> (0 to U+10FFFF).</summary>
        public static byte Lookup(int codePoint)
        {
            if (codePoint >= 0x{{foldedLimit:X}})
            {
                // Planes 4 and up are Other but for U+E0000 to U+E0FFF, which follow plane 3 in the table; U+0000 is Other.
                codePoint = (uint)(codePoint - 0x{{planeFourteen:X}}) < 0x1000 ? codePoint - 0x{{planeFourteen - foldedLimit:X}} : 0;
            }

            return Stage2[(Stage1[codePoint >> Shift] << Shift) | (codePoint & ((1 << Shift) - 1))];
        }

        private static ReadOnlySpan<{{(wide ? "ushort" : "byte")}}> Stage1 =>
        [

    """);
AppendValues(code, index);
code.Append("""
        ];

        private static ReadOnlySpan<byte> Stage2 =>
        [

    """);
AppendValues(code, blocks.Select(static value => (int)value).ToArray());
code.Append("""
        ];
    }

    """);
string tableOut = Path.Combine(root, "src", "Broadside", "Text", "WordBreakData.g.cs");
File.WriteAllText(tableOut, code.ToString().ReplaceLineEndings("\n"), new UTF8Encoding(false));
Console.WriteLine($"{tableOut}: shift {shift}, {index.Length} index entries, {blocks.Length} table bytes");

// The conformance test: the header (copyright, format) kept, the per-line comments (character names and rule numbers) removed.
var test = new StringBuilder();
bool header = true;
foreach (string line in testText.Split('\n'))
{
    string trimmed = line.TrimEnd('\r');
    if (header && trimmed.StartsWith('#'))
    {
        test.Append(trimmed).Append('\n');
        continue;
    }

    if (header)
    {
        test.Append("# Modified by tools/WordBreakData of Broadside: the comment of each test line is removed.\n");
        header = false;
    }

    int hash = trimmed.IndexOf('#', StringComparison.Ordinal);
    string data = (hash < 0 ? trimmed : trimmed[..hash]).Trim();
    if (data.Length > 0)
    {
        test.Append(data).Append('\n');
    }
}

string testOut = Path.Combine(root, "tests", "Broadside.Tests", "Text", "Data", $"WordBreakTest-{version}.txt");
Directory.CreateDirectory(Path.GetDirectoryName(testOut)!);
File.WriteAllText(testOut, test.ToString(), new UTF8Encoding(false));
Console.WriteLine(testOut);
return 0;

string Read(string name)
{
    string path = Path.Combine(source, name);
    byte[] bytes = File.ReadAllBytes(path);
    string actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
    if (actual != hashes[name])
    {
        throw new InvalidDataException($"{path}: SHA-256 {actual}, expected {hashes[name]} (the unmodified Unicode {version} file).");
    }

    return Encoding.UTF8.GetString(bytes);
}

static IEnumerable<(int First, int Last, string Value)> Ranges(string text)
{
    foreach (string raw in text.Split('\n'))
    {
        int hash = raw.IndexOf('#', StringComparison.Ordinal);
        string line = (hash < 0 ? raw : raw[..hash]).Trim();
        if (line.Length == 0)
        {
            continue;
        }

        string[] fields = line.Split(';', StringSplitOptions.TrimEntries);
        string[] bounds = fields[0].Split("..");
        int first = int.Parse(bounds[0], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        int last = bounds.Length == 2 ? int.Parse(bounds[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture) : first;
        yield return (first, last, fields[1]);
    }
}

static (int Shift, byte[] Blocks, int[] Index) Compact(byte[] table, int shift)
{
    int size = 1 << shift;
    var blocks = new List<byte>();
    var seen = new Dictionary<string, int>(StringComparer.Ordinal);
    var index = new int[table.Length >> shift];
    for (int block = 0; block < index.Length; block++)
    {
        byte[] values = table.AsSpan(block * size, size).ToArray();
        string key = Convert.ToHexString(values);
        if (!seen.TryGetValue(key, out int number))
        {
            number = seen.Count;
            seen.Add(key, number);
            blocks.AddRange(values);
        }

        index[block] = number;
    }

    return (shift, [.. blocks], index);
}

static void AppendValues(StringBuilder code, int[] values)
{
    for (int i = 0; i < values.Length; i += 48)
    {
        code.Append("        ").AppendJoin(',', values.Skip(i).Take(48)).Append(",\n");
    }
}

static string FindRepositoryRoot()
{
    for (string? directory = Directory.GetCurrentDirectory(); directory is not null; directory = Path.GetDirectoryName(directory))
    {
        if (File.Exists(Path.Combine(directory, "Broadside.slnx")))
        {
            return directory;
        }
    }

    throw new InvalidOperationException("Run from inside the repository.");
}
