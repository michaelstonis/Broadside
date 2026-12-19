using System.IO.Compression;
using System.Xml.Linq;

namespace Broadside.Office.Tests;

/// <summary>An Office Open XML package read back with the BCL: its parts in order, each XML part parsed.</summary>
internal sealed class OfficePackage
{
    public static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    public static readonly XNamespace S = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    public static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static readonly XNamespace Rels = "http://schemas.openxmlformats.org/package/2006/relationships";
    public static readonly XNamespace Types = "http://schemas.openxmlformats.org/package/2006/content-types";
    public static readonly XNamespace Wp = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    public static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";

    private readonly Dictionary<string, byte[]> _parts = new(StringComparer.Ordinal);

    public OfficePackage(byte[] bytes)
    {
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        foreach (ZipArchiveEntry entry in archive.Entries)
        {
            using Stream stream = entry.Open();
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            _parts.Add(entry.FullName, buffer.ToArray());
            PartNames.Add(entry.FullName);
        }
    }

    public List<string> PartNames { get; } = [];

    public byte[] Bytes(string part) => _parts[part];

    public XDocument Xml(string part) => XDocument.Load(new MemoryStream(_parts[part]));

    /// <summary>The relationships of a part's relationships part, by ID: type and target.</summary>
    public Dictionary<string, (string Type, string Target, string? Mode)> Relationships(string part) =>
        Xml(part).Root!.Elements(Rels + "Relationship").ToDictionary(
            static element => (string)element.Attribute("Id")!,
            static element => ((string)element.Attribute("Type")!, (string)element.Attribute("Target")!, (string?)element.Attribute("TargetMode")));

    /// <summary>The content type of each override.</summary>
    public Dictionary<string, string> Overrides() =>
        Xml("[Content_Types].xml").Root!.Elements(Types + "Override").ToDictionary(static element => (string)element.Attribute("PartName")!, static element => (string)element.Attribute("ContentType")!);
}
