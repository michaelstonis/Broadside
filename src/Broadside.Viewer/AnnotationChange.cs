using Broadside.Diagnostics;

namespace Broadside.Viewer;

/// <summary>
/// One annotation added, modified or removed in a viewer, as an <see cref="AnnotationSyncSession"/> publishes it and its peers apply
/// it. It holds only strings and numbers, so a transport can serialize it as it likes (System.Text.Json round-trips it as is).
/// </summary>
/// <param name="AnnotationName">The annotation's name (<c>NM</c>), which addresses it in every peer's copy of the document.</param>
/// <param name="Kind">Whether the annotation was added, modified or removed.</param>
/// <param name="PageIndex">The zero-based page the annotation is on, or was on before it was removed.</param>
/// <param name="Xfdf">
/// For <see cref="AnnotationChangeKind.Added"/> and <see cref="AnnotationChangeKind.Modified"/>, an XFDF file holding the annotation
/// alone (with its pop-up); <see langword="null"/> for <see cref="AnnotationChangeKind.Removed"/>.
/// </param>
/// <param name="Author">The annotation's author (its title, <c>T</c>), or <see langword="null"/>.</param>
/// <param name="Timestamp">When the change was made, by the publishing session's clock: the later change to an annotation wins.</param>
/// <param name="Sequence">The publishing session's count of its changes, from 1: breaks a tie between equal timestamps.</param>
/// <param name="Origin">The publishing session's <see cref="AnnotationSyncSession.Id"/>: breaks a remaining tie, and lets a session ignore its own changes sent back to it.</param>
/// <param name="PageCount">How many pages the publishing session's document has: a change from a document with another page count is rejected.</param>
/// <remarks>
/// Not a spec feature. The name is <c>NM</c> (ISO 32000-2 §12.5.2, Table 166) and the fragment is XFDF (ISO 19444-1, through Adobe's
/// public XFDF 3.0 specification), written by <see cref="PdfDocument.SaveFormData"/>.
/// </remarks>
public sealed record AnnotationChange(
    string AnnotationName,
    AnnotationChangeKind Kind,
    int PageIndex,
    string? Xfdf,
    string? Author,
    DateTimeOffset Timestamp,
    long Sequence,
    string Origin,
    int PageCount);

/// <summary>What an <see cref="AnnotationChange"/> did to its annotation.</summary>
/// <remarks>Not a spec feature.</remarks>
public enum AnnotationChangeKind
{
    /// <summary>The annotation was added.</summary>
    Added,

    /// <summary>The annotation's entries changed (its text, rectangle, color and so on).</summary>
    Modified,

    /// <summary>The annotation was removed, with its pop-up and replies.</summary>
    Removed,
}

/// <summary>What <see cref="AnnotationSyncSession.ApplyAsync"/> did with a peer's change.</summary>
/// <remarks>Not a spec feature.</remarks>
public enum AnnotationSyncStatus
{
    /// <summary>The change was applied to the document.</summary>
    Applied,

    /// <summary>
    /// The change was not needed: the session's own change sent back to it, a change older than the version the document has (see
    /// <see cref="AnnotationSyncSession.Conflict"/>), or the removal of an annotation the document does not have.
    /// </summary>
    Ignored,

    /// <summary>The change was malformed or does not fit the document, and nothing of it was applied: <see cref="AnnotationSyncResult.Diagnostics"/> says why.</summary>
    Rejected,
}

/// <summary>The outcome of applying a peer's <see cref="AnnotationChange"/>.</summary>
/// <param name="Status">Whether the change was applied, ignored or rejected.</param>
/// <param name="Diagnostics">
/// What the import repaired or skipped when the change was applied, or why it was rejected; empty when there is nothing to say.
/// </param>
/// <remarks>Not a spec feature.</remarks>
public sealed record AnnotationSyncResult(AnnotationSyncStatus Status, IReadOnlyList<Diagnostic> Diagnostics);

/// <summary>Which version of an annotation a sync conflict kept.</summary>
/// <remarks>Not a spec feature.</remarks>
public enum AnnotationConflictResolution
{
    /// <summary>The peer's change was later and was applied over the local one.</summary>
    RemoteApplied,

    /// <summary>The local change was later and was kept; the peer's change was not applied.</summary>
    LocalKept,

    /// <summary>
    /// The peer's change was applied, and a local undo or redo step that changed the same annotation could no longer be applied: it
    /// was dropped from the edit history (<see cref="AnnotationSyncConflictEventArgs.DroppedStep"/> and
    /// <see cref="AnnotationSyncConflictEventArgs.Reason"/> say which and why). Steps that changed other annotations are kept.
    /// </summary>
    HistoryStepDropped,
}

/// <summary>
/// A peer's change to an annotation this viewer changed too, and has not finished publishing or changed later: an app shows it, for
/// example as a notice that someone else edited the same comment. Also a local undo or redo step such a change dropped from the history.
/// </summary>
/// <remarks>Not a spec feature: the later change wins, by timestamp, then sequence, then origin.</remarks>
public sealed class AnnotationSyncConflictEventArgs : EventArgs
{
    internal AnnotationSyncConflictEventArgs(
        AnnotationChange remote, AnnotationChange? local, AnnotationConflictResolution resolution, IEditStep? droppedStep = null, string? reason = null)
    {
        Remote = remote;
        Local = local;
        Resolution = resolution;
        DroppedStep = droppedStep;
        Reason = reason;
    }

    /// <summary>Gets the peer's change.</summary>
    public AnnotationChange Remote { get; }

    /// <summary>
    /// Gets the latest local change to the annotation, or <see langword="null"/> when the conflict is a peer removing the annotation
    /// the local user has selected or focused (the layer then lets go of it).
    /// </summary>
    public AnnotationChange? Local { get; }

    /// <summary>Gets which change was kept.</summary>
    public AnnotationConflictResolution Resolution { get; }

    /// <summary>
    /// Gets the local undo or redo step dropped from the edit history for <see cref="AnnotationConflictResolution.HistoryStepDropped"/>
    /// (its <see cref="IEditStep.Name"/> is what a menu showed), or <see langword="null"/> for the other resolutions.
    /// </summary>
    public IEditStep? DroppedStep { get; }

    /// <summary>Gets why <see cref="DroppedStep"/> was dropped, or <see langword="null"/> for the other resolutions.</summary>
    public string? Reason { get; }
}

/// <summary>A local change <see cref="IAnnotationSync.PublishAsync"/> failed to send.</summary>
/// <remarks>Not a spec feature.</remarks>
public sealed class AnnotationPublishFailedEventArgs : EventArgs
{
    internal AnnotationPublishFailedEventArgs(AnnotationChange change, Exception exception)
    {
        Change = change;
        Exception = exception;
    }

    /// <summary>Gets the change that was not sent.</summary>
    public AnnotationChange Change { get; }

    /// <summary>Gets what the transport threw.</summary>
    public Exception Exception { get; }
}
