using System.Collections.Frozen;
using System.Globalization;

namespace Broadside.Html.Css;

/// <summary>An RGB color with alpha, each channel 0 to 1.</summary>
/// <param name="Red">The red channel.</param>
/// <param name="Green">The green channel.</param>
/// <param name="Blue">The blue channel.</param>
/// <param name="Alpha">The opacity; 0 is transparent.</param>
internal readonly record struct CssColor(double Red, double Green, double Blue, double Alpha)
{
    /// <summary>Gets black.</summary>
    public static CssColor Black { get; } = new(0, 0, 0, 1);

    /// <summary>Gets a value indicating whether the color is fully transparent.</summary>
    public bool IsTransparent => Alpha <= 0;
}

/// <summary>What lengths are resolved against: the element's font size, the root's, and the base of percentages.</summary>
/// <param name="FontSize">The font size em is relative to, in points.</param>
/// <param name="RootFontSize">The root element's font size, for rem, in points.</param>
/// <param name="PercentBase">What 100% is, in points, or NaN where percentages do not resolve.</param>
internal readonly record struct CssLengthContext(double FontSize, double RootFontSize, double PercentBase);

/// <summary>
/// Reads CSS values: lengths in every absolute and font-relative unit, percentages, <c>calc()</c> expressions of them, colors
/// (keywords, hexadecimal, <c>rgb()</c>, <c>hsl()</c>) and <c>var()</c> substitution.
/// </summary>
/// <remarks>
/// CSS Values and Units Level 3 §5 (lengths: 1in = 2.54cm = 25.4mm = 101.6Q = 72pt = 6pc = 96px), §4.5 (percentages), §8.1
/// (<c>calc()</c>, nested at most 32 deep); CSS 2.1 §4.3.6 (colors) and the color keywords of CSS Color Level 3; CSS Custom
/// Properties Level 1 §3 (<c>var()</c>, with the length guard of §3.3).
/// </remarks>
internal static class CssValues
{
    /// <summary>The deepest nesting of <c>calc()</c> read.</summary>
    public const int MaxCalcDepth = 32;

    /// <summary>The most component values a <c>var()</c> substitution may produce (CSS Custom Properties Level 1 §3.3).</summary>
    public const int MaxSubstitutedComponents = 4096;

    /// <summary>The deepest chain of <c>var()</c> references followed.</summary>
    public const int MaxVarDepth = 16;

    private static readonly FrozenDictionary<string, CssColor> Named = CreateNamedColors();

    /// <summary>Reads a length, percentage (against <see cref="CssLengthContext.PercentBase"/>) or <c>calc()</c>, in points.</summary>
    public static bool TryLength(CssComponent component, CssLengthContext context, out double points) =>
        TryLength(component, context, 0, out points);

    private static bool TryLength(CssComponent component, CssLengthContext context, int depth, out double points)
    {
        points = 0;
        if (component.IsFunction)
        {
            return component.IsFunctionNamed("calc") && depth < MaxCalcDepth && TryCalc(component.Children!, context, depth + 1, out points);
        }

        if (component.Block == '(')
        {
            return depth < MaxCalcDepth && TryCalc(component.Children!, context, depth + 1, out points);
        }

        CssToken token = component.Token;
        switch (token.Kind)
        {
            case CssTokenKind.Number when token.Number == 0:
                return true;
            case CssTokenKind.Percentage when !double.IsNaN(context.PercentBase):
                points = token.Number * context.PercentBase / 100;
                return double.IsFinite(points);
            case CssTokenKind.Dimension:
                double? scale = token.Value.ToLowerInvariant() switch
                {
                    "px" => 0.75,
                    "pt" => 1,
                    "pc" => 12,
                    "in" => 72,
                    "cm" => 72 / 2.54,
                    "mm" => 72 / 25.4,
                    "q" => 72 / 101.6,
                    "em" => context.FontSize,
                    "rem" => context.RootFontSize,
                    "ex" => context.FontSize / 2,
                    "ch" => context.FontSize / 2,
                    _ => null,
                };
                if (scale is null)
                {
                    return false;
                }

                points = token.Number * scale.Value;
                return double.IsFinite(points);
            default:
                return false;
        }
    }

