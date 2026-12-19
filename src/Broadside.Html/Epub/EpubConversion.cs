using Broadside.Diagnostics;
using Broadside.Html.Dom;
using Broadside.Html.Layout;
using Broadside.Layout.Flow;
using Broadside.Objects;

namespace Broadside.Html.Epub;

/// <summary>
/// One EPUB conversion: opens the container, reads the package document and the table of contents, parses every content document of
/// the spine, then lays them out in reading order, each from a new page, into one tagged document whose outline is the table of
/// contents. Resources load from the container only.
/// </summary>
/// <remarks>
/// EPUB 3.3 §4 (OCF), §4.2.5 (URLs in the container: content documents convert under a reserved host whose resolver reads only
/// container entries), §4.4 (font obfuscation), §5.7.1 (the spine: each content document from a new page), §6.1 (XHTML content
/// documents), §6.3.2 (scripting: never run, reported) and §7.4.2 (the <c>toc nav</c>, written as the outline).
/// Each content document's ids become anchors named <c>path#id</c> and its first block the anchor <c>path</c>, so links between
/// content documents and the outline go to named destinations (ISO 32000-2 §12.3.2.4) with structure destinations (§12.3.2.3).
/// </remarks>
internal sealed class EpubConversion : IDisposable
{
    /// <summary>The host of the base URIs content documents are converted under; reserved, so it never names a real server (RFC 2606).</summary>
    internal const string Host = "epub.invalid";

    private static readonly CosName ActionKey = new("A");
    private static readonly CosName ActionTypeKey = new("S");
    private static readonly CosName DestKey = new("Dest");
    private static readonly CosName GoTo = new("GoTo");
    private static readonly CosName DKey = new("D");
    private static readonly CosName SDKey = new("SD");

    private static readonly HashSet<string> LeafBlocks = new(StringComparer.Ordinal)
    {
        "h1", "h2", "h3", "h4", "h5", "h6", "p", "img", "table", "ul", "ol", "dl", "hr", "pre", "blockquote", "figure",
    };

    private readonly OcfContainer _container;
    private readonly FontObfuscation _obfuscation;
    private readonly EpubOptions _options;
    private readonly List<ContentDocument> _documents = [];
    private readonly Dictionary<string, ContentDocument> _byPath = new(StringComparer.Ordinal);

    /// <summary>Opens and parses the publication in <paramref name="stream"/>.</summary>
    /// <exception cref="InvalidDataException">The input is not an EPUB publication, or its spine has no content document.</exception>
    /// <exception cref="NotSupportedException">The publication is encrypted (DRM).</exception>
    public EpubConversion(Stream stream, EpubOptions options)
    {
        _options = options;
        Report = new ConversionReport();
        _container = OcfContainer.Open(stream, options, Report);
        try
        {
            _obfuscation = FontObfuscation.Read(_container);
            Package = EpubPackage.Read(_container, Report);
            ParseContentDocuments();
            if (_documents.Count == 0)
            {
                throw new InvalidDataException("The EPUB publication has no content document in its spine.");
            }

            Navigation = EpubNavigation.Read(_container, Package, options.Html.MaxInputLength);
        }
        catch
        {
            _container.Dispose();
            throw;
        }
    }

    /// <summary>Gets what the conversion could not do.</summary>
    public ConversionReport Report { get; }

    /// <summary>Gets the package document.</summary>
    public EpubPackage Package { get; }

    /// <summary>Gets the table of contents, empty when the publication has none.</summary>
    public List<EpubNavPoint> Navigation { get; }

    /// <summary>Gets the paths of the content documents, in reading order.</summary>
    public IEnumerable<string> ContentPaths => _documents.Select(static d => d.Path);

    /// <summary>Lays the publication out into a new document.</summary>
    public PdfDocument Create(Action<DocumentBuilder>? configure)
    {
        PdfDocument document = PdfDocument.Create(builder =>
        {
            Describe(builder);
            configure?.Invoke(builder);
            PageSetup page = builder.Theme.Page;
            foreach (ContentDocument content in _documents)
            {
                // Each content document starts a new section, one per run of its body on one page type; its first run carries
                // the document's start anchor and :first page boxes.
                content.Conversion.BuildSections(builder, page);
            }
        });

        try
        {
            AddOutline(document);
            Report.Flush(document);
        }
        catch
        {
            document.Dispose();
            throw;
        }

        return document;
    }

