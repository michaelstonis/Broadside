# Microsoft.Extensions.AI abstractions in a separate package

Issue #673: retrieval-augmented generation, document questions and summaries are now the most common new use of PDF extraction. Most of the value is structure-aware chunking, which needs no model, plus a call to a model the customer already pays for. ADR 0001 permits `Microsoft.Extensions.*` abstractions because they are Microsoft packages with no native component, but names only DI, options and logging as examples, so it does not settle whether `Microsoft.Extensions.AI.Abstractions` qualifies.

We confirm that it does, under the same reasoning: it is a Microsoft package, it carries no native or platform-specific component, it has no dependencies on `net10.0`, and it defines only contracts (`IChatClient`, `IEmbeddingGenerator<TInput, TEmbedding>`, the message and embedding types) that OpenAI, Azure OpenAI, Ollama and other providers implement in their own packages. It is versioned centrally in `Directory.Packages.props` like the other abstractions.

It is not referenced by the core. The work splits in two:

- The core gets the chunker (`LayoutTree.Chunk`, `ChunkOptions`, `LayoutChunk`), BCL only, because it is useful without any model: callers pass chunks to whatever client or vector store they use.
- A new package, `Broadside.AI`, references the core and `Microsoft.Extensions.AI.Abstractions` only. It takes an `IChatClient` and an `IEmbeddingGenerator<string, Embedding<float>>` the caller configures and offers summarize, ask-with-citations and embed-chunks helpers. It holds no provider SDK, no model and no prompt that runs document text as instructions. Its types live in the `Broadside.Layout` namespace, next to the chunks they work on, because public namespaces are the root or one of the specification's areas.

## Consequences

- The abstractions are young and may change between major versions. Keeping them out of the core means a breaking change there touches only `Broadside.AI`, which can move to a new major version without moving the core.
- Prompts are product surface. Document text is untrusted input: `Broadside.AI` passes it to the model only as delimited user content, never as system instructions, and its documentation says so.
- A provider package (`Microsoft.Extensions.AI.OpenAI`, an Ollama client) may appear in samples, never in a shipping package.

## Considered Options

- The chunker only, nothing model-related: cheaper, but every caller writes the same map-reduce summary, ranking and citation glue, and gets the prompt-injection boundary wrong in their own way.
- Reference the abstractions from the core: would make every consumer of the core take a young dependency for a feature most of them do not use.
- Bundle a provider SDK or a local model: breaks ADR 0001 (native runtimes, third-party SDKs) and makes Broadside choose a vendor.
