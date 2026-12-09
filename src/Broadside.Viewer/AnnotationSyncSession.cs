using System.Text;
using Broadside.Annotations;
using Broadside.Diagnostics;
using Broadside.Forms;
using Broadside.Objects;
using Broadside.Rendering;

namespace Broadside.Viewer;

/// <summary>
/// Keeps a viewer's annotations in step with peers that have the same document open: publishes each local annotation edit through an
/// app's <see cref="IAnnotationSync"/>, and applies the changes the peers send to <see cref="ApplyAsync"/>. The app brings the
/// transport (SignalR, a WebSocket, a REST API it polls) and owns authentication and storage; the viewer runs no server and opens no
/// connection.
/// </summary>
/// <remarks>
/// <para>
/// Not a spec feature. A change addresses its annotation by name (<c>NM</c>, ISO 32000-2 §12.5.2, Table 166) and carries it as an XFDF
/// fragment (ISO 19444-1, through Adobe's public XFDF 3.0 specification; ISO 32000-2 §12.7.8 for the data it holds), written by
/// <see cref="PdfDocument.SaveFormData"/> and read by <see cref="PdfDocument.ImportFormData"/>. The markup annotations XFDF carries
/// are synced: text, free text, line, square, circle, polygon, polyline, the text markup annotations, caret, stamp and ink, with
/// their pop-ups and replies. XFDF carries no appearance streams: a peer generates them. Form field values, page changes and other
/// content edits are not synced.
/// </para>
/// <para>
/// Every step the <see cref="History"/> records, undoes or redoes is compared with the annotations of the pages it touched, and each
/// annotation it added, modified or removed becomes one <see cref="AnnotationChange"/>. While a session is attached, the layer gives
/// each annotation it adds or edits a generated name when it has none, inside the step, so an undo keeps the name. Edits made around
/// the history (an app calling <see cref="PdfPage.AddTextAnnotation(PdfRectangle, string, PdfAnnotationOptions?)"/> directly) and
/// app-defined <see cref="IEditStep"/>s are not published.
/// </para>
/// <para>
/// A peer's change is applied in place, inside <see cref="DocumentSession.BeginEdit"/>, and is not recorded in the history: Ctrl+Z
/// never undoes another user's edit. The local undo and redo steps are rebased over it, so a step that changed another annotation, even
/// on the same page, still undoes and redoes only its own edit. A step that added, modified or removed the annotation the peer changed
/// is dropped from the history: the result carries a warning and <see cref="Conflict"/> reports the step and why, with
/// <see cref="AnnotationConflictResolution.HistoryStepDropped"/>. Each annotation keeps the later version, by timestamp, then
/// sequence, then origin. A peer's change to an annotation with a local change not yet published, or with a later local change,
/// raises <see cref="Conflict"/>. A malformed fragment, one that names another annotation or page, or a change from a document with
/// another page count is rejected with diagnostics, and nothing of it is applied.
/// </para>
/// <para>
/// Like the document, the session is single-threaded: create it and edit on the UI thread. <see cref="ApplyAsync"/> may be called
/// from any thread (a transport's receive loop) and runs the change on the synchronization context the session was created on.
/// <see cref="IAnnotationSync.PublishAsync"/> is called after the edit, one change at a time, on that context.
/// </para>
/// </remarks>
public sealed class AnnotationSyncSession : IDisposable
{
    /// <summary>The code of the diagnostic that says why a peer's change was rejected.</summary>
    internal const string RejectedCode = "ViewerSyncChangeRejected";

    /// <summary>The code of the diagnostic for the removal of an annotation the document does not have.</summary>
    internal const string NotFoundCode = "ViewerSyncAnnotationNotFound";

    /// <summary>The code of the diagnostic for a local undo or redo step dropped because a peer changed what it changed.</summary>
    internal const string StepDroppedCode = "ViewerSyncHistoryStepDropped";

    private static readonly CosName Annots = new("Annots");
    private static readonly CosName NameKey = new("NM");
    private static readonly CosName SubtypeKey = new("Subtype");
    private static readonly CosName TitleKey = new("T");

