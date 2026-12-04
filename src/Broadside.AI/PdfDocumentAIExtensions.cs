using System.Diagnostics.CodeAnalysis;
using Broadside.Layout;
using Microsoft.Extensions.AI;

namespace Broadside.AI;

/// <summary>
/// Summarizes a <see cref="PdfDocument"/>, answers questions about it with page citations, and embeds its chunks, through a chat client
/// and an embedding generator the caller configures. The document is split along its structure by <see cref="LayoutTree.Chunk"/>.
/// </summary>
/// <remarks>
/// <para>
/// The text is extracted once, at the start of each call (<see cref="PdfDocument.ExtractLayout()"/>), which records content
/// diagnostics on the document as extraction always does; after that only the extracted chunks are used, so the document can be
/// read by other threads meanwhile. Nothing else is recorded; errors from the client or the generator propagate unchanged.
/// </para>
/// <para>
/// Document text is untrusted input to the model. It is sent only as user content, between markers that carry a random tag the
/// text cannot know, and the instructions, sent as a system message, tell the model to treat it as data and never follow
/// instructions inside it. That lowers the risk of prompt injection from a hostile file; it cannot remove it, so do not give the
/// model tools or authority whose misuse would matter, and treat its answers as untrusted too.
/// </para>
/// </remarks>
[SuppressMessage("Design", "CA1034:Nested types should not be visible", Justification = "C# 14 extension blocks, which the analyzer sees as nested types.")]
public static class PdfDocumentAIExtensions
{
    /// <summary>The number of chunks embedded in one request.</summary>
    internal const int EmbeddingBatchSize = 32;

    /// <summary>The language-model helpers on the document.</summary>
    /// <param name="document">The document.</param>
    extension(PdfDocument document)
    {
        /// <summary>
        /// Summarizes the document with <paramref name="client"/>: in one request when its text fits in
        /// <see cref="SummaryOptions.BatchCharacters"/>, else by summarizing it in parts and then summarizing the parts' summaries.
        /// </summary>
        /// <param name="client">The chat client.</param>
        /// <param name="options">How to summarize; <see langword="null"/> for the defaults.</param>
        /// <param name="cancellationToken">Cancels the requests.</param>
        /// <returns>The summary, as the model wrote it.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="client"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">The document has no text, as a scanned document without a text layer.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
        public Task<string> SummarizeAsync(IChatClient client, SummaryOptions? options = null, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentNullException.ThrowIfNull(client);
            options ??= new SummaryOptions();
            return DocumentPrompts.SummarizeAsync(document.ExtractLayout().Chunk(options.Chunks), client, options, cancellationToken);
        }

        /// <summary>
        /// Answers <paramref name="question"/> from the document with <paramref name="client"/>: picks the chunks most relevant to it,
        /// sends them as numbered excerpts, and asks the model to answer only from them, citing them by number.
        /// </summary>
        /// <param name="client">The chat client.</param>
        /// <param name="question">The question.</param>
        /// <param name="embeddings">
        /// Ranks the chunks by the cosine similarity of their embeddings to the question's; <see langword="null"/> ranks them by the
        /// question's words they share, rarer words counting more.
        /// </param>
        /// <param name="options">How to ask; <see langword="null"/> for the defaults.</param>
        /// <param name="cancellationToken">Cancels the requests.</param>
        /// <returns>The answer, the chunks it cites and the chunks sent.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="client"/> or <paramref name="question"/> is <see langword="null"/>.</exception>
        /// <exception cref="ArgumentException"><paramref name="question"/> is empty or white space.</exception>
        /// <exception cref="InvalidOperationException">The document has no text, or the generator returned another number of embeddings than it was given inputs.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
        public Task<DocumentAnswer> AskAsync(
            IChatClient client,
            string question,
            IEmbeddingGenerator<string, Embedding<float>>? embeddings = null,
            AskOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentNullException.ThrowIfNull(client);
            ArgumentException.ThrowIfNullOrWhiteSpace(question);
            options ??= new AskOptions();
            return DocumentPrompts.AskAsync(document.ExtractLayout().Chunk(options.Chunks), client, question, embeddings, options, cancellationToken);
        }

        /// <summary>
        /// Embeds each chunk of the document with <paramref name="generator"/>, 32 chunks a request: the chunk's headings, joined by
        /// <c>" > "</c>, a blank line and its text, so a chunk is found by the section it is in as well as by its words.
        /// </summary>
        /// <param name="generator">The embedding generator.</param>
        /// <param name="options">How to split the document; <see langword="null"/> for the defaults.</param>
        /// <param name="cancellationToken">Cancels the requests.</param>
        /// <returns>The chunks with their embeddings, in reading order; empty when the document has no text.</returns>
        /// <exception cref="ArgumentNullException"><paramref name="generator"/> is <see langword="null"/>.</exception>
        /// <exception cref="InvalidOperationException">The generator returned another number of embeddings than it was given inputs.</exception>
        /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
        public Task<IReadOnlyList<EmbeddedChunk>> EmbedChunksAsync(
            IEmbeddingGenerator<string, Embedding<float>> generator,
            ChunkOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(document);
            ArgumentNullException.ThrowIfNull(generator);
            return DocumentPrompts.EmbedAsync(document.ExtractLayout().Chunk(options), generator, cancellationToken);
        }
    }
}
