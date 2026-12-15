using System.Globalization;
using System.Runtime.CompilerServices;
using Broadside.Caching;
using Broadside.Fonts;
using Broadside.Graphics;
using Broadside.Objects;

namespace Broadside.Content;

/// <summary>
/// What the content interpreter derives from a document's resources once and reuses on every run: the decoded content of pages,
/// form XObjects and other nested streams, form and image views, the parameters of graphics state parameter dictionaries, and the
/// metrics Type 3 glyph descriptions declare.
/// </summary>
/// <remarks>
/// ISO 32000-2 §7.8.2, §7.8.3, §8.4.5, §8.10, §9.6.4. Entries are keyed by the object's identity and rebuilt when the object's
/// <c>Version</c> moved (a public mutation), so an edit is seen by the next run. Decoded data of a stream whose <c>Filter</c> or
/// <c>DecodeParms</c> is reached through a reference is also rebuilt after an object is added or removed (§7.3.10, issue #305). Thread-safe for concurrent runs: two threads may
/// compute the same entry and the last published wins; the values are immutable, so either is right. Entries live as long as the
/// object they are keyed on, which the document's object cache keeps for the document's lifetime, except decoded content: pages',
/// form XObjects' and patterns' decoded streams live in the document's content cache (issue #103), within
/// <see cref="PdfOptions.ContentCacheBudget"/>, the least recently used dropped and decoded again at their next run.
/// </remarks>
internal sealed class ContentResourceCache(PdfDocument document)
{
    private readonly ConditionalWeakTable<CosDictionary, ExtGStateParameters> _graphicsStates = [];
    private readonly ConditionalWeakTable<CosStream, PdfFormXObject> _forms = [];
    private readonly ConditionalWeakTable<CosStream, Images.PdfImage> _images = [];
    private readonly ConditionalWeakTable<CosStream, GlyphHead> _glyphHeads = [];

    /// <summary>The bytes charged for a content cache entry beyond its data.</summary>
    private const long ContentOverhead = 64;

    /// <summary>The scratch operands of <see cref="GetType3GlyphMetrics"/> on this thread.</summary>
    [ThreadStatic]
    private static OperandArena? _headArena;

    /// <summary>
    /// Returns the image view of an image XObject's stream, one per stream, so that painting an image allocates nothing (the view is
    /// stateless and live: it reads the stream's dictionary on every access).
    /// </summary>
    public Images.PdfImage? GetImage(CosStream stream, CosReference? reference)
    {
        if (_images.TryGetValue(stream, out Images.PdfImage? image) && Equals(image.Reference, reference))
        {
            return image;
        }

        image = Images.PdfImage.Create(document, (CosObject?)reference ?? stream);
        if (image is not null)
        {
            _images.AddOrUpdate(stream, image);
        }

        return image;
    }

    /// <summary>Returns the form view of a form XObject's stream, one per stream, so that painting a form allocates nothing.</summary>
    public PdfFormXObject GetForm(CosStream stream, CosReference? reference)
    {
        if (_forms.TryGetValue(stream, out PdfFormXObject? form) && Equals(form.Reference, reference))
        {
            return form;
        }

        form = new PdfFormXObject(document, stream, reference);
        _forms.AddOrUpdate(stream, form);
        return form;
    }

    /// <summary>
    /// Returns the decoded data of a content stream, decoded once while the stream and its dictionary are unchanged and the
    /// document's content cache holds it (issue #103: least recently used dropped beyond <see cref="PdfOptions.ContentCacheBudget"/>).
    /// </summary>
    public ReadOnlyMemory<byte> GetContent(CosStream stream, CancellationToken cancellationToken = default)
    {
        if (document.Caches.Content.TryGet(stream, out IBudgetedEntry? cached) && cached is DecodedContent content)
        {
            return content.Data;
        }

        // A cancelled decode throws before anything is stored, so the next run decodes afresh. The stamp is read before decoding.
        int dataVersion = stream.Version;
        int dictionaryVersion = stream.Dictionary.Version;
        int? stamp = DecodeStamp.Of(document, stream);
        ReadOnlyMemory<byte> data = document.Streams.Decode(stream, 0, cancellationToken);
        DecodedContent decoded = stamp is int objectsVersion
            ? new StampedContent(stream, dataVersion, dictionaryVersion, data, document, objectsVersion)
            : new DecodedContent(stream, dataVersion, dictionaryVersion, data);
        document.Caches.Content.Add(stream, decoded);
        return decoded.Data;
    }

