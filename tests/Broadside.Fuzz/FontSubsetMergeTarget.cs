namespace Broadside.Fuzz;

/// <summary>
/// The <c>font-subset-merge</c> target (issue #731): the input is a whole file, saved once as it is and once with
/// <see cref="PdfSaveOptions.MergeFontSubsets"/>. Invariants: neither save throws; both saved files reopen with the same number of
/// pages; and every glyph a page shows in a font that shows its code (a glyph other than 0) extracts the same text and advances the
/// same from both, so no merge changes what a code means (the corpus files <c>duplicate-font-subsets.pdf</c> and <c>duplicate-simple-font-subsets.pdf</c> seed merges of every kind).
/// </summary>
/// <remarks>ISO 32000-2 §9.9.2, §9.6.5, §9.7.4 and §9.10.</remarks>
internal static class FontSubsetMergeTarget
{
    public static void Target(ReadOnlySpan<byte> data)
    {
        using PdfDocument? document = FuzzTargets.OpenOrNull(data);
        if (document is null)
        {
            return;
        }

        byte[] plain;
        try
        {
            plain = Save(document, new PdfSaveOptions());
        }
        catch (NotSupportedException)
        {
            // The documented outcome for what a save cannot write (data its credentials do not decrypt, an integrity MAC it cannot keep).
            return;
        }

        // The save that could write the document as it is writes it with its fonts merged.
        byte[] merged = Save(document, new PdfSaveOptions().WithMergeFontSubsets(true));
        using PdfDocument? left = FuzzTargets.OpenOrNull(plain);
        using PdfDocument? right = FuzzTargets.OpenOrNull(merged);
        if (left is null || right is null || left.Pages.Count != right.Pages.Count)
        {
            throw new InvalidOperationException("The merged save does not reopen with the pages of the plain save.");
        }

        for (int index = 0; index < Math.Min(left.Pages.Count, 8); index++)
        {
            Text.TextPage before = left.Pages[index].ExtractText();
            Text.TextPage after = right.Pages[index].ExtractText();
            if (before.Glyphs.Count != after.Glyphs.Count)
            {
                throw new InvalidOperationException($"Page {index + 1} extracts {after.Glyphs.Count} glyphs after the fonts merged, {before.Glyphs.Count} before.");
            }

            for (int glyph = 0; glyph < before.Glyphs.Count; glyph++)
            {
                // A code its own font draws as glyph 0 is not one the font shows (FontSubsetMerge: "shown" comes from the font's own
                // objects), so the merged font may give it another font's glyph, width and text.
                Text.TextGlyph old = before.Glyphs[glyph];
                Text.TextGlyph now = after.Glyphs[glyph];
                if (!Shows(old))
                {
                    continue;
                }

                string oldText = before.Text.Substring(old.TextStart, old.TextLength);
                string newText = after.Text.Substring(now.TextStart, now.TextLength);
                if (!string.Equals(oldText, newText, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Glyph {glyph} of page {index + 1} extracts \"{newText}\" after the fonts merged, \"{oldText}\" before.");
                }

                if (Math.Abs(old.Advance.X - now.Advance.X) > 1e-6 || Math.Abs(old.Advance.Y - now.Advance.Y) > 1e-6)
                {
                    throw new InvalidOperationException($"Glyph {glyph} of page {index + 1} advances otherwise after the fonts merged.");
                }
            }
        }
    }