    /// <summary>Evaluates a <c>calc()</c> sum (CSS Values and Units Level 3 §8.1.1): products joined by <c>+</c> and <c>-</c>.</summary>
    private static bool TryCalc(IReadOnlyList<CssComponent> arguments, CssLengthContext context, int depth, out double points)
    {
        points = 0;
        List<CssComponent> items = [.. arguments.Where(static c => !(c.Token.Kind == CssTokenKind.WhiteSpace && c.Block == '\0' && !c.IsFunction))];
        int index = 0;
        if (!TryProduct(items, ref index, context, depth, out double total, out bool isLength))
        {
            return false;
        }

        while (index < items.Count)
        {
            CssToken op = items[index].Token;
            bool plus = op.IsDelim('+');
            bool minus = op.IsDelim('-');
            CssComponent? signed = null;

            // "a -1px" tokenizes the sign into the number; read it as a subtraction of 1px.
            if (!plus && !minus && op.Kind is CssTokenKind.Dimension or CssTokenKind.Number or CssTokenKind.Percentage && op.Number < 0)
            {
                signed = items[index];
            }
            else if (!plus && !minus)
            {
                return false;
            }

            if (signed is null)
            {
                index++;
            }

            if (!TryProduct(items, ref index, context, depth, out double term, out bool termIsLength) || termIsLength != isLength)
            {
                return false;
            }

            total = minus ? total - term : total + term;
        }

        points = total;
        return isLength && double.IsFinite(points);
    }

    private static bool TryProduct(List<CssComponent> items, ref int index, CssLengthContext context, int depth, out double value, out bool isLength)
    {
        if (!TryFactor(items, ref index, context, depth, out value, out isLength))
        {
            return false;
        }

        while (index < items.Count && (items[index].Token.IsDelim('*') || items[index].Token.IsDelim('/')))
        {
            bool divide = items[index].Token.IsDelim('/');
            index++;
            if (!TryFactor(items, ref index, context, depth, out double factor, out bool factorIsLength))
            {
                return false;
            }

            if (divide)
            {
                if (factorIsLength || factor == 0)
                {
                    return false;
                }

                value /= factor;
            }
            else
            {
                if (isLength && factorIsLength)
                {
                    return false;
                }

                value *= factor;
                isLength |= factorIsLength;
            }
        }

        return true;
    }

    private static bool TryFactor(List<CssComponent> items, ref int index, CssLengthContext context, int depth, out double value, out bool isLength)
    {
        value = 0;
        isLength = false;
        if (index >= items.Count)
        {
            return false;
        }

        CssComponent item = items[index++];
        if (item.Token.Kind == CssTokenKind.Number && item.Block == '\0' && !item.IsFunction)
        {
            value = item.Token.Number;
            return true;
        }

        isLength = true;
        return TryLength(item, context, depth, out value);
    }

