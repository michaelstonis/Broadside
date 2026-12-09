using System.Threading.Channels;
using Broadside.Annotations;
using Broadside.Diagnostics;
using Broadside.Graphics;
using Broadside.Rendering;

namespace Broadside.Viewer.Tests;

/// <summary>Two viewers of the same document exchanging annotation changes through an in-memory transport (#700).</summary>
[Collection(HeavyTestCollection.Name)]
public sealed class AnnotationSyncSessionTests
{
    private static readonly PdfRectangle Box = new(72, 600, 200, 700);

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_added_annotation_reaches_the_peer_with_its_name_and_outside_its_undo_history()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        var invalidated = new List<PageInvalidatedEventArgs>();
        grace.Layer.Invalidated += (_, e) => invalidated.Add(e);

        ada.Layer.Add(0, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions().WithTitle("Ada").WithContents("Look here")));
        AnnotationChange change = await ada.Relay.NextAsync();

        Assert.Equal(AnnotationChangeKind.Added, change.Kind);
        Assert.Equal((0, "Ada", ada.Sync.Id, 2), (change.PageIndex, change.Author, change.Origin, change.PageCount));
        Assert.True(Guid.TryParse(change.AnnotationName, out _), "an annotation without a name gets a generated one");
        Assert.Contains("<square", change.Xfdf, StringComparison.Ordinal);

        AnnotationSyncResult result = await grace.Sync.ApplyAsync(change, Token);

        Assert.Equal(AnnotationSyncStatus.Applied, result.Status);
        var square = (PdfSquareAnnotation)Find(grace, change.AnnotationName)!;
        Assert.Equal("Look here", square.Contents);
        Assert.Equal("Ada", square.Title);
        Assert.False(grace.History.CanUndo); // a peer's edit is never undone by Ctrl+Z
        Assert.Contains(invalidated, e => e.PageIndex == 0 && e.Layers == DisplayLayers.Annotations);
        Assert.Equal(2, grace.Layer.GetCount(0)); // the layer re-read the page
        Assert.False(grace.Relay.TryNext(out _)); // and nothing echoes back
    }

    [Fact]
    public async Task A_modification_replaces_the_annotation_in_place()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        PdfAnnotation before = Find(grace, "ada-1")!;

        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Edited"));
        AnnotationChange change = await ada.Relay.NextAsync();

        Assert.Equal((AnnotationChangeKind.Modified, "ada-1"), (change.Kind, change.AnnotationName));
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(change, Token)).Status);
        PdfAnnotation after = Find(grace, "ada-1")!;
        Assert.Equal("Edited", after.Contents);
        Assert.Same(before.Dictionary, after.Dictionary);
        Assert.Single(grace.Session.Document.Pages[0].Annotations.OfType<PdfMarkupAnnotation>());
    }

    [Fact]
    public async Task A_removal_reaches_the_peer_and_an_undo_publishes_the_annotation_again()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());

        Assert.True(ada.Layer.Remove(Target(ada, "ada-1")));
        AnnotationChange removal = await ada.Relay.NextAsync();
        Assert.Equal((AnnotationChangeKind.Removed, "ada-1", null), (removal.Kind, removal.AnnotationName, removal.Xfdf));
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(removal, Token)).Status);
        Assert.Null(Find(grace, "ada-1"));

        Assert.True(ada.History.Undo());
        AnnotationChange restored = await ada.Relay.NextAsync();
        Assert.Equal((AnnotationChangeKind.Added, "ada-1"), (restored.Kind, restored.AnnotationName));
        Assert.True(restored.Sequence > removal.Sequence);
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(restored, Token)).Status);
        Assert.Equal("A comment", Find(grace, "ada-1")!.Contents);
    }

    [Fact]
    public async Task A_later_remote_change_wins_over_an_unpublished_local_one_and_raises_a_conflict()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        await using Peer ada = await Peer.OpenAsync(Commented(), clock);
        await using Peer grace = await Peer.OpenAsync(Commented(), clock);
        var conflicts = new List<AnnotationSyncConflictEventArgs>();
        grace.Sync.Conflict += (_, e) => conflicts.Add(e);
        grace.Relay.Hold(); // Grace's transport is slow: her change is not published yet

        Assert.True(grace.Layer.Edit(Target(grace, "ada-1"), annotation => annotation.Contents = "Grace's"));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Ada's"));
        AnnotationChange later = await ada.Relay.NextAsync();

        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(later, Token)).Status);
        Assert.Equal(2, conflicts.Count);
        AnnotationSyncConflictEventArgs conflict = conflicts[0];
        Assert.Equal(AnnotationConflictResolution.RemoteApplied, conflict.Resolution);
        Assert.Same(later, conflict.Remote);
        Assert.Equal("ada-1", conflict.Local?.AnnotationName);
        Assert.Equal("Ada's", Find(grace, "ada-1")!.Contents);

        // Grace's edit of the same annotation can no longer be undone: it is dropped and reported (#867).
        Assert.Equal(AnnotationConflictResolution.HistoryStepDropped, conflicts[1].Resolution);
        Assert.False(grace.History.CanUndo);
        grace.Relay.Release();
    }

    [Fact]
    public async Task An_older_remote_change_is_ignored_and_the_local_version_kept()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 3, 9, 0, 0, TimeSpan.Zero));
        await using Peer ada = await Peer.OpenAsync(Commented(), clock);
        await using Peer grace = await Peer.OpenAsync(Commented(), clock);
        var conflicts = new List<AnnotationSyncConflictEventArgs>();
        grace.Sync.Conflict += (_, e) => conflicts.Add(e);

        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Ada's"));
        AnnotationChange earlier = await ada.Relay.NextAsync();
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(grace.Layer.Edit(Target(grace, "ada-1"), annotation => annotation.Contents = "Grace's"));
        AnnotationChange local = await grace.Relay.NextAsync();

        Assert.Equal(AnnotationSyncStatus.Ignored, (await grace.Sync.ApplyAsync(earlier, Token)).Status);
        Assert.Equal("Grace's", Find(grace, "ada-1")!.Contents);
        AnnotationSyncConflictEventArgs conflict = Assert.Single(conflicts);
        Assert.Equal(AnnotationConflictResolution.LocalKept, conflict.Resolution);
        Assert.Equal(local, conflict.Local);

        // Ada gets Grace's later change and applies it: both converge on it.
        Assert.Equal(AnnotationSyncStatus.Applied, (await ada.Sync.ApplyAsync(local, Token)).Status);
        Assert.Equal("Grace's", Find(ada, "ada-1")!.Contents);
    }

    [Fact]
    public async Task A_remote_removal_of_the_selected_annotation_releases_it_and_raises_a_conflict()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        var conflicts = new List<AnnotationSyncConflictEventArgs>();
        grace.Sync.Conflict += (_, e) => conflicts.Add(e);
        grace.Layer.Select(Target(grace, "ada-1"));

        Assert.True(ada.Layer.Remove(Target(ada, "ada-1")));
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(await ada.Relay.NextAsync(), Token)).Status);

        Assert.Null(grace.Layer.Selected);
        AnnotationSyncConflictEventArgs conflict = Assert.Single(conflicts);
        Assert.Null(conflict.Local);
        Assert.Equal(AnnotationConflictResolution.RemoteApplied, conflict.Resolution);
    }

    [Theory]
    [InlineData("<?xml version=\"1.0\"?><xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots><square page=\"0\"")]
    [InlineData("not xml at all")]
    [InlineData("<?xml version=\"1.0\"?><xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots><square page=\"0\" rect=\"1,1,9,9\" name=\"other\"/></annots></xfdf>")]
    [InlineData("<?xml version=\"1.0\"?><xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots><square page=\"1\" rect=\"1,1,9,9\" name=\"new-1\"/></annots></xfdf>")]
    [InlineData("<?xml version=\"1.0\"?><xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots><square page=\"0\" rect=\"1,1,9,9\" name=\"new-1\"/><circle page=\"0\" rect=\"1,1,9,9\" name=\"new-2\"/></annots></xfdf>")]
    [InlineData("<?xml version=\"1.0\"?><xfdf xmlns=\"http://ns.adobe.com/xfdf/\"><annots></annots></xfdf>")]
    public async Task A_malformed_fragment_is_rejected_and_nothing_of_it_applied(string xfdf)
    {
        await using Peer grace = await Peer.OpenAsync(Commented());
        int before = grace.Session.Document.Pages.Sum(page => page.Annotations.Count);
        var change = new AnnotationChange("new-1", AnnotationChangeKind.Added, 0, xfdf, "Mallory", DateTimeOffset.UtcNow, 1, "peer", 2);

        AnnotationSyncResult result = await grace.Sync.ApplyAsync(change, Token);

        Assert.Equal(AnnotationSyncStatus.Rejected, result.Status);
        Assert.Contains(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(before, grace.Session.Document.Pages.Sum(page => page.Annotations.Count));
        Assert.Null(Find(grace, "new-1"));
        Assert.Null(Find(grace, "new-2"));
    }

    [Fact]
    public async Task A_change_from_a_document_with_another_page_count_is_rejected()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        ada.Layer.Add(0, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions()));
        AnnotationChange change = await ada.Relay.NextAsync();

        AnnotationSyncResult result = await grace.Sync.ApplyAsync(change with { PageCount = 3 }, Token);

        Assert.Equal(AnnotationSyncStatus.Rejected, result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == AnnotationSyncSession.RejectedCode && d.Message.Contains("3 pages", StringComparison.Ordinal));
        Assert.Null(Find(grace, change.AnnotationName));
    }

    [Fact]
    public async Task The_session_ignores_its_own_changes_and_unknown_removals()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        ada.Layer.Add(0, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions()));
        AnnotationChange own = await ada.Relay.NextAsync();

        Assert.Equal(AnnotationSyncStatus.Ignored, (await ada.Sync.ApplyAsync(own, Token)).Status);

        var unknown = new AnnotationChange("nobody", AnnotationChangeKind.Removed, 0, null, null, DateTimeOffset.UtcNow, 1, "peer", 2);
        AnnotationSyncResult result = await ada.Sync.ApplyAsync(unknown, Token);
        Assert.Equal(AnnotationSyncStatus.Ignored, result.Status);
        Assert.Contains(result.Diagnostics, d => d.Code == AnnotationSyncSession.NotFoundCode);
    }

    [Fact]
    public async Task A_failed_publish_is_reported_and_the_next_change_still_sent()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        var failures = new List<AnnotationPublishFailedEventArgs>();
        var reported = new TaskCompletionSource();
        ada.Sync.PublishFailed += (_, e) =>
        {
            failures.Add(e);
            reported.TrySetResult();
        };
        ada.Relay.FailNext = new IOException("offline");

        ada.Layer.Add(0, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions()));
        await reported.Task.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Equal("offline", Assert.Single(failures).Exception.Message);

        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Again"));
        Assert.Equal("ada-1", (await ada.Relay.NextAsync()).AnnotationName);
    }

    [Fact]
    public async Task A_session_needs_a_history_of_the_layers_session()
    {
        await using DocumentSession session = Open(Commented());
        await using DocumentSession other = Open(Commented());
        var layer = new AnnotationLayer(session);

        Assert.Throws<ArgumentException>(() => new AnnotationSyncSession(layer, new Relay()));
        Assert.Throws<ArgumentException>(() => new AnnotationSyncSession(layer, new Relay(), new EditHistory(other)));
    }

    [Fact]
    public async Task Disposing_stops_publishing()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        ada.Sync.Dispose();

        ada.Layer.Add(0, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions()));

        Assert.Null(Assert.Single(ada.Session.Document.Pages[0].Annotations, a => a.Name != "ada-1").Name); // no generated name either
        await Task.Delay(50, Token);
        Assert.False(ada.Relay.TryNext(out _));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => ada.Sync.ApplyAsync(new AnnotationChange("x", AnnotationChangeKind.Removed, 0, null, null, default, 1, "peer", 2), Token));
    }

    [Theory]
    [InlineData("<square page=\"0\" rect=\"1\"/>", 0, null)]
    [InlineData("<square page = '2' /><popup page=\"2\"/>", 2, null)]
    [InlineData("<square page=\"0\"/><popup page=\"1\"/>", 0, "1")]
    [InlineData("<text inreplyto-page=\"4\" page=\"0\"><contents>see page = \"9\"</contents></text>", 0, "9")]
    public void The_page_check_reads_every_page_attribute(string xfdf, int pageIndex, string? other) =>
        Assert.Equal(other, AnnotationSyncSession.OtherPage(xfdf, pageIndex));

    // ---- Undo and redo across a peer's changes (#867) ----

    [Fact]
    public async Task Concurrent_adds_on_one_page_stay_undoable_on_both_sides()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        var conflicts = new List<AnnotationSyncConflictEventArgs>();
        ada.Sync.Conflict += (_, e) => conflicts.Add(e);
        grace.Sync.Conflict += (_, e) => conflicts.Add(e);

        // Page 1 has no annotations: each side creates its Annots array, then gets the other's annotation into it.
        ada.Layer.Add(1, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions().WithContents("Ada's")));
        grace.Layer.Add(1, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions().WithContents("Grace's")));
        AnnotationChange fromAda = await ada.Relay.NextAsync();
        AnnotationChange fromGrace = await grace.Relay.NextAsync();
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(fromAda, Token)).Status);
        AnnotationSyncResult applied = await ada.Sync.ApplyAsync(fromGrace, Token);
        Assert.Equal(AnnotationSyncStatus.Applied, applied.Status);
        Assert.Empty(applied.Diagnostics);

        // Each undoes only its own add; the peer's annotation stays, and the removal reaches the peer.
        Assert.True(ada.History.Undo());
        Assert.Equal([fromGrace.AnnotationName], Names(ada, 1));
        AnnotationChange adaRemoved = await ada.Relay.NextAsync();
        Assert.Equal((AnnotationChangeKind.Removed, fromAda.AnnotationName), (adaRemoved.Kind, adaRemoved.AnnotationName));
        Assert.True(grace.History.Undo());
        Assert.Equal([fromAda.AnnotationName], Names(grace, 1));
        AnnotationChange graceRemoved = await grace.Relay.NextAsync();
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(adaRemoved, Token)).Status);
        Assert.Equal(AnnotationSyncStatus.Applied, (await ada.Sync.ApplyAsync(graceRemoved, Token)).Status);
        Assert.Empty(Names(ada, 1));
        Assert.Empty(Names(grace, 1));

        // And redoes it, over the peer's removal.
        Assert.True(ada.History.Redo());
        Assert.Equal([fromAda.AnnotationName], Names(ada, 1));
        Assert.Equal((AnnotationChangeKind.Added, fromAda.AnnotationName), Kind(await ada.Relay.NextAsync()));
        Assert.True(grace.History.Redo());
        Assert.Equal([fromGrace.AnnotationName], Names(grace, 1));
        Assert.Equal((AnnotationChangeKind.Added, fromGrace.AnnotationName), Kind(await grace.Relay.NextAsync()));
        Assert.Empty(conflicts);
    }

    [Fact]
    public async Task A_remote_modification_of_another_annotation_on_the_page_keeps_the_local_step()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        grace.Layer.Add(0, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions().WithContents("Grace's")));
        string circle = (await grace.Relay.NextAsync()).AnnotationName;
        Assert.True(grace.Layer.Move(Target(grace, circle), 10, 10));
        _ = await grace.Relay.NextAsync();

        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Ada's"));
        AnnotationSyncResult result = await grace.Sync.ApplyAsync(await ada.Relay.NextAsync(), Token);
        Assert.Equal(AnnotationSyncStatus.Applied, result.Status);
        Assert.Empty(result.Diagnostics);
        Assert.Equal(2, grace.History.UndoCount);

        Assert.True(grace.History.Undo()); // the move
        Assert.True(grace.History.Undo()); // the add
        Assert.Null(Find(grace, circle));
        Assert.Equal("Ada's", Find(grace, "ada-1")!.Contents);
        Assert.Equal((AnnotationChangeKind.Modified, circle), Kind(await grace.Relay.NextAsync()));
        Assert.Equal((AnnotationChangeKind.Removed, circle), Kind(await grace.Relay.NextAsync()));
        Assert.False(grace.Relay.TryNext(out _)); // Ada's annotation is not published back

        Assert.True(grace.History.Redo());
        Assert.True(grace.History.Redo());
        Assert.NotNull(Find(grace, circle));
        Assert.Equal("Ada's", Find(grace, "ada-1")!.Contents);
        Assert.DoesNotContain(grace.Session.Document.Diagnostics, d => d.Code == EditHistory.RestoreFailedCode);
    }

    [Fact]
    public async Task A_remote_removal_of_another_annotation_keeps_the_local_step()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        grace.Layer.Add(0, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions().WithContents("Grace's")));
        string circle = (await grace.Relay.NextAsync()).AnnotationName;

        Assert.True(ada.Layer.Remove(Target(ada, "ada-1")));
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(await ada.Relay.NextAsync(), Token)).Status);
        Assert.Equal([circle], Names(grace, 0));

        Assert.True(grace.History.Undo());
        Assert.Empty(Names(grace, 0)); // the removed annotation does not come back with the undo
        Assert.True(grace.History.Redo());
        Assert.Equal([circle], Names(grace, 0));
    }

    [Fact]
    public async Task A_remote_change_to_the_same_annotation_drops_only_that_step_and_reports_it()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
        await using Peer ada = await Peer.OpenAsync(Commented(), clock);
        await using Peer grace = await Peer.OpenAsync(Commented(), clock);
        var conflicts = new List<AnnotationSyncConflictEventArgs>();
        grace.Sync.Conflict += (_, e) => conflicts.Add(e);
        grace.Layer.Add(0, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions().WithContents("Grace's")));
        string circle = (await grace.Relay.NextAsync()).AnnotationName;
        Assert.True(grace.Layer.Edit(Target(grace, "ada-1"), annotation => annotation.Contents = "Grace's edit"));
        _ = await grace.Relay.NextAsync();
        IEditStep edit = grace.History.LastStep!;

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Ada's edit"));
        AnnotationChange later = await ada.Relay.NextAsync();
        AnnotationSyncResult result = await grace.Sync.ApplyAsync(later, Token);

        Assert.Equal(AnnotationSyncStatus.Applied, result.Status);
        Diagnostic warning = Assert.Single(result.Diagnostics, d => d.Code == AnnotationSyncSession.StepDroppedCode);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        AnnotationSyncConflictEventArgs conflict = Assert.Single(conflicts);
        Assert.Equal(AnnotationConflictResolution.HistoryStepDropped, conflict.Resolution);
        Assert.Same(edit, conflict.DroppedStep);
        Assert.Same(later, conflict.Remote);
        Assert.Contains("ada-1", conflict.Reason, StringComparison.Ordinal);
        Assert.Equal(1, grace.History.UndoCount);

        // The add under it still undoes, and leaves the peer's version of the edited annotation.
        Assert.True(grace.History.Undo());
        Assert.Null(Find(grace, circle));
        Assert.Equal("Ada's edit", Find(grace, "ada-1")!.Contents);
        Assert.False(grace.History.CanUndo);
    }

    [Fact]
    public async Task A_dropped_step_stays_in_effect_for_the_steps_under_it()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
        await using Peer ada = await Peer.OpenAsync(Commented(), clock);
        await using Peer grace = await Peer.OpenAsync(Commented(), clock);

        // Grace adds a circle, then edits it, then edits Ada's comment; Ada removes the comment later.
        grace.Layer.Add(0, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions().WithContents("Draft")));
        string circle = (await grace.Relay.NextAsync()).AnnotationName;
        Assert.True(grace.Layer.Edit(Target(grace, "ada-1"), annotation => annotation.Contents = "Grace's edit"));
        Assert.True(grace.Layer.Edit(Target(grace, circle), annotation => annotation.Contents = "Final"));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(ada.Layer.Remove(Target(ada, "ada-1")));

        AnnotationSyncResult result = await grace.Sync.ApplyAsync(await ada.Relay.NextAsync(), Token);

        Assert.Equal(AnnotationSyncStatus.Applied, result.Status);
        Assert.Single(result.Diagnostics, d => d.Code == AnnotationSyncSession.StepDroppedCode);
        Assert.Equal(2, grace.History.UndoCount);
        Assert.True(grace.History.Undo());
        Assert.Equal("Draft", Find(grace, circle)!.Contents);
        Assert.True(grace.History.Undo());
        Assert.Null(Find(grace, circle));
        Assert.Null(Find(grace, "ada-1"));
    }

    [Fact]
    public async Task Redo_steps_are_rebased_and_a_conflicting_one_is_dropped()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
        await using Peer ada = await Peer.OpenAsync(Commented(), clock);
        await using Peer grace = await Peer.OpenAsync(Commented(), clock);
        var conflicts = new List<AnnotationSyncConflictEventArgs>();
        grace.Sync.Conflict += (_, e) => conflicts.Add(e);

        grace.Layer.Add(0, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions().WithContents("Grace's")));
        string circle = (await grace.Relay.NextAsync()).AnnotationName;
        Assert.True(grace.Layer.Edit(Target(grace, "ada-1"), annotation => annotation.Contents = "Grace's edit"));
        Assert.True(grace.History.Undo());
        Assert.True(grace.History.Undo());
        Assert.Equal(2, grace.History.RedoCount);

        // A peer's add on the page keeps the redo of Grace's add; its edit of the comment drops the redo of Grace's edit.
        ada.Layer.Add(0, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions().WithContents("Ada's")));
        AnnotationChange square = await ada.Relay.NextAsync();
        Assert.Empty((await grace.Sync.ApplyAsync(square, Token)).Diagnostics);
        Assert.Equal(2, grace.History.RedoCount);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Ada's edit"));
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(await ada.Relay.NextAsync(), Token)).Status);

        AnnotationSyncConflictEventArgs conflict = Assert.Single(conflicts);
        Assert.Equal(AnnotationConflictResolution.HistoryStepDropped, conflict.Resolution);
        Assert.Equal(1, grace.History.RedoCount);
        Assert.True(grace.History.Redo());
        Assert.Equal("Grace's", Find(grace, circle)!.Contents);
        Assert.Equal("Ada's edit", Find(grace, "ada-1")!.Contents);
        Assert.NotNull(Find(grace, square.AnnotationName));
        Assert.False(grace.History.CanRedo);
        Assert.True(grace.History.Undo());
        Assert.Null(Find(grace, circle));
        Assert.NotNull(Find(grace, square.AnnotationName));
    }

    [Fact]
    public async Task A_group_step_is_rebased_whole()
    {
        await using Peer ada = await Peer.OpenAsync(Commented());
        await using Peer grace = await Peer.OpenAsync(Commented());
        using (grace.History.BeginGroup("Add two"))
        {
            grace.Layer.Add(0, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions()));
            grace.Layer.Add(0, page => page.AddSquareAnnotation(Box, new PdfAnnotationOptions()));
        }

        string[] names = [(await grace.Relay.NextAsync()).AnnotationName, (await grace.Relay.NextAsync()).AnnotationName];
        ada.Layer.Add(0, page => page.AddInkAnnotation([[new PathPoint(80, 610), new PathPoint(120, 650)]], new PdfAnnotationOptions()));
        AnnotationChange ink = await ada.Relay.NextAsync();
        Assert.Empty((await grace.Sync.ApplyAsync(ink, Token)).Diagnostics);

        Assert.True(grace.History.Undo());
        Assert.Equal(["ada-1", ink.AnnotationName], Names(grace, 0));
        Assert.True(grace.History.Redo());
        Assert.Equal(["ada-1", .. names, ink.AnnotationName], Names(grace, 0));
    }

    [Fact]
    public async Task A_dropped_saved_step_hands_the_saved_state_to_the_step_under_it()
    {
        var clock = new Clock(new DateTimeOffset(2026, 12, 4, 9, 0, 0, TimeSpan.Zero));
        await using Peer ada = await Peer.OpenAsync(Commented(), clock);
        await using Peer grace = await Peer.OpenAsync(Commented(), clock);
        Assert.True(grace.Layer.Edit(Target(grace, "ada-1"), annotation => annotation.Contents = "Grace's edit"));
        grace.History.MarkSaved();
        grace.Layer.Add(0, page => page.AddCircleAnnotation(Box, new PdfAnnotationOptions()));
        Assert.True(grace.History.IsModified);

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(ada.Layer.Edit(Target(ada, "ada-1"), annotation => annotation.Contents = "Ada's edit"));
        Assert.Equal(AnnotationSyncStatus.Applied, (await grace.Sync.ApplyAsync(await ada.Relay.NextAsync(), Token)).Status);

        // The saved edit is dropped and stays in effect: undoing the add brings back the saved state.
        Assert.Equal(1, grace.History.UndoCount);
        Assert.True(grace.History.Undo());
        Assert.False(grace.History.IsModified);
    }

    private static (AnnotationChangeKind, string) Kind(AnnotationChange change) => (change.Kind, change.AnnotationName);

    private static List<string?> Names(Peer peer, int pageIndex) =>
        [.. peer.Session.Document.Pages[pageIndex].Annotations.Where(static a => a is not PdfPopupAnnotation).Select(static a => a.Name)];

    private static AnnotationTarget Target(Peer peer, string name) => peer.Layer.FindTarget(0, Find(peer, name)!.Dictionary)!.Value;

    private static PdfAnnotation? Find(Peer peer, string name) =>
        peer.Session.Document.Pages.SelectMany(page => page.Annotations).SingleOrDefault(annotation => annotation.Name == name);

    private static byte[] Commented()
    {
        using PdfDocument document = PdfDocument.Open(new MemoryStream(AnnotationToolsTests.Blank(2)));
        document.Pages[0].AddSquareAnnotation(Box, new PdfAnnotationOptions { Name = "ada-1" }.WithTitle("Ada").WithContents("A comment"));
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }

    private static DocumentSession Open(byte[] file) =>
        DocumentSession.Open(file, new ViewerOptions().WithDocumentOptions(new PdfOptions().UseStandard14Fonts()).WithThreading(ViewerThreading.Cooperative));

    /// <summary>One viewer: a session, its layer and history, and a sync session over an in-memory transport.</summary>
    private sealed class Peer : IAsyncDisposable
    {
        private Peer(DocumentSession session, AnnotationLayer layer, EditHistory history, Relay relay, AnnotationSyncSession sync)
        {
            Session = session;
            Layer = layer;
            History = history;
            Relay = relay;
            Sync = sync;
        }

        public DocumentSession Session { get; }

        public AnnotationLayer Layer { get; }

        public EditHistory History { get; }

        public Relay Relay { get; }

        public AnnotationSyncSession Sync { get; }

        public static async Task<Peer> OpenAsync(byte[] file, TimeProvider? clock = null)
        {
            DocumentSession session = Open(file);
            var history = new EditHistory(session);
            var layer = new AnnotationLayer(session) { History = history };
            await layer.ReadPageAsync(0, Token);
            await layer.ReadPageAsync(1, Token);
            var relay = new Relay();
            return new Peer(session, layer, history, relay, new AnnotationSyncSession(layer, relay, timeProvider: clock));
        }

        public async ValueTask DisposeAsync()
        {
            Sync.Dispose();
            await Session.DisposeAsync();
        }
    }

    /// <summary>An in-memory transport: what a session publishes is read back in order; a hold keeps it unpublished.</summary>
    private sealed class Relay : IAnnotationSync
    {
        private readonly Channel<AnnotationChange> _sent = Channel.CreateUnbounded<AnnotationChange>();
        private TaskCompletionSource? _hold;

        public Exception? FailNext { get; set; }

        public void Hold() => _hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        public void Release() => _hold?.TrySetResult();

        public async ValueTask PublishAsync(AnnotationChange change, CancellationToken cancellationToken)
        {
            if (_hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }

            if (FailNext is { } failure)
            {
                FailNext = null;
                throw failure;
            }

            _sent.Writer.TryWrite(change);
        }

        public async Task<AnnotationChange> NextAsync() =>
            await _sent.Reader.ReadAsync(Token).AsTask().WaitAsync(TimeSpan.FromSeconds(10), Token);

        public bool TryNext(out AnnotationChange? change) => _sent.Reader.TryRead(out change);
    }

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;

        public void Advance(TimeSpan by) => _now += by;

        public override DateTimeOffset GetUtcNow() => _now;
    }
}
