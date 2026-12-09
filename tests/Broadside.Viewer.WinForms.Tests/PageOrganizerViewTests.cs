// CA1849: the tests build and save small in-memory files synchronously. CA2025: the organizer, not the test, disposes the file it is handed.
#pragma warning disable CA1849, CA2025
using Broadside.TestSupport;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;

namespace Broadside.Viewer.WinForms.Tests;

/// <summary>
/// The Windows Forms page organizer control (#654, #833) over a real <see cref="PdfView"/> on an STA thread: its thumbnails, selection,
/// keys and drag reorder (through the handlers its mouse and key events call), the rotate button, the "+" gaps, the commands, "Insert
/// from file", and the view laying its pages out again after each change and after undo.
/// </summary>
public sealed class PageOrganizerViewTests
{
    [Fact]
    public void The_organizer_lists_the_pages_and_draws_their_thumbnails() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(Numbered(3), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        using Form form = Show(out PdfPageOrganizer organizer, host.View);
        Assert.NotNull(organizer.Organizer);
        Assert.Same(session, organizer.Organizer.Session);
        Assert.Equal(["Page 1", "Page 2", "Page 3"], organizer.Thumbnails.Select(static frame => frame.AccessibleName));
        Assert.Equal(4, organizer.Gaps.Count);
        Assert.Equal("Insert a blank page at the end", organizer.Gaps[3].AccessibleName);
        await UntilAsync(host.View, () => organizer.RenderedCount == 3);
    });

    [Fact]
    public void Clicks_keys_and_drags_select_and_move_pages_and_the_view_follows_and_undo_restores() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(Numbered(3), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        PdfView view = host.View;
        using Form form = Show(out PdfPageOrganizer organizer, view);
        PageOrganizer model = organizer.Organizer!;
        Click(organizer, 0, Keys.None);
        Assert.Equal([0], model.Selected.Order());
        Click(organizer, 2, Keys.Control);
        Assert.Equal([0, 2], model.Selected.Order());
        Click(organizer, 1, Keys.Shift);
        Assert.Equal([1, 2], model.Selected.Order());

        // Right arrow: the next page alone. Ctrl+Left: that page one place back.
        Assert.True(organizer.HandleKey(Keys.Right, Keys.None));
        Assert.Equal([2], model.Selected.Order());
        Assert.True(organizer.HandleKey(Keys.Left, Keys.Control));
        Assert.Equal([1, 3, 2], Widths(session));
        await host.SettleAsync();
        Assert.Equal(3, view.State.PageCount);

        // A drag of the first page past the last one's center drops it at the end.
        Rectangle first = organizer.FrameBounds(0);
        Rectangle last = organizer.FrameBounds(2);
        var from = new Point(first.Left + (first.Width / 2), first.Top + (first.Height / 2));
        var to = new Point(last.Right - 4, from.Y);
        organizer.PressThumbnail(0, from, Keys.None);
        organizer.DragThumbnail(to);
        Assert.Equal(3, organizer.DropGap);
        organizer.ReleaseThumbnail(to);
        Assert.Equal(-1, organizer.DropGap);
        Assert.Equal([3, 2, 1], Widths(session));
        await host.SettleAsync();
        Assert.Equal([300, 200, 100], Enumerable.Range(0, 3).Select(page => (int)view.Controller.Zoom!.Layout.GetPageMetrics(page).Width));

        // Delete removes the selected page from the document, the grid and the view's layout.
        model.Select(0);
        Assert.True(organizer.HandleKey(Keys.Delete, Keys.None));
        await host.SettleAsync();
        Assert.Equal(2, organizer.Thumbnails.Count);
        Assert.Equal(2, view.State.PageCount);
        Assert.Equal(2, view.Controller.Zoom!.Layout.PageCount);

        EditHistory history = view.Annotations!.History!;
        while (history.Undo())
        {
        }

        await host.SettleAsync();
        Assert.Equal([1, 2, 3], Widths(session));
        Assert.Equal(3, organizer.Thumbnails.Count);
        Assert.Equal(3, view.State.PageCount);
        Assert.Equal(3, view.Controller.Zoom!.Layout.PageCount);
    });

    [Fact]
    public void The_rotate_button_the_gaps_the_commands_and_insert_from_file_edit_pages() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(Numbered(3), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        PdfView view = host.View;
        using Form form = Show(out PdfPageOrganizer organizer, view);
        organizer.RotateButtons[0].Visible = true; // shown on hover
        organizer.RotateButtons[0].PerformClick();
        Assert.Equal(90, session.Document.Pages[0].Rotation);

        organizer.Gaps[3].PerformClick();
        Assert.Equal(4, session.PageCount);
        await host.SettleAsync();
        Assert.Equal(4, organizer.Thumbnails.Count);
        Assert.Equal(4, view.State.PageCount);

        PageOrganizer model = organizer.Organizer!;
        model.ClearSelection();
        Assert.False(organizer.RotateSelected(1)); // nothing selected
        model.Select(1);
        Assert.True(organizer.RotateSelected(-1));
        Assert.Equal(270, session.Document.Pages[1].Rotation);
        Assert.True(organizer.DeleteSelected());
        Assert.Equal([1, 3, 3], Widths(session)); // the blank page takes the size of the page before it
        Assert.Equal(1, organizer.InsertBlank(1));
        Assert.Equal(4, session.PageCount);

        // Insert from file: the app supplies the stream; the organizer inserts its pages and disposes it.
        var file = new MemoryStream(Numbered(2, scale: 5));
        organizer.OpenRequested += (_, e) => e.File = Task.FromResult<Stream?>(file);
        await organizer.InsertFromFileAsync(4);
        Assert.Equal(6, session.PageCount);
        Assert.Equal([5, 10], Widths(session)[4..]);
        Assert.False(file.CanRead);
        await host.SettleAsync();
        Assert.Equal(6, organizer.Thumbnails.Count);
        Assert.Equal(6, view.State.PageCount);

        EditHistory history = view.Annotations!.History!;
        while (history.Undo())
        {
        }

        await host.SettleAsync();
        Assert.Equal([1, 2, 3], Widths(session));
        Assert.All(session.Document.Pages, page => Assert.Equal(0, page.Rotation));
        Assert.Equal(3, view.State.PageCount);
        Assert.Equal(3, organizer.Thumbnails.Count);
    });

    [Fact]
    public void Thumbnails_show_and_are_named_by_their_page_labels() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(Corpus.Bytes("page-labels.pdf"), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        using Form form = Show(out PdfPageOrganizer organizer, host.View);
        await UntilAsync(host.View, () => organizer.Labels[0] == "i");
        Assert.Equal(["i", "ii", "iii", "1", "2", "IV"], organizer.Labels.Take(6));
        Assert.Equal("Page IV", organizer.Thumbnails[5].AccessibleName);
        Assert.Equal("Rotate page Cover clockwise", organizer.RotateButtons[11].AccessibleName);
        Assert.Equal("Insert a blank page before page ii", organizer.Gaps[1].AccessibleName);

        Assert.Equal(0, organizer.InsertBlank(0));
        await UntilAsync(host.View, () => organizer.Labels.Count == 13 && organizer.Labels[12] == "Cover");
        Assert.Equal("i", organizer.Labels[0]);
    });

    [Fact]
    public void A_drag_near_the_bottom_edge_scrolls_the_grid_and_the_drop_follows() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(Numbered(30), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        using Form form = Show(out PdfPageOrganizer organizer, host.View);
        Assert.True(organizer.ScrollableHeight > 0);
        Rectangle first = organizer.FrameBounds(0);
        var from = new Point(first.Left + (first.Width / 2), first.Top + (first.Height / 2));
        organizer.PressThumbnail(0, from, Keys.None);
        organizer.DragThumbnail(new Point(from.X, from.Y + 20));
        Assert.False(organizer.AutoScrolling); // not near an edge
        System.Drawing.Size viewport = organizer.ThumbnailGrid.ClientSize;
        var bottom = new Point(viewport.Width / 2, viewport.Height - 2); // not scrolled yet: the content's top is the viewport's
        organizer.DragThumbnail(bottom);
        Assert.True(organizer.AutoScrolling);
        int gap = organizer.DropGap;

        Assert.True(organizer.AutoScrollTick());
        Assert.True(organizer.ScrollOffset > 0);
        while (organizer.AutoScrollTick())
        {
        }

        Assert.False(organizer.AutoScrolling); // stopped at the end
        Assert.Equal(organizer.ScrollableHeight, organizer.ScrollOffset);
        Assert.True(organizer.DropGap > gap);
        organizer.ReleaseThumbnail(new Point(bottom.X, bottom.Y + organizer.ScrollOffset));
        Assert.NotEqual(1, Widths(session)[0]);
    });

    [Fact]
    public void A_warning_of_the_organizer_shows_above_the_grid_until_dismissed() => Sta.Run(async () =>
    {
        byte[] bytes;
        using (PdfDocument tagged = PdfDocument.Open(Numbered(3)))
        {
            tagged.CreateStructureTree();
            using var file = new MemoryStream();
            tagged.Save(file);
            bytes = file.ToArray();
        }

        await using DocumentSession session = DocumentSession.Open(bytes, Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        using Form form = Show(out PdfPageOrganizer organizer, host.View);
        Assert.Null(organizer.WarningText);
        organizer.Organizer!.Select(0);
        Assert.True(organizer.RotateSelected(1));
        Assert.Null(organizer.WarningText); // a rotation leaves the structure as it is
        Assert.True(organizer.DeleteSelected());
        Assert.StartsWith("This document is tagged", organizer.WarningText, StringComparison.Ordinal);
    });

    private static Form Show(out PdfPageOrganizer organizer, PdfView view)
    {
        var form = new Form
        {
            ClientSize = new System.Drawing.Size(600, 500),
            StartPosition = FormStartPosition.Manual,
            Location = new Point(420, 0),
            ShowInTaskbar = false,
        };
        organizer = new PdfPageOrganizer { Dock = DockStyle.Fill, Viewer = view };
        form.Controls.Add(organizer);
        form.Show();
        form.PerformLayout();
        return form;
    }

    private static void Click(PdfPageOrganizer organizer, int page, Keys modifiers)
    {
        Rectangle frame = organizer.FrameBounds(page);
        var at = new Point(frame.Left + (frame.Width / 2), frame.Top + (frame.Height / 2));
        organizer.PressThumbnail(page, at, modifiers);
        organizer.ReleaseThumbnail(at);
    }

    // Runs the view's frames (its tiles go first, the thumbnails behind them) until the condition holds.
    private static async Task UntilAsync(PdfView view, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1), "The organizer did not draw its thumbnails.");
            view.RunFrame();
            await Task.Delay(1, TestContext.Current.CancellationToken);
        }
    }

    private static int[] Widths(DocumentSession session) => [.. session.Document.Pages.Select(page => (int)Math.Round(page.MediaBox.Width / 100))];

    /// <summary>A document of <paramref name="count"/> pages, page n being n × 100 (× scale) points wide, so a page's width names it.</summary>
    private static byte[] Numbered(int count, int scale = 1)
    {
        using PdfDocument document = PdfDocument.Create();
        for (int i = 1; i <= count; i++)
        {
            document.Pages.Add(new PdfRectangle(0, 0, i * 100 * scale, 300));
        }

        document.Pages.RemoveAt(0); // the page a new document starts with
        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }
}