    /// <summary>Reads a color: a keyword, <c>transparent</c>, <c>currentColor</c>, <c>#rgb[a]</c>, <c>#rrggbb[aa]</c>, <c>rgb[a]()</c> or <c>hsl[a]()</c>.</summary>
    public static bool TryColor(CssComponent component, CssColor current, out CssColor color)
    {
        color = default;
        if (component.IsFunction)
        {
            string name = component.Token.Value.ToLowerInvariant();
            List<double>? channels = ReadChannels(component.Children!, name.StartsWith("hsl", StringComparison.Ordinal));
            if (channels is null || channels.Count is < 3 or > 4)
            {
                return false;
            }

            double alpha = channels.Count == 4 ? Math.Clamp(channels[3], 0, 1) : 1;
            switch (name)
            {
                case "rgb" or "rgba":
                    color = new CssColor(Math.Clamp(channels[0], 0, 255) / 255, Math.Clamp(channels[1], 0, 255) / 255, Math.Clamp(channels[2], 0, 255) / 255, alpha);
                    return true;
                case "hsl" or "hsla":
                    (double r, double g, double b) = HslToRgb(channels[0], Math.Clamp(channels[1], 0, 100) / 100, Math.Clamp(channels[2], 0, 100) / 100);
                    color = new CssColor(r, g, b, alpha);
                    return true;
                default:
                    return false;
            }
        }

        CssToken token = component.Token;
        if (token.Kind == CssTokenKind.Hash)
        {
            return TryHex(token.Value, out color);
        }

        if (token.Kind != CssTokenKind.Ident)
        {
            return false;
        }

        string keyword = token.Value.ToLowerInvariant();
        if (keyword == "currentcolor")
        {
            color = current;
            return true;
        }

        if (keyword == "transparent")
        {
            color = new CssColor(0, 0, 0, 0);
            return true;
        }

        return Named.TryGetValue(keyword, out color);
    }

    /// <summary>Reads the channels of <c>rgb()</c> or <c>hsl()</c>, comma- or space-separated, an alpha after a slash; percentages of 255 for rgb.</summary>
    private static List<double>? ReadChannels(IReadOnlyList<CssComponent> arguments, bool hsl)
    {
        var values = new List<double>();
        foreach (CssComponent argument in arguments)
        {
            CssToken token = argument.Token;
            if (argument.Block != '\0' || argument.IsFunction)
            {
                return null;
            }

            switch (token.Kind)
            {
                case CssTokenKind.WhiteSpace or CssTokenKind.Comma:
                    continue;
                case CssTokenKind.Delim when token.Value == "/":
                    continue;
                case CssTokenKind.Number:
                    values.Add(token.Number);
                    break;
                case CssTokenKind.Percentage:
                    values.Add(values.Count == 3 ? token.Number / 100 : hsl ? token.Number : token.Number * 2.55);
                    break;
                case CssTokenKind.Dimension when hsl && values.Count == 0 && token.Value.Equals("deg", StringComparison.OrdinalIgnoreCase):
                    values.Add(token.Number);
                    break;
                default:
                    return null;
            }
        }

        return values;
    }

    private static (double R, double G, double B) HslToRgb(double hue, double saturation, double lightness)
    {
        hue = ((hue % 360) + 360) % 360 / 360;
        double t2 = lightness <= 0.5 ? lightness * (saturation + 1) : lightness + saturation - (lightness * saturation);
        double t1 = (lightness * 2) - t2;
        return (Channel(t1, t2, hue + (1.0 / 3)), Channel(t1, t2, hue), Channel(t1, t2, hue - (1.0 / 3)));

        static double Channel(double t1, double t2, double h)
        {
            if (h < 0)
            {
                h += 1;
            }

            if (h > 1)
            {
                h -= 1;
            }

            return h * 6 < 1 ? t1 + ((t2 - t1) * h * 6) : h * 2 < 1 ? t2 : h * 3 < 2 ? t1 + ((t2 - t1) * ((2.0 / 3) - h) * 6) : t1;
        }
    }

