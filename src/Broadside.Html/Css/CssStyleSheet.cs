using System.Text;

namespace Broadside.Html.Css;

/// <summary>A component value: a preserved token, a function with its arguments, or a simple block with its contents.</summary>
/// <remarks>CSS Syntax Module Level 3 §5.5.8 (consume a component value).</remarks>
internal sealed class CssComponent
{
    private CssComponent(CssToken token, char block, IReadOnlyList<CssComponent>? children)
    {
        Token = token;
        Block = block;
        Children = children;
    }

    /// <summary>Gets the token; for a function, a <see cref="CssTokenKind.Function"/> token holding its name.</summary>
    public CssToken Token { get; }

    /// <summary>Gets the opening character of a simple block ('(', '[' or '{'), or '\0' for a token or a function.</summary>
    public char Block { get; }

    /// <summary>Gets the arguments of a function or the contents of a block; null for a preserved token.</summary>
    public IReadOnlyList<CssComponent>? Children { get; }

    /// <summary>Gets a value indicating whether this is a function.</summary>
    public bool IsFunction => Token.Kind == CssTokenKind.Function && Block == '\0';

    /// <summary>Creates a preserved token.</summary>
    public static CssComponent FromToken(CssToken token) => new(token, '\0', null);

    /// <summary>Creates a function.</summary>
    public static CssComponent Function(string name, IReadOnlyList<CssComponent> arguments) => new(new CssToken(CssTokenKind.Function, name), '\0', arguments);

    /// <summary>Creates a simple block.</summary>
    public static CssComponent SimpleBlock(char open, IReadOnlyList<CssComponent> contents) => new(default, open, contents);

    /// <summary>Whether this is the function <paramref name="name"/>, ASCII case-insensitively.</summary>
    public bool IsFunctionNamed(string name) => IsFunction && string.Equals(Token.Value, name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Serializes a list of component values, for messages and custom properties.</summary>
    public static string Serialize(IReadOnlyList<CssComponent> components)
    {
        var builder = new StringBuilder();
        Append(builder, components);
        return builder.ToString().Trim();
    }

    private static void Append(StringBuilder builder, IReadOnlyList<CssComponent> components)
    {
        foreach (CssComponent component in components)
        {
            if (component.Block != '\0')
            {
                builder.Append(component.Block);
                Append(builder, component.Children!);
                builder.Append(component.Block switch { '(' => ')', '[' => ']', _ => '}' });
            }
            else if (component.IsFunction)
            {
                builder.Append(component.Token.Value).Append('(');
                Append(builder, component.Children!);
                builder.Append(')');
            }
            else
            {
                builder.Append(component.Token.ToString());
            }
        }
    }

    /// <inheritdoc/>
    public override string ToString() => Serialize([this]);
}

/// <summary>A declaration: a property name, its value as component values, and whether it is <c>!important</c>.</summary>
/// <param name="Property">The property name, lowercase, or a custom property's name as written (<c>--name</c>).</param>
/// <param name="Value">The value, trimmed of white space, without <c>!important</c>.</param>
/// <param name="Important">Whether the declaration ends in <c>!important</c>.</param>
/// <remarks>CSS Syntax Module Level 3 §5.5.6 (consume a declaration).</remarks>
internal sealed record CssDeclaration(string Property, IReadOnlyList<CssComponent> Value, bool Important);

/// <summary>Where a style sheet comes from, in cascade order (CSS 2.1 §6.4.1).</summary>
internal enum CssOrigin : byte
{
    /// <summary>The converter's default sheet.</summary>
    UserAgent,

    /// <summary>The caller's sheet (<c>HtmlOptions.UserStyleSheet</c>).</summary>
    User,

    /// <summary>The document's sheets and <c>style</c> attributes.</summary>
    Author,
}

/// <summary>A style rule with one selector of its selector list, so each has its own specificity.</summary>
/// <param name="Selector">The selector.</param>
/// <param name="Declarations">The declarations, in order.</param>
/// <param name="Origin">The origin of the sheet it came from.</param>
/// <param name="Order">Its position among every rule of the conversion; a later rule wins over an earlier one of equal weight.</param>
/// <remarks>CSS Syntax Module Level 3 §8.1 (style rules).</remarks>
internal sealed record CssStyleRule(CssSelector Selector, IReadOnlyList<CssDeclaration> Declarations, CssOrigin Origin, int Order);

/// <summary>An <c>@page</c> rule for one page selector: the selector, declarations and margin boxes.</summary>
/// <param name="Name">The page type name (case-sensitive), or null for pages of any type.</param>
/// <param name="PseudoClasses">The page pseudo-classes (<c>first</c>, <c>left</c>, <c>right</c>, <c>blank</c>), lowercase; empty for every page.</param>
/// <param name="Declarations">The page's declarations (<c>size</c>, <c>margin</c>, ...).</param>
/// <param name="MarginBoxes">The margin boxes by name (<c>top-center</c>, ...), lowercase.</param>
/// <param name="Order">Its position among every rule of the conversion.</param>
/// <remarks>CSS Paged Media Module Level 3 §4.1 (the @page rule), §4.2 (page selectors), §4.3 (its grammar) and §5.1 (page-margin boxes).</remarks>
internal sealed record CssPageRule(string? Name, IReadOnlyList<string> PseudoClasses, IReadOnlyList<CssDeclaration> Declarations, IReadOnlyDictionary<string, IReadOnlyList<CssDeclaration>> MarginBoxes, int Order)
{
    /// <summary>
    /// The specificity of the selector (CSS Paged Media Module Level 3 §4.4): the page type name, then the <c>:first</c> and <c>:blank</c>
    /// pseudo-classes, then the <c>:left</c> and <c>:right</c> ones, each count clamped to 255.
    /// </summary>
    public int Specificity => ((Name is null ? 0 : 1) << 16)
        | (Math.Min(PseudoClasses.Count(static p => p is "first" or "blank"), 255) << 8)
        | Math.Min(PseudoClasses.Count(static p => p is "left" or "right"), 255);

    /// <summary>The pseudo-class of the selector when it has exactly one, else null.</summary>
    public string? PseudoClass => PseudoClasses.Count == 1 ? PseudoClasses[0] : null;
}

/// <summary>A parsed style sheet: style rules (from <c>@media print</c> blocks too), page rules, font faces and imports, in order.</summary>
/// <remarks>CSS Syntax Module Level 3 §8 (CSS style sheets). Immutable once parsed, so it may be shared.</remarks>
internal sealed class CssStyleSheet
{
    /// <summary>Gets the style rules.</summary>
    public List<CssStyleRule> StyleRules { get; } = [];

    /// <summary>Gets the page rules.</summary>
    public List<CssPageRule> PageRules { get; } = [];

    /// <summary>Gets the descriptors of each <c>@font-face</c> rule.</summary>
    public List<IReadOnlyList<CssDeclaration>> FontFaces { get; } = [];

    /// <summary>Gets the URLs of the <c>@import</c> rules, as written.</summary>
    public List<string> Imports { get; } = [];
}
