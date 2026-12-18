using Broadside.Diagnostics;
using Broadside.Fonts;
using Broadside.Html.Css;
using Broadside.Layout.Flow;

namespace Broadside.Html.Layout;

/// <summary>
/// Picks the font of a <c>font-family</c> list: the first family that is an <c>@font-face</c> loaded through the resolver, one of
/// the standard families (by generic name or by a common metric-compatible name), or Times when none is. Families are never looked
/// up on the system, so the output does not depend on the machine.
/// </summary>
/// <remarks>
/// CSS 2.1 §15.3 (font family, generic families) and CSS Fonts Level 3 §4 (<c>@font-face</c>: <c>font-family</c>, <c>src</c> with
/// TrueType and OpenType programs and WOFF and WOFF2 fonts, <c>font-weight</c> and <c>font-style</c> selecting the face).
/// </remarks>
internal sealed class FontCatalog
{
    private static readonly Dictionary<string, Standard14Family> Standard = new(StringComparer.OrdinalIgnoreCase)
    {
        ["serif"] = Standard14Family.Times,
        ["times"] = Standard14Family.Times,
        ["times new roman"] = Standard14Family.Times,
        ["liberation serif"] = Standard14Family.Times,
        ["sans-serif"] = Standard14Family.Helvetica,
        ["system-ui"] = Standard14Family.Helvetica,
        ["helvetica"] = Standard14Family.Helvetica,
        ["arial"] = Standard14Family.Helvetica,
        ["liberation sans"] = Standard14Family.Helvetica,
        ["monospace"] = Standard14Family.Courier,
        ["courier"] = Standard14Family.Courier,
        ["courier new"] = Standard14Family.Courier,
        ["liberation mono"] = Standard14Family.Courier,
    };

    private readonly Dictionary<Standard14Family, FontFamily> _standard = [];
    private readonly Dictionary<string, FontFamily> _faces = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, FontFamily> _resolved = new(StringComparer.Ordinal);

    /// <summary>Loads the <c>@font-face</c> rules of <paramref name="conversion"/>'s sheets.</summary>
    public FontCatalog(HtmlConversion conversion)
    {
        var slots = new Dictionary<string, ReadOnlyMemory<byte>[]>(StringComparer.OrdinalIgnoreCase);
        foreach (IReadOnlyList<CssDeclaration> face in conversion.Sheets.SelectMany(static s => s.FontFaces))
        {
            string? family = null;
            IReadOnlyList<CssComponent>? src = null;
            bool bold = false, italic = false;
            foreach (CssDeclaration descriptor in face)
            {
                List<CssComponent> value = CssParser.Trim([.. descriptor.Value]);
                switch (descriptor.Property)
                {
                    case "font-family" when value.Count > 0:
                        family = value[0].Token.Kind == CssTokenKind.String ? value[0].Token.Value
                            : string.Join(' ', value.Where(static c => c.Token.Kind == CssTokenKind.Ident).Select(static c => c.Token.Value));
                        break;
                    case "src":
                        src = value;
                        break;
                    case "font-weight" when value.Count > 0:
                        bold = value[0].Token.IsIdent("bold") || (value[0].Token.Kind == CssTokenKind.Number && value[0].Token.Number >= 600);
                        break;
                    case "font-style" when value.Count > 0:
                        italic = value[0].Token.IsIdent("italic") || value[0].Token.IsIdent("oblique");
                        break;
                }
            }

            if (family is not { Length: > 0 } || src is null || Load(src, conversion) is not { } program)
            {
                continue;
            }

            if (!slots.TryGetValue(family, out ReadOnlyMemory<byte>[]? faces))
            {
                slots[family] = faces = new ReadOnlyMemory<byte>[4];
            }

            faces[(bold ? 1 : 0) + (italic ? 2 : 0)] = program;
        }

        foreach ((string family, ReadOnlyMemory<byte>[] faces) in slots)
        {
            ReadOnlyMemory<byte> regular = faces.FirstOrDefault(static f => !f.IsEmpty);
            _faces[family] = FontFamily.FromPrograms(faces[0].IsEmpty ? regular : faces[0], faces[1], faces[2], faces[3]);
        }
    }

