namespace Broadside.Layout.Flow;

/// <summary>An image in a line's modifiers in the document builder: its size and where it sits on the line.</summary>
/// <remarks>ISO 32000-2 §14.8.4.8.5 (<c>Figure</c>); CSS 2.1 §10.8 (<c>vertical-align</c>).</remarks>
public readonly ref struct InlineImageElement
{
    private readonly BuildContext? _context;
    private readonly InlineObjectNode? _image;

    internal InlineImageElement(BuildContext context, InlineObjectNode image)
    {
        _context = context;
        _image = image;
    }

    private InlineObjectNode Node
    {
        get
        {
            _ = BuildContext.Check(_context);
            return _image!;
        }
    }

    /// <summary>Sets the width; the height follows the image's aspect ratio unless set too.</summary>
    /// <param name="width">The width.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is not positive.</exception>
    public InlineImageElement Width(Length width)
    {
        Node.Width = InlineObjects.Positive(width, nameof(width));
        return this;
    }

    /// <summary>Sets the height; the width follows the image's aspect ratio unless set too.</summary>
    /// <param name="height">The height.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="height"/> is not positive.</exception>
    public InlineImageElement Height(Length height)
    {
        Node.Height = InlineObjects.Positive(height, nameof(height));
        return this;
    }

    /// <summary>Sets where the image sits on its line.</summary>
    /// <param name="alignment">The alignment.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="alignment"/> is not defined.</exception>
    public InlineImageElement Align(InlineAlignment alignment)
    {
        Node.Alignment = InlineObjects.Defined(alignment);
        return this;
    }

    /// <summary>Raises the image from where its alignment puts it (lowers it when negative).</summary>
    /// <param name="rise">The distance.</param>
    /// <returns>This builder.</returns>
    public InlineImageElement Rise(Length rise)
    {
        Node.Rise = rise;
        return this;
    }
}

/// <summary>A box in a line's modifiers in the document builder: its decoration, its width, where it sits on the line and the style of its text.</summary>
/// <remarks>CSS 2.1 §9.2.2 (<c>inline-block</c>), §10.4 and §10.8; ISO 32000-2 §14.8.4.7.2 (<c>Span</c>).</remarks>
public readonly ref struct InlineBoxElement
{
    private readonly BuildContext? _context;
    private readonly InlineObjectNode? _box;

    internal InlineBoxElement(BuildContext context, InlineObjectNode box)
    {
        _context = context;
        _box = box;
    }

    private InlineObjectNode Node
    {
        get
        {
            _ = BuildContext.Check(_context);
            return _box!;
        }
    }

    /// <summary>Draws <paramref name="decoration"/> around the box's text: its background, border and padding.</summary>
    /// <param name="decoration">The decoration.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="decoration"/> is null.</exception>
    public InlineBoxElement Decoration(BoxDecoration decoration)
    {
        ArgumentNullException.ThrowIfNull(decoration);
        Node.Decoration = decoration;
        return this;
    }

    /// <summary>Sets the width of the border box; its text wraps inside it.</summary>
    /// <param name="width">The width.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is not positive.</exception>
    public InlineBoxElement Width(Length width)
    {
        Node.Width = InlineObjects.Positive(width, nameof(width));
        return this;
    }

    /// <summary>Sets the least width of the border box; it wins over <see cref="MaxWidth"/>.</summary>
    /// <param name="width">The width.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is negative.</exception>
    public InlineBoxElement MinWidth(Length width)
    {
        Node.MinWidth = InlineObjects.NotNegative(width, nameof(width));
        return this;
    }

    /// <summary>Sets the greatest width of the border box; longer text wraps inside it.</summary>
    /// <param name="width">The width.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="width"/> is negative.</exception>
    public InlineBoxElement MaxWidth(Length width)
    {
        Node.MaxWidth = InlineObjects.NotNegative(width, nameof(width));
        return this;
    }

    /// <summary>Sets where the box sits on its line.</summary>
    /// <param name="alignment">The alignment.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="alignment"/> is not defined.</exception>
    public InlineBoxElement Align(InlineAlignment alignment)
    {
        Node.Alignment = InlineObjects.Defined(alignment);
        return this;
    }

    /// <summary>Raises the box from where its alignment puts it (lowers it when negative).</summary>
    /// <param name="rise">The distance.</param>
    /// <returns>This builder.</returns>
    public InlineBoxElement Rise(Length rise)
    {
        Node.Rise = rise;
        return this;
    }

    /// <summary>Applies a partial style to the box's text and lines (font, size, color, line height, alignment); its set properties win over earlier calls.</summary>
    /// <param name="style">The style.</param>
    /// <returns>This builder.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="style"/> is null.</exception>
    public InlineBoxElement Style(Style style)
    {
        ArgumentNullException.ThrowIfNull(style);
        ParagraphNode spans = Node.Spans!;
        spans.Local = (spans.Local ?? Flow.Style.Empty).Merge(style);
        return this;
    }
}

/// <summary>Argument checks shared by the builders of images and boxes in a line.</summary>
internal static class InlineObjects
{
    public static Length Positive(Length value, string name) =>
        value.ToPoints() > 0 ? value : throw new ArgumentOutOfRangeException(name, value, "The length shall be positive.");

    public static Length NotNegative(Length value, string name) =>
        value.ToPoints() >= 0 ? value : throw new ArgumentOutOfRangeException(name, value, "The length shall not be negative.");

    public static InlineAlignment Defined(InlineAlignment alignment) =>
        Enum.IsDefined(alignment) ? alignment : throw new ArgumentOutOfRangeException(nameof(alignment), alignment, "Unknown inline alignment.");
}
