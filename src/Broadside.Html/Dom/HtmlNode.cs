namespace Broadside.Html.Dom;

/// <summary>A node of a parsed HTML document: an element or a run of text, linked to its parent and siblings.</summary>
/// <remarks>HTML Standard §13.2.6 (tree construction): the tree the tree builder produces. It knows nothing of CSS.</remarks>
internal abstract class HtmlNode
{
    /// <summary>Gets the element this node is a child of, or null for the root.</summary>
    public HtmlElement? Parent { get; internal set; }

    /// <summary>Gets the sibling before this node, or null.</summary>
    public HtmlNode? PreviousSibling { get; internal set; }

    /// <summary>Gets the sibling after this node, or null.</summary>
    public HtmlNode? NextSibling { get; internal set; }
}

/// <summary>A run of character data.</summary>
internal sealed class HtmlText(string text) : HtmlNode
{
    /// <summary>Gets the text, with character references decoded and white space as written.</summary>
    public string Text { get; internal set; } = text;
}

/// <summary>An attribute of an element: a lowercase name and its value with character references decoded.</summary>
/// <param name="Name">The name, lowercase.</param>
/// <param name="Value">The value; empty for an attribute written without one.</param>
internal readonly record struct HtmlAttribute(string Name, string Value);

/// <summary>An element: a lowercase name, its attributes in document order and its children.</summary>
internal sealed class HtmlElement : HtmlNode
{
    private HtmlAttribute[] _attributes;
    private int _attributeCount;

    /// <summary>Creates an element named <paramref name="name"/> (lowercase).</summary>
    public HtmlElement(string name)
    {
        Name = name;
        _attributes = [];
    }

    /// <summary>Gets the element's name, lowercase (an HTML element's local name).</summary>
    public string Name { get; }

    /// <summary>Gets the first child, or null.</summary>
    public HtmlNode? FirstChild { get; private set; }

    /// <summary>Gets the last child, or null.</summary>
    public HtmlNode? LastChild { get; private set; }

    /// <summary>Gets the attributes, in document order, first occurrence of each name only.</summary>
    public ReadOnlySpan<HtmlAttribute> Attributes => _attributes.AsSpan(0, _attributeCount);

    /// <summary>Gets the position of this element among its parent's element children, from 1, set by the tree builder; 0 for the root.</summary>
    public int ElementIndex { get; internal set; }

    /// <summary>Gets the value of the attribute named <paramref name="name"/> (lowercase), or null.</summary>
    public string? GetAttribute(string name)
    {
        foreach (HtmlAttribute attribute in Attributes)
        {
            if (string.Equals(attribute.Name, name, StringComparison.Ordinal))
            {
                return attribute.Value;
            }
        }

        return null;
    }

    /// <summary>Adds an attribute unless one of the same name is already there (the first one wins, HTML Standard §13.2.5.33).</summary>
    internal void AddAttribute(string name, string value)
    {
        if (GetAttribute(name) is not null)
        {
            return;
        }

        if (_attributeCount == _attributes.Length)
        {
            Array.Resize(ref _attributes, Math.Max(2, _attributes.Length * 2));
        }

        _attributes[_attributeCount++] = new HtmlAttribute(name, value);
    }

    /// <summary>Appends <paramref name="child"/> as the last child.</summary>
    internal void Append(HtmlNode child)
    {
        child.Parent = this;
        child.PreviousSibling = LastChild;
        child.NextSibling = null;
        if (LastChild is null)
        {
            FirstChild = child;
        }
        else
        {
            LastChild.NextSibling = child;
        }

        LastChild = child;
    }

    /// <summary>Inserts <paramref name="child"/> before <paramref name="reference"/>, which is a child of this element.</summary>
    internal void InsertBefore(HtmlNode child, HtmlNode reference)
    {
        child.Parent = this;
        child.NextSibling = reference;
        child.PreviousSibling = reference.PreviousSibling;
        if (reference.PreviousSibling is null)
        {
            FirstChild = child;
        }
        else
        {
            reference.PreviousSibling.NextSibling = child;
        }

        reference.PreviousSibling = child;
    }

    /// <summary>Gets the element children, in order.</summary>
    public IEnumerable<HtmlElement> Elements()
    {
        for (HtmlNode? node = FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is HtmlElement element)
            {
                yield return element;
            }
        }
    }

    /// <summary>Gets the first element child named <paramref name="name"/>, or null.</summary>
    public HtmlElement? Element(string name)
    {
        for (HtmlNode? node = FirstChild; node is not null; node = node.NextSibling)
        {
            if (node is HtmlElement element && string.Equals(element.Name, name, StringComparison.Ordinal))
            {
                return element;
            }
        }

        return null;
    }

    /// <summary>Gets the concatenated text of the descendants, in document order.</summary>
    public string TextContent()
    {
        var builder = new System.Text.StringBuilder();
        AppendText(this, builder);
        return builder.ToString();

        static void AppendText(HtmlElement element, System.Text.StringBuilder builder)
        {
            var stack = new Stack<HtmlNode>();
            for (HtmlNode? node = element.LastChild; node is not null; node = node.PreviousSibling)
            {
                stack.Push(node);
            }

            while (stack.Count > 0)
            {
                HtmlNode node = stack.Pop();
                if (node is HtmlText text)
                {
                    builder.Append(text.Text);
                }
                else if (node is HtmlElement child)
                {
                    for (HtmlNode? inner = child.LastChild; inner is not null; inner = inner.PreviousSibling)
                    {
                        stack.Push(inner);
                    }
                }
            }
        }
    }

    /// <inheritdoc/>
    public override string ToString() => "<" + Name + ">";
}

/// <summary>A parsed HTML document: the <c>html</c> element and its <c>head</c> and <c>body</c>, which the tree builder always creates.</summary>
internal sealed class HtmlDocument(HtmlElement root, HtmlElement head, HtmlElement body, int elementCount)
{
    /// <summary>Gets the root element, <c>html</c>.</summary>
    public HtmlElement Root { get; } = root;

    /// <summary>Gets the <c>head</c> element.</summary>
    public HtmlElement Head { get; } = head;

    /// <summary>Gets the <c>body</c> element.</summary>
    public HtmlElement Body { get; } = body;

    /// <summary>Gets the number of elements in the tree, the three implied ones included.</summary>
    public int ElementCount { get; } = elementCount;

    /// <summary>Gets every element in document order (pre-order), the root first.</summary>
    public IEnumerable<HtmlElement> Descendants()
    {
        var stack = new Stack<HtmlElement>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            HtmlElement element = stack.Pop();
            yield return element;
            HtmlElement[] children = [.. element.Elements()];
            for (int i = children.Length - 1; i >= 0; i--)
            {
                stack.Push(children[i]);
            }
        }
    }
}
