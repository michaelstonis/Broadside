using System.Text;
using System.Xml;

namespace Broadside.Html.Epub;

/// <summary>
/// Rewrites a well-formed XHTML content document as HTML the HTML parser reads the same way: elements in the XHTML namespace keep
/// their names and attributes, empty non-void elements (<c>&lt;a id="x"/&gt;</c>, <c>&lt;script src="s.js"/&gt;</c>) get an end tag,
/// <c>xml:lang</c> becomes <c>lang</c>, embedded SVG and MathML become empty elements the converter reports, and script content is
/// dropped. A document that is not well-formed XML (such as an EPUB 2 document using HTML named entities) is left to the HTML parser
/// as it is.
/// </summary>
/// <remarks>EPUB 3.3 §6.1 (XHTML content documents: the XML syntax of the HTML Standard), §6.3.2 (scripting: script content is dropped,
/// never run) and HTML Standard §13.2.</remarks>
internal static class XhtmlSerializer
{
    private const string XhtmlNamespace = "http://www.w3.org/1999/xhtml";
    private const string XmlNamespace = "http://www.w3.org/XML/1998/namespace";
    private const string XmlnsNamespace = "http://www.w3.org/2000/xmlns/";

    private static readonly HashSet<string> VoidElements = new(StringComparer.Ordinal)
    {
        "area", "base", "br", "col", "embed", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    /// <summary>Returns <paramref name="xhtml"/> as HTML, or null when it is not well-formed XML.</summary>
    /// <param name="xhtml">The content document.</param>
    /// <param name="maxCharacters">The most characters read.</param>
    public static string? ToHtml(string xhtml, long maxCharacters)
    {
        var settings = EpubXml.Settings.Clone();
        settings.MaxCharactersInDocument = maxCharacters;
        var html = new StringBuilder(xhtml.Length);
        try
        {
            using var reader = XmlReader.Create(new StringReader(xhtml), settings);
            bool rawText = false;
            _ = reader.Read();
            while (!reader.EOF)
            {
                switch (reader.NodeType)
                {
                    case XmlNodeType.DocumentType:
                        _ = html.Append("<!DOCTYPE html>");
                        break;
                    case XmlNodeType.Element when reader.NamespaceURI is XhtmlNamespace or "":
                        string name = reader.LocalName;
                        bool empty = reader.IsEmptyElement;
                        StartTag(reader, name, html);
                        if (name == "script")
                        {
                            _ = html.Append("</script>");
                            if (!empty)
                            {
                                reader.Skip();
                                continue;
                            }
                        }
                        else if (empty && !VoidElements.Contains(name))
                        {
                            _ = html.Append("</").Append(name).Append('>');
                        }
                        else
                        {
                            rawText = !empty && name == "style";
                        }

                        break;
                    case XmlNodeType.Element:
                        // SVG, MathML and EPUB elements: an empty element the converter reports as not converted.
                        string foreign = reader.LocalName is "svg" or "math" ? reader.LocalName : "object";
                        _ = html.Append('<').Append(foreign).Append("></").Append(foreign).Append('>');
                        reader.Skip();
                        continue;
                    case XmlNodeType.EndElement when reader.NamespaceURI is XhtmlNamespace or "":
                        rawText = false;
                        if (!VoidElements.Contains(reader.LocalName))
                        {
                            _ = html.Append("</").Append(reader.LocalName).Append('>');
                        }

                        break;
                    case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace:
                        if (rawText)
                        {
                            _ = html.Append(reader.Value.Replace("</", "<\\/", StringComparison.Ordinal));
                        }
                        else
                        {
                            Escape(reader.Value, html, attribute: false);
                        }

                        break;
                }

                _ = reader.Read();
            }
        }
        catch (XmlException)
        {
            return null;
        }

        return html.ToString();
    }

    private static void StartTag(XmlReader reader, string name, StringBuilder html)
    {
        _ = html.Append('<').Append(name);
        string? xmlLang = null;
        bool hasLang = false;
        if (reader.MoveToFirstAttribute())
        {
            do
            {
                string ns = reader.NamespaceURI;
                if (ns == XmlnsNamespace)
                {
                    continue;
                }

                if (ns == XmlNamespace)
                {
                    if (reader.LocalName == "lang")
                    {
                        xmlLang = reader.Value;
                    }

                    continue;
                }

                string attribute = ns.Length == 0 ? reader.LocalName : reader.Prefix + ":" + reader.LocalName;
                hasLang |= attribute == "lang";
                _ = html.Append(' ').Append(attribute).Append("=\"");
                Escape(reader.Value, html, attribute: true);
                _ = html.Append('"');
            }
            while (reader.MoveToNextAttribute());

            _ = reader.MoveToElement();
        }

        if (xmlLang is not null && !hasLang)
        {
            _ = html.Append(" lang=\"");
            Escape(xmlLang, html, attribute: true);
            _ = html.Append('"');
        }

        _ = html.Append('>');
    }

    private static void Escape(string text, StringBuilder html, bool attribute)
    {
        foreach (char c in text)
        {
            _ = c switch
            {
                '&' => html.Append("&amp;"),
                '<' => html.Append("&lt;"),
                '>' => html.Append("&gt;"),
                '"' when attribute => html.Append("&quot;"),
                _ => html.Append(c),
            };
        }
    }
}
