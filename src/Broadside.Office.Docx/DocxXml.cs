using System.Text;
using System.Xml;
using Broadside.Diagnostics;

namespace Broadside.Office;

/// <summary>
/// An XML part being read: the reader, the child-element walk every reader of the converter uses, and the bounds it enforces (the
/// element count across the conversion, the nesting depth, which skips deeper content). A part that is not well-formed is reported and
/// what was read before the error is kept.
/// </summary>
/// <remarks>ISO/IEC 29500-1 §17.2 (the main document part) and ISO/IEC 29500-2 §9.1 (parts as XML).</remarks>
internal sealed class DocxXml : IDisposable
{
    private readonly DocxPackage _package;

    /// <summary>Whether the reader already stands on the node after the one last returned, so <see cref="Next"/> must not read first.</summary>
    private bool _advanced;

    public DocxXml(XmlReader reader, string part, DocxPackage package)
    {
        Reader = reader;
        Part = part;
        _package = package;
    }

    /// <summary>Gets the reader.</summary>
    public XmlReader Reader { get; }

    /// <summary>Gets the part name.</summary>
    public string Part { get; }

    /// <summary>Gets a value indicating whether a bound stopped reading.</summary>
    public bool Stopped => _package.Stopped;

    /// <summary>Runs <paramref name="read"/>, reporting a part that is not well-formed instead of throwing.</summary>
    public void Run(Action read)
    {
        try
        {
            read();
        }
        catch (XmlException exception)
        {
            _package.Report.Add(DocxDiagnostics.DocxPartMalformed, $"The part /{Part} is not well-formed XML ({exception.Message}); the rest of it is skipped.");
        }
    }

    /// <summary>
    /// Reads the next node in document order, counting elements, for parts scanned flat (relationships, properties, the theme); content
    /// deeper than the bound is skipped. False at the end or once a bound stopped reading.
    /// </summary>
    public bool Next()
    {
        while (!Stopped && (_advanced || Reader.Read()) && !Reader.EOF)
        {
            _advanced = false;
            if (Reader.NodeType == XmlNodeType.Element && !Enter())
            {
                if (Stopped)
                {
                    return false;
                }

                Reader.Skip();
                _advanced = true;
                continue;
            }

            return true;
        }

        return false;
    }

    /// <summary>Moves to the root element; false when the part has none (or a bound stopped reading).</summary>
    public bool MoveToRoot()
    {
        while (!Stopped && Reader.Read())
        {
            if (Reader.NodeType == XmlNodeType.Element)
            {
                return _package.CountElement();
            }
        }

        return false;
    }

    /// <summary>
    /// Starts walking the children of the element the reader is on: returns its depth, or -1 for an empty element (which is consumed).
    /// Pass the depth to <see cref="Child"/>.
    /// </summary>
    public int Begin()
    {
        if (Reader.IsEmptyElement)
        {
            Reader.Read();
            return -1;
        }

        int depth = Reader.Depth;
        Reader.Read();
        return depth;
    }

    /// <summary>
    /// Moves to the next child element of the element at <paramref name="depth"/>; false when the element ends (its end tag consumed) or
    /// reading stopped. The caller consumes each child it is given, by reading it or with <see cref="Skip"/>.
    /// </summary>
    public bool Child(int depth)
    {
        if (depth < 0)
        {
            return false;
        }

        while (!Stopped && !Reader.EOF)
        {
            if (Reader.Depth <= depth)
            {
                if (Reader.NodeType == XmlNodeType.EndElement)
                {
                    Reader.Read();
                }

                return false;
            }

            if (Reader.NodeType == XmlNodeType.Element)
            {
                if (Enter())
                {
                    return true;
                }

                if (Stopped)
                {
                    return false;
                }

                Reader.Skip();
                continue;
            }

            Reader.Read();
        }

        return false;
    }

    /// <summary>Skips the element the reader is on, with everything inside it.</summary>
    public void Skip() => Reader.Skip();

    /// <summary>Returns whether the current element is <paramref name="localName"/> in the WordprocessingML namespace.</summary>
    public bool IsW(string localName) => Reader.LocalName == localName && Reader.NamespaceURI == DocxPackage.W;

    /// <summary>Gets an attribute in the WordprocessingML namespace (or, failing that, without a namespace).</summary>
    public string? Attr(string localName) => Reader.GetAttribute(localName, DocxPackage.W) ?? Reader.GetAttribute(localName);

    /// <summary>Gets an attribute in <paramref name="ns"/>.</summary>
    public string? Attr(string localName, string ns) => Reader.GetAttribute(localName, ns);

    /// <summary>Reads the text content of the current element, ignoring child elements, and consumes it.</summary>
    public string ReadText()
    {
        _advanced = true;
        int depth = Begin();
        if (depth < 0)
        {
            return string.Empty;
        }

        StringBuilder? text = null;
        string? single = null;
        while (!Stopped && !Reader.EOF)
        {
            if (Reader.Depth <= depth)
            {
                if (Reader.NodeType == XmlNodeType.EndElement)
                {
                    Reader.Read();
                }

                break;
            }

            switch (Reader.NodeType)
            {
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                    if (single is null && text is null)
                    {
                        single = Reader.Value;
                    }
                    else
                    {
                        text ??= new StringBuilder(single);
                        text.Append(Reader.Value);
                    }

                    Reader.Read();
                    break;
                case XmlNodeType.Element:
                    _ = _package.CountElement();
                    Reader.Skip();
                    break;
                default:
                    Reader.Read();
                    break;
            }
        }

        return text?.ToString() ?? single ?? string.Empty;
    }

    /// <inheritdoc/>
    public void Dispose() => Reader.Dispose();

    /// <summary>Counts the element the reader is on and checks its depth; false when it is to be skipped.</summary>
    private bool Enter()
    {
        if (!_package.CountElement())
        {
            return false;
        }

        if (Reader.Depth > _package.MaxDepth)
        {
            _package.Report.Add(DocxDiagnostics.DocxLimitExceeded, $"The part /{Part} nests elements deeper than {_package.MaxDepth}; the deeper content is skipped.", "depth:" + Part);
            return false;
        }

        return true;
    }
}
