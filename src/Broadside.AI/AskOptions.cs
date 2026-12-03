using Broadside.Layout;
using Microsoft.Extensions.AI;

namespace Broadside.AI;

/// <summary>
/// Options for asking a document a question (<see cref="PdfDocumentAIExtensions"/>'s <c>AskAsync</c>). Immutable: each <c>With*</c>
/// member returns a changed copy, so one instance is safe to share between threads.
/// </summary>
public sealed class AskOptions
{
    /// <summary>Initializes a new instance of the <see cref="AskOptions"/> class with the defaults: the default chunks, the 5 most relevant sent.</summary>
    public AskOptions()
    {
    }

    private AskOptions(AskOptions other)
    {
        Chunks = other.Chunks;
        MaxExcerpts = other.MaxExcerpts;
        ChatOptions = other.ChatOptions;
    }

    /// <summary>Gets how the document is split into chunks. Default <see cref="ChunkOptions"/>' defaults.</summary>
    public ChunkOptions Chunks { get; private init; } = new();

    /// <summary>Gets how many of the most relevant chunks are sent to the model as excerpts. Default 5.</summary>
    public int MaxExcerpts { get; private init; } = 5;

    /// <summary>Gets the chat options the request carries (the model, the temperature), or <see langword="null"/> for the client's defaults.</summary>
    public ChatOptions? ChatOptions { get; private init; }

    /// <summary>Returns a copy that splits the document as <paramref name="options"/> says.</summary>
    /// <param name="options">The chunk options.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="options"/> is <see langword="null"/>.</exception>
    public AskOptions WithChunks(ChunkOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new(this) { Chunks = options };
    }

    /// <summary>Returns a copy that sends the <paramref name="count"/> most relevant chunks.</summary>
    /// <param name="count">The number of excerpts, at least 1.</param>
    /// <returns>The changed copy.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is less than 1.</exception>
    public AskOptions WithMaxExcerpts(int count)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(count, 1);
        return new(this) { MaxExcerpts = count };
    }

    /// <summary>Returns a copy whose request carries <paramref name="options"/>.</summary>
    /// <param name="options">The chat options, or <see langword="null"/> for the client's defaults.</param>
    /// <returns>The changed copy.</returns>
    public AskOptions WithChatOptions(ChatOptions? options) => new(this) { ChatOptions = options };
}
