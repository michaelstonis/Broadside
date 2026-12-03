using Broadside.Viewer;
using Microsoft.AspNetCore.SignalR.Client;

namespace Broadside.Samples.Collaboration;

/// <summary>
/// The transport of one viewer: publishes its changes to the hub, and applies the changes the hub relays from the other viewers.
/// </summary>
public sealed class SignalRAnnotationSync : IAnnotationSync, IAsyncDisposable
{
    private readonly HubConnection _connection;
    private readonly string _document;
    private IDisposable? _subscription;

    private SignalRAnnotationSync(HubConnection connection, string document)
    {
        _connection = connection;
        _document = document;
    }

    /// <summary>Connects to the hub and joins the document's group.</summary>
    /// <param name="hub">The hub's address.</param>
    /// <param name="document">The document's identity.</param>
    /// <param name="cancellationToken">Cancels the connection.</param>
    /// <returns>The connected transport.</returns>
    public static async Task<SignalRAnnotationSync> ConnectAsync(Uri hub, string document, CancellationToken cancellationToken)
    {
        HubConnection connection = new HubConnectionBuilder().WithUrl(hub).WithAutomaticReconnect().Build();
        await connection.StartAsync(cancellationToken);
        await connection.InvokeAsync("Join", document, cancellationToken);
        return new SignalRAnnotationSync(connection, document);
    }

    /// <summary>Starts applying the changes the other viewers publish to a viewer's sync session.</summary>
    /// <param name="session">The viewer's sync session.</param>
    /// <param name="received">Called after each relayed change was applied, ignored or rejected, or <see langword="null"/>.</param>
    public void ApplyTo(AnnotationSyncSession session, Action<AnnotationChange, AnnotationSyncResult>? received = null) =>
        _subscription = _connection.On<AnnotationChange>("Change", async change =>
        {
            // ApplyAsync runs the change on the synchronization context the session was created on (a viewer's UI thread).
            AnnotationSyncResult result = await session.ApplyAsync(change);
            received?.Invoke(change, result);
        });

    /// <inheritdoc/>
    public async ValueTask PublishAsync(AnnotationChange change, CancellationToken cancellationToken) =>
        await _connection.InvokeAsync("Publish", _document, change, cancellationToken);

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        _subscription?.Dispose();
        await _connection.DisposeAsync();
    }
}
