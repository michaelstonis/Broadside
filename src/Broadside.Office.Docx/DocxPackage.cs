using System.IO.Compression;
using System.Xml;
using Broadside.Diagnostics;

namespace Broadside.Office;

/// <summary>One relationship of a part: its id, type, target part name (or external target) and whether the target is external.</summary>
internal sealed record DocxRelationship(string Id, string Type, string Target, bool External);

/// <summary>
/// A WordprocessingML package read under the conversion's bounds: parts by name (case-insensitive, as part names are), relationships,
/// and XML readers that refuse DTDs and resolve nothing. Bytes are counted as they are inflated, so a ZIP header that understates a
/// part's size gains nothing.
/// </summary>
/// <remarks>ISO/IEC 29500-2 §9.1 (abstract package model), §9.3 (relationships) and §10 (physical package, ZIP).</remarks>
internal sealed class DocxPackage : IDisposable
{
    /// <summary>The transitional WordprocessingML namespace.</summary>
    public const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    /// <summary>The relationships namespace of attributes such as <c>r:id</c> and <c>r:embed</c>.</summary>
    public const string R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

    /// <summary>The DrawingML main namespace.</summary>
    public const string A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    /// <summary>The WordprocessingML drawing namespace (<c>wp:inline</c>, <c>wp:anchor</c>).</summary>
    public const string WP = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";

    private const string PackageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";

    private static readonly byte[] OleSignature = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly DocxOptions _options;
    private readonly DocxReport _report;
    private long _expanded;
    private long _elements;

