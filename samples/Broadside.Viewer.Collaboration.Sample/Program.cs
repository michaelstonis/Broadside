using System.Threading.Channels;
using Broadside;
using Broadside.Annotations;
using Broadside.Samples.Collaboration;
using Broadside.Viewer;

// dotnet run                 hosts the hub on a free local port, runs two viewers of one document against it, checks they agree
// dotnet run -- serve        only hosts the hub (http://localhost:5000/annotations), for real viewers to connect to
WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
builder.Services.AddSignalR();
builder.Logging.SetMinimumLevel(LogLevel.Warning);
bool serve = args is ["serve", ..];
if (!serve)
{
    builder.WebHost.UseUrls("http://127.0.0.1:0");
}

await using WebApplication app = builder.Build();
app.MapHub<AnnotationHub>("/annotations");
if (serve)
{
    await app.RunAsync();
    return 0;
}

await app.StartAsync();
var hub = new Uri(new Uri(app.Urls.First()), "/annotations");
using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
CancellationToken token = timeout.Token;
byte[] file = CreateDocument();

// Two reviewers open the same document; each viewer gets a layer, an undo history and a sync session over its own connection.
await using Reviewer ada = await Reviewer.OpenAsync("Ada", file, hub, token);
await using Reviewer grace = await Reviewer.OpenAsync("Grace", file, hub, token);

ada.Layer.Add(0, page => page.AddTextAnnotation(new PdfRectangle(72, 700, 92, 720), "Is this figure current?", new PdfAnnotationOptions().WithTitle("Ada")));
AnnotationChange added = await grace.NextAsync(token);
PdfAnnotation? comment = grace.Find(added.AnnotationName);
string? received = comment?.Contents;
Console.WriteLine($"Grace sees Ada's comment {added.AnnotationName}: \"{received}\"");

AnnotationTarget target = grace.Layer.FindTarget(0, comment!.Dictionary)!.Value;
grace.Layer.Edit(target, annotation => annotation.Contents = "Updated in the March data.");
await ada.NextAsync(token);
string? edited = ada.Find(added.AnnotationName)?.Contents;
Console.WriteLine($"Ada sees Grace's edit: \"{edited}\"");

ada.Layer.Remove(ada.Layer.FindTarget(0, ada.Find(added.AnnotationName)!.Dictionary)!.Value);
await grace.NextAsync(token);
bool removed = grace.Find(added.AnnotationName) is null;
Console.WriteLine($"After Ada resolves it, Grace's copy {(removed ? "no longer has" : "still has")} the comment.");

await app.StopAsync(token);
return received == "Is this figure current?" && edited == "Updated in the March data." && removed ? 0 : 1;

static byte[] CreateDocument()
{
    using PdfDocument document = PdfDocument.Create();
    using var stream = new MemoryStream();
    document.Save(stream);
    return stream.ToArray();
}

/// <summary>One reviewer's viewer: a document session, its annotation layer, history and sync session, and a SignalR connection.</summary>
internal sealed class Reviewer : IAsyncDisposable
{
    private readonly Channel<AnnotationChange> _applied = Channel.CreateUnbounded<AnnotationChange>();
    private readonly SignalRAnnotationSync _transport;
    private readonly AnnotationSyncSession _sync;

    private Reviewer(DocumentSession session, AnnotationLayer layer, SignalRAnnotationSync transport)
    {
        Session = session;
        Layer = layer;
        _transport = transport;
        _sync = new AnnotationSyncSession(layer, transport);
        _sync.Conflict += (_, e) => Console.WriteLine($"Conflict on {e.Remote.AnnotationName}: {e.Resolution}");
        transport.ApplyTo(_sync, (change, result) =>
        {
            if (result.Status == AnnotationSyncStatus.Applied)
            {
                _applied.Writer.TryWrite(change);
            }
        });
    }

    public DocumentSession Session { get; }

    public AnnotationLayer Layer { get; }

    public static async Task<Reviewer> OpenAsync(string name, byte[] file, Uri hub, CancellationToken cancellationToken)
    {
        DocumentSession session = DocumentSession.Open(file, new ViewerOptions().WithThreading(ViewerThreading.Cooperative));
        var layer = new AnnotationLayer(session) { History = new EditHistory(session) };
        await layer.ReadPageAsync(0, cancellationToken);
        SignalRAnnotationSync transport = await SignalRAnnotationSync.ConnectAsync(hub, "review.pdf", cancellationToken);
        Console.WriteLine($"{name} joined the review.");
        return new Reviewer(session, layer, transport);
    }

    /// <summary>Waits for the next change another reviewer made to arrive here and be applied.</summary>
    public async Task<AnnotationChange> NextAsync(CancellationToken cancellationToken) => await _applied.Reader.ReadAsync(cancellationToken);

    public PdfAnnotation? Find(string name) => Session.Document.Pages[0].Annotations.FirstOrDefault(annotation => annotation.Name == name);

    public async ValueTask DisposeAsync()
    {
        _sync.Dispose();
        await _transport.DisposeAsync();
        await Session.DisposeAsync();
    }
}