    /// <summary>
    /// Returns what a Type 3 glyph description declares with its first operator (§9.6.4, Table 111), read once while the stream and
    /// its dictionary are unchanged, from the same decoded data the interpreter runs.
    /// </summary>
    public Type3GlyphMetrics GetType3GlyphMetrics(CosStream stream)
    {
        if (_glyphHeads.TryGetValue(stream, out GlyphHead? cached) && cached.IsCurrent(stream, document))
        {
            return cached.Metrics;
        }

        int dataVersion = stream.Version;
        int dictionaryVersion = stream.Dictionary.Version;
        int? stamp = DecodeStamp.Of(document, stream);
        Type3GlyphMetrics metrics = Type3GlyphMetrics.Read(GetContent(stream).Span, _headArena ??= new OperandArena());
        _glyphHeads.AddOrUpdate(
            stream,
            stamp is int objectsVersion ? new StampedGlyphHead(dataVersion, dictionaryVersion, metrics, objectsVersion) : new GlyphHead(dataVersion, dictionaryVersion, metrics));
        return metrics;
    }

    /// <summary>
    /// Returns the parameters of a graphics state parameter dictionary, read once while the dictionary is unchanged and no object is
    /// added or removed (a removal changes what its references resolve to, §7.3.10).
    /// </summary>
    public ExtGStateParameters GetGraphicsState(CosDictionary dictionary, CosReference? reference)
    {
        if (_graphicsStates.TryGetValue(dictionary, out ExtGStateParameters? cached) && cached.Version == dictionary.Version && cached.ObjectsVersion == document.ObjectsVersion)
        {
            return cached;
        }

        ExtGStateParameters parameters = ExtGStateParameters.Read(document, dictionary, reference);
        _graphicsStates.AddOrUpdate(dictionary, parameters);
        return parameters;
    }

    /// <summary>
    /// Returns the content of a page's <c>Contents</c> array: its streams decoded and joined with a line feed after each (Table 31),
    /// built once while the array, the objects its elements resolve to and their data and dictionaries are unchanged.
    /// </summary>
    public JoinedContent GetContent(CosArray contents, CancellationToken cancellationToken = default)
    {
        if (document.Caches.Content.TryGet(contents, out IBudgetedEntry? cached) && cached is JoinedContent joined)
        {
            return joined;
        }

        joined = JoinedContent.Create(contents, document, cancellationToken);
        document.Caches.Content.Add(contents, joined);
        return joined;
    }

    /// <summary>
    /// Returns the content of a page's <c>Contents</c> array as <see cref="GetContent(CosArray, CancellationToken)"/> joins it, for a
    /// reader that does not run the content interpreter: the same data, held to the same limit, and the same diagnostic, the first of
    /// the array's problems as <c>ContentStreamInvalid</c> against the array's first stream, or
    /// <paramref name="page"/> when that stream is a direct object.
    /// </summary>
    /// <param name="contents">The page's <c>Contents</c> array.</param>
    /// <param name="page">The page's reference, when it has one.</param>
    /// <param name="cancellationToken">Cancels the decoding.</param>
    public ReadOnlyMemory<byte> ReadContent(CosArray contents, CosReference? page, CancellationToken cancellationToken = default)
    {
        JoinedContent joined = GetContent(contents, cancellationToken);
        if (joined.Problems.Length > 0)
        {
            document.DiagnosticSink.ReportOnce(
                ContentIssues.Code(ContentIssue.StreamInvalid),
                ContentIssues.Severity(ContentIssue.StreamInvalid),
                joined.Problems[0],
                offset: null,
                (joined.Parts.Length > 0 ? joined.Parts[0].Reference : null) ?? page);
        }

        return joined.Data;
    }