    private DocxPackage(ZipArchive zip, DocxOptions options, DocxReport report)
    {
        _zip = zip;
        _options = options;
        _report = report;
        int count = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (++count > options.MaxPartCount)
            {
                report.Add(DocxDiagnostics.DocxLimitExceeded, $"The package has more than {options.MaxPartCount} parts; the rest are ignored.");
                break;
            }

            if (entry.FullName.Length > 0 && entry.FullName[^1] != '/')
            {
                _entries.TryAdd(entry.FullName.TrimStart('/'), entry);
            }
        }
    }

    /// <summary>Gets a value indicating whether a bound was reached; reading stops once it is.</summary>
    public bool Stopped { get; private set; }

    /// <summary>Opens the package held by <paramref name="input"/>, copying a stream that cannot seek under <see cref="DocxOptions.MaxPackageSize"/>.</summary>
    /// <exception cref="NotSupportedException">The input is an OLE compound file: a legacy .doc file or an encrypted package.</exception>
    /// <exception cref="InvalidDataException">The input is larger than the bound or is not a ZIP package.</exception>
    public static DocxPackage Open(Stream input, DocxOptions options, DocxReport report)
    {
        Stream seekable = input;
        if (!input.CanSeek)
        {
            var copy = new MemoryStream();
            CopyBounded(input, copy, options.MaxPackageSize, "The package is larger than the bound of {0} bytes.");
            copy.Position = 0;
            seekable = copy;
        }
        else if (input.Length - input.Position > options.MaxPackageSize)
        {
            throw new InvalidDataException($"The package is larger than the bound of {options.MaxPackageSize} bytes.");
        }

        Span<byte> head = stackalloc byte[8];
        long start = seekable.Position;
        int read = seekable.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        seekable.Position = start;
        if (read == head.Length && head.SequenceEqual(OleSignature))
        {
            throw new NotSupportedException("The input is an OLE compound file: a legacy Word document (.doc) or an encrypted package, neither of which is converted.");
        }

        ZipArchive zip;
        try
        {
            zip = new ZipArchive(seekable, ZipArchiveMode.Read, leaveOpen: ReferenceEquals(seekable, input));
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException("The input is not a ZIP package, so it is not a Word document.", exception);
        }

        return new DocxPackage(zip, options, report);
    }

    /// <summary>Returns whether the package holds the part <paramref name="name"/>.</summary>
    public bool Has(string name) => _entries.ContainsKey(name);

    /// <summary>
    /// Reads the part <paramref name="name"/>, or returns null (with a diagnostic) when it is missing, larger than the part bound or
    /// would exceed the expansion bound. A missing optional part is not a diagnostic when <paramref name="optional"/> is set.
    /// </summary>
    public byte[]? Read(string name, bool optional = false)
    {
        if (Stopped)
        {
            return null;
        }

        if (!_entries.TryGetValue(name, out ZipArchiveEntry? entry))
        {
            if (!optional)
            {
                _report.Add(DocxDiagnostics.DocxPartMissing, $"The part /{name} is referred to but not in the package; its content is left out.");
            }

            return null;
        }

        long limit = Math.Min(_options.MaxPartSize, _options.MaxExpandedSize - _expanded);
        if (entry.Length > limit)
        {
            ReportSize(name, entry.Length > _options.MaxPartSize);
            return null;
        }

        try
        {
            using Stream stream = entry.Open();
            var buffer = new MemoryStream((int)Math.Min(Math.Max(entry.Length, 0), 1 << 20));
            if (!CopyBounded(stream, buffer, limit))
            {
                ReportSize(name, limit == _options.MaxPartSize);
                return null;
            }

            _expanded += buffer.Length;
            return buffer.ToArray();
        }
        catch (InvalidDataException exception)
        {
            _report.Add(DocxDiagnostics.DocxPartMissing, $"The part /{name} cannot be inflated ({exception.Message}); its content is left out.");
            return null;
        }
    }

    /// <summary>Opens an XML reader over the part <paramref name="name"/>, or returns null when the part cannot be read.</summary>
    public DocxXml? OpenXml(string name, bool optional = false)
    {
        byte[]? bytes = Read(name, optional);
        if (bytes is null)
        {
            return null;
        }

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            IgnoreComments = true,
            IgnoreProcessingInstructions = true,
            IgnoreWhitespace = false,
            CloseInput = true,
            MaxCharactersFromEntities = 0,
            MaxCharactersInDocument = Math.Max(bytes.LongLength * 4, 1024),
        };

        return new DocxXml(XmlReader.Create(new MemoryStream(bytes, writable: false), settings), name, this);
    }

    /// <summary>
    /// Reads the relationships of <paramref name="sourcePart"/> (empty for the package itself), with internal targets resolved to
    /// part names. A missing relationships part yields none.
    /// </summary>
    public Dictionary<string, DocxRelationship> Relationships(string sourcePart)
    {
        var relationships = new Dictionary<string, DocxRelationship>(StringComparer.Ordinal);
        string directory = sourcePart.Length == 0 ? string.Empty : DirectoryOf(sourcePart);
        string relsName = sourcePart.Length == 0 ? "_rels/.rels" : string.Concat(directory, "_rels/", sourcePart[directory.Length..], ".rels");
        using DocxXml? xml = OpenXml(relsName, optional: true);
        if (xml is null)
        {
            return relationships;
        }

        xml.Run(() =>
        {
            XmlReader reader = xml.Reader;
            while (xml.Next())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "Relationship" && reader.NamespaceURI == PackageRelationships)
                {
                    string? id = reader.GetAttribute("Id");
                    string? type = reader.GetAttribute("Type");
                    string? target = reader.GetAttribute("Target");
                    bool external = string.Equals(reader.GetAttribute("TargetMode"), "External", StringComparison.OrdinalIgnoreCase);
                    if (id is not null && type is not null && target is not null)
                    {
                        relationships.TryAdd(id, new DocxRelationship(id, type, external ? target : Resolve(directory, target), external));
                    }
                }
            }
        });

        return relationships;
    }

    /// <summary>Counts one element read against the conversion's bound; false (with a diagnostic, once) when the bound is reached.</summary>
    public bool CountElement()
    {
        if (Stopped)
        {
            return false;
        }

        if (++_elements > _options.MaxElementCount)
        {
            LimitReached($"The package has more than {_options.MaxElementCount} XML elements; reading stops there.");
            return false;
        }

        return true;
    }

    /// <summary>Gets the deepest element nesting read.</summary>
    public int MaxDepth => _options.MaxXmlDepth;

    /// <summary>Gets the conversion's report.</summary>
    public DocxReport Report => _report;

    /// <summary>Records that a bound was reached and stops reading.</summary>
    public void LimitReached(string message)
    {
        if (!Stopped)
        {
            Stopped = true;
            _report.Add(DocxDiagnostics.DocxLimitExceeded, message);
        }
    }

    /// <inheritdoc/>
    public void Dispose() => _zip.Dispose();

    /// <summary>The directory of a part name, with its trailing slash, or empty at the root.</summary>
    private static string DirectoryOf(string part)
    {
        int slash = part.LastIndexOf('/');
        return slash < 0 ? string.Empty : part[..(slash + 1)];
    }

    /// <summary>Resolves a relative target against <paramref name="directory"/>: <c>..</c> and <c>.</c> segments, a leading slash for the root.</summary>
    internal static string Resolve(string directory, string target)
    {
        string path = target.Length > 0 && target[0] == '/' ? target[1..] : directory + target;
        int hash = path.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0)
        {
            path = path[..hash];
        }

        var segments = new List<string>();
        foreach (string segment in path.Split('/'))
        {
            if (segment is "" or ".")
            {
                continue;
            }

            if (segment == "..")
            {
                if (segments.Count > 0)
                {
                    segments.RemoveAt(segments.Count - 1);
                }

                continue;
            }

            segments.Add(Uri.UnescapeDataString(segment));
        }

        return string.Join('/', segments);
    }

    private void ReportSize(string name, bool partBound)
    {
        if (partBound)
        {
            _report.Add(DocxDiagnostics.DocxLimitExceeded, $"The part /{name} is larger than the bound of {_options.MaxPartSize} bytes; it is skipped.");
        }
        else
        {
            LimitReached($"Reading the part /{name} would inflate more than {_options.MaxExpandedSize} bytes from the package; reading stops there.");
        }
    }

    /// <summary>Copies at most <paramref name="limit"/> bytes; false when the source holds more.</summary>
    private static bool CopyBounded(Stream source, Stream destination, long limit, string? throwMessage = null)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > limit)
            {
                if (throwMessage is not null)
                {
                    throw new InvalidDataException(string.Format(System.Globalization.CultureInfo.InvariantCulture, throwMessage, limit));
                }

                return false;
            }

            destination.Write(buffer, 0, read);
        }

        return true;
    }
}
