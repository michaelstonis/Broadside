using Broadside.Viewer;
using Microsoft.AspNetCore.SignalR;

namespace Broadside.Samples.Collaboration;

/// <summary>
/// Relays annotation changes between the viewers of one document. It keeps nothing: a real server would check who may edit, store
/// the changes so a viewer that joins late can catch up, and keep the document itself.
/// </summary>
public sealed class AnnotationHub : Hub
{
    /// <summary>Joins the group of the viewers of a document.</summary>
    /// <param name="document">The document's identity, chosen by the app (here a fixed name).</param>
    /// <returns>A task that completes once joined.</returns>
    public Task Join(string document) => Groups.AddToGroupAsync(Context.ConnectionId, document);

    /// <summary>Sends a change to every other viewer of the document.</summary>
    /// <param name="document">The document's identity.</param>
    /// <param name="change">The change a viewer published.</param>
    /// <returns>A task that completes once the change is sent.</returns>
    public Task Publish(string document, AnnotationChange change) => Clients.OthersInGroup(document).SendAsync("Change", change);
}