    /// <summary>Returns the family for <paramref name="families"/>.</summary>
    public FontFamily Resolve(string[] families)
    {
        string key = string.Join('\u0001', families);
        if (_resolved.TryGetValue(key, out FontFamily? cached))
        {
            return cached;
        }

        FontFamily? result = null;
        int first = 0;
        for (; first < families.Length && result is null; first++)
        {
            result = Find(families[first]);
        }

        result ??= StandardFamily(Standard14Family.Times);
        if (_faces.ContainsValue(result))
        {
            // A loaded font may lack glyphs, even the space or the question mark the builder draws for a missing one: the later
            // families, and the default family last, supply them (CSS Fonts: a character missing from a font falls back along the
            // list). The standard families cover the same characters as each other, so they need no chain.
            var chain = new List<FontFamily> { result };
            foreach (string name in families.AsSpan(first))
            {
                if (Find(name) is { } next && !chain.Contains(next))
                {
                    chain.Add(next);
                    result = result.WithFallback(next);
                }
            }

            FontFamily fallback = StandardFamily(Standard14Family.Times);
            if (!chain.Contains(fallback))
            {
                result = result.WithFallback(fallback);
            }
        }

        _resolved[key] = result;
        return result;
    }

    private FontFamily? Find(string name) =>
        _faces.TryGetValue(name, out FontFamily? face) ? face
        : Standard.TryGetValue(name, out Standard14Family standard) ? StandardFamily(standard)
        : null;

    private FontFamily StandardFamily(Standard14Family family)
    {
        if (!_standard.TryGetValue(family, out FontFamily? result))
        {
            _standard[family] = result = FontFamily.Standard(family);
        }

        return result;
    }

    /// <summary>
    /// Loads the first <c>url()</c> of a <c>src</c> list that holds a TrueType or OpenType program, or a WOFF or WOFF2 font, which is
    /// decoded to the program it wraps (WOFF File Format 1.0 §3; WOFF File Format 2.0 §3).
    /// </summary>
    private static ReadOnlyMemory<byte>? Load(IReadOnlyList<CssComponent> src, HtmlConversion conversion)
    {
        foreach (List<CssComponent> source in CssParser.SplitOnCommas(src))
        {
            string? url = null;
            foreach (CssComponent component in source)
            {
                if (component.Token.Kind == CssTokenKind.Url && !component.IsFunction)
                {
                    url = component.Token.Value;
                }
                else if (component.IsFunctionNamed("url") && component.Children!.FirstOrDefault(static c => c.Token.Kind == CssTokenKind.String) is { } argument)
                {
                    url = argument.Token.Value;
                }
                else if (component.IsFunctionNamed("local"))
                {
                    conversion.Report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, "local() fonts (system fonts are not used)");
                }
            }

            if (url is null || conversion.Resources.Load(url) is not { } bytes)
            {
                continue;
            }

            if (IsFontProgram(bytes.Span))
            {
                if (Embeds(bytes))
                {
                    return bytes;
                }

                conversion.Report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, "a font program that cannot be embedded (damaged, or with no Unicode character map)");
                continue;
            }

            if (WebFont.Detect(bytes.Span) is not null)
            {
                var context = new FontProgramContext();
                byte[]? sfnt = WebFont.Decode(bytes.Span, context);
                foreach (Diagnostic diagnostic in context.Diagnostics)
                {
                    conversion.Report.Forward(diagnostic);
                }

                if (sfnt is not null)
                {
                    return sfnt;
                }

                conversion.Report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, "WOFF and WOFF2 fonts that could not be decoded");
                continue;
            }

            conversion.Report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, "fonts other than TrueType, OpenType, WOFF and WOFF2");
        }

        return null;
    }

    /// <summary>Whether the builder can embed <paramref name="program"/>: it is embedded once in a document of its own (untrusted input).</summary>
    private static bool Embeds(ReadOnlyMemory<byte> program)
    {
        try
        {
            using PdfDocument trial = PdfDocument.Create();
            _ = FontFamily.FromPrograms(program).Embed(trial);
            return true;
        }
        catch (Exception exception) when (exception is not (OutOfMemoryException or StackOverflowException or InsufficientExecutionStackException))
        {
            return false;
        }
    }

    private static bool IsFontProgram(ReadOnlySpan<byte> bytes) =>
        bytes.StartsWith((ReadOnlySpan<byte>)[0, 1, 0, 0]) || bytes.StartsWith("OTTO"u8) || bytes.StartsWith("true"u8);
}
