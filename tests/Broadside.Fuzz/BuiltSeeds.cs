using System.Globalization;
using System.IO.Compression;
using System.Text;

namespace Broadside.Fuzz;

/// <summary>
/// Hand-built seeds for the targets whose parser the corpus files reach too little of (issue #617, <c>docs/fuzz-coverage.md</c>):
/// inputs in each target's own format that take the parser's paths the corpus lacks, so the scheduled libFuzzer run starts from them
/// rather than having to find them by mutation. <see cref="SeedWriter"/> writes them with <c>--seeds</c>.
/// </summary>
internal static class BuiltSeeds
{
    /// <summary>Returns the built seeds of <paramref name="target"/>; none for a target that has no built seeds.</summary>
    public static IEnumerable<byte[]> For(string target) => target switch
    {
        "cmap" => CMaps().Select(Encoding.Latin1.GetBytes),
        "xmp-xml" => XmpPackets().Select(Encoding.UTF8.GetBytes),
        "filter-flate" => FlateStreams(),
        "filter-sliced" => SlicedChains(),
        "shading-mesh" => Meshes(),
        "structure-tree" => StructureTrees().Select(Encoding.Latin1.GetBytes),
        "document" => Documents(),
        "filter-jbig2" => Jbig2Streams(),
        _ => [],
    };

