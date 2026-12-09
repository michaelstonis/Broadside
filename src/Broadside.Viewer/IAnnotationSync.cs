namespace Broadside.Viewer;

/// <summary>
/// The transport an <see cref="AnnotationSyncSession"/> sends local annotation changes through: an app implements it over SignalR, a
/// WebSocket, a REST API it polls, or anything else, and hands the changes its peers send to <see cref="AnnotationSyncSession.ApplyAsync"/>.
/// </summary>
/// <remarks>
/// <para>
/// Not a spec feature; each change carries one annotation as an XFDF fragment (ISO 19444-1, through Adobe's public XFDF 3.0
/// specification) keyed by the annotation's name (<c>NM</c>, ISO 32000-2 §12.5.2, Table 166). The viewer opens no connection and
/// sends nothing by itself: authentication, storage, presence and permissions belong to the app and its server.
/// </para>
/// <para>
/// The session calls <see cref="PublishAsync"/> one change at a time, in the order the edits were made, never inside an edit and never
/// while input waits on it. A publish that throws is reported through <see cref="AnnotationSyncSession.PublishFailed"/>; the next
/// change is still sent.
/// </para>
/// </remarks>
public interface IAnnotationSync
{
    /// <summary>Sends a change made in this viewer to its peers.</summary>
    /// <param name="change">The change.</param>
    /// <param name="cancellationToken">Canceled when the sync session is disposed.</param>
    /// <returns>A task that completes once the change is handed to the transport.</returns>
    ValueTask PublishAsync(AnnotationChange change, CancellationToken cancellationToken);
}
