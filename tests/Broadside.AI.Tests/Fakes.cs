using Microsoft.Extensions.AI;

namespace Broadside.AI.Tests;

/// <summary>A chat client that records each request and answers from a function of it.</summary>
internal sealed class FakeChatClient(Func<IReadOnlyList<ChatMessage>, string> answer) : IChatClient
{
    public List<IReadOnlyList<ChatMessage>> Requests { get; } = [];

    public List<ChatOptions?> Options { get; } = [];

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<ChatMessage> request = [.. messages];
        Requests.Add(request);
        Options.Add(options);
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, answer(request))));
    }

    public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}

/// <summary>
/// An embedding generator whose vectors count a fixed vocabulary's words in each input, so inputs that share words are similar; it
/// records the size of each batch and can be made to return too few embeddings.
/// </summary>
internal sealed class FakeEmbeddingGenerator(params string[] vocabulary) : IEmbeddingGenerator<string, Embedding<float>>
{
    public List<int> Batches { get; } = [];

    public List<string> Inputs { get; } = [];

    public bool DropOne { get; init; }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        List<string> inputs = [.. values];
        Batches.Add(inputs.Count);
        Inputs.AddRange(inputs);
        var embeddings = new GeneratedEmbeddings<Embedding<float>>();
        foreach (string input in DropOne ? inputs.Skip(1) : inputs)
        {
            string[] words = input.ToLowerInvariant().Split([' ', '\n', '.', ',', '?'], StringSplitOptions.RemoveEmptyEntries);
            float[] vector = [.. vocabulary.Select(term => (float)words.Count(word => word == term)), 0.01f];
            embeddings.Add(new Embedding<float>(vector));
        }

        return Task.FromResult(embeddings);
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
