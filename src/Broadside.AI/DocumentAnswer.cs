using Broadside.Layout;

namespace Broadside.AI;

/// <summary>A model's answer to a question about a document, with the chunks it cites.</summary>
/// <param name="Text">The answer as the model wrote it, its citations as excerpt numbers in square brackets (<c>[2]</c>).</param>
/// <param name="Citations">
/// The chunks the answer cites, in the order it first cites them; empty when it cites none, as when the excerpts did not hold the
/// answer. Each carries its pages (<see cref="LayoutChunk.FirstPageIndex"/>, <see cref="LayoutChunk.LastPageIndex"/>) and headings.
/// </param>
/// <param name="Excerpts">The chunks sent to the model as excerpts, numbered from 1 in this order.</param>
public sealed record DocumentAnswer(string Text, IReadOnlyList<LayoutChunk> Citations, IReadOnlyList<LayoutChunk> Excerpts);
