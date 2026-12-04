using System.ClientModel;
using Broadside;
using Broadside.AI;
using Broadside.Layout;
using Broadside.Samples;
using Microsoft.Extensions.AI;
using OpenAI;

Sample.Start("AI pipelines");

ChunkForRetrieval();
if (Environment.GetEnvironmentVariable("BROADSIDE_OLLAMA_URL") is { Length: > 0 } endpoint)
{
    await AskAndSummarize(new Uri(endpoint));
}
else
{
    Console.WriteLine("BROADSIDE_OLLAMA_URL is not set: the model calls are skipped. Run Ollama and set it to http://localhost:11434/v1 to try them.");
}

Sample.Finish();

static void ChunkForRetrieval()
{
    #region chunking
    using PdfDocument document = PdfDocument.Open("layout-headings-lists.pdf");
    LayoutTree layout = document.ExtractLayout();
    ChunkOptions options = new ChunkOptions().WithMaxCharacters(400).WithOverlap(100).WithFormat(ChunkFormat.Markdown);
    foreach (LayoutChunk chunk in layout.Chunk(options))
    {
        // Store the text with its headings and pages, so an answer built from it can say where it came from.
        string section = string.Join(" > ", chunk.HeadingPath);
        Console.WriteLine($"[{section}] page {chunk.FirstPageIndex + 1}, {chunk.Text.Length} characters");
    }
    #endregion

    List<LayoutChunk> chunks = [.. layout.Chunk(options)];
    Sample.Expect(chunks.Count > 1 && chunks.All(static chunk => chunk.Text.Length <= 400), "chunks within the limit");
    Sample.Expect(chunks.Any(static chunk => chunk.HeadingPath is ["Headings and Lists", "2 Numbered items", ..]), "a chunk under its headings");
}

static async Task AskAndSummarize(Uri endpoint)
{
    #region ask
    // Any IChatClient and IEmbeddingGenerator will do: here Ollama, through its OpenAI-compatible endpoint.
    var openAI = new OpenAIClient(new ApiKeyCredential("ollama"), new OpenAIClientOptions { Endpoint = endpoint });
    IChatClient chat = openAI.GetChatClient("llama3.2").AsIChatClient();
    IEmbeddingGenerator<string, Embedding<float>> embeddings = openAI.GetEmbeddingClient("nomic-embed-text").AsIEmbeddingGenerator();

    using PdfDocument document = await PdfDocument.OpenAsync("layout-headings-lists.pdf");
    DocumentAnswer answer = await document.AskAsync(chat, "Which markers start ordered lists?", embeddings);
    Console.WriteLine(answer.Text);
    foreach (LayoutChunk cited in answer.Citations)
    {
        Console.WriteLine($"  from page {cited.FirstPageIndex + 1}, {string.Join(" > ", cited.HeadingPath)}");
    }

    string summary = await document.SummarizeAsync(chat, new SummaryOptions().WithMaxWords(80));
    Console.WriteLine(summary);
    #endregion

    Sample.Expect(answer.Excerpts.Count > 0 && summary.Length > 0, "an answer and a summary");
}
