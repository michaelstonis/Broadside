# WordBreakData

Generates the UAX #29 word break table of Broadside's index text (issue #856, `PageIndexText`) from the Unicode Character
Database, and the conformance test data its tests read.

```sh
# Unicode 16.0.0, the version the .NET 10 base class library implements (CharUnicodeInfo). Downloaded unmodified into the
# gitignored Specs/References/; the generator checks their SHA-256 before reading them.
mkdir -p Specs/References && cd Specs/References
curl -sSfO https://www.unicode.org/Public/16.0.0/ucd/auxiliary/WordBreakProperty.txt
curl -sSfO https://www.unicode.org/Public/16.0.0/ucd/emoji/emoji-data.txt
curl -sSfO https://www.unicode.org/Public/16.0.0/ucd/auxiliary/WordBreakTest.txt
cd ../..
dotnet run --project tools/WordBreakData            # or: dotnet run --project tools/WordBreakData -- <directory of the three files>
```

Inputs (https://www.unicode.org/Public/16.0.0/ucd/, Unicode License v3, https://www.unicode.org/terms_of_use.html):

- `auxiliary/WordBreakProperty.txt`: the Word_Break property; Other where it lists nothing.
- `emoji/emoji-data.txt`: Extended_Pictographic, for rule WB3c.
- `auxiliary/WordBreakTest.txt`: the conformance test of the default rules.

The General_Category of each code point comes from the running base class library. The generator stops when a code point the
property file lists is unassigned in the runtime, so the data and the runtime cannot drift apart: bump the version, the URLs and
the hashes in `Program.cs` together when the runtime moves to a new Unicode version, then regenerate.

Outputs (deterministic: the same inputs reproduce them byte for byte, so a reviewer can regenerate and `git diff`):

- `src/Broadside/Text/WordBreakData.g.cs`: a two-stage table, one byte per code point of planes 0 to 3 and of U+E0000 to
  U+E0FFF (every other code point is Other, which the generator checks). The low five bits are the Word_Break value (the C# enum
  `WordBreakProperty`); bit 5 is Extended_Pictographic; bit 6 marks a word character (ALetter, Hebrew_Letter, Numeric, Katakana,
  and the letters, decimal digits and letter numbers that are Other: Han, Hiragana, the Line_Break SA scripts); bit 7 marks the
  Other letters of the Line_Break SA scripts (by block: Thai, Lao, Myanmar, Khmer, Tai Le, New Tai Lue, Tai Tham, Tai Viet, Ahom),
  which the index groups into runs for want of a dictionary.
- `tests/Broadside.Tests/Text/Data/WordBreakTest-16.0.0.txt`: the test file with its header kept and the comment of each line
  removed (a modification of the file: the comments only name the characters and rules). CI reads this copy; when
  `Specs/References/WordBreakTest.txt` is present locally, a test also checks the copy against it.
