using System.Globalization;
using Broadside.Graphics;
using Broadside.Layout.Flow;

namespace Broadside.Office;

/// <summary>Run properties as read (each null when not set) and as resolved by overlaying one set on another.</summary>
/// <remarks>ISO/IEC 29500-1 §17.3.2 (run properties) and §17.7.2 (style hierarchy).</remarks>
internal sealed class RunProps
{
    public static RunProps Empty { get; } = new();

    public string? Font { get; set; }

    public double? Size { get; set; }

    public bool? Bold { get; set; }

    public bool? Italic { get; set; }

    public bool? Underline { get; set; }

    public bool? Strike { get; set; }

    public bool? Caps { get; set; }

    public bool? Hidden { get; set; }

    public PdfColor? Color { get; set; }

    /// <summary>Set when <c>w:color</c> is <c>auto</c>, which clears an inherited color.</summary>
    public bool ColorAuto { get; set; }

    public string? Language { get; set; }

    public string? StyleId { get; set; }

    /// <summary>Returns these properties with every property <paramref name="top"/> sets replacing the one here.</summary>
    public RunProps Overlay(RunProps? top)
    {
        if (top is null || ReferenceEquals(top, Empty))
        {
            return this;
        }

        return new RunProps
        {
            Font = top.Font ?? Font,
            Size = top.Size ?? Size,
            Bold = top.Bold ?? Bold,
            Italic = top.Italic ?? Italic,
            Underline = top.Underline ?? Underline,
            Strike = top.Strike ?? Strike,
            Caps = top.Caps ?? Caps,
            Hidden = top.Hidden ?? Hidden,
            Color = top.ColorAuto ? null : top.Color ?? Color,
            ColorAuto = top.ColorAuto || (top.Color is null && ColorAuto),
            Language = top.Language ?? Language,
            StyleId = top.StyleId ?? StyleId,
        };
    }
}

/// <summary>Paragraph properties as read (each null when not set) and as resolved by overlaying one set on another.</summary>
/// <remarks>ISO/IEC 29500-1 §17.3.1 (paragraph properties) and §17.7.2 (style hierarchy).</remarks>
internal sealed class ParaProps
{
    public static ParaProps Empty { get; } = new();

    public TextAlignment? Alignment { get; set; }

    public double? SpaceBefore { get; set; }

    public double? SpaceAfter { get; set; }

    public double? LineMultiple { get; set; }

    public double? FirstLineIndent { get; set; }

    public bool? KeepNext { get; set; }

    public bool? KeepLines { get; set; }

    public bool? PageBreakBefore { get; set; }

    public int? OutlineLevel { get; set; }

    public int? NumId { get; set; }

    public int? Level { get; set; }

    public string? StyleId { get; set; }

    /// <summary>Returns these properties with every property <paramref name="top"/> sets replacing the one here.</summary>
    public ParaProps Overlay(ParaProps? top)
    {
        if (top is null || ReferenceEquals(top, Empty))
        {
            return this;
        }

        return new ParaProps
        {
            Alignment = top.Alignment ?? Alignment,
            SpaceBefore = top.SpaceBefore ?? SpaceBefore,
            SpaceAfter = top.SpaceAfter ?? SpaceAfter,
            LineMultiple = top.LineMultiple ?? LineMultiple,
            FirstLineIndent = top.FirstLineIndent ?? FirstLineIndent,
            KeepNext = top.KeepNext ?? KeepNext,
            KeepLines = top.KeepLines ?? KeepLines,
            PageBreakBefore = top.PageBreakBefore ?? PageBreakBefore,
            OutlineLevel = top.OutlineLevel ?? OutlineLevel,
            NumId = top.NumId ?? NumId,
            Level = top.Level ?? Level,
            StyleId = top.StyleId ?? StyleId,
        };
    }
}

/// <summary>A border as written: its width in points and color.</summary>
internal sealed record DocxBorder(double Width, PdfColor? Color);

/// <summary>The value parsers shared by the property readers: ST_OnOff, measures in twentieths, half and eighths of a point, colors.</summary>
/// <remarks>ISO/IEC 29500-1 §17.18 (simple types).</remarks>
internal static class DocxValues
{
    /// <summary>Reads an ST_OnOff: an absent value is on.</summary>
    public static bool OnOff(string? value) => value is not ("0" or "false" or "off");

    /// <summary>Reads an integer, or null.</summary>
    public static long? Integer(string? value) =>
        value is not null && long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long result) ? result : null;

    /// <summary>Reads a measure in twentieths of a point (twips), as points; a universal measure such as <c>1in</c> is accepted too.</summary>
    public static double? Twips(string? value)
    {
        if (value is null)
        {
            return null;
        }

        if (Integer(value) is { } twips)
        {
            return Clamp(twips / 20.0);
        }

        return Universal(value);
    }

    /// <summary>Reads a measure in half-points, as points.</summary>
    public static double? HalfPoints(string? value) => Integer(value) is { } half ? Clamp(half / 2.0) : Universal(value);

    /// <summary>Reads a color written as six hexadecimal digits, or null (<c>auto</c> and anything else).</summary>
    public static PdfColor? Color(string? value)
    {
        if (value is { Length: 6 } && int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
        {
            return PdfColor.FromRgb(((rgb >> 16) & 0xFF) / 255f, ((rgb >> 8) & 0xFF) / 255f, (rgb & 0xFF) / 255f);
        }

        return null;
    }

    /// <summary>Keeps a measure inside what a page can hold, so a hostile value cannot reach the layout as infinity.</summary>
    public static double Clamp(double points) => Math.Clamp(points, -14_400, 14_400);

    private static double? Universal(string? value)
    {
        if (value is null || value.Length < 3)
        {
            return null;
        }

        double scale = value[^2..] switch
        {
            "pt" => 1,
            "in" => 72,
            "cm" => 72 / 2.54,
            "mm" => 72 / 25.4,
            "pc" or "pi" => 12,
            _ => double.NaN,
        };

        return !double.IsNaN(scale) && double.TryParse(value.AsSpan(0, value.Length - 2), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number)
            ? Clamp(number * scale)
            : null;
    }
}
