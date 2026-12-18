namespace Broadside.Html;

/// <summary>
/// The options of an EPUB conversion: the HTML options its content documents are converted with, and the bounds on the container that
/// keep an untrusted publication from running without limit. Immutable; each <c>With*</c> method returns a changed copy.
/// </summary>
/// <remarks>
/// EPUB 3.3 §4.3 (the OCF ZIP container) and §4.2.3 (file paths and file names). Resources load from the container only:
/// <see cref="HtmlOptions.ResourceResolver"/> and <see cref="HtmlOptions.BaseUri"/> of <see cref="Html"/> are replaced for each content
/// document.
/// </remarks>
public sealed record EpubOptions
{
    /// <summary>The default for <see cref="MaxEntries"/>.</summary>
    public const int DefaultMaxEntries = 10_000;

    /// <summary>The default for <see cref="MaxEntryLength"/>: 64 MiB.</summary>
    public const long DefaultMaxEntryLength = 64L * 1024 * 1024;

    /// <summary>The default for <see cref="MaxTotalLength"/>: 1 GiB.</summary>
    public const long DefaultMaxTotalLength = 1024L * 1024 * 1024;

    /// <summary>The default for <see cref="MaxPathDepth"/>.</summary>
    public const int DefaultMaxPathDepth = 32;

    /// <summary>Gets the defaults: the default HTML options and the default bounds.</summary>
    public static EpubOptions Default { get; } = new();

    /// <summary>
    /// Gets the options each content document is converted with: a user style sheet, the page used when its CSS names none, tagging,
    /// and the HTML bounds. Their resolver and base URI are replaced by the container's.
    /// </summary>
    public HtmlOptions Html { get; init; } = HtmlOptions.Default;

    /// <summary>Gets the most container entries read; the rest are not read and reported as <c>EpubInputLimitExceeded</c>.</summary>
    public int MaxEntries { get; init; } = DefaultMaxEntries;

    /// <summary>Gets the most bytes one entry may expand to; a larger entry is not read and is reported.</summary>
    public long MaxEntryLength { get; init; } = DefaultMaxEntryLength;

    /// <summary>Gets the most bytes all entries read may expand to together (and the most bytes buffered from a stream that cannot seek).</summary>
    public long MaxTotalLength { get; init; } = DefaultMaxTotalLength;

    /// <summary>Gets the deepest path read, in segments; a deeper entry is not read and is reported.</summary>
    public int MaxPathDepth { get; init; } = DefaultMaxPathDepth;

    /// <summary>Returns a copy with <see cref="Html"/> set.</summary>
    /// <param name="html">The HTML options.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
    public EpubOptions WithHtmlOptions(HtmlOptions html)
    {
        ArgumentNullException.ThrowIfNull(html);
        return this with { Html = html };
    }

    /// <summary>Returns a copy with the container bounds set.</summary>
    /// <param name="maxEntries">The most entries read, at least 1.</param>
    /// <param name="maxEntryLength">The most bytes one entry expands to, at least 1.</param>
    /// <param name="maxTotalLength">The most bytes all entries expand to, at least <paramref name="maxEntryLength"/>.</param>
    /// <param name="maxPathDepth">The deepest path, 1 to 1024 segments.</param>
    /// <returns>The copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException">A bound is out of range.</exception>
    public EpubOptions WithLimits(int maxEntries, long maxEntryLength, long maxTotalLength, int maxPathDepth)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntries, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxEntryLength, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxTotalLength, maxEntryLength);
        ArgumentOutOfRangeException.ThrowIfLessThan(maxPathDepth, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxPathDepth, 1024);
        return this with { MaxEntries = maxEntries, MaxEntryLength = maxEntryLength, MaxTotalLength = maxTotalLength, MaxPathDepth = maxPathDepth };
    }
}
