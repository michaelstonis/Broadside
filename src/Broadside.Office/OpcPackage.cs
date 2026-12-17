using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Broadside.Office;

/// <summary>
/// An Office Open XML package written forward only: a ZIP archive whose parts are written one after another, each XML part streamed
/// through its own <see cref="XmlWriter"/>.
/// </summary>
/// <remarks>
/// ISO/IEC 29500-2 (Open Packaging Conventions) §8 (parts, relationships, content types) and Annex C (ZIP). Deterministic (ADR 0021):
/// every entry is dated 1980-01-01, the earliest date ZIP can hold, and the output stream is wrapped so it is written forward only,
/// so a seekable and a non-seekable stream receive the same bytes. Not thread-safe.
/// </remarks>
internal sealed class OpcPackage : IDisposable
{
    public const string RelationshipsNamespace = "http://schemas.openxmlformats.org/package/2006/relationships";
    public const string DocumentRelationshipsNamespace = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string ContentTypesNamespace = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly DateTimeOffset EntryDate = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly XmlWriterSettings Settings = new()
    {
        Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        CloseOutput = false,
        Indent = false,
        NewLineHandling = NewLineHandling.None,
        CheckCharacters = true,
    };

    private readonly ZipArchive _archive;

    public OpcPackage(Stream output)
    {
        _archive = new ZipArchive(new ForwardOnlyStream(output), ZipArchiveMode.Create, leaveOpen: true, Encoding.UTF8);
    }

    /// <summary>Writes the part <paramref name="name"/> (without the leading slash) with <paramref name="write"/>.</summary>
    public void WriteXml(string name, Action<XmlWriter> write)
    {
        using Stream stream = Open(name);
        using var writer = XmlWriter.Create(stream, Settings);
        writer.WriteStartDocument(standalone: true);
        write(writer);
        writer.WriteEndDocument();
    }

    /// <summary>Writes the binary part <paramref name="name"/>.</summary>
    public void WriteBinary(string name, ReadOnlySpan<byte> data)
    {
        using Stream stream = Open(name);
        stream.Write(data);
    }

    /// <summary>Writes <c>[Content_Types].xml</c>: the defaults by extension and the overrides by part name, in the order given.</summary>
    public void WriteContentTypes(IEnumerable<(string Extension, string Type)> defaults, IEnumerable<(string Part, string Type)> overrides)
    {
        WriteXml("[Content_Types].xml", writer =>
        {
            writer.WriteStartElement("Types", ContentTypesNamespace);
            foreach ((string extension, string type) in defaults)
            {
                writer.WriteStartElement("Default", ContentTypesNamespace);
                writer.WriteAttributeString("Extension", extension);
                writer.WriteAttributeString("ContentType", type);
                writer.WriteEndElement();
            }

            foreach ((string part, string type) in overrides)
            {
                writer.WriteStartElement("Override", ContentTypesNamespace);
                writer.WriteAttributeString("PartName", "/" + part);
                writer.WriteAttributeString("ContentType", type);
                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        });
    }

    /// <summary>Writes a relationships part: each relationship's ID, type, target and whether the target is external.</summary>
    public void WriteRelationships(string name, IEnumerable<(string Id, string Type, string Target, bool External)> relationships)
    {
        WriteXml(name, writer =>
        {
            writer.WriteStartElement("Relationships", RelationshipsNamespace);
            foreach ((string id, string type, string target, bool external) in relationships)
            {
                writer.WriteStartElement("Relationship", RelationshipsNamespace);
                writer.WriteAttributeString("Id", id);
                writer.WriteAttributeString("Type", type);
                writer.WriteAttributeString("Target", target);
                if (external)
                {
                    writer.WriteAttributeString("TargetMode", "External");
                }

                writer.WriteEndElement();
            }

            writer.WriteEndElement();
        });
    }

    public void Dispose() => _archive.Dispose();

    private Stream Open(string name)
    {
        ZipArchiveEntry entry = _archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = EntryDate;
        return entry.Open();
    }

    /// <summary>A write-only view of a stream that cannot seek, so the archive writes every entry the same way whatever the stream.</summary>
    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => false;

        public override bool CanSeek => false;

        public override bool CanWrite => true;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() => inner.Flush();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);

        public override void Write(ReadOnlySpan<byte> buffer) => inner.Write(buffer);
    }
}
