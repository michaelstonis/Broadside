using System.Text;
using Broadside.Diagnostics;

namespace Broadside.Html.Layout;

/// <summary>
/// Loads the resources a document names: <c>data:</c> URLs are decoded here, everything else goes through the caller's resolver, and
/// nothing goes anywhere when there is none. Bounded in count and in size, since the document is untrusted.
/// </summary>
/// <remarks>CSS Values and Units Level 3 §3.4 (resource locators) and RFC 2397 (the <c>data:</c> URL scheme).</remarks>
internal sealed class ResourceLoader(HtmlOptions options, ConversionReport report)
{
    /// <summary>The most resources loaded in one conversion.</summary>
    public const int MaxResources = 256;

    /// <summary>The largest resource accepted, in bytes.</summary>
    public const int MaxResourceBytes = 64 * 1024 * 1024;

    private readonly Dictionary<string, ReadOnlyMemory<byte>?> _cache = new(StringComparer.Ordinal);
    private int _loads;

    /// <summary>Returns the bytes of <paramref name="url"/>, or null (reported) when it cannot be loaded.</summary>
    public ReadOnlyMemory<byte>? Load(string url)
    {
        url = url.Trim();
        if (url.Length == 0)
        {
            return null;
        }

        if (_cache.TryGetValue(url, out ReadOnlyMemory<byte>? cached))
        {
            return cached;
        }

        ReadOnlyMemory<byte>? result = LoadUncached(url);
        _cache[url] = result;
        if (result is null)
        {
            report.Add(LayoutDiagnostics.HtmlResourceNotLoaded, Shorten(url));
        }

        return result;
    }

    /// <summary>Returns the text of <paramref name="url"/> decoded as UTF-8 (a BOM selects UTF-16), or null.</summary>
    public string? LoadText(string url) => Load(url) is { } bytes ? Decode(bytes.Span) : null;

    /// <summary>Decodes text: a byte order mark selects UTF-8 or UTF-16, otherwise UTF-8.</summary>
    public static string Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes is [0xEF, 0xBB, 0xBF, ..])
        {
            return Encoding.UTF8.GetString(bytes[3..]);
        }

        if (bytes is [0xFF, 0xFE, ..])
        {
            return Encoding.Unicode.GetString(bytes[2..]);
        }

        if (bytes is [0xFE, 0xFF, ..])
        {
            return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        }

        return Encoding.UTF8.GetString(bytes);
    }

    private ReadOnlyMemory<byte>? LoadUncached(string url)
    {
        if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return DecodeDataUrl(url);
        }

        if (options.ResourceResolver is not { } resolver)
        {
            return null;
        }

        if (++_loads > MaxResources)
        {
            if (_loads == MaxResources + 1)
            {
                report.Add(LayoutDiagnostics.HtmlInputLimitExceeded, $"resources (limit {MaxResources})");
            }

            return null;
        }

        Uri? uri = Resolve(url);
        if (uri is null || (uri.IsAbsoluteUri && uri.Scheme is "javascript" or "about"))
        {
            return null;
        }

        ReadOnlyMemory<byte>? bytes = resolver(uri);
        return bytes is { Length: > MaxResourceBytes } ? null : bytes;
    }

    /// <summary>Resolves <paramref name="url"/> against the base URI; null when it is not a URL.</summary>
    public Uri? Resolve(string url)
    {
        if (Uri.TryCreate(url, UriKind.Absolute, out Uri? absolute) && !(absolute.IsFile && !url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)))
        {
            return absolute;
        }

        if (options.BaseUri is { } baseUri)
        {
            return Uri.TryCreate(baseUri, url, out Uri? combined) ? combined : null;
        }

        return Uri.TryCreate(url, UriKind.Relative, out Uri? relative) ? relative : null;
    }

    /// <summary>Decodes a <c>data:</c> URL (RFC 2397): base64 or percent-encoded; null when it is malformed.</summary>
    internal static ReadOnlyMemory<byte>? DecodeDataUrl(string url)
    {
        int comma = url.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return null;
        }

        ReadOnlySpan<char> header = url.AsSpan(5, comma - 5);
        string data = url[(comma + 1)..];
        if (header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            string compact = string.Concat(Uri.UnescapeDataString(data).Where(static c => !char.IsWhiteSpace(c)));
            byte[] buffer = new byte[(compact.Length * 3 / 4) + 3];
            return Convert.TryFromBase64String(compact, buffer, out int written) ? buffer.AsMemory(0, written) : null;
        }

        try
        {
            return Encoding.UTF8.GetBytes(Uri.UnescapeDataString(data));
        }
        catch (UriFormatException)
        {
            return null;
        }
    }

    private static string Shorten(string url) => url.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? "a malformed data: URL" : url;
}