    /// <summary>
    /// Sets the document information from the package metadata: <c>dc:title</c>, <c>dc:creator</c>, <c>dc:language</c>,
    /// <c>dc:description</c> (or <c>schema:accessibilitySummary</c>) and <c>dc:subject</c>; the first content document's title and
    /// language stand in for missing ones. With a table of contents, the outline comes from it instead of the headings.
    /// </summary>
    /// <remarks>EPUB 3.3 §5.5.3 (Dublin Core elements), EPUB Accessibility 1.1 §2.2, ISO 32000-2 §14.3.3 and §14.9.2.2 (Lang).</remarks>
    private void Describe(DocumentBuilder builder)
    {
        _ = builder.WithTagging(_options.Html.Tagged);
        HtmlConversion first = _documents[0].Conversion;
        if ((Package.Titles.FirstOrDefault() ?? first.Title) is { Length: > 0 } title)
        {
            _ = builder.WithTitle(title);
        }

        if ((Package.Languages.FirstOrDefault() ?? first.Language) is { Length: > 0 } language)
        {
            _ = builder.WithLanguage(language);
        }

        if (Package.Creators.Count > 0)
        {
            _ = builder.WithAuthor(string.Join(", ", Package.Creators));
        }

        if ((Package.Description ?? Package.AccessibilitySummary) is { } subject)
        {
            _ = builder.WithSubject(subject);
        }

        if (Package.Subjects.Count > 0)
        {
            _ = builder.WithKeywords(string.Join(", ", Package.Subjects));
        }

        if (Navigation.Count > 0)
        {
            _ = builder.WithOutlineDepth(0);
        }
    }

    private void ParseContentDocuments()
    {
        var scripted = new SortedSet<string>(StringComparer.Ordinal);
        var fixedLayout = new SortedSet<string>(StringComparer.Ordinal);
        foreach (EpubSpineItem item in Package.Spine)
        {
            string path = item.Item.Path;
            if (_byPath.ContainsKey(path))
            {
                Report.Add(LayoutDiagnostics.EpubPackageRepaired, "spine repeats " + path);
                continue;
            }

            if (_container.Read(path) is not { } bytes)
            {
                Report.Add(LayoutDiagnostics.EpubPackageRepaired, "content document " + path + " could not be read");
                continue;
            }

            string text = ResourceLoader.Decode(bytes);
            string html = XhtmlSerializer.ToHtml(text, _options.Html.MaxInputLength) ?? text;
            var content = new ContentDocument(path);
            HtmlOptions options = _options.Html
                .WithBaseUri(BaseUriOf(path))
                .WithResourceResolver(ReadResource);
            var scope = new HtmlDocumentScope(path, id => content.Aliases.Contains(id) ? null : Anchor(path, id), href => ResolveLink(path, href));
            content.Conversion = new HtmlConversion(html, options, Report, scope);
            CollectIds(content);
            _documents.Add(content);
            _byPath[path] = content;
            if (item.Item.Properties.Contains("scripted", StringComparer.Ordinal) || content.Conversion.Document.Descendants().Any(static e => e.Name == "script"))
            {
                _ = scripted.Add(path);
            }

            if (item.PrePaginated)
            {
                _ = fixedLayout.Add(path);
            }
        }

        if (scripted.Count > 0)
        {
            Report.Add(LayoutDiagnostics.EpubScriptedContentIgnored, string.Join(", ", scripted));
        }

        if (fixedLayout.Count > 0)
        {
            Report.Add(LayoutDiagnostics.EpubFixedLayoutUnsupported, string.Join(", ", fixedLayout));
        }
    }

    /// <summary>
    /// Collects the ids of a content document, and the ids of the elements that open it (the body and the first element of each level
    /// down to the first block), which stand for its start: their anchors are the start anchor, carried by the first block.
    /// </summary>
    private static void CollectIds(ContentDocument content)
    {
        HtmlDocument document = content.Conversion.Document;
        foreach (HtmlElement element in document.Descendants())
        {
            if (element.GetAttribute("id") is { Length: > 0 } id)
            {
                _ = content.Ids.Add(id);
            }
        }

        HtmlElement? current = document.Body;
        for (int depth = 0; current is not null && depth < 64; depth++)
        {
            if (current.GetAttribute("id") is { Length: > 0 } id)
            {
                _ = content.Aliases.Add(id);
            }

            if (LeafBlocks.Contains(current.Name))
            {
                break;
            }

            HtmlElement? next = null;
            for (HtmlNode? node = current.FirstChild; node is not null; node = node.NextSibling)
            {
                if (node is HtmlText text)
                {
                    if (!string.IsNullOrWhiteSpace(text.Text))
                    {
                        break;
                    }

                    continue;
                }

                next = (HtmlElement)node;
                break;
            }

            current = next;
        }
    }

    /// <summary>The anchor of <paramref name="id"/> in the content document at <paramref name="path"/>.</summary>
    private static string Anchor(string path, string id) => path + "#" + id;

