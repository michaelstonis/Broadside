using Broadside.Layout.Flow;

namespace Broadside.Html;

/// <summary>
/// The options of an HTML conversion: where resources come from, an extra style sheet, the page used when the document's CSS names
/// none, tagging, and the bounds that keep untrusted input from running without limit. Immutable; each <c>With*</c> method returns a
/// changed copy.
/// </summary>
/// <remarks>
/// HTML Standard §13.2 (parsing HTML documents) and CSS 2.1 §6.4 (the cascade: <see cref="UserStyleSheet"/> is the user origin).
/// Nothing is read from the network or the file system unless <see cref="ResourceResolver"/> reads it; <c>data:</c> URLs are decoded
/// without a resolver.
/// </remarks>
public sealed record HtmlOptions
{
    /// <summary>The default for <see cref="MaxInputLength"/>: 16 Mi characters.</summary>
    public const int DefaultMaxInputLength = 16 * 1024 * 1024;

    /// <summary>The default for <see cref="MaxNestingDepth"/>.</summary>
    public const int DefaultMaxNestingDepth = 256;

    /// <summary>The default for <see cref="MaxElements"/>.</summary>
    public const int DefaultMaxElements = 100_000;

    /// <summary>Gets the defaults: no resolver, no base URI, no user style sheet, the document builder's page, tagged output.</summary>
    public static HtmlOptions Default { get; } = new();

    /// <summary>Gets the URI relative URLs in the document resolve against, or null to pass them to the resolver as relative URIs.</summary>
    public Uri? BaseUri { get; init; }

    /// <summary>
    /// Gets the function that returns the bytes of a style sheet, image or font for its URL, or null when it is not available; null
    /// (the default) loads nothing but <c>data:</c> URLs. Each refused or failed load is reported as <c>HtmlResourceNotLoaded</c>.
    /// </summary>
    public Func<Uri, ReadOnlyMemory<byte>?>? ResourceResolver { get; init; }

    /// <summary>Gets a style sheet applied with user origin, between the converter's defaults and the document's own CSS, or null.</summary>
    public string? UserStyleSheet { get; init; }

    /// <summary>Gets the page used when the document's CSS has no <c>@page</c> size or margin, or null for the document builder's default.</summary>
    public PageSetup? DefaultPage { get; init; }

    /// <summary>Gets a value indicating whether the output is tagged PDF; true by default.</summary>
    public bool Tagged { get; init; } = true;

    /// <summary>Gets the most characters of HTML read; the rest is left out and reported as <c>HtmlInputLimitExceeded</c>.</summary>
    public int MaxInputLength { get; init; } = DefaultMaxInputLength;

    /// <summary>Gets the deepest element nesting kept; deeper elements are flattened into their ancestor and reported.</summary>
    public int MaxNestingDepth { get; init; } = DefaultMaxNestingDepth;

    /// <summary>Gets the most elements kept; the rest are left out and reported.</summary>
    public int MaxElements { get; init; } = DefaultMaxElements;

    /// <summary>Returns a copy with <see cref="BaseUri"/> set.</summary>
    /// <param name="baseUri">The base URI, absolute, or null.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentException"><paramref name="baseUri"/> is relative.</exception>
    public HtmlOptions WithBaseUri(Uri? baseUri)
    {
        if (baseUri is { IsAbsoluteUri: false })
        {
            throw new ArgumentException("The base URI shall be absolute.", nameof(baseUri));
        }

        return this with { BaseUri = baseUri };
    }

    /// <summary>Returns a copy with <see cref="ResourceResolver"/> set.</summary>
    /// <param name="resolver">The resolver, or null to load nothing but <c>data:</c> URLs.</param>
    /// <returns>The copy.</returns>
    public HtmlOptions WithResourceResolver(Func<Uri, ReadOnlyMemory<byte>?>? resolver) => this with { ResourceResolver = resolver };

    /// <summary>Returns a copy with <see cref="UserStyleSheet"/> set.</summary>
    /// <param name="css">The style sheet, or null.</param>
    /// <returns>The copy.</returns>
    public HtmlOptions WithUserStyleSheet(string? css) => this with { UserStyleSheet = css };

    /// <summary>Returns a copy with <see cref="DefaultPage"/> set.</summary>
    /// <param name="page">The page, or null.</param>
    /// <returns>The copy.</returns>
    public HtmlOptions WithDefaultPage(PageSetup? page) => this with { DefaultPage = page };

    /// <summary>Returns a copy with <see cref="Tagged"/> set.</summary>
    /// <param name="tagged">Whether to tag the output.</param>
    /// <returns>The copy.</returns>
    /// <remarks>ISO 32000-2 §14.8 (tagged PDF).</remarks>
    public HtmlOptions WithTagging(bool tagged) => this with { Tagged = tagged };

    /// <summary>Returns a copy with the input bounds set.</summary>
    /// <param name="maxInputLength">The most characters read, at least 1.</param>
    /// <param name="maxNestingDepth">The deepest nesting kept, 8 to 4096.</param>
    /// <param name="maxElements">The most elements kept, at least 1.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A bound is out of range.</exception>
    public HtmlOptions WithLimits(int maxInputLength, int maxNestingDepth, int maxElements)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxInputLength, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxNestingDepth, 8);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxNestingDepth, 4096);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxElements, 1);
        return this with { MaxInputLength = maxInputLength, MaxNestingDepth = maxNestingDepth, MaxElements = maxElements };
    }
}