    /// <summary>
    /// Whether the glyph's own font selects a glyph other than 0 for its code (an embedded program's glyph, §9.6.5, §9.7.4.2) that
    /// is not a blank of width 0 (a Type 0 font's CID: a blank of the default width). FontSubsetMerge takes a simple font's code whose glyph draws nothing, has width 0 and has no
    /// ToUnicode entry for one its subset left out, as a subset writes it, and lets another font's glyph, width and text replace it
    /// (1.1.0-rc.1 fuzz run; listed in docs/known-limitations.md).
    /// </summary>
    private static bool Shows(Text.TextGlyph glyph) => glyph.Font switch
    {
        Fonts.PdfTrueTypeFont font => font.Program is not null && font.GetGlyphId((byte)glyph.CharacterCode) is > 0 and int id && !Blank(font, id, (byte)glyph.CharacterCode),
        Fonts.PdfType1Font font => font.Program is not null && font.GetGlyphId((byte)glyph.CharacterCode) is > 0 and int id && !Blank(font, id, (byte)glyph.CharacterCode),
        Fonts.PdfType0Font { DescendantFont: { Program: not null } descendant } type0 => Cid(type0, glyph) is int cid && descendant.GetGlyphId(cid) is > 0 and int id && !Blank(type0, descendant, cid, id),
        _ => true,
    };

    /// <summary>
    /// The CID a Type 0 font's CMap selects for the glyph's code, or <see langword="null"/> for a code in no codespace range of the
    /// CMap (§9.7.6.3: an invalid code, such as the odd last byte of a string shown in an Identity-H font, shows the glyph of CID 0,
    /// which no font shows). The code's value is not its CID: text extraction still reads an invalid code's value in the ToUnicode
    /// CMap, under another code length, so a merged ToUnicode CMap that lists that value for a CID another font shows gives it that
    /// font's text (issue #1014; listed in docs/known-limitations.md).
    /// </summary>
    private static int? Cid(Fonts.PdfType0Font font, Text.TextGlyph glyph)
    {
        if (glyph.CodeLength is < 1 or > 4)
        {
            return null;
        }

        Span<byte> bytes = stackalloc byte[glyph.CodeLength];
        for (int index = 0; index < bytes.Length; index++)
        {
            bytes[index] = (byte)(glyph.CharacterCode >> (8 * (bytes.Length - 1 - index)));
        }

        Fonts.CharacterCode code = font.Encoding.ReadCode(bytes);
        return code.IsValid && code.Length == glyph.CodeLength ? font.Encoding.GetCid(code) : null;
    }

    /// <summary>Whether a simple font's code draws nothing, advances nothing and has no ToUnicode entry.</summary>
    private static bool Blank(Fonts.PdfSimpleFont font, int glyph, byte code)
    {
        Span<char> buffer = stackalloc char[Fonts.FontUnicode.MaxLength];
        return font.GetWidth(code) == 0
            && font.ToUnicodeMap?.TryMap(code, 1, buffer, out _, out _) is not true
            && font.Program!.GetOutline(glyph, new Fonts.GlyphOutline()) == Fonts.GlyphOutlineStatus.Empty;
    }

    /// <summary>
    /// Whether a Type 0 font's CID draws nothing, has no width of its own (no <c>W</c> entry: the default width) and has no
    /// ToUnicode entry: FontSubsetMerge takes such a CID as one the subset left out, as it does a simple font's blank code, and lets
    /// another font of the set that shows it give it its glyph, width and text (1.1.0-rc.1 fuzz run 48654281359; listed in
    /// docs/known-limitations.md). When no font of the set shows it, the merge keeps the text extraction read for it.
    /// </summary>
    private static bool Blank(Fonts.PdfType0Font font, Fonts.PdfCidFont descendant, int cid, int glyph)
    {
        Span<char> buffer = stackalloc char[Fonts.FontUnicode.MaxLength];
        return descendant.GetWidth(cid) == descendant.DefaultWidth
            && font.ToUnicodeMap?.TryMap((uint)cid, 2, buffer, out _, out _) is not true
            && descendant.Program!.GetOutline(glyph, new Fonts.GlyphOutline()) == Fonts.GlyphOutlineStatus.Empty;
    }

    private static byte[] Save(PdfDocument document, PdfSaveOptions options)
    {
        using var output = new MemoryStream();
        document.Save(output, options.WithUpdateModificationDate(false));
        return output.ToArray();
    }
}
