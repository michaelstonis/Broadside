using System.Xml.Linq;
using Broadside.Diagnostics;
using Broadside.Html.Layout;

namespace Broadside.Html.Epub;

/// <summary>An item of the manifest: a publication resource with its path in the container.</summary>
/// <param name="Id">The item's <c>id</c>.</param>
/// <param name="Path">The resource's path in the container, resolved against the package document.</param>
/// <param name="MediaType">The <c>media-type</c>.</param>
/// <param name="Properties">The <c>properties</c> (EPUB 3), such as <c>nav</c> and <c>scripted</c>.</param>
/// <param name="Fallback">The <c>fallback</c> item's id, or null.</param>
/// <remarks>EPUB 3.3 §5.6.2 (the <c>item</c> element).</remarks>
internal sealed record EpubManifestItem(string Id, string Path, string MediaType, string[] Properties, string? Fallback)
{
    /// <summary>Gets whether the item is an XHTML content document (or, leniently, HTML).</summary>
    public bool IsXhtml => MediaType is "application/xhtml+xml" or "text/html";
}

/// <summary>A content document in reading order: its manifest item and whether its <c>itemref</c> marks it fixed layout.</summary>
/// <param name="Item">The XHTML content document the spine item resolves to through its fallback chain.</param>
/// <param name="PrePaginated">Whether the <c>itemref</c> carries <c>rendition:layout-pre-paginated</c>.</param>
/// <remarks>EPUB 3.3 §5.7.2 (the <c>itemref</c> element) and §8.2.2.1.1 (the layout override).</remarks>
internal sealed record EpubSpineItem(EpubManifestItem Item, bool PrePaginated);

/// <summary>
/// The package document of a publication (EPUB 3 or EPUB 2 OPF): its metadata, manifest and spine, and where its navigation is.
/// Lenient: what breaks a rule but can be worked around is reported as <c>EpubPackageRepaired</c>.
/// </summary>
/// <remarks>
/// EPUB 3.3 §4.2.6.3.1 (the container file: the first <c>rootfile</c> of media type <c>application/oebps-package+xml</c>), §5.4 (the
/// <c>package</c> element and its <c>unique-identifier</c>), §5.5.3.1.1 (<c>dc:identifier</c>), §5.5.3.1.2 (<c>dc:title</c>),
/// §5.5.3.1.3 (<c>dc:language</c>), §5.5.3.2.3 (<c>dc:creator</c>), §5.5.4 (<c>meta</c>), §5.6.2 (<c>item</c>), §3.5.1 (manifest
/// fallbacks), §5.7.1 (<c>spine</c>), §5.7.2 (<c>itemref</c>; <c>linear="no"</c> items are printed in spine order too), §6.3.2
/// (scripting) and §8.2.2.1 (<c>rendition:layout</c>).
/// EPUB Accessibility 1.1 §2.2 (package metadata: <c>schema:accessMode</c>, <c>schema:accessibilityFeature</c>,
/// <c>schema:accessibilitySummary</c>). EPUB 2 packages (IDPF OPF 2.0.1) are read through the same elements, with the NCX named by the
/// spine's <c>toc</c> attribute.
/// </remarks>
internal sealed class EpubPackage
{
    private const string DublinCore = "http://purl.org/dc/elements/1.1/";

    /// <summary>The longest manifest fallback chain followed.</summary>
    private const int MaxFallbacks = 16;

    private EpubPackage(string path)
    {
        Path = path;
        Directory = OcfContainer.DirectoryOf(path);
    }

    /// <summary>Gets the package document's path in the container.</summary>
    public string Path { get; }

    /// <summary>Gets the directory relative URLs of the package document resolve against.</summary>
    public string Directory { get; }

    /// <summary>Gets the <c>version</c> of the <c>package</c> element (<c>3.0</c>, <c>2.0</c>), or null.</summary>
    public string? Version { get; private set; }

    /// <summary>Gets the publication's unique identifier, or null.</summary>
    public string? UniqueIdentifier { get; private set; }

    /// <summary>Gets the titles, the main title first.</summary>
    public List<string> Titles { get; } = [];