    /// <summary>A content stream's decoded data, current while the stream's data and dictionary are unchanged.</summary>
    private record DecodedContent(CosStream Stream, int DataVersion, int DictionaryVersion, ReadOnlyMemory<byte> Data) : IBudgetedEntry
    {
        /// <inheritdoc/>
        public long Bytes => ContentOverhead + Data.Length;

        /// <inheritdoc/>
        public virtual bool IsCurrent => Stream.Version == DataVersion && Stream.Dictionary.Version == DictionaryVersion;
    }

    /// <summary>
    /// The decoded data of a stream whose <c>Filter</c> or <c>DecodeParms</c> is reached through a reference: also current only while
    /// no object is added or removed, which can change what the reference resolves to (§7.3.10, issue #305).
    /// </summary>
    private sealed record StampedContent(CosStream Stream, int DataVersion, int DictionaryVersion, ReadOnlyMemory<byte> Data, PdfDocument Document, int ObjectsVersion)
        : DecodedContent(Stream, DataVersion, DictionaryVersion, Data)
    {
        /// <inheritdoc/>
        public override bool IsCurrent => base.IsCurrent && Document.ObjectsVersion == ObjectsVersion;
    }

    /// <summary>What a Type 3 glyph description declares, current while the stream's data and dictionary are unchanged.</summary>
    private record GlyphHead(int DataVersion, int DictionaryVersion, Type3GlyphMetrics Metrics)
    {
        public virtual bool IsCurrent(CosStream stream, PdfDocument document) => stream.Version == DataVersion && stream.Dictionary.Version == DictionaryVersion;
    }

    /// <summary>A glyph head decoded through a referenced <c>Filter</c> or <c>DecodeParms</c>: also current only while no object is added or removed.</summary>
    private sealed record StampedGlyphHead(int DataVersion, int DictionaryVersion, Type3GlyphMetrics Metrics, int ObjectsVersion)
        : GlyphHead(DataVersion, DictionaryVersion, Metrics)
    {
        public override bool IsCurrent(CosStream stream, PdfDocument document) => base.IsCurrent(stream, document) && document.ObjectsVersion == ObjectsVersion;
    }

    /// <summary>A page's <c>Contents</c> array read as one stream, and what it was built from.</summary>
    internal sealed class JoinedContent : IBudgetedEntry
    {
        private readonly CosArray _array;
        private readonly PdfDocument _document;
        private readonly int _arrayVersion;

        /// <summary>
        /// The document's <c>ObjectsVersion</c> before decoding, when a stream's <c>Filter</c> or <c>DecodeParms</c> is reached through
        /// a reference (an added or removed object can change what it resolves to, §7.3.10, issue #305); -1 otherwise.
        /// </summary>
        private readonly int _objectsVersion;
        private readonly CosObject[] _elements;
        private readonly int[] _dataVersions;
        private readonly int[] _dictionaryVersions;

        private JoinedContent(CosArray array, PdfDocument document, int arrayVersion, int objectsVersion, CosObject[] elements, int[] dataVersions, int[] dictionaryVersions, byte[] data, ContentPart[] parts, string[] problems)
        {
            _array = array;
            _document = document;
            _arrayVersion = arrayVersion;
            _objectsVersion = objectsVersion;
            _elements = elements;
            _dataVersions = dataVersions;
            _dictionaryVersions = dictionaryVersions;
            Data = data;
            Parts = parts;
            Problems = problems;
        }

        /// <summary>Gets the decoded streams, each followed by a line feed.</summary>
        public ReadOnlyMemory<byte> Data { get; }

        /// <summary>Gets where each stream starts in <see cref="Data"/>, in array order; empty when no element is a stream.</summary>
        public ContentPart[] Parts { get; }

        /// <summary>
        /// Gets the messages of the truncation at the decoded length limit, first, and of the elements that are not streams; every run
        /// reports the first again (<see cref="ContentIssue.StreamInvalid"/>).
        /// </summary>
        public string[] Problems { get; }