    // The annotation subtypes XFDF carries (the library's XFDF writer leaves the others out).
    private static readonly HashSet<string> Synced = new(StringComparer.Ordinal)
    {
        "Text", "FreeText", "Line", "Square", "Circle", "Polygon", "PolyLine", "Highlight", "Underline", "Squiggly", "StrikeOut", "Caret", "Stamp", "Ink",
    };

    private readonly IAnnotationSync _sync;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext? _context;
    private readonly CancellationTokenSource _closing = new();
    private readonly Dictionary<string, Version> _versions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AnnotationChange> _lastLocal = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();
    private readonly Queue<AnnotationChange> _outbox = new();
    private readonly Dictionary<string, int> _unpublished = new(StringComparer.Ordinal);
    private bool _pumping;
    private long _sequence;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="AnnotationSyncSession"/> class and starts publishing the layer's edits.</summary>
    /// <param name="layer">The annotation layer of the open document.</param>
    /// <param name="sync">The app's transport.</param>
    /// <param name="history">The history whose steps are published, or <see langword="null"/> for the layer's <see cref="AnnotationLayer.History"/>.</param>
    /// <param name="timeProvider">The clock that stamps local changes, or <see langword="null"/> for the system clock.</param>
    /// <exception cref="ArgumentException">There is no history (the layer has none and none is given), or it belongs to another session.</exception>
    /// <remarks>Not a spec feature. Create it on the UI thread: peers' changes are applied on its synchronization context.</remarks>
    public AnnotationSyncSession(AnnotationLayer layer, IAnnotationSync sync, EditHistory? history = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(sync);
        history ??= layer.History ?? throw new ArgumentException("The layer records no edit history: set its History, or pass one.", nameof(history));
        if (!ReferenceEquals(history.Session, layer.Session))
        {
            throw new ArgumentException("The history belongs to another session.", nameof(history));
        }

        Layer = layer;
        History = history;
        _sync = sync;
        _time = timeProvider ?? TimeProvider.System;
        _context = SynchronizationContext.Current;
        Id = Guid.NewGuid().ToString("N");
        history.Applied += OnApplied;
        layer.SyncSessions++;
    }

    /// <summary>
    /// Raised on the UI thread when a peer changed an annotation this viewer changed too: the later change was kept
    /// (<see cref="AnnotationSyncConflictEventArgs.Resolution"/>). Also raised when a peer removed the annotation the local user has
    /// selected or focused; the layer lets go of it, and a shell closes any editor it has open on it. Raised as well for each local
    /// undo or redo step a peer's change made impossible to apply, which was dropped from the history
    /// (<see cref="AnnotationConflictResolution.HistoryStepDropped"/>).
    /// </summary>
    public event EventHandler<AnnotationSyncConflictEventArgs>? Conflict;

    /// <summary>Raised on the UI thread when <see cref="IAnnotationSync.PublishAsync"/> threw: the change was not sent, and the next one is.</summary>
    public event EventHandler<AnnotationPublishFailedEventArgs>? PublishFailed;

    /// <summary>Gets the session's identity, sent as each change's <see cref="AnnotationChange.Origin"/>: a new GUID per session.</summary>
    public string Id { get; }

    /// <summary>Gets the annotation layer.</summary>
    public AnnotationLayer Layer { get; }

    /// <summary>Gets the history whose steps are published.</summary>
    public EditHistory History { get; }

    /// <summary>Gets the document session.</summary>
    public DocumentSession Session => Layer.Session;

