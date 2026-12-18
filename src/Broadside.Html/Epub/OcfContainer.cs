using System.IO.Compression;
using System.Text;
using Broadside.Diagnostics;
using Broadside.Html.Layout;

namespace Broadside.Html.Epub;

/// <summary>
/// The OCF ZIP container of an EPUB publication: its entries by path, read on demand and bounded in count, in expanded size per entry
/// and in total, and in path depth, since the publication is untrusted. Entries are never written anywhere, and a path that names
/// anything outside the container cannot be formed: <see cref="Combine"/> keeps every path under the root.
/// </summary>
/// <remarks>
/// EPUB 3.3 §4.2.2 (file and directory structure), §4.2.3 (file paths and file names), §4.2.4 (deriving file paths), §4.2.5 (URLs in
/// the OCF abstract container: parsing <c>..</c> at the root returns the root), §4.3.2 (ZIP file requirements) and §4.3.3 (the
/// <c>mimetype</c> file).
/// </remarks>
internal sealed class OcfContainer : IDisposable
{
    /// <summary>The content of the <c>mimetype</c> file (EPUB 3.3 §4.3.3).</summary>
    public const string MediaType = "application/epub+zip";

    /// <summary>The longest path accepted, in UTF-8 bytes (EPUB 3.3 §4.2.3).</summary>
    private const int MaxPathBytes = 65535;