        /// <inheritdoc/>
        public long Bytes => ContentOverhead + Data.Length;

        /// <inheritdoc/>
        bool IBudgetedEntry.IsCurrent => IsCurrent(_array, _document);

        public static JoinedContent Create(CosArray array, PdfDocument document, CancellationToken cancellationToken)
        {
            int arrayVersion = array.Version;
            int objectsVersion = document.ObjectsVersion;
            bool stamped = false;
            int count = array.Count;
            var elements = new CosObject[count];
            int[] dataVersions = new int[count];
            int[] dictionaryVersions = new int[count];
            var decoded = new ReadOnlyMemory<byte>[count];
            int[] lengths = new int[count];
            List<string>? problems = null;

            // Table 31: the array's streams are one stream split in parts, so the joined data is held to the one-stream limit
            // (MaxDecodedLength, §7.4) and truncated there like a stream. Each element alone already is, but one stream named many
            // times would otherwise join to that limit times the array's length.
            int limit = (int)Math.Min(document.Streams.MaxDecodedLength, Array.MaxLength);
            int total = 0;
            bool truncated = false;
            for (int index = 0; index < count; index++)
            {
                CosObject element = document.Resolve(array[index]);
                elements[index] = element;
                if (element is CosStream stream)
                {
                    dataVersions[index] = stream.Version;
                    dictionaryVersions[index] = stream.Dictionary.Version;
                    stamped |= DecodeStamp.ReadsReferences(stream.Dictionary);
                    if (total == limit)
                    {
                        truncated = true;
                        continue;
                    }

                    decoded[index] = document.Streams.Decode(stream, 0, cancellationToken);
                    int length = (int)Math.Min(decoded[index].Length + 1L, limit - total);
                    truncated |= length <= decoded[index].Length;
                    lengths[index] = length;
                    total += length;
                }
                else
                {
                    (problems ??= []).Add($"Element {index} of the page's Contents array is not a stream; skipped.");
                }
            }

            if (truncated)
            {
                // First: a run reports one problem of the array, and content left out matters more than an element skipped.
                (problems ??= []).Insert(0, string.Create(
                    CultureInfo.InvariantCulture,
                    $"The page's Contents array decodes to more than the limit of {limit} bytes; it is truncated there."));
            }

            byte[] data = new byte[total];
            var parts = new List<ContentPart>(count);
            int position = 0;
            for (int index = 0; index < count; index++)
            {
                if (lengths[index] > 0)
                {
                    parts.Add(new ContentPart(position, array[index] as CosReference));
                    ReadOnlySpan<byte> part = decoded[index].Span;
                    part = part[..Math.Min(part.Length, lengths[index])];
                    part.CopyTo(data.AsSpan(position));
                    position += part.Length;
                    if (lengths[index] > part.Length)
                    {
                        data[position++] = (byte)'\n';
                    }
                }
            }

            return new JoinedContent(array, document, arrayVersion, stamped ? objectsVersion : -1, elements, dataVersions, dictionaryVersions, data, [.. parts], problems is null ? [] : [.. problems]);
        }

        /// <summary>
        /// Returns whether nothing this content was built from has changed since: the array, what its elements resolve to, their data
        /// and dictionaries, and, for a stream decoded through a referenced <c>Filter</c> or <c>DecodeParms</c>, the document's objects.
        /// </summary>
        public bool IsCurrent(CosArray array, PdfDocument document)
        {
            if (array.Version != _arrayVersion || array.Count != _elements.Length || (_objectsVersion >= 0 && document.ObjectsVersion != _objectsVersion))
            {
                return false;
            }

            for (int index = 0; index < _elements.Length; index++)
            {
                CosObject element = document.Resolve(array[index]);
                if (!ReferenceEquals(element, _elements[index])
                    || (element is CosStream stream && (stream.Version != _dataVersions[index] || stream.Dictionary.Version != _dictionaryVersions[index])))
                {
                    return false;
                }
            }

            return true;
        }
    }
}