    /// <summary>Gets the creators.</summary>
    public List<string> Creators { get; } = [];

    /// <summary>Gets the languages.</summary>
    public List<string> Languages { get; } = [];

    /// <summary>Gets the subjects.</summary>
    public List<string> Subjects { get; } = [];

    /// <summary>Gets the description, or null.</summary>
    public string? Description { get; private set; }

    /// <summary>Gets the access modes (<c>schema:accessMode</c>).</summary>
    public List<string> AccessModes { get; } = [];

    /// <summary>Gets the accessibility features (<c>schema:accessibilityFeature</c>).</summary>
    public List<string> AccessibilityFeatures { get; } = [];

    /// <summary>Gets the accessibility summary (<c>schema:accessibilitySummary</c>), or null.</summary>
    public string? AccessibilitySummary { get; private set; }

    /// <summary>Gets whether the package declares a fixed layout for every content document (<c>rendition:layout</c> <c>pre-paginated</c>).</summary>
    public bool PrePaginated { get; private set; }

    /// <summary>Gets the manifest by item id.</summary>
    public Dictionary<string, EpubManifestItem> Manifest { get; } = new(StringComparer.Ordinal);

    /// <summary>Gets the content documents in reading order.</summary>
    public List<EpubSpineItem> Spine { get; } = [];

    /// <summary>Gets the EPUB 3 navigation document, or null.</summary>
    public EpubManifestItem? Navigation { get; private set; }

    /// <summary>Gets the EPUB 2 NCX, or null.</summary>
    public EpubManifestItem? Ncx { get; private set; }

    /// <summary>Reads the package document the container file names.</summary>
    /// <exception cref="InvalidDataException">The container has no container file, it names no package document, or the package document is not XML.</exception>
    public static EpubPackage Read(OcfContainer container, ConversionReport report)
    {
        XDocument containerFile = EpubXml.Load(container.Read("META-INF/container.xml"))
            ?? throw new InvalidDataException("The input is not an EPUB publication: META-INF/container.xml is missing or not XML.");
        string? path = null;
        foreach (XElement rootfile in containerFile.DescendantsNamed("rootfile"))
        {
            if (rootfile.Attr("full-path") is { } fullPath && rootfile.Attr("media-type") is null or "application/oebps-package+xml")
            {
                path = OcfContainer.Combine(string.Empty, fullPath);
                if (path is not null)
                {
                    break;
                }
            }
        }

        if (path is null)
        {
            throw new InvalidDataException("The EPUB container file names no package document.");
        }

        XDocument document = EpubXml.Load(container.Read(path))
            ?? throw new InvalidDataException($"The EPUB package document '{path}' is missing or not XML.");
        var package = new EpubPackage(path);
        package.Parse(document, container, report);
        return package;
    }

