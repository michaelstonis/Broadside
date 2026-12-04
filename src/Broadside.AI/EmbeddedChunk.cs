using Broadside.Layout;
using Microsoft.Extensions.AI;

namespace Broadside.AI;

/// <summary>A chunk of a document with its embedding.</summary>
/// <param name="Chunk">The chunk.</param>
/// <param name="Embedding">The embedding of the chunk's headings and text.</param>
public sealed record EmbeddedChunk(LayoutChunk Chunk, Embedding<float> Embedding);