    private static bool TryHex(string hex, out CssColor color)
    {
        color = default;
        if (hex.Length is not (3 or 4 or 6 or 8) || !hex.All(char.IsAsciiHexDigit))
        {
            return false;
        }

        int Digit(int i) => int.Parse(hex.AsSpan(i, 1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        int Pair(int i) => int.Parse(hex.AsSpan(i, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        if (hex.Length <= 4)
        {
            color = new CssColor(Digit(0) * 17 / 255.0, Digit(1) * 17 / 255.0, Digit(2) * 17 / 255.0, hex.Length == 4 ? Digit(3) * 17 / 255.0 : 1);
        }
        else
        {
            color = new CssColor(Pair(0) / 255.0, Pair(2) / 255.0, Pair(4) / 255.0, hex.Length == 8 ? Pair(6) / 255.0 : 1);
        }

        return true;
    }

    /// <summary>Whether <paramref name="value"/> holds a <c>var()</c> anywhere.</summary>
    public static bool ContainsVar(IReadOnlyList<CssComponent> value)
    {
        foreach (CssComponent component in value)
        {
            if (component.IsFunctionNamed("var"))
            {
                return true;
            }

            if (component.Children is { } children && ContainsVar(children))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Replaces every <c>var(--name[, fallback])</c> in <paramref name="value"/>; null when a reference is invalid at computed-value
    /// time (an unknown name without fallback, a cycle, or a result past the length guard), which makes the declaration invalid.
    /// </summary>
    public static List<CssComponent>? Substitute(IReadOnlyList<CssComponent> value, Func<string, IReadOnlyList<CssComponent>?> lookup, int depth = 0)
    {
        int produced = 0;
        return Substitute(value, lookup, depth, ref produced);
    }

    private static List<CssComponent>? Substitute(IReadOnlyList<CssComponent> value, Func<string, IReadOnlyList<CssComponent>?> lookup, int depth, ref int produced)
    {
        if (depth > MaxVarDepth)
        {
            return null;
        }

        var result = new List<CssComponent>(value.Count);
        foreach (CssComponent component in value)
        {
            if (++produced > MaxSubstitutedComponents)
            {
                return null;
            }

            if (component.IsFunctionNamed("var"))
            {
                List<CssComponent> arguments = CssParser.Trim([.. component.Children!]);
                if (arguments.Count == 0 || arguments[0].Token.Kind != CssTokenKind.Ident || !arguments[0].Token.Value.StartsWith("--", StringComparison.Ordinal))
                {
                    return null;
                }

                IReadOnlyList<CssComponent>? replacement = lookup(arguments[0].Token.Value);
                if (replacement is null)
                {
                    int comma = arguments.FindIndex(static c => c.Token.Kind == CssTokenKind.Comma && c.Block == '\0' && !c.IsFunction);
                    if (comma < 0)
                    {
                        return null;
                    }

                    replacement = CssParser.Trim(arguments.GetRange(comma + 1, arguments.Count - comma - 1));
                }

                List<CssComponent>? expanded = Substitute(replacement, lookup, depth + 1, ref produced);
                if (expanded is null)
                {
                    return null;
                }

                result.AddRange(expanded);
                continue;
            }

            if (component.Children is { } children && ContainsVar(children))
            {
                List<CssComponent>? inner = Substitute(children, lookup, depth, ref produced);
                if (inner is null)
                {
                    return null;
                }

                result.Add(component.IsFunction ? CssComponent.Function(component.Token.Value, inner) : CssComponent.SimpleBlock(component.Block, inner));
                continue;
            }

            result.Add(component);
        }

        return result;
    }

    private static FrozenDictionary<string, CssColor> CreateNamedColors()
    {
        // CSS Color Level 3 §4.3 (extended color keywords), name=rrggbb.
        const string table =
            "aliceblue=f0f8ff,antiquewhite=faebd7,aqua=00ffff,aquamarine=7fffd4,azure=f0ffff,beige=f5f5dc,bisque=ffe4c4,black=000000," +
            "blanchedalmond=ffebcd,blue=0000ff,blueviolet=8a2be2,brown=a52a2a,burlywood=deb887,cadetblue=5f9ea0,chartreuse=7fff00," +
            "chocolate=d2691e,coral=ff7f50,cornflowerblue=6495ed,cornsilk=fff8dc,crimson=dc143c,cyan=00ffff,darkblue=00008b," +
            "darkcyan=008b8b,darkgoldenrod=b8860b,darkgray=a9a9a9,darkgreen=006400,darkgrey=a9a9a9,darkkhaki=bdb76b,darkmagenta=8b008b," +
            "darkolivegreen=556b2f,darkorange=ff8c00,darkorchid=9932cc,darkred=8b0000,darksalmon=e9967a,darkseagreen=8fbc8f," +
            "darkslateblue=483d8b,darkslategray=2f4f4f,darkslategrey=2f4f4f,darkturquoise=00ced1,darkviolet=9400d3,deeppink=ff1493," +
            "deepskyblue=00bfff,dimgray=696969,dimgrey=696969,dodgerblue=1e90ff,firebrick=b22222,floralwhite=fffaf0,forestgreen=228b22," +
            "fuchsia=ff00ff,gainsboro=dcdcdc,ghostwhite=f8f8ff,gold=ffd700,goldenrod=daa520,gray=808080,green=008000,greenyellow=adff2f," +
            "grey=808080,honeydew=f0fff0,hotpink=ff69b4,indianred=cd5c5c,indigo=4b0082,ivory=fffff0,khaki=f0e68c,lavender=e6e6fa," +
            "lavenderblush=fff0f5,lawngreen=7cfc00,lemonchiffon=fffacd,lightblue=add8e6,lightcoral=f08080,lightcyan=e0ffff," +
            "lightgoldenrodyellow=fafad2,lightgray=d3d3d3,lightgreen=90ee90,lightgrey=d3d3d3,lightpink=ffb6c1,lightsalmon=ffa07a," +
            "lightseagreen=20b2aa,lightskyblue=87cefa,lightslategray=778899,lightslategrey=778899,lightsteelblue=b0c4de,lightyellow=ffffe0," +
            "lime=00ff00,limegreen=32cd32,linen=faf0e6,magenta=ff00ff,maroon=800000,mediumaquamarine=66cdaa,mediumblue=0000cd," +
            "mediumorchid=ba55d3,mediumpurple=9370db,mediumseagreen=3cb371,mediumslateblue=7b68ee,mediumspringgreen=00fa9a," +
            "mediumturquoise=48d1cc,mediumvioletred=c71585,midnightblue=191970,mintcream=f5fffa,mistyrose=ffe4e1,moccasin=ffe4b5," +
            "navajowhite=ffdead,navy=000080,oldlace=fdf5e6,olive=808000,olivedrab=6b8e23,orange=ffa500,orangered=ff4500,orchid=da70d6," +
            "palegoldenrod=eee8aa,palegreen=98fb98,paleturquoise=afeeee,palevioletred=db7093,papayawhip=ffefd5,peachpuff=ffdab9," +
            "peru=cd853f,pink=ffc0cb,plum=dda0dd,powderblue=b0e0e6,purple=800080,rebeccapurple=663399,red=ff0000,rosybrown=bc8f8f," +
            "royalblue=4169e1,saddlebrown=8b4513,salmon=fa8072,sandybrown=f4a460,seagreen=2e8b57,seashell=fff5ee,sienna=a0522d," +
            "silver=c0c0c0,skyblue=87ceeb,slateblue=6a5acd,slategray=708090,slategrey=708090,snow=fffafa,springgreen=00ff7f," +
            "steelblue=4682b4,tan=d2b48c,teal=008080,thistle=d8bfd8,tomato=ff6347,turquoise=40e0d0,violet=ee82ee,wheat=f5deb3," +
            "white=ffffff,whitesmoke=f5f5f5,yellow=ffff00,yellowgreen=9acd32";
        var map = new Dictionary<string, CssColor>(StringComparer.Ordinal);
        foreach (string entry in table.Split(','))
        {
            int equals = entry.IndexOf('=', StringComparison.Ordinal);
            _ = TryHex(entry[(equals + 1)..], out CssColor color);
            map[entry[..equals]] = color;
        }

        return map.ToFrozenDictionary(StringComparer.Ordinal);
    }
}