    private readonly ZipArchive _zip;
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]?> _cache = new(StringComparer.Ordinal);
    private readonly EpubOptions _options;
    private readonly ConversionReport _report;
    private long _expanded;

    private OcfContainer(ZipArchive zip, EpubOptions options, ConversionReport report)
    {
        _zip = zip;
        _options = options;
        _report = report;
        int count = 0;
        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            if (++count > options.MaxEntries)
            {
                report.Add(LayoutDiagnostics.EpubInputLimitExceeded, $"container entries (limit {options.MaxEntries})");
                break;
            }

            string name = entry.FullName;
            if (name.EndsWith('/'))
            {
                continue;
            }

            if (!IsSafeName(name, options.MaxPathDepth, out bool tooDeep))
            {
                report.Add(tooDeep ? LayoutDiagnostics.EpubInputLimitExceeded : LayoutDiagnostics.EpubPackageRepaired,
                    tooDeep ? $"path depth (limit {options.MaxPathDepth})" : "an entry with an unsafe file name was skipped");
                continue;
            }

            _ = _entries.TryAdd(name, entry);
        }

        if (zip.Entries is not [{ FullName: "mimetype" }, ..] || Read("mimetype") is not { } mimetype || Encoding.ASCII.GetString(mimetype) != MediaType)
        {
            report.Add(LayoutDiagnostics.EpubPackageRepaired, "the mimetype file is missing, not first, or not " + MediaType);
        }
    }

    /// <summary>Opens the container in <paramref name="stream"/>.</summary>
    /// <exception cref="InvalidDataException">The stream is not a ZIP archive, or is larger than the total limit.</exception>
    public static OcfContainer Open(Stream stream, EpubOptions options, ConversionReport report)
    {
        Stream source = stream;
        if (!stream.CanSeek)
        {
            var buffer = new MemoryStream();
            if (CopyBounded(stream, buffer, options.MaxTotalLength) > options.MaxTotalLength)
            {
                throw new InvalidDataException($"The EPUB container is larger than the limit of {options.MaxTotalLength} bytes.");
            }

            buffer.Position = 0;
            source = buffer;
        }

        ZipArchive zip;
        try
        {
            zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: ReferenceEquals(source, stream));
        }
        catch (InvalidDataException exception)
        {
            throw new InvalidDataException("The input is not an EPUB publication: it is not a ZIP archive.", exception);
        }

        try
        {
            return new OcfContainer(zip, options, report);
        }
        catch
        {
            zip.Dispose();
            throw;
        }
    }

    /// <summary>Gets whether the container has an entry at <paramref name="path"/>.</summary>
    public bool Contains(string path) => _entries.ContainsKey(path);

    /// <summary>Returns the expanded bytes of the entry at <paramref name="path"/>, or null when there is none or it is past a limit (reported).</summary>
    public byte[]? Read(string path)
    {
        if (_cache.TryGetValue(path, out byte[]? cached))
        {
            return cached;
        }

        byte[]? bytes = _entries.TryGetValue(path, out ZipArchiveEntry? entry) ? ReadEntry(entry) : null;
        _cache[path] = bytes;
        return bytes;
    }

    private byte[]? ReadEntry(ZipArchiveEntry entry)
    {
        long limit = Math.Min(_options.MaxEntryLength, _options.MaxTotalLength - _expanded);
        if (entry.Length > _options.MaxEntryLength)
        {
            _report.Add(LayoutDiagnostics.EpubInputLimitExceeded, $"expanded size of an entry (limit {_options.MaxEntryLength} bytes)");
            return null;
        }

        try
        {
            using Stream input = entry.Open();
            using var output = new MemoryStream();

            // The declared length may lie; the bound is on what actually inflates.
            long read = CopyBounded(input, output, limit);
            if (read > limit)
            {
                _report.Add(LayoutDiagnostics.EpubInputLimitExceeded, read > _options.MaxEntryLength
                    ? $"expanded size of an entry (limit {_options.MaxEntryLength} bytes)"
                    : $"expanded size of the container (limit {_options.MaxTotalLength} bytes)");
                return null;
            }

            _expanded += read;
            return output.ToArray();
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or NotSupportedException)
        {
            _report.Add(LayoutDiagnostics.EpubPackageRepaired, "an entry that could not be inflated was skipped");
            return null;
        }
    }

    /// <summary>Copies at most <paramref name="limit"/> + 1 bytes; returns the count copied, past the limit when the source is longer.</summary>
    private static long CopyBounded(Stream input, Stream output, long limit)
    {
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = input.Read(buffer, 0, (int)Math.Min(buffer.Length, limit + 1 - total))) > 0)
        {
            output.Write(buffer, 0, read);
            total += read;
            if (total > limit)
            {
                break;
            }
        }

        return total;
    }

    /// <summary>
    /// Whether an entry name is a path this reader accepts: relative, separated by <c>/</c>, without empty, <c>.</c> or <c>..</c>
    /// segments, backslashes, colons or control characters, at most <paramref name="maxDepth"/> segments and 65,535 bytes.
    /// </summary>
    /// <remarks>EPUB 3.3 §4.2.3 forbids these characters in file names and bounds the path length.</remarks>
    internal static bool IsSafeName(string name, int maxDepth, out bool tooDeep)
    {
        tooDeep = false;
        if (name.Length == 0 || name[0] == '/' || Encoding.UTF8.GetByteCount(name) > MaxPathBytes)
        {
            return false;
        }

        int depth = 1;
        int start = 0;
        for (int i = 0; i <= name.Length; i++)
        {
            if (i < name.Length && name[i] != '/')
            {
                char c = name[i];
                if (c is '\\' or ':' or '\0' || char.IsControl(c))
                {
                    return false;
                }

                continue;
            }

            ReadOnlySpan<char> segment = name.AsSpan(start, i - start);
            if (segment.Length == 0 || segment is "." or "..")
            {
                return false;
            }

            if (i < name.Length && ++depth > maxDepth)
            {
                tooDeep = true;
                return false;
            }

            start = i + 1;
        }

        return true;
    }

    /// <summary>The directory part of <paramref name="path"/>, with its trailing <c>/</c>, or empty at the root.</summary>
    public static string DirectoryOf(string path) => path.LastIndexOf('/') is int slash and >= 0 ? path[..(slash + 1)] : string.Empty;

    /// <summary>
    /// Resolves the relative URL <paramref name="href"/> (its fragment and query removed, percent-decoded) against
    /// <paramref name="directory"/>; <c>..</c> at the root stays at the root. Null when <paramref name="href"/> is absolute (has a scheme
    /// or starts with <c>//</c>) or empty.
    /// </summary>
    /// <remarks>EPUB 3.3 §4.2.5: URLs resolve against the container root URL, and none can leave the container.</remarks>
    public static string? Combine(string directory, string href)
    {
        int cut = href.IndexOfAny(['#', '?']);
        string path = (cut >= 0 ? href[..cut] : href).Trim();
        if (path.Length == 0 || path.StartsWith("//", StringComparison.Ordinal) || HasScheme(path))
        {
            return null;
        }

        try
        {
            path = Uri.UnescapeDataString(path);
        }
        catch (UriFormatException)
        {
            return null;
        }

        var segments = new List<string>();
        string combined = path.StartsWith('/') ? path : directory + path;
        foreach (string segment in combined.Split('/'))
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

            segments.Add(segment);
        }

        return segments.Count == 0 ? null : string.Join('/', segments);
    }

    /// <summary>The fragment of <paramref name="href"/>, percent-decoded, or null.</summary>
    public static string? FragmentOf(string href)
    {
        int hash = href.IndexOf('#', StringComparison.Ordinal);
        if (hash < 0 || hash == href.Length - 1)
        {
            return null;
        }

        try
        {
            return Uri.UnescapeDataString(href[(hash + 1)..]);
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static bool HasScheme(string path)
    {
        int colon = path.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0)
        {
            return false;
        }

        for (int i = 0; i < colon; i++)
        {
            char c = path[i];
            if (!(char.IsAsciiLetter(c) || (i > 0 && (char.IsAsciiDigit(c) || c is '+' or '-' or '.'))))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public void Dispose() => _zip.Dispose();
}
