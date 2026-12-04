namespace Broadside.Viewer.WinForms.Tests;

/// <summary>
/// The Windows Forms view's reading mode (issue #693) on an STA thread: the switch reads the page in view into rows of native labels,
/// headings say their level to accessibility clients, list items are indented by their depth, the text follows the reflow text scale,
/// links raise their actions, and switching back keeps the page.
/// </summary>
public sealed class ReflowViewTests
{
    [Fact]
    public void The_reading_mode_shows_the_page_as_labels_with_heading_levels_and_list_depths() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(Shell.CorpusFile("layout-headings-lists.pdf"), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        PdfView view = host.View;
        using var toolbar = new ViewerToolbar(view, new ViewerToolbarOptions().WithItems([.. ViewerCommandIds.Reading]));
        var reading = (ViewerToggleCommand)toolbar.Find(ViewerCommandIds.ReadingMode)!;

        reading.IsChecked = true;
        await WaitForAsync(() => view.ReflowItems.Any(item => item.Block is not null));
        Assert.Equal(ViewMode.Reflow, view.ViewMode);
        Assert.True(view.ReflowHost.Visible);
        Assert.Equal(view.ReflowItems.Count, view.ReflowHost.Controls.Count); // one native row per row of the flow

        ReflowItem title = view.ReflowItems.First(item => item.Block is { Kind: ReflowBlockKind.Heading });
        using var heading = (LinkLabel)view.BuildReflowRow(title);
        Assert.Equal("Headings and Lists", heading.Text);
        Assert.Equal("heading level 1", heading.AccessibleDescription);
        Assert.True(heading.Font.Bold);
        float size = heading.Font.SizeInPoints;

        ReflowItem nested = view.ReflowItems.First(item => item.Block is { Kind: ReflowBlockKind.ListItem, Level: 3 });
        using var item = (LinkLabel)view.BuildReflowRow(nested);
        Assert.Equal("i. a roman item at the third level", item.Text);
        Assert.Equal((int)Math.Round((16 + 40) * view.DeviceDpi / 96.0), item.Margin.Left);
        Assert.Empty(item.Links);

        // The zoom commands scale the text in the reading mode.
        view.ZoomBy(2);
        Assert.Equal(2, view.ReflowTextScale);
        using var larger = (LinkLabel)view.BuildReflowRow(title);
        Assert.Equal(size * 2, larger.Font.SizeInPoints, 1);

        reading.IsChecked = false;
        await host.SettleAsync();
        Assert.Equal(ViewMode.Pages, view.ViewMode);
        Assert.False(view.ReflowHost.Visible);
        Assert.Equal(0, view.State.PageIndex);
    });

    [Fact]
    public void A_click_on_a_reading_mode_link_raises_ActionRequested_with_its_address() => Sta.Run(async () =>
    {
        await using DocumentSession session = DocumentSession.Open(Shell.CorpusFile("layout-tagged.pdf"), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        PdfView view = host.View;
        var raised = new List<ViewerActionEventArgs>();
        view.ActionRequested += (_, e) => raised.Add(e);

        view.ViewMode = ViewMode.Reflow;
        await WaitForAsync(() => view.ReflowItems.Any(item => item.Block is not null));

        ReflowItem row = view.ReflowItems.First(item => item.Block?.Spans.Any(span => span.Link is not null) == true);
        using var text = (LinkLabel)view.BuildReflowRow(row);
        LinkLabel.Link link = Assert.Single(text.Links.Cast<LinkLabel.Link>());
        Assert.Equal("report", text.Text.Substring(link.Start, link.Length));
        Assert.Equal("Open https://example.com/report", link.Description);

        view.FollowReflowLink(link);

        ViewerActionEventArgs action = Assert.Single(raised);
        Assert.Equal(new Uri("https://example.com/report"), action.Uri);
        Assert.Equal(PdfActionKind.Uri, action.Kind);
    });

    private static async Task WaitForAsync(Func<bool> condition)
    {
        for (int i = 0; i < 3000 && !condition(); i++)
        {
            await Sta.YieldAsync();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(condition(), "the reading mode did not read the page");
    }
}