    /// <summary>
    /// Applies a peer's change to the document, in place and outside the undo history, then redraws the annotations of its page.
    /// </summary>
    /// <param name="change">The change a peer published.</param>
    /// <param name="cancellationToken">Cancels the change while it waits for the UI thread.</param>
    /// <returns>Whether the change was applied, ignored or rejected, with the diagnostics of the import or of the rejection.</returns>
    /// <exception cref="ObjectDisposedException">The sync session or the document session is closed.</exception>
    /// <remarks>
    /// Not a spec feature. An added or modified annotation is imported from the change's XFDF fragment, replacing the one of the same
    /// name (<c>NM</c>, ISO 32000-2 §12.5.2) on its page in place; a removed one is removed with its pop-up and replies. The fragment
    /// must hold exactly that annotation (and its pop-up) on that page; otherwise, or when the import reports an error, the page is put
    /// back as it was and the change is rejected. Warnings the import reports are returned with an applied change.
    /// </remarks>
    public Task<AnnotationSyncResult> ApplyAsync(AnnotationChange change, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(change);
        ObjectDisposedException.ThrowIf(_disposed, this);
        cancellationToken.ThrowIfCancellationRequested();
        if (_context is null || ReferenceEquals(SynchronizationContext.Current, _context))
        {
            return Task.FromResult(Apply(change));
        }

        var completion = new TaskCompletionSource<AnnotationSyncResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _context.Post(
            _ =>
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    completion.TrySetCanceled(cancellationToken);
                    return;
                }

                try
                {
                    completion.TrySetResult(Apply(change));
                }
#pragma warning disable CA1031 // the failure is handed to the caller's task
                catch (Exception exception)
#pragma warning restore CA1031
                {
                    completion.TrySetException(exception);
                }
            },
            null);
        return completion.Task;
    }

    /// <summary>Stops publishing: cancels the change being sent, drops those waiting, and leaves the document as it is.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        History.Applied -= OnApplied;
        Layer.SyncSessions--;
        lock (_gate)
        {
            _outbox.Clear();
            _unpublished.Clear();
        }

        _closing.Cancel();
        _closing.Dispose();
    }

    /// <summary>Gets whether an annotation dictionary is one a sync session publishes: a markup annotation XFDF carries.</summary>
    internal static bool IsSynced(CosDictionary dictionary) =>
        dictionary.TryGetValue(SubtypeKey, out CosObject? subtype) && subtype is CosName { Value: { } name } && Synced.Contains(name);

    // ---- Applying a peer's change ----

    private AnnotationSyncResult Apply(AnnotationChange change)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ObjectDisposedException.ThrowIf(Session.IsClosed, Session);
        if (string.Equals(change.Origin, Id, StringComparison.Ordinal))
        {
            return new AnnotationSyncResult(AnnotationSyncStatus.Ignored, []); // our own change, sent back by the transport
        }

        if (string.IsNullOrEmpty(change.AnnotationName))
        {
            return Reject("The change names no annotation.");
        }

        if (change.PageCount != Session.PageCount)
        {
            return Reject($"The change comes from a document of {change.PageCount} pages; this one has {Session.PageCount}. Page changes are not synced.");
        }

        if ((uint)change.PageIndex >= (uint)Session.PageCount)
        {
            return Reject($"The change is on page {change.PageIndex}, which the document does not have.");
        }

        var version = new Version(change.Timestamp, change.Sequence, change.Origin ?? string.Empty, Local: false);
        string name = change.AnnotationName;
        if (_versions.TryGetValue(name, out Version known) && version.CompareTo(known) <= 0)
        {
            // An older change than the one the document has: the later one stays.
            if (known.Local)
            {
                Conflict?.Invoke(this, new AnnotationSyncConflictEventArgs(change, _lastLocal.GetValueOrDefault(name), AnnotationConflictResolution.LocalKept));
            }

            return new AnnotationSyncResult(AnnotationSyncStatus.Ignored, []);
        }

        bool unpublished;
        lock (_gate)
        {
            unpublished = _unpublished.ContainsKey(name);
        }

        bool released = false;
        ForeignChange? foreign = null;
        AnnotationSyncResult result = change.Kind switch
        {
            AnnotationChangeKind.Added or AnnotationChangeKind.Modified => Import(change, out foreign),
            AnnotationChangeKind.Removed => Remove(change, out released, out foreign),
            _ => Reject($"The change kind {change.Kind} is not one the session knows."),
        };

        if (result.Status == AnnotationSyncStatus.Rejected)
        {
            return result;
        }

        _versions[name] = version; // a removal of an annotation not here yet still outranks an older add that arrives later
        if (result.Status == AnnotationSyncStatus.Applied && unpublished)
        {
            Conflict?.Invoke(this, new AnnotationSyncConflictEventArgs(change, _lastLocal.GetValueOrDefault(name), AnnotationConflictResolution.RemoteApplied));
        }
        else if (released)
        {
            Conflict?.Invoke(this, new AnnotationSyncConflictEventArgs(change, null, AnnotationConflictResolution.RemoteApplied));
        }

        return foreign is null ? result : RebaseHistory(change, foreign, result);
    }

    /// <summary>
    /// Rebases the local undo and redo steps over a peer's change that was applied (#867): a step that changed another annotation
    /// keeps working; one that changed the same annotation is dropped, with a warning and a <see cref="Conflict"/>.
    /// </summary>
    private AnnotationSyncResult RebaseHistory(AnnotationChange change, ForeignChange foreign, AnnotationSyncResult result)
    {
        IReadOnlyList<(IEditStep Step, bool Redo, string Reason)> dropped = History.Rebase(foreign);
        if (dropped.Count == 0)
        {
            return result;
        }

        var diagnostics = new List<Diagnostic>(result.Diagnostics);
        foreach ((IEditStep step, bool redo, string reason) in dropped)
        {
            string message = $"A peer's change to annotation {change.AnnotationName} was applied, and the local {(redo ? "redo" : "undo")} step \"{step.Name}\" was dropped: {reason}";
            diagnostics.Add(new Diagnostic(StepDroppedCode, DiagnosticSeverity.Warning, message));
            Conflict?.Invoke(
                this,
                new AnnotationSyncConflictEventArgs(change, _lastLocal.GetValueOrDefault(change.AnnotationName), AnnotationConflictResolution.HistoryStepDropped, step, reason));
        }

        return result with { Diagnostics = diagnostics };
    }

    private AnnotationSyncResult Import(AnnotationChange change, out ForeignChange? foreign)
    {
        foreign = null;
        if (change.Xfdf is not { Length: > 0 } xfdf)
        {
            return Reject("The change has no XFDF fragment.");
        }

        if (OtherPage(xfdf, change.PageIndex) is { } page)
        {
            return Reject($"The fragment puts an annotation on page {page}, not on page {change.PageIndex} the change names.");
        }

        PdfDocument document = Session.Document;
        PdfPage target = document.Pages[change.PageIndex];
        IReadOnlyList<Diagnostic> diagnostics;
        using (Session.BeginEdit())
        {
            CosSnapshot before = StateEditStep.CapturePage(document, target);
            PdfFormDataImport import;
            try
            {
                using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xfdf), writable: false);
                import = document.ImportFormData(
                    stream, new PdfFormDataOptions().WithFormat(PdfFormDataFormat.Xfdf).WithFields(false).WithAnnotations().WithReplaceExisting());
            }
            catch (DiagnosticException exception)
            {
                before.Restore();
                return Reject(exception.Diagnostic);
            }

            diagnostics = import.Diagnostics;
            if (Problem(import, change, target) is { } problem)
            {
                foreach (PdfAnnotation added in import.AnnotationsAdded)
                {
                    if (added.Page is { } other && !ReferenceEquals(other.Dictionary, target.Dictionary))
                    {
                        other.RemoveAnnotation(added);
                    }
                }

                before.Restore();
                return new AnnotationSyncResult(AnnotationSyncStatus.Rejected, [.. diagnostics, Rejection(problem)]);
            }

            foreign = ForeignChange.Between(before, StateEditStep.CapturePage(document, target), document.Resolve);
        }

        Redraw(change.PageIndex);
        return new AnnotationSyncResult(AnnotationSyncStatus.Applied, diagnostics);
    }

    /// <summary>Why an import does not hold exactly the change's annotation on its page, or <see langword="null"/> when it does.</summary>
    private static string? Problem(PdfFormDataImport import, AnnotationChange change, PdfPage target)
    {
        if (import.Diagnostics.FirstOrDefault(static d => d.Severity == DiagnosticSeverity.Error) is { } error)
        {
            return $"The import reported an error: {error.Message}";
        }

        int found = 0;
        foreach (PdfAnnotation annotation in import.AnnotationsAdded.Concat(import.AnnotationsReplaced))
        {
            if (annotation.Page is not { } page || !ReferenceEquals(page.Dictionary, target.Dictionary))
            {
                return $"The fragment puts an annotation on another page than page {change.PageIndex}.";
            }

            if (annotation is PdfPopupAnnotation)
            {
                continue;
            }

            if (!string.Equals(annotation.Name, change.AnnotationName, StringComparison.Ordinal) || !IsSynced(annotation.Dictionary))
            {
                return $"The fragment holds an annotation other than {change.AnnotationName}.";
            }

            found++;
        }

        return found == 1 ? null : $"The fragment holds {found} annotations named {change.AnnotationName}, not one.";
    }

    private AnnotationSyncResult Remove(AnnotationChange change, out bool released, out ForeignChange? foreign)
    {
        released = false;
        foreign = null;
        PdfPage page = Session.Document.Pages[change.PageIndex];
        PdfAnnotation? annotation = page.Annotations.FirstOrDefault(
            a => string.Equals(a.Name, change.AnnotationName, StringComparison.Ordinal) && IsSynced(a.Dictionary));
        if (annotation is null)
        {
            return new AnnotationSyncResult(
                AnnotationSyncStatus.Ignored,
                [new Diagnostic(NotFoundCode, DiagnosticSeverity.Information, $"Page {change.PageIndex} has no annotation named {change.AnnotationName} to remove.")]);
        }

        released = Release(annotation.Dictionary);
        using (Session.BeginEdit())
        {
            PdfDocument document = Session.Document;
            CosSnapshot before = StateEditStep.CapturePage(document, page);
            page.RemoveAnnotation(annotation);
            foreign = ForeignChange.Between(before, StateEditStep.CapturePage(document, page), document.Resolve);
        }

        Redraw(change.PageIndex);
        return new AnnotationSyncResult(AnnotationSyncStatus.Applied, []);
    }

    /// <summary>Lets go of an annotation the layer holds (pressed, dragged, selected or focused); whether it held it.</summary>
    private bool Release(CosDictionary dictionary)
    {
        bool Holds(AnnotationTarget? target) =>
            target is { } held && Layer.TryGetAnnotation(held, out PdfAnnotation? annotation) && ReferenceEquals(annotation.Dictionary, dictionary);

        bool released = false;
        if (Holds(Layer.Pressed))
        {
            Layer.PointerCancel();
            released = true;
        }

        if (Holds(Layer.Selected))
        {
            Layer.Select(null);
            released = true;
        }

        if (Holds(Layer.Focused))
        {
            Layer.Focus(null);
            released = true;
        }

        return released;
    }

    private void Redraw(int pageIndex)
    {
        Layer.ReloadPage(pageIndex);
        Layer.InvalidatePage(pageIndex, null, DisplayLayers.Annotations);
    }

    /// <summary>
    /// The first page number a <c>page</c> attribute of the fragment names other than <paramref name="pageIndex"/>, or
    /// <see langword="null"/>: checked before the import, so a fragment can never touch a page the session did not capture.
    /// </summary>
    internal static string? OtherPage(string xfdf, int pageIndex)
    {
        string expected = pageIndex.ToString(System.Globalization.CultureInfo.InvariantCulture);
        ReadOnlySpan<char> text = xfdf;
        int start = 0;
        while (start < text.Length)
        {
            int found = text[start..].IndexOf("page", StringComparison.Ordinal);
            if (found < 0)
            {
                return null;
            }

            int at = start + found;
            start = at + 4;
            if (at == 0 || !char.IsWhiteSpace(text[at - 1]))
            {
                continue; // part of another name, such as "inreplyto-page"
            }

            int index = start;
            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index >= text.Length || text[index] != '=')
            {
                continue; // the word "page" in text, not an attribute
            }

            index++;
            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            if (index >= text.Length || text[index] is not ('"' or '\''))
            {
                continue;
            }

            char quote = text[index];
            int end = text[(index + 1)..].IndexOf(quote);
            if (end < 0)
            {
                return text[(index + 1)..].ToString();
            }

            ReadOnlySpan<char> value = text.Slice(index + 1, end);
            if (!value.SequenceEqual(expected))
            {
                return value.ToString();
            }

            start = index + 1 + end;
        }

        return null;
    }

    private static AnnotationSyncResult Reject(string message) => new(AnnotationSyncStatus.Rejected, [Rejection(message)]);

    private static AnnotationSyncResult Reject(Diagnostic diagnostic) => new(AnnotationSyncStatus.Rejected, [diagnostic]);

    private static Diagnostic Rejection(string message) =>
        new(RejectedCode, DiagnosticSeverity.Error, $"A peer's annotation change was rejected and nothing of it applied: {message}");

    // ---- Publishing local changes ----

    private void OnApplied(IEditStep step, bool undo)
    {
        if (_disposed || Session.IsClosed)
        {
            return;
        }

        var before = new Dictionary<CosObject, CosObject>(ReferenceEqualityComparer.Instance);
        var pages = new List<PdfPage>();
        Collect(step, undo, before, pages);
        PdfDocument document = Session.Document;
        var seen = new HashSet<CosDictionary>(ReferenceEqualityComparer.Instance);
        foreach (PdfPage page in pages)
        {
            int pageIndex = document.Pages.IndexOf(page);
            if (pageIndex >= 0 && seen.Add(page.Dictionary))
            {
                Compare(document, page, pageIndex, before);
            }
        }
    }

    /// <summary>
    /// The state each container had before the step was applied (the first capture of it in the order the step's parts were applied:
    /// latest first for an undo), and the pages the step drew on. App-defined steps hold no state and add nothing.
    /// </summary>
    private static void Collect(IEditStep step, bool undo, Dictionary<CosObject, CosObject> before, List<PdfPage> pages)
    {
        switch (step)
        {
            case StateEditStep state:
                foreach ((CosObject live, CosObject copy) in state.StateBefore(undo).States)
                {
                    before.TryAdd(live, copy);
                }

                pages.AddRange(state.Pages);
                break;
            case GroupEditStep group:
                for (int i = 0; i < group.Steps.Count; i++)
                {
                    Collect(group.Steps[undo ? group.Steps.Count - 1 - i : i], undo, before, pages);
                }

                break;
        }
    }

    /// <summary>Publishes what changed among a page's synced annotations: those added, then those modified, then those removed.</summary>
    private void Compare(PdfDocument document, PdfPage page, int pageIndex, Dictionary<CosObject, CosObject> before)
    {
        CosObject Old(CosObject live) => before.TryGetValue(live, out CosObject? copy) ? copy : live;

        // The page's annotations before the step: its Annots entry and array as captured, each annotation as captured.
        var previous = new List<(string Name, CosDictionary Content)>();
        if (Old(page.Dictionary) is CosDictionary oldPage && oldPage.TryGetValue(Annots, out CosObject? entry))
        {
            CosObject array = entry is CosReference ? Old(document.Resolve(entry)) : before.ContainsKey(page.Dictionary) ? entry : Old(entry);
            if (array is CosArray elements)
            {
                foreach (CosObject element in elements)
                {
                    CosObject content = element is CosReference ? Old(document.Resolve(element)) : element;
                    if (content is CosDictionary annotation && NameOf(annotation) is { } name && IsSynced(annotation))
                    {
                        previous.Add((name, annotation));
                    }
                }
            }
        }

        var current = new List<(string Name, CosDictionary Live)>();
        if (page.Dictionary.TryGetValue(Annots, out CosObject? own) && document.Resolve(own) is CosArray annots)
        {
            foreach (CosObject element in annots)
            {
                if (document.Resolve(element) is CosDictionary annotation && NameOf(annotation) is { } name && IsSynced(annotation))
                {
                    current.Add((name, annotation));
                }
            }
        }

        var old = new Dictionary<string, CosDictionary>(StringComparer.Ordinal);
        foreach ((string name, CosDictionary content) in previous)
        {
            old.TryAdd(name, content);
        }

        var kept = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string name, CosDictionary live) in current)
        {
            if (!kept.Add(name))
            {
                continue; // a second annotation of the same name cannot be addressed
            }

            if (!old.TryGetValue(name, out CosDictionary? content))
            {
                Publish(document, page, pageIndex, name, AnnotationChangeKind.Added, live);
            }
            else if (!CosObject.DeepEquals(content, live))
            {
                Publish(document, page, pageIndex, name, AnnotationChangeKind.Modified, live);
            }
        }

        foreach ((string name, CosDictionary content) in previous)
        {
            if (kept.Add(name))
            {
                Publish(document, page, pageIndex, name, AnnotationChangeKind.Removed, content);
            }
        }
    }

    private void Publish(PdfDocument document, PdfPage page, int pageIndex, string name, AnnotationChangeKind kind, CosDictionary annotation)
    {
        string? xfdf = null;
        if (kind != AnnotationChangeKind.Removed)
        {
            xfdf = Fragment(document, page, annotation);
            if (xfdf is null)
            {
                return; // nothing XFDF can carry
            }
        }

        string? author = document.Resolve(annotation.TryGetValue(TitleKey, out CosObject? title) ? title : null) is CosString text ? text.DecodeText() : null;
        var change = new AnnotationChange(name, kind, pageIndex, xfdf, author, _time.GetUtcNow(), ++_sequence, Id, Session.PageCount);
        _versions[name] = new Version(change.Timestamp, change.Sequence, Id, Local: true);
        _lastLocal[name] = change;
        bool start;
        lock (_gate)
        {
            _outbox.Enqueue(change);
            _unpublished[name] = _unpublished.GetValueOrDefault(name) + 1;
            start = !_pumping;
            _pumping = true;
        }

        if (start)
        {
            _ = PumpAsync();
        }
    }

    /// <summary>The XFDF file of one annotation (with its pop-up), or <see langword="null"/> when the export leaves it out.</summary>
    private static string? Fragment(PdfDocument document, PdfPage page, CosDictionary dictionary)
    {
        PdfAnnotation? annotation = page.Annotations.FirstOrDefault(a => ReferenceEquals(a.Dictionary, dictionary));
        if (annotation is null)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        document.SaveFormData(
            buffer,
            new PdfFormDataOptions().WithFormat(PdfFormDataFormat.Xfdf).WithFields(false).WithAnnotations()
                .WithAnnotationFilter(candidate => ReferenceEquals(candidate.Dictionary, annotation.Dictionary)));
        string xfdf = Encoding.UTF8.GetString(buffer.ToArray());
        return xfdf.Contains("<annots>", StringComparison.Ordinal) ? xfdf : null;
    }

    /// <summary>Sends the waiting changes one at a time, in order, after the edit that made them has returned.</summary>
    private async Task PumpAsync()
    {
        await Task.Yield(); // off the edit path: the step that made the change is still on the stack
        CancellationToken token;
        try
        {
            token = _closing.Token;
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        while (true)
        {
            AnnotationChange change;
            lock (_gate)
            {
                if (_disposed || !_outbox.TryDequeue(out change!))
                {
                    _pumping = false;
                    return;
                }
            }

            try
            {
                await _sync.PublishAsync(change, token).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return;
            }
#pragma warning disable CA1031 // a transport failure is reported through PublishFailed, never thrown into the UI thread's loop
            catch (Exception exception)
#pragma warning restore CA1031
            {
                PublishFailed?.Invoke(this, new AnnotationPublishFailedEventArgs(change, exception));
            }

            lock (_gate)
            {
                if (_unpublished.TryGetValue(change.AnnotationName, out int count))
                {
                    if (count <= 1)
                    {
                        _unpublished.Remove(change.AnnotationName);
                    }
                    else
                    {
                        _unpublished[change.AnnotationName] = count - 1;
                    }
                }
            }
        }
    }

    private string? NameOf(CosDictionary annotation) =>
        Session.Document.Resolve(annotation.TryGetValue(NameKey, out CosObject? name) ? name : null) is CosString text ? text.DecodeText() : null;

    /// <summary>The version of an annotation the document has: the later one wins, by timestamp, then sequence, then origin.</summary>
    private readonly record struct Version(DateTimeOffset Timestamp, long Sequence, string Origin, bool Local) : IComparable<Version>
    {
        public int CompareTo(Version other)
        {
            int order = Timestamp.CompareTo(other.Timestamp);
            if (order == 0)
            {
                order = Sequence.CompareTo(other.Sequence);
            }

            return order != 0 ? order : string.CompareOrdinal(Origin, other.Origin);
        }
    }
}