    private void Parse(XDocument document, OcfContainer container, ConversionReport report)
    {
        XElement root = document.Root!;
        Version = root.Attr("version");
        string? uniqueId = root.Attr("unique-identifier");
        XElement? metadata = root.ElementsNamed("metadata").FirstOrDefault();
        if (metadata is not null)
        {
            ReadMetadata(metadata, uniqueId);
        }

        XElement? manifest = root.ElementsNamed("manifest").FirstOrDefault();
        foreach (XElement item in manifest?.ElementsNamed("item") ?? [])
        {
            if (item.Attr("id") is not { } id || item.Attr("href") is not { } href)
            {
                report.Add(LayoutDiagnostics.EpubPackageRepaired, "a manifest item without id or href");
                continue;
            }

            if (OcfContainer.Combine(Directory, href) is not { } itemPath)
            {
                // A remote resource (EPUB 3.3 §3.3.4) is never fetched.
                continue;
            }

            _ = Manifest.TryAdd(id, new EpubManifestItem(id, itemPath, item.Attr("media-type")?.ToLowerInvariant() ?? string.Empty,
                EpubXml.Words(item.Attr("properties")), item.Attr("fallback")));
        }

        Navigation = Manifest.Values.FirstOrDefault(static item => item.Properties.Contains("nav", StringComparer.Ordinal));
        XElement? spine = root.ElementsNamed("spine").FirstOrDefault();
        Ncx = spine?.Attr("toc") is { } toc && Manifest.TryGetValue(toc, out EpubManifestItem? ncx)
            ? ncx
            : Manifest.Values.FirstOrDefault(static item => item.MediaType == "application/x-dtbncx+xml");
        foreach (XElement itemref in spine?.ElementsNamed("itemref") ?? [])
        {
            if (itemref.Attr("idref") is not { } idref || !Manifest.TryGetValue(idref, out EpubManifestItem? item))
            {
                report.Add(LayoutDiagnostics.EpubPackageRepaired, "spine item " + (itemref.Attr("idref") ?? "without idref") + " is not in the manifest");
                continue;
            }

            if (ContentDocument(item) is not { } content)
            {
                report.Add(LayoutDiagnostics.EpubPackageRepaired, $"spine item {idref} ({item.MediaType}) has no XHTML content document in its fallback chain");
                continue;
            }

            if (!container.Contains(content.Path))
            {
                report.Add(LayoutDiagnostics.EpubPackageRepaired, "content document " + content.Path + " is not in the container");
                continue;
            }

            string[] properties = EpubXml.Words(itemref.Attr("properties"));
            bool prePaginated = properties.Contains("rendition:layout-pre-paginated", StringComparer.Ordinal)
                || (PrePaginated && !properties.Contains("rendition:layout-reflowable", StringComparer.Ordinal));
            Spine.Add(new EpubSpineItem(content, prePaginated));
        }
    }

    /// <summary>The first XHTML content document in <paramref name="item"/>'s fallback chain (EPUB 3.3 §3.5.1), or null.</summary>
    private EpubManifestItem? ContentDocument(EpubManifestItem item)
    {
        EpubManifestItem? current = item;
        for (int i = 0; i <= MaxFallbacks && current is not null; i++)
        {
            if (current.IsXhtml)
            {
                return current;
            }

            current = current.Fallback is { } fallback ? Manifest.GetValueOrDefault(fallback) : null;
        }

        return null;
    }

    private void ReadMetadata(XElement metadata, string? uniqueId)
    {
        string? firstIdentifier = null;
        foreach (XElement element in metadata.Elements())
        {
            string value = EpubXml.Collapse(element.Value);
            if (element.Name.Namespace == DublinCore)
            {
                switch (element.Name.LocalName)
                {
                    case "identifier":
                        firstIdentifier ??= value;
                        if (uniqueId is not null && element.Attr("id") == uniqueId)
                        {
                            UniqueIdentifier = value;
                        }

                        break;
                    case "title" when value.Length > 0:
                        Titles.Add(value);
                        break;
                    case "creator" when value.Length > 0:
                        Creators.Add(value);
                        break;
                    case "language" when value.Length > 0:
                        Languages.Add(value);
                        break;
                    case "subject" when value.Length > 0:
                        Subjects.Add(value);
                        break;
                    case "description" when value.Length > 0:
                        Description ??= value;
                        break;
                }

                continue;
            }

            if (element.Name.LocalName != "meta" || element.Attr("refines") is not null)
            {
                continue;
            }

            // EPUB 3 writes <meta property="p">value</meta>; EPUB 2 writes <meta name="p" content="value"/>.
            string? property = element.Attr("property") ?? element.Attr("name");
            string content = element.Attr("property") is not null ? value : EpubXml.Collapse(element.Attr("content") ?? string.Empty);
            if (property is null || content.Length == 0)
            {
                continue;
            }

            switch (property)
            {
                case "schema:accessMode":
                    AccessModes.Add(content);
                    break;
                case "schema:accessibilityFeature":
                    AccessibilityFeatures.Add(content);
                    break;
                case "schema:accessibilitySummary":
                    AccessibilitySummary ??= content;
                    break;
                case "rendition:layout":
                    PrePaginated = content == "pre-paginated";
                    break;
            }
        }

        UniqueIdentifier ??= firstIdentifier;
    }
}
