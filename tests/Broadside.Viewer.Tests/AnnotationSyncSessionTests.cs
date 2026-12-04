using System.Threading.Channels;
using Broadside.Annotations;
using Broadside.Diagnostics;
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
        AnnotationSyncConflictEventArgs conflict = Assert.Single(conflicts);
        Assert.Equal(AnnotationConflictResolution.RemoteApplied, conflict.Resolution);
        Assert.Same(later, conflict.Remote);
        Assert.Equal("ada-1", conflict.Local?.AnnotationName);
        Assert.Equal("Ada's", Find(grace, "ada-1")!.Contents);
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
