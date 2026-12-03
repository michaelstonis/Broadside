using Broadside.Layout;
using Microsoft.Extensions.AI;

namespace Broadside.AI;

/// <summary>
/// Options for summarizing a document (<see cref="PdfDocumentAIExtensions"/>'s <c>SummarizeAsync</c>). Immutable: each <c>With*</c>
/// member returns a changed copy, so one instance is safe to share between threads.
/// </summary>
public sealed class SummaryOptions
{
    /// <summary>Initializes a new instance of the <see cref="SummaryOptions"/> class with the defaults: the default chunks, 12,000 characters of text a request, at most 200 words.</summary>
    public SummaryOptions()
    {
    }

    private SummaryOptions(SummaryOptions other)
    {
        Chunks = other.Chunks;
        BatchCharacters = other.BatchCharacters;
        MaxWords = other.MaxWords;
        Focus = other.Focus;
        ChatOptions = other.ChatOptions;
    }

    /// <summary>Gets how the document is split into chunks. Default <see cref="ChunkOptions"/>' defaults.</summary>
    public ChunkOptions Chunks { get; private init; } = new();

    /// <summary>
    /// Gets the most characters of document text (whole chunks) one request sends to the model. A document longer than this is
    /// summarized in parts whose summaries are summarized in turn. Default 12,000, about 3,000 tokens of English text; keep it well
    /// inside the model's context window.
    /// </summary>
    public int BatchCharacters { get; private init; } = 12_000;

    /// <summary>Gets the most words the summary should have. Default 200.</summary>
    public int MaxWords { get; private init; } = 200;

    /// <summary>Gets what the summary should concentrate on, in the caller's words, such as "the obligations of each party"; <see langword="null"/> for none.</summary>
    public string? Focus { get; private init; }

    /// <summary>Gets the chat options every request carries (the model, the temperature), or <see langword="null"/> for the client's defaults.</summary>
    public ChatOptions? ChatOptions { get; private init; }

    /// <summary>Returns a copy that splits the document as <paramref name="options"/> says.</summary>
    /// <param name="options">The chunk options.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public SummaryOptions WithChunks(ChunkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new(this) { Chunks = options };
    }

    /// <summary>Returns a copy that sends at most <paramref name="characters"/> characters of document text a request.</summary>
    /// <param name="characters">The budget, at least 1.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="characters"/> is less than 1.</exception>
    public SummaryOptions WithBatchCharacters(int characters)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(characters, 1);
        return new(this) { BatchCharacters = characters };
    }

    /// <summary>Returns a copy that asks for a summary of at most <paramref name="words"/> words.</summary>
    /// <param name="words">The limit, at least 1.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="words"/> is less than 1.</exception>
    public SummaryOptions WithMaxWords(int words)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(words, 1);
        return new(this) { MaxWords = words };
    }

    /// <summary>Returns a copy whose summary concentrates on <paramref name="focus"/>.</summary>
    /// <param name="focus">What to concentrate on, or <see langword="null"/> for none. It is an instruction from the caller, unlike the document's text.</param>
    /// <returns>The changed copy.</returns>
    public SummaryOptions WithFocus(string? focus) => new(this) { Focus = string.IsNullOrWhiteSpace(focus) ? null : focus };

    /// <summary>Returns a copy whose requests carry <paramref name="options"/>.</summary>
    /// <param name="options">The chat options, or <see langword="null"/> for the client's defaults.</param>
    /// <returns>The changed copy.</returns>
    public SummaryOptions WithChatOptions(ChatOptions? options) => new(this) { ChatOptions = options };
}