    /// <summary>
    /// Embedded JBIG2 streams in the <c>filter-jbig2</c> target's format (width, height, globals length, globals, page stream):
    /// a page information segment, then regions of every kind (generic with each template, TPGDON and MMR, refinement, text and
    /// halftone with the dictionaries they refer to), stripes, combination operators, and the malformed headers the decoder
    /// reports. The coded data is random: an MQ decoder reads any bytes, so random data takes the decoding paths that need no
    /// particular image (ITU-T T.88 §7.2 to §7.4, Annex E; ISO 32000-2 §7.4.7).
    /// </summary>
    private static IEnumerable<byte[]> Jbig2Streams()
    {
        var random = new Random(617);
        byte[] info = PageInformation(64, 48, flags: 0x00, striping: 0);
        for (int template = 0; template < 4; template++)
        {
            foreach (byte flags in new byte[] { 0x00, 0x08 })
            {
                foreach (int type in new[] { 38, 39, 36 })
                {
                    byte[] generic = Segment(1, type, [], 1, [.. Region(64, 48, 0, 0, 0), (byte)((template << 1) | flags), .. Pixels(template), .. Bytes(random, 600)]);
                    yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. generic, .. Segment(2, 49, [], 1, [])]);
                }
            }
        }

        // MMR generic regions, and regions placed off the page, combined with each operator, and cut short.
        for (int op = 0; op < 5; op++)
        {
            byte[] mmr = Segment(1, 38, [], 1, [.. Region(40, 20, 30, 40, (byte)op), 0x01, .. Bytes(random, 200)]);
            byte[] arithmetic = Segment(2, 39, [], 1, [.. Region(32, 32, (uint)(op * 7), 3, (byte)op), 0x02, 3, 0xFF, .. Bytes(random, 300)]);
            yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, PageInformation(64, 48, (byte)(0x04 | (op << 3)), 0)), .. mmr, .. arithmetic, .. Segment(3, 49, [], 1, [])]);
        }

        // Striping with an unknown page height: generic regions in stripes, each ended by an end-of-stripe segment.
        var striped = new List<byte>(Segment(0, 48, [], 1, PageInformation(64, 0xFFFFFFFF, 0x00, 0x8010)));
        for (uint stripe = 0; stripe < 3; stripe++)
        {
            striped.AddRange(Segment(1 + (stripe * 2), 38, [], 1, [.. Region(64, 16, 0, stripe * 16, 0), 0x00, .. Pixels(0), .. Bytes(random, 200)]));
            striped.AddRange(Segment(2 + (stripe * 2), 50, [], 1, U32((stripe * 16) + 15)));
        }

        yield return Jbig2(64, 48, [], [.. striped, .. Segment(9, 49, [], 1, [])]);

        // Refinement of an intermediate region and of the page, with each template and TPGRON.
        foreach (byte refinement in new byte[] { 0x00, 0x01, 0x02, 0x03 })
        {
            byte[] intermediate = Segment(1, 36, [], 1, [.. Region(32, 24, 4, 4, 0), 0x00, .. Pixels(0), .. Bytes(random, 300)]);
            byte[] at = (refinement & 1) == 0 ? [0xFF, 0xFF, 0xFF, 0xFF] : [];
            byte[] refined = Segment(2, 42, [1], 1, [.. Region(32, 24, 4, 4, 0), refinement, .. at, .. Bytes(random, 300)]);
            byte[] page = Segment(3, 43, [], 1, [.. Region(64, 48, 0, 0, 2), refinement, .. at, .. Bytes(random, 300)]);
            yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. intermediate, .. refined, .. page, .. Segment(4, 49, [], 1, [])]);
        }

        // A symbol dictionary (arithmetic, with and without refinement and aggregation) and a text region that uses it, the
        // dictionary in the page stream and in the globals.
        foreach (ushort dictionaryFlags in new ushort[] { 0x0000, 0x0002, 0x0400, 0x0C00, 0x1002, 0x0300 })
        {
            byte[] at = (dictionaryFlags & 0x0C00) == 0 ? [3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE] : [2, 0xFF];
            byte[] refinementAt = (dictionaryFlags & 0x1002) == 0x0002 ? [0xFF, 0xFF, 0xFF, 0xFF] : [];
            byte[] dictionary = [.. U16(dictionaryFlags), .. at, .. refinementAt, .. U32(4), .. U32(4), .. Bytes(random, 500)];
            foreach (ushort textFlags in new ushort[] { 0x0000, 0x0002, 0x0050, 0x8022, 0x0E00 | 0x0180 })
            {
                byte[] textAt = (textFlags & 0x8002) == 0x0002 ? [0xFF, 0xFF, 0xFF, 0xFF] : [];
                byte[] text = Segment(2, 6, [1], 1, [.. Region(64, 48, 0, 0, 0), .. U16(textFlags), .. textAt, .. U32(6), .. Bytes(random, 400)]);
                yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. Segment(1, 0, [], 1, dictionary), .. text, .. Segment(3, 49, [], 1, [])]);
            }

            byte[] globalText = Segment(2, 7, [1], 1, [.. Region(64, 48, 0, 0, 0), 0x00, 0x00, .. U32(3), .. Bytes(random, 300)]);
            yield return Jbig2(64, 48, Segment(1, 0, [], 0, dictionary), [.. Segment(0, 48, [], 1, info), .. globalText, .. Segment(3, 49, [], 1, [])]);
        }

        // A pattern dictionary (arithmetic with each template, and MMR) and a halftone region over it, with skip and each
        // combination operator; and one whose grid is rotated.
        for (int template = 0; template < 4; template++)
        {
            byte[] patterns = Segment(1, 16, [], 1, [(byte)(template << 1), 4, 4, .. U32(7), .. Bytes(random, 300)]);
            byte halftoneFlags = (byte)((template << 1) | (template == 2 ? 0x08 : 0) | (template << 4) | (template == 3 ? 0x80 : 0));
            byte[] halftone = Segment(2, 22, [1], 1, [.. Region(64, 48, 0, 0, 0), halftoneFlags, .. U32(16), .. U32(12), .. U32(0), .. U32(0), .. U16(0x0400), .. U16(template == 1 ? (ushort)0x0100 : (ushort)0), .. Bytes(random, 400)]);
            yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. patterns, .. halftone, .. Segment(3, 49, [], 1, [])]);
        }

        byte[] mmrPatterns = Segment(1, 16, [], 1, [0x01, 8, 8, .. U32(3), .. Bytes(random, 100)]);
        byte[] mmrHalftone = Segment(2, 23, [1], 1, [.. Region(64, 48, 0, 0, 0), 0x01, .. U32(8), .. U32(6), .. U32(0), .. U32(0), .. U16(0x0800), .. U16(0), .. Bytes(random, 200)]);
        yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. mmrPatterns, .. mmrHalftone, .. Segment(3, 49, [], 1, [])]);

        // Malformed: a region before the page, a referred-to segment that does not exist, a second page, an unknown type, an
        // extension, a region larger than its data, a length past the end, tables, profiles, end of file.
        byte[] generic0 = [.. Region(64, 48, 0, 0, 0), 0x00, .. Pixels(0), .. Bytes(random, 100)];
        yield return Jbig2(64, 48, [], [.. Segment(1, 38, [], 1, generic0), .. Segment(0, 48, [], 1, info)]);
        yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. Segment(1, 42, [7], 1, [.. Region(8, 8, 0, 0, 0), 0x01, .. Bytes(random, 50)])]);
        yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. Segment(1, 48, [], 2, info), .. Segment(2, 38, [], 2, generic0)]);
        yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. Segment(1, 21, [], 1, Bytes(random, 20)), .. Segment(2, 62, [], 1, [0x80, 0, 0, 0, .. Bytes(random, 8)])]);
        yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. Segment(1, 38, [], 1, [.. Region(4096, 4096, 0, 0, 0), 0x00, .. Pixels(0)])]);
        yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, info), .. Segment(1, 53, [], 1, Bytes(random, 30)), .. Segment(2, 52, [], 1, Bytes(random, 10)), .. Segment(3, 51, [], 1, [])]);
        byte[] cut = [.. Segment(0, 48, [], 1, info), .. Segment(1, 38, [], 1, generic0)];
        yield return Jbig2(64, 48, [], cut[..^60]);
        yield return Jbig2(64, 48, [], [.. Segment(0, 48, [], 1, PageInformation(0, 0, 0, 0)), .. Segment(1, 38, [], 1, generic0)]);
    }

    private static byte[] Jbig2(ushort width, ushort height, byte[] globals, byte[] page) =>
        [.. U16((ushort)(width - 1)), .. U16((ushort)(height - 1)), .. U32((uint)globals.Length), .. globals, .. page];

    /// <summary>A segment header (T.88 §7.2) with a one-byte page association and one-byte referred-to numbers, then the data.</summary>
    private static byte[] Segment(uint number, int type, byte[] referred, byte page, byte[] data) =>
        [.. U32(number), (byte)type, (byte)(referred.Length << 5), .. referred, page, .. U32((uint)data.Length), .. data];

    private static byte[] PageInformation(uint width, uint height, byte flags, ushort striping) =>
        [.. U32(width), .. U32(height), .. U32(0), .. U32(0), flags, .. U16(striping)];

    private static byte[] Region(uint width, uint height, uint x, uint y, byte flags) =>
        [.. U32(width), .. U32(height), .. U32(x), .. U32(y), flags];

    /// <summary>The adaptive template pixels of a generic region: four pairs for template 0, one otherwise (T.88 §7.4.6.3).</summary>
    private static byte[] Pixels(int template) => template == 0 ? [3, 0xFF, 0xFD, 0xFF, 2, 0xFE, 0xFE, 0xFE] : [2, 0xFF];

    private static byte[] U16(ushort value) => [(byte)(value >> 8), (byte)value];

    private static byte[] U32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    /// <summary>
    /// Whole files for the <c>document</c> target: page trees with inherited attributes, nested Kids, loops, missing and wrong
    /// Count, and pages without a tree; name and number trees with Kids, Limits that disagree, and odd-length arrays; associated
    /// files and object metadata in several locations; text strings in each encoding; and cross-reference tables with subsections,
    /// damaged entries and offsets, and incremental updates (ISO 32000-2 §7.3.4, §7.5.4 to §7.5.6, §7.7.3, §7.9.2, §7.9.6, §7.9.7,
    /// §12.4.2, §14.3.2, §14.13).
    /// </summary>
    private static IEnumerable<byte[]> Documents()
    {
        const string content = "<< /Length 8 >>\nstream\n0 0 m S\n\nendstream";
        const string xmp = "<< /Type /Metadata /Subtype /XML /Length 63 >>\nstream\n<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"r\"/>\n</x:xmpmeta>\nendstream";
        const string embedded = "<< /Type /EmbeddedFile /Subtype /text#2Fplain /Params << /Size 5 /CheckSum <00112233445566778899AABBCCDDEEFF> >> /Length 5 >>\nstream\nhello\nendstream";

        // Each seed's objects are numbered from 1: the catalog, then the page tree root, then the rest.
        string[][] files =
        [
            [
                "<< /Type /Catalog /Pages 2 0 R /AF [7 0 R << /Type /Filespec /F (b.txt) /UF <FEFF0062002E007400780074> /AFRelationship /Data >>] /Metadata 8 0 R "
                    + "/Names << /EmbeddedFiles 9 0 R /Dests << /Kids [10 0 R 11 0 R] >> >> /PageLabels << /Kids [12 0 R] >> /Lang <EFBBBF656E> >>",
                "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 4 /Resources << >> /MediaBox [0 0 612 792] /Rotate 90 /AF << /Type /Filespec /F (c) >> >>",
                "<< /Type /Pages /Parent 2 0 R /Kids [5 0 R 6 0 R] /Count 2 /CropBox [10 10 600 780] /Metadata 8 0 R >>",
                "<< /Type /Page /Parent 2 0 R /Contents 13 0 R /AF 7 0 R /Metadata 14 0 R /UserUnit 2 /Rotate -90 >>",
                "<< /Type /Page /Parent 3 0 R /Contents 13 0 R /MediaBox [612 792 0 0] /AF [(not a file) 7 0 R null] >>",
                "<< /Type /Page /Parent 3 0 R /Contents [13 0 R 13 0 R] /Rotate 45 /Resources << /XObject << /X 15 0 R >> >> >>",
                "<< /Type /Filespec /F (a.txt) /UF (a.txt) /EF << /F 16 0 R /UF 16 0 R >> /AFRelationship /Source /Desc (\\376\\377\\000d) /V true >>",
                xmp,
                "<< /Names [(z) 7 0 R (a) << /F (x) /EF << /F 17 0 R >> >> (odd)] >>",
                "<< /Limits [(a) (m)] /Names [(a) [3 0 R /Fit] (b) 18 0 R] >>",
                "<< /Limits [(n) (c)] /Kids [19 0 R] >>",
                "<< /Limits [0 10] /Nums [0 << /S /r /P (p-) >> 2 << /S /A /St 3 >> 1 << /S /D >>] >>",
                content,
                "<< /Type /Metadata /Length 3 >>\nstream\nabc\nendstream",
                "<< /Type /XObject /Subtype /Form /BBox [0 0 1 1] /AF [7 0 R] /Metadata 5 /Length 0 >>\nstream\n\nendstream",
                embedded,
                "<< /Type /EmbeddedFile /Params << /Size 3 >> /Length 3 >>\nstream\nabc\nendstream",
                "<< /D [4 0 R /XYZ 0 0 0] >>",
                "<< /Names [(n) [5 0 R /FitH 10] (o) 99 0 R] /Kids [20 0 R] >>",
                "<< /Kids [19 0 R] >>",
            ],
            [
                // A page tree with a loop, a Kids entry that is no array, a page with Kids, and a Count that is no integer.
                "<< /Type /Catalog /Pages 2 0 R /PageLabels << /Nums [0 << /S /R >> -1 << /S /a >> (x) 3] >> /Names << /Dests << /Names [(a) (b)] >> >> >>",
                "<< /Type /Pages /Kids [3 0 R 2 0 R 4 0 R 5 0 R 3 0 R 6 0 R] /Count (four) >>",
                "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 100 100] /Kids [4 0 R] >>",
                "<< /Type /Pages /Parent 2 0 R /Kids 5 >>",
                "<< /Parent 2 0 R /MediaBox [0 0 50] >>",
                "<< /Type /Pages /Kids [] /Count 0 >>",
            ],
            [
                // No Pages in the catalog: the pages are recovered from the objects.
                "<< /Type /Catalog >>",
                "<< /Type /Pages /Kids [3 0 R] /Count 1 /MediaBox [0 0 200 200] >>",
                "<< /Type /Page /Parent 2 0 R >>",
                "<< /Type /Page /Parent 5 0 R >>",
                "<< /Type /Pages /Kids [] /Count 0 /Rotate 180 >>",
                "<< /Type /Page >>",
            ],
        ];
        foreach (string[] objects in files)
        {
            yield return Pdf(objects, static xref => xref);
        }

        string[] simple = ["<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 10 10] >>"];

        // Damaged cross-reference tables: a wrong offset, bad entry types, short and CR LF lines, several subsections, an entry
        // count past the table and short of it, a free list, a subsection not from 0, bad numbers, no trailer keyword, a Prev and
        // an XRefStm that point nowhere, a startxref that points nowhere, and the subsection on the keyword's line.
        Func<string, string>[] damage =
        [
            static xref => xref.Replace("0000000015 00000 n", "0000000001 00000 n", StringComparison.Ordinal),
            static xref => xref.Replace(" 00000 n \n", " 00000 x \n", StringComparison.Ordinal),
            static xref => xref.Replace(" 00000 n \n", " 0 n\n", StringComparison.Ordinal),
            static xref => xref.Replace(" n \n", " n\r\n", StringComparison.Ordinal).Replace("xref\n0 4", "xref\r\n0 4", StringComparison.Ordinal),
            static xref => xref.Replace("xref\n0 4\n", "xref\n0 1\n", StringComparison.Ordinal).Replace("65535 f \n", "65535 f \n1 3\n", StringComparison.Ordinal),
            static xref => xref.Replace("xref\n0 4", "xref\n0 9", StringComparison.Ordinal),
            static xref => xref.Replace("xref\n0 4", "xref\n0 2", StringComparison.Ordinal),
            static xref => xref.Replace("0000000000 65535 f", "0000000003 65535 f", StringComparison.Ordinal).Replace(" 00000 n \ntrailer", " 99999 f \ntrailer", StringComparison.Ordinal),
            static xref => xref.Replace("xref\n0 4", "xref\n1 3", StringComparison.Ordinal),
            static xref => xref.Replace("xref\n0 4", "xref\n-1 x", StringComparison.Ordinal),
            static xref => xref.Replace("trailer\n", string.Empty, StringComparison.Ordinal),
            static xref => xref.Replace("/Size 4", "/Size 2 /Prev 5", StringComparison.Ordinal),
            static xref => xref.Replace("/Size 4", "/Size 4 /Prev 0 /XRefStm 9", StringComparison.Ordinal),
            static xref => xref.Replace("startxref\n", "startxref\n1", StringComparison.Ordinal),
            static xref => xref.Replace("xref\n", "xref 0 4\n", StringComparison.Ordinal),
        ];
        foreach (Func<string, string> edit in damage)
        {
            yield return Pdf(simple, edit);
        }

        // Incremental updates: a second revision that replaces the page and frees an object, and a third whose Prev loops.
        string text = Encoding.Latin1.GetString(Pdf(simple, static xref => xref));
        int previous = text.LastIndexOf("xref\n", StringComparison.Ordinal);
        var update = new StringBuilder(text);
        int page = update.Length;
        update.Append("3 0 obj\n<< /Type /Page /Parent 2 0 R /MediaBox [0 0 20 20] >>\nendobj\n");
        int second = update.Length;
        update.Append(CultureInfo.InvariantCulture, $"xref\n0 1\n0000000004 65535 f \n3 2\n{page:D10} 00000 n \n0000000000 00001 f \ntrailer\n<< /Size 5 /Root 1 0 R /Prev {previous} /Info << /Title <FEFFD800> /Author (\\216) /Subject <EFBBBF61> >> >>\nstartxref\n{second}\n%%EOF\n");
        yield return Encoding.Latin1.GetBytes(update.ToString());
        int third = update.Length;
        update.Append(CultureInfo.InvariantCulture, $"xref\n0 1\n0000000000 65535 f \ntrailer\n<< /Size 5 /Root 1 0 R /Prev {third} >>\nstartxref\n{third}\n%%EOF\n");
        yield return Encoding.Latin1.GetBytes(update.ToString());
    }

    /// <summary>A file of <paramref name="objects"/> numbered from 1, its cross-reference section passed through <paramref name="edit"/>.</summary>
    private static byte[] Pdf(string[] objects, Func<string, string> edit)
    {
        var text = new StringBuilder("%PDF-2.0\n%âãÏÓ\n");
        var offsets = new List<int>();
        for (int index = 0; index < objects.Length; index++)
        {
            offsets.Add(text.Length);
            text.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }

        int start = text.Length;
        var xref = new StringBuilder();
        xref.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets)
        {
            xref.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        }

        xref.Append(CultureInfo.InvariantCulture, $"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R /ID [<0011> <0011>] >>\nstartxref\n{start}\n%%EOF\n");
        text.Append(edit(xref.ToString()));
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    /// <summary>
    /// Synthetic tagged files in the <c>structure-tree</c> target's line format (the first line is the inside of the structure tree
    /// root, object 4; each further line is the next object from 5; the page is object 3): attribute objects as dictionaries and
    /// streams, with and without revision numbers, of every owner including NSO with and without a namespace; class names with
    /// revisions and a class map; kids of every kind (MCIDs, MCRs and OBJRs with and without their Type, elements without Type) and
    /// the malformed forms each check reports (ISO 32000-2 §14.7.2, §14.7.4.3, §14.7.6, Tables 355 to 360).
    /// </summary>
    private static IEnumerable<string> StructureTrees()
    {
        const string root = "/K [5 0 R] /ParentTree << /Nums [0 [6 0 R 6 0 R 7 0 R]] >> /ClassMap << /Bold << /O /Layout /FontWeight 700 >> "
            + "/Wide [<< /O /Layout /Width 300 >> 1 << /O /Table /ColSpan 2 >>] /Spaced 9 0 R /Bad 5 >> /RoleMap << /Heading /H1 >> /IDTree << /Names [(a) 6 0 R] >>";
        yield return string.Join('\n',
            root,
            "<< /Type /StructElem /S /Document /P 4 0 R /K [6 0 R 7 0 R 8 0 R] /C [/Bold 2 /Wide /Spaced 3 4 7] >>",
            "<< /Type /StructElem /S /Heading /P 5 0 R /ID (a) /Pg 3 0 R /K [0 << /Type /MCR /MCID 1 >> << /MCID 1 /Pg 3 0 R >>] "
                + "/A [<< /O /Layout /Placement /Block >> 3 << /O /List /ListNumbering /Decimal >> 4 5 10 0 R << /O /NSO /NS 11 0 R /x 1 >> (bad) -1] >>",
            "<< /S /P /P 5 0 R /Pg 3 0 R /K [<< /Type /OBJR /Obj 3 0 R >> << /Obj 3 0 R >> << /Type /OBJR >> << /Type /MCR /MCID -2 >> << /Type /Other /S /Span >> "
                + "<< /Type /Other >> 2 -5 1.5 true (s) /N [1] 10 0 R] /A << /O /NSO >> /C /Bold >>",
            "<< /Type /StructElem /S /Figure /P 5 0 R /A 12 0 R /C [3 /Missing (x) /Wide 2 2] /K << /Type /MCR /MCID 2 /Pg 3 0 R >> >>",
            "<< /O /PrintField /Role /rb /checked /on >>",
            "<< /Length 0 /O /Layout /Width 10 >>\nstream\n\nendstream",
            "<< /Type /Namespace /NS (http://iso.org/pdf2/ssn) >>",
            "[<< /O /Layout >> 0 << /NS 11 0 R >> 1 2 null]");

        // Attribute entries that are neither objects nor arrays, C that is neither a name nor an array, K that is a single dictionary.
        yield return string.Join('\n',
            "/K 5 0 R /ClassMap 7",
            "<< /Type /StructElem /S /Sect /P 4 0 R /A 42 /C 42 /K << /Type /StructElem /S /P /A (s) /C << >> /K 0 >> >>");

        // A K array of references to elements, MCRs and OBJRs as indirect objects; elements without a Type entry, and an empty K.
        yield return string.Join('\n',
            "/K [5 0 R 6 0 R]",
            "<< /S /Part /K [7 0 R 8 0 R 9 0 R] /A [5 0 R] >>",
            "<< /S /Div /K [] /A [] /C [] >>",
            "<< /Type /MCR /MCID 0 /Pg 3 0 R >>",
            "<< /Type /OBJR /Obj 3 0 R /Pg 3 0 R >>",
            "<< /S /Span /K 1 /A << /O /Layout /TextDecorationType /Underline >> >>");
    }

    /// <summary>
    /// CMap files (Adobe TN 5014 §7; ISO 32000-2 §9.7.5) that use every operator the reader keeps: codespace ranges of one to four
    /// bytes, CID ranges and characters, notdef ranges and characters, bf characters and ranges (string, name and array
    /// destinations), usecmap, usefont, rearranged fonts and use matrices, then the malformed forms each entry check reports.
    /// </summary>
    private static IEnumerable<string> CMaps()
    {
        const string header = "%!PS-Adobe-3.0 Resource-CMap\n/CIDInit /ProcSet findresource begin\n12 dict begin\nbegincmap\n"
            + "/CIDSystemInfo 3 dict dup begin /Registry (Adobe) def /Ordering (Identity) def /Supplement 0 def end def\n"
            + "/CMapName /Seed-H def\n/CMapVersion 1.000 def\n/CMapType 1 def\n";
        const string footer = "endcmap\nCMapName currentdict /CMap defineresource pop\nend\nend\n";

        yield return header + "/WMode 1 def\n/Adobe-Japan1-UCS2 usecmap\n"
            + "4 begincodespacerange\n<00> <80>\n<8140> <9FFC>\n<A0A0A0> <A0FFFF>\n<E0000000> <E0FFFFFF>\nendcodespacerange\n"
            + "3 begincidrange\n<00> <7F> 1\n<8140> <817E> 633\n<E0000000> <E00000FF> 9000\nendcidrange\n"
            + "3 begincidchar\n<80> 200\n<8180> 700\n<A0A0A1> 800\nendcidchar\n"
            + "2 beginnotdefrange\n<00> <1F> 1\n<8140> <8150> 2\nendnotdefrange\n"
            + "2 beginnotdefchar\n<20> 3\n<9FFC> 4\nendnotdefchar\n" + footer;

        yield return header + "1 begincodespacerange\n<0000> <FFFF>\nendcodespacerange\n"
            + "4 beginbfchar\n<0001> <0041>\n<0002> <00660066>\n<0003> /space\n<0004> <D83DDE00>\nendbfchar\n"
            + "3 beginbfrange\n<0010> <0020> <0061>\n<0030> <0032> [<0041> <0042> <00430044>]\n<00FE> <0102> <00FE>\nendbfrange\n" + footer;

        yield return header + "1 begincodespacerange\n<00> <FF>\nendcodespacerange\n"
            + "1 usefont\n0 usefont\n"
            + "2 beginusematrix\n[1 0 0 1 0 0]\nendusematrix\n"
            + "1 beginrearrangedfont\n/Base [/F0 /F1]\nendrearrangedfont\n"
            + "1 begincidrange\n<00> <FF> 0\nendcidrange\n" + footer;

        // Malformed entries: literal and odd-length codes, codes of 0 or 5 bytes, real and out-of-range CIDs, a destination that is not a
        // string, reversed ranges and codespace ranges, ranges whose codes differ in length or run past CID 65,535, an unknown
        // operator, blocks without their end, a WMode of 2, a CIDSystemInfo that is not a dictionary, glued operators.
        yield return "/CIDSystemInfo 5 def /WMode 2 def\n"
            + "2 begincodespacerange\n<FF> <00>\n<0000> <00FF> \nendcodespacerange\n"
            + "6 begincidchar\n(A) 1\n<0> 2\n<> 3\n<0102030405> 4\n<41> 1.5\n<42> 70000\nendcidchar\n"
            + "4 begincidrange\n<50> <40> 1\n<00> <00FF> 2\n<0000> <FFFF> 65000\n<60> <70> -1\nendcidrange\n"
            + "2 beginbfchar\n<41> 12\n<42> (B)\nendbfchar\n"
            + "2 beginbfrange\n<0050> <0040> <0041>\n<41> <43> [<0041>]\nendbfrange\n"
            + "unknownoperator 1 begincidchar <43> 3 endcidchar1 begincidchar <44> 4 endcidcharendcmap";

        yield return "1 begincodespacerange <00> <FF> 2 begincidrange <00> <0F> 1 1 beginbfchar <10> <0041> endcmap";
        yield return "/Unused usecmap\n1 begincodespacerange\n<8140> <FEFE>\n<00> <7F>\nendcodespacerange\n"
            + "1 beginnotdefrange\n<00> <7F> 1\nendnotdefrange\n1 beginnotdefchar\n<8140> 5\nendnotdefchar\n";
        yield return "1 usefont 5 usefont 1 beginusematrix endusematrix 1 beginrearrangedfont endrearrangedfont <<\n/Nested << /Deep [1 2 [3]] >>\n>> pop";
    }

    /// <summary>
    /// XMP packets (ISO 16684-1 §7) for the XML reader: namespaces declared on elements and attributes, default and prefixed
    /// namespaces, entities and character references, CDATA, comments, processing instructions, a DOCTYPE, empty elements,
    /// qualified and unqualified attributes, white space of every kind, then malformed markup each check refuses.
    /// </summary>
    private static IEnumerable<string> XmpPackets()
    {
        const string begin = "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>\n";
        const string end = "\n<?xpacket end=\"w\"?>";
        const string rdf = "http://www.w3.org/1999/02/22-rdf-syntax-ns#";
        yield return begin + "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"seed\">\n"
            + $"<rdf:RDF xmlns:rdf=\"{rdf}\">\n"
            + "<rdf:Description rdf:about=\"\" xmlns:dc=\"http://purl.org/dc/elements/1.1/\" xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\""
            + " xmp:CreatorTool=\"Seed &amp; &lt;tool&gt; &quot;1&quot; &apos;2&apos; &#65;&#x42;\" xmp:CreateDate='2026-12-14T10:00:00Z'>\n"
            + "<dc:title><rdf:Alt><rdf:li xml:lang=\"x-default\">A title</rdf:li><rdf:li xml:lang=\"de\">Ein Titel</rdf:li></rdf:Alt></dc:title>\n"
            + "<dc:creator><rdf:Seq><rdf:li>One</rdf:li><rdf:li><![CDATA[Two <b>&</b>]]></rdf:li></rdf:Seq></dc:creator>\n"
            + "<dc:subject><rdf:Bag><rdf:li>a</rdf:li><rdf:li/></rdf:Bag></dc:subject>\n"
            + "<!-- a comment -->\n<?php ignored?>\n"
            + "<xmp:Thumbnails><rdf:Description xmlns:t=\"http://ns.example/t/\" t:w=\"1\"><t:h>2</t:h></rdf:Description></xmp:Thumbnails>\n"
            + "<dc:description rdf:parseType=\"Resource\"><rdf:value>v</rdf:value></dc:description>\n"
            + "</rdf:Description>\n</rdf:RDF>\n</x:xmpmeta>" + end;

        yield return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE rdf:RDF [ <!ENTITY e \"x\"> ]>\n"
            + $"<rdf:RDF xmlns:rdf=\"{rdf}\" xmlns=\"http://ns.example/default/\"><Description xmlns=\"\" about=\"\"/></rdf:RDF>";
        yield return $"<RDF xmlns=\"{rdf}\"><Description\r\n\tabout=\"\"\r\n/><Description about=\"&#x1F600; &#128512;\"></Description></RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description xmlns:a=\"urn:a\" xmlns:b=\"urn:a\" a:x=\"1\" b:x=\"2\"/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description rdf:about=\"\" undeclared:x=\"1\"/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description a=\"1\" a=\"2\"/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description>&unknown; &#0; &#xD800; &#xFFFFFF;</rdf:Description></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description></rdf:Other></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description x=\"<\"/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description x=1/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><1bad/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><![CDATA[unterminated</rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><!-- unterminated </rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><?pi unterminated </rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><a:b xmlns:a=\"\"/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\" xmlns:xml=\"urn:wrong\" xmlns:xmlns=\"urn:x\"><rdf:Description xml:lang=\"en\"/></rdf:RDF>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\">text before<rdf:Description/>\u0001</rdf:RDF>";
        yield return $"<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><rdf:RDF xmlns:rdf=\"{rdf}\"/><rdf:RDF xmlns:rdf=\"{rdf}\"/></x:xmpmeta>";
        yield return "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"><other/></x:xmpmeta>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\"><rdf:Description>" + new string('a', 4096) + "</rdf:Description>";
        yield return $"<rdf:RDF xmlns:rdf=\"{rdf}\">" + string.Concat(Enumerable.Repeat("<rdf:li>", 300)) + "</rdf:RDF>";
    }

    /// <summary>
    /// FlateDecode data (RFC 1950, RFC 1951; ISO 32000-2 §7.4.4): zlib streams of stored, fixed-Huffman and dynamic blocks, several
    /// blocks, a preset dictionary, raw deflate without the zlib header, a wrong checksum, data cut before the final block, corrupt
    /// data after good output and trailing bytes after the end.
    /// </summary>
    private static IEnumerable<byte[]> FlateStreams()
    {
        byte[] text = Encoding.ASCII.GetBytes(string.Concat(Enumerable.Repeat("BT /F1 12 Tf 72 712 Td (Seed text) Tj ET\n", 200)));
        byte[] random = new byte[20000];
        new Random(617).NextBytes(random);
        foreach (CompressionLevel level in (CompressionLevel[])[CompressionLevel.NoCompression, CompressionLevel.Fastest, CompressionLevel.Optimal, CompressionLevel.SmallestSize])
        {
            yield return Zlib(text, level);
            yield return Zlib(random, level);
        }

        byte[] dynamic = Zlib(text, CompressionLevel.Optimal);
        yield return dynamic[2..^4]; // raw deflate
        byte[] checksum = (byte[])dynamic.Clone();
        checksum[^1] ^= 0xFF;
        yield return checksum;
        yield return dynamic[..(dynamic.Length / 2)];
        byte[] corrupt = (byte[])dynamic.Clone();
        for (int i = dynamic.Length / 2; i < dynamic.Length / 2 + 8; i++)
        {
            corrupt[i] = 0xFF;
        }

        yield return corrupt;
        yield return [.. dynamic, .. "trailing bytes\r\n"u8];

        // A fixed-Huffman block of "a" and end of block (BFINAL 1, BTYPE 01), and an empty stored block before it.
        yield return [0x78, 0x9C, 0x00, 0x00, 0x00, 0xFF, 0xFF, 0x4B, 0x04, 0x00, 0x00, 0x62, 0x00, 0x62];

        // FDICT set (RFC 1950 §2.2): a dictionary identifier the reader does not have.
        yield return [0x78, 0xBB, 0x12, 0x34, 0x56, 0x78, .. dynamic[2..]];

        // A reserved block type (BTYPE 11), and a header with a bad check value.
        yield return [0x78, 0x9C, 0x07, 0x00];
        yield return [0x78, 0x00, .. dynamic[2..]];
        yield return [0x08, 0x1D, .. dynamic[2..]];
    }

    /// <summary>
    /// Inputs of the <c>filter-sliced</c> target (four bytes choose the chain and predictor, the rest is the stream): every chain with
    /// long data, so the sliced decode pauses many times, under each predictor of TIFF 2 and PNG, with colors and depths that leave
    /// partial bytes.
    /// </summary>
    private static IEnumerable<byte[]> SlicedChains()
    {
        byte[] rows = new byte[64 * 1024];
        new Random(566).NextBytes(rows);
        for (int i = 0; i < rows.Length; i += 97)
        {
            rows[i] = (byte)(i % 5); // PNG row tags 0 to 4
        }

        byte[] flate = Zlib(rows, CompressionLevel.Fastest);
        byte[] lzw = Lzw(rows.AsSpan(0, 8192));
        byte[] hex = Encoding.ASCII.GetBytes(Convert.ToHexString(Zlib(rows.AsSpan(0, 16384).ToArray(), CompressionLevel.Optimal)) + ">");

        // Chain 0 is Flate with parameters, 1 LZW, 2 ASCIIHex then Flate, 3 Flate alone. Byte 1 is the predictor (index into 1, 2, 10,
        // 15, 3) and, divided by five, the colors; byte 2 the depth (1, 2, 4, 8, 16); byte 3 the columns less one.
        for (int predictor = 0; predictor < 5; predictor++)
        {
            yield return [0, (byte)(predictor + (5 * 2)), 3, 99, .. flate];
            yield return [0, (byte)(predictor + 5), 0, 13, .. flate];
            yield return [1, (byte)predictor, 4, 199, .. lzw];
            yield return [2, (byte)(predictor + 15), 1, 7, .. hex];
        }

        yield return [3, 0, 0, 0, .. flate];
        yield return [0, 1, 3, 49, .. flate[..(flate.Length / 3)]];
        yield return [0, 2, 3, 49, .. flate[..^4], 0xDE, 0xAD];
        yield return [1, 1, 3, 9, .. lzw[..(lzw.Length / 2)]];
        yield return [2, 0, 3, 0, .. "7 8 9 c z"u8, .. hex];

        // Stream dictionaries (Table 5) the chain reader repairs or refuses; the data after each is Flate, or hex of Flate, or data
        // inflating past the target's decoded-length limit. An odd total length also stops before an image filter.
        byte[] small = Zlib(rows.AsSpan(0, 2000).ToArray(), CompressionLevel.Optimal);
        byte[] smallHex = Encoding.ASCII.GetBytes(Convert.ToHexString(small) + ">");
        byte[] bomb = Zlib(new byte[2 << 20], CompressionLevel.Optimal);
        (string Dictionary, byte[] Data)[] streams =
        [
            ("<< /Filter /Fl >>", small),
            ("<< /Filter [/AHx /Fl] /DecodeParms << /Predictor 12 /Columns 5 >> >>", smallHex),
            ("<< /Filter [/FlateDecode] /DecodeParms << /Predictor 12 /Columns 5 >> >>", small),
            ("<< /Filter [/ASCIIHexDecode /FlateDecode] /DecodeParms [null] >>", smallHex),
            ("<< /Filter [/ASCIIHexDecode /FlateDecode] /DecodeParms [null << /Predictor 2 /Colors 3 /BitsPerComponent 8 /Columns 4 >> null] >>", smallHex),
            ("<< /Filter [/FlateDecode 5] >>", small),
            ("<< /Filter 5 >>", small),
            ("<< /Filter /FlateDecode /DecodeParms [<< /Predictor 2 /Colors 3 /Columns 4 >>] >>", small),
            ("<< /Filter /FlateDecode /DecodeParms [] >>", small),
            ("<< /Filter /FlateDecode /DecodeParms 7 >>", small),
            ("<< /Filter [/FlateDecode] /DecodeParms 7 >>", small),
            ("<< /Filter [/FlateDecode] /DecodeParms [7] >>", small),
            ("<< /Filter [/Crypt /FlateDecode] /DecodeParms [<< /Name /Identity >> null] >>", small),
            ("<< /Filter [/FlateDecode /Crypt] >>", small),
            ("<< /Filter /Crypt /DecodeParms << /Name /StdCF >> >>", small),
            ("<< /Filter /Crypt >>", small),
            ("<< /Filter /BroadsideUnknownDecode >>", small),
            ("<< /Filter [/FlateDecode /BroadsideUnknownDecode] >>", small),
            ("<< /Filter [/FlateDecode /DCTDecode] >>", small),
            ("<< /Filter [/FlateDecode /DCTDecode] >>", [.. small, 0]),
            ("<< /Filter /DCTDecode >>", [0xFF, 0xD8, 0xFF, 0xD9]),
            ("<< /Filter /DCTDecode >>", [0xFF, 0xD8, 0xFF, 0xD9, 0]),
            ("<< /F (external.bin) /Filter /FlateDecode >>", small),
            ("<< /F (external.bin) >>", small),
            ("<< >>", small),
            ("<< /Filter [/RunLengthDecode /LZWDecode] /DecodeParms [null << /EarlyChange 0 /Predictor 15 /Columns 3 >>] >>", [2, .. "abc"u8, 254, (byte)'d', 128]),
            ("<< /Filter [/ASCII85Decode /FlateDecode] /DecodeParms [null << /Predictor 10 /Colors 2 /BitsPerComponent 4 /Columns 9 >>] >>", "<~z!!~>"u8.ToArray()),
            ("<< /Filter /FlateDecode >>", bomb),
            ("<< /Filter /FlateDecode /DecodeParms << /Predictor 2 /BitsPerComponent 16 /Colors 4 /Columns 2 >> >>", bomb),
            ("<< /Filter [/FlateDecode /FlateDecode] >>", Zlib(small, CompressionLevel.Fastest)),
        ];
        foreach ((string dictionary, byte[] data) in streams)
        {
            yield return [.. Encoding.ASCII.GetBytes(dictionary + "\nstream\r\n"), .. data];
        }
    }

    /// <summary>
    /// Mesh data of every type (ISO 32000-2 §8.7.4.5.5 to §8.7.4.5.8) in the target's layout: the first six bytes choose the type,
    /// field widths, value count and lattice width; edge flags 0 to 3 for types 4, 6 and 7, Indexed palettes, odd widths, and data
    /// cut in the middle of a vertex.
    /// </summary>
    private static IEnumerable<byte[]> Meshes()
    {
        // Byte 0: type 4 + (b & 3), b & 4 odd widths, b & 8 Indexed; byte 1 coordinate width (index into 1, 2, 4, 8, 12, 16, 24, 32);
        // byte 2 component width (index into 1, 2, 4, 8, 12, 16); byte 3 flag width (index into 2, 4, 8); byte 4 values less one;
        // byte 5 the lattice width less two.
        var random = new Random(79);
        for (int type = 0; type < 4; type++)
        {
            foreach ((byte coordinates, byte components, byte flags, byte values) in ((byte, byte, byte, byte)[])[(3, 3, 2, 0), (5, 3, 2, 2), (7, 5, 0, 3), (4, 1, 1, 1)])
            {
                yield return [(byte)type, coordinates, components, flags, values, 2, .. Vertices(type, coordinates, components, flags, values + 1, random)];
                yield return [(byte)(type | 8), coordinates, components, flags, 0, 3, .. Vertices(type, coordinates, components, flags, 1, random)];
            }

            // Odd widths: 1 + b % 32 bits for each field.
            yield return [(byte)(type | 4), 10, 6, 1, 1, 1, .. Bytes(random, 600)];
            yield return [(byte)(type | 4 | 8), 31, 2, 2, 0, 4, .. Bytes(random, 600)];

            // Cut mid-vertex.
            byte[] cut = Vertices(type, 3, 3, 2, 1, random);
            yield return [(byte)type, 3, 3, 2, 0, 2, .. cut[..(cut.Length / 2 + 1)]];
        }
    }

    /// <summary>
    /// Eight-bit coordinates, components and flags for a mesh of the given layout: for types 4, 6 and 7 a run of vertices or patches
    /// whose flags go 0, 1, 2, 3 in turn (each new figure, then sharing one, two or three of the last), for type 5 a lattice.
    /// </summary>
    private static byte[] Vertices(int type, int coordinates, int components, int flags, int values, Random random)
    {
        var bytes = new List<byte>();
        int coordinateBytes = Width(coordinates, [1, 2, 4, 8, 12, 16, 24, 32]);
        int componentBytes = Width(components, [1, 2, 4, 8, 12, 16]);
        int flagBytes = Width(flags, [2, 4, 8]);
        int shading = 4 + type;
        int figures = 12;
        for (int figure = 0; figure < figures; figure++)
        {
            int flag = figure == 0 ? 0 : figure % 4;
            int points = shading switch
            {
                4 or 5 => 1,
                6 => flag == 0 ? 12 : 8,
                _ => flag == 0 ? 16 : 12,
            };
            int colors = shading switch
            {
                4 or 5 => 1,
                _ => flag == 0 ? 4 : 2,
            };
            if (shading != 5)
            {
                bytes.AddRange(new byte[flagBytes]);
                bytes[^1] = (byte)(shading == 4 ? Math.Min(flag, 2) : flag);
            }

            for (int p = 0; p < points * 2; p++)
            {
                bytes.AddRange(Bytes(random, coordinateBytes));
            }

            for (int c = 0; c < colors * values; c++)
            {
                bytes.AddRange(Bytes(random, componentBytes));
            }
        }

        return [.. bytes];

        static int Width(int index, ReadOnlySpan<int> widths) => (widths[index % widths.Length] + 7) / 8;
    }

    private static byte[] Bytes(Random random, int count)
    {
        byte[] bytes = new byte[count];
        random.NextBytes(bytes);
        return bytes;
    }

    private static byte[] Zlib(byte[] data, CompressionLevel level)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, level))
        {
            zlib.Write(data);
        }

        return output.ToArray();
    }

    /// <summary>LZW codes (ISO 32000-2 §7.4.4.2, EarlyChange 1) for <paramref name="data"/>: a clear code, the bytes, end of data.</summary>
    private static byte[] Lzw(ReadOnlySpan<byte> data)
    {
        var dictionary = new Dictionary<(int Prefix, byte Next), int>();
        var output = new List<byte>();
        int buffer = 0;
        int bits = 0;
        int width = 9;
        int next = 258;
        void Emit(int code)
        {
            buffer = (buffer << width) | code;
            bits += width;
            while (bits >= 8)
            {
                output.Add((byte)(buffer >> (bits - 8)));
                bits -= 8;
            }

            buffer &= (1 << bits) - 1;
        }

        Emit(256);
        int prefix = -1;
        foreach (byte b in data)
        {
            if (prefix < 0)
            {
                prefix = b;
                continue;
            }

            if (dictionary.TryGetValue((prefix, b), out int code))
            {
                prefix = code;
                continue;
            }

            Emit(prefix);
            dictionary[(prefix, b)] = next++;
            // EarlyChange 1 (the default): the code width grows one code early.
            if (next + 1 >= (1 << width) && width < 12)
            {
                width++;
            }

            if (next >= 4094)
            {
                Emit(256);
                dictionary.Clear();
                next = 258;
                width = 9;
            }

            prefix = b;
        }

        if (prefix >= 0)
        {
            Emit(prefix);
        }

        Emit(257);
        if (bits > 0)
        {
            output.Add((byte)(buffer << (8 - bits)));
        }

        return [.. output];
    }
}