    /// <summary>
    /// The anchor a reference to <paramref name="path"/> and <paramref name="fragment"/> goes to: the start of the document without a
    /// fragment or for one that stands for its start, the fragment's anchor, or the start (reported) when the document has no such id;
    /// null when <paramref name="path"/> is not a content document of the spine.
    /// </summary>
    private string? Target(string path, string? fragment)
    {
        if (!_byPath.TryGetValue(path, out ContentDocument? content))
        {
            return null;
        }

        if (fragment is null || content.Aliases.Contains(fragment))
        {
            return path;
        }

        if (!content.Ids.Contains(fragment))
        {
            Report.Add(LayoutDiagnostics.EpubPackageRepaired, "missing link target (document start used) " + path + "#" + fragment);
            return path;
        }

        return Anchor(path, fragment);
    }

    private ScopedLink ResolveLink(string path, string href)
    {
        if (href.StartsWith('#'))
        {
            return new ScopedLink(true, Target(path, OcfContainer.FragmentOf(href)));
        }

        if (OcfContainer.Combine(OcfContainer.DirectoryOf(path), href) is not { } target)
        {
            // An absolute URI (https:, mailto:) is the converter's to write; anything else names nothing.
            return new ScopedLink(!href.Contains(':', StringComparison.Ordinal), null);
        }

        return new ScopedLink(true, Target(target, OcfContainer.FragmentOf(href)));
    }

    /// <summary>The base URI of a content document: its path under the reserved host, so relative URLs resolve inside the container.</summary>
    private static Uri BaseUriOf(string path) =>
        new("https://" + Host + "/" + string.Join('/', path.Split('/').Select(Uri.EscapeDataString)));

    /// <summary>
    /// The resource resolver of every content document: a URI under the reserved host names a container entry, read with its font
    /// obfuscation removed; anything else (another host, <c>META-INF</c>) is not loaded.
    /// </summary>
    private ReadOnlyMemory<byte>? ReadResource(Uri uri)
    {
        if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, Host, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string path = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        if (path.StartsWith("META-INF/", StringComparison.Ordinal) || _container.Read(path) is not { } bytes)
        {
            return null;
        }

        return _obfuscation.Restore(path, bytes, Package.UniqueIdentifier);
    }

    /// <summary>
    /// Writes the table of contents as the document outline, each entry going to its anchor through a go-to action with the structure
    /// destination the named destination carries. An entry without a target in the spine is left out, its children kept.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.3.3 (document outline), §12.6.4.2 (go-to actions, <c>SD</c>); ISO 14289-2 §8.8.</remarks>
    private void AddOutline(PdfDocument document)
    {
        if (Navigation.Count == 0)
        {
            return;
        }

        PdfOutline outline = document.Outline ?? document.CreateOutline();
        foreach (EpubNavPoint point in Navigation)
        {
            AddPoint(document, point, outline.Add, 0);
        }
    }

    private void AddPoint(PdfDocument document, EpubNavPoint point, Func<string, PdfOutlineItem> add, int depth)
    {
        CosDictionary? destination = point.Path is { } path && Target(path, point.Fragment) is { } anchor ? DestinationOf(document, anchor) : null;
        if (destination is null || point.Title.Length == 0)
        {
            if (point.Path is not null || point.Title.Length == 0)
            {
                Report.Add(LayoutDiagnostics.EpubPackageRepaired, "navigation entry left out " + (point.Title.Length > 0 ? point.Title : point.Path ?? "(empty)"));
            }

            foreach (EpubNavPoint child in point.Children)
            {
                AddPoint(document, child, add, depth);
            }

            return;
        }

        PdfOutlineItem item = add(point.Title);
        item.Dictionary[ActionKey] = destination;
        _ = item.Dictionary.Remove(DestKey);
        foreach (EpubNavPoint child in point.Children)
        {
            AddPoint(document, child, item.Add, depth + 1);
        }
    }

    /// <summary>A go-to action to the named destination <paramref name="anchor"/>: its destination and, when it has one, its structure destination.</summary>
    private static CosDictionary? DestinationOf(PdfDocument document, string anchor)
    {
        if (document.Names?.Dests is not { } tree || !tree.TryGetValue(anchor, out CosObject? value))
        {
            return null;
        }

        CosObject resolved = document.Resolve(value);
        var action = new CosDictionary { [ActionTypeKey] = GoTo };
        if (resolved is CosDictionary named && named.TryGetValue(DKey, out CosObject? d))
        {
            action[DKey] = d;
            if (named.TryGetValue(SDKey, out CosObject? sd))
            {
                action[SDKey] = sd;
            }
        }
        else if (resolved is CosArray)
        {
            action[DKey] = value;
        }
        else
        {
            return null;
        }

        return action;
    }

    /// <inheritdoc/>
    public void Dispose() => _container.Dispose();

    /// <summary>A content document of the spine: its path, its conversion, its ids and the ids that stand for its start.</summary>
    private sealed class ContentDocument(string path)
    {
        public string Path { get; } = path;

        public HtmlConversion Conversion { get; set; } = null!;

        public HashSet<string> Ids { get; } = new(StringComparer.Ordinal);

        public HashSet<string> Aliases { get; } = new(StringComparer.Ordinal);
    }
}
