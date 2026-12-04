namespace Broadside.Viewer.WinForms.Tests;

/// <summary>
/// The compare view (#680) over this shell's controllers: the views follow each other's page through the comparison's page pairs, and
/// each draws its side's changes over its tiles in the theme's compare colors.
/// </summary>
public sealed class CompareViewTests
{
    [Fact]
    public void Scrolling_one_view_brings_the_other_to_the_paired_page_and_each_draws_its_changes() => UiThread.Run(async () =>
    {
        using Shell left = await Shell.OpenAsync(Shell.CorpusFile("compare-original.pdf"));
        using Shell right = await Shell.OpenAsync(Shell.CorpusFile("compare-revised.pdf"));
        var original = new ControllerViewer(left);
        var revised = new ControllerViewer(right);
        using DocumentComparison comparison = await DocumentComparison.CreateAsync(left.Controller.Session!, right.Controller.Session!, cancellationToken: TestContext.Current.CancellationToken);
        await comparison.Completion.WaitAsync(TestContext.Current.CancellationToken);
        using var sync = new CompareViewSync(comparison, original, revised);

        // The original's second page pairs with the revision's third: the revision inserted its second.
        original.GoToPage(1);
        await SettleAsync(left, original);
        await SettleAsync(right, revised);
        Assert.Equal(2, right.Controller.State.PageIndex);

        // Back to the first pair: each view draws its side's change over its first page, in the theme's compare colors.
        original.GoToPage(0);
        await SettleAsync(left, original);
        await SettleAsync(right, revised);
        Assert.Equal(0, right.Controller.State.PageIndex);
        left.Controller.SetComparison(comparison, DocumentSide.Original, ViewerTheme.Light);
        right.Controller.SetComparison(comparison, DocumentSide.Revised, ViewerTheme.Light);
        await left.SettleAsync();
        await right.SettleAsync();
        Assert.Contains(left.Frame.Items.ToArray(), item => item.Kind == ViewerFrame.ItemKind.ToolStroke && item.Image is uint color && color == ViewerTheme.Light.CompareReplaced);
        Assert.Contains(right.Frame.Items.ToArray(), item => item.Kind == ViewerFrame.ItemKind.ToolStroke && item.Image is uint color && color == ViewerTheme.Light.CompareInserted);

        left.Controller.SetComparison(null, DocumentSide.Original, ViewerTheme.Light);
        await left.SettleAsync();
        Assert.Equal(0, left.Count(ViewerFrame.ItemKind.ToolStroke));
    });

    [Fact]
    public void The_compare_view_lists_the_changes_steps_through_them_draws_the_overlay_and_stacks_when_narrow() => Sta.Run(async () =>
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        using var form = new Form
        {
            ClientSize = new System.Drawing.Size(1000, 600),
            StartPosition = FormStartPosition.Manual,
            Location = new System.Drawing.Point(0, 0),
            ShowInTaskbar = false,
        };
        var compare = new PdfCompareView { Dock = DockStyle.Fill, Options = Shell.Options() };
        form.Controls.Add(compare);
        form.Show();
        Assert.False(compare.IsStacked);

        await compare.CompareFilesAsync(Shell.CorpusFile("compare-original.pdf"), Shell.CorpusFile("compare-revised.pdf"), token);
        DocumentComparison comparison = compare.Comparison!;
        await comparison.Completion.WaitAsync(token);
        await UntilAsync(compare, () => comparison.Changes.Count > 0 && compare.ChangeItems.Count == comparison.Changes.Count);
        Assert.All(compare.ChangeItems, item => Assert.Equal("compare-change", item.Name));
        Assert.Equal(comparison.Describe(comparison.Changes[0]), compare.ChangeItems[0].AccessibleName);
        Assert.False(string.IsNullOrEmpty(compare.StatusText));

        // Stepping makes a change current; the overlay draws its pair in one image.
        CompareChange? first = compare.NextChange();
        Assert.NotNull(first);
        Assert.Same(first, compare.CurrentChange);
        compare.Mode = CompareMode.Overlay;
        await UntilAsync(compare, () => compare.OverlayImage is not null);
        Assert.True(compare.OverlayImage!.Width > 0);
        compare.Mode = CompareMode.SideBySide;

        // Under the narrow width the views are stacked.
        form.ClientSize = new System.Drawing.Size(500, 600);
        Assert.True(compare.IsStacked);
    });

    // Runs both views' frames until the condition holds.
    private static async Task UntilAsync(PdfCompareView compare, Func<bool> condition)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromMinutes(1), "The compare view did not get there.");
            compare.OriginalView.RunFrame();
            compare.RevisedView.RunFrame();
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
    }

    private static async Task SettleAsync(Shell shell, ControllerViewer viewer)
    {
        await shell.SettleAsync();
        viewer.Raise();
    }

    /// <summary>What the shell's <c>PdfView</c> does for <see cref="IDocumentViewer"/> page and zoom, over the controller the test hosts.</summary>
    private sealed class ControllerViewer(Shell shell) : IDocumentViewer
    {
        public event EventHandler? ViewChanged;

        public event EventHandler? ViewportChanged
        {
            add => shell.Controller.ViewportChanged += value;
            remove => shell.Controller.ViewportChanged -= value;
        }

        public bool TryGetPagePoint(double x, double y, out PagePoint point) => shell.Controller.TryGetPagePoint(x, y, out point);

        public bool TryGetPageTransform(int pageIndex, out Broadside.Graphics.Matrix transform) => shell.Controller.TryGetPageTransform(pageIndex, out transform);

        public DocumentSession? Session => shell.Controller.Session;

        public int PageIndex => shell.Controller.State.PageIndex;

        public int PageCount => shell.Controller.State.PageCount;

        public double Zoom => shell.Controller.State.Zoom;

        public TextSelection? Selection => null;

        public DocumentSearch? Search => null;

        public AnnotationLayer? Annotations => null;

        public PageLabelTable? PageLabels => null;

        public PageLayoutOptions? LayoutOptions => null;

        public Broadside.Rendering.ColorFilter? ColorFilter { get; set; }

        public void Raise() => ViewChanged?.Invoke(this, EventArgs.Empty);

        public void GoToPage(int pageIndex) => shell.Controller.GoToPage(pageIndex);

        public void NextPage() => GoToPage(PageIndex + 1);

        public void PreviousPage() => GoToPage(PageIndex - 1);

        public void GoTo(ViewTarget target) => shell.Controller.GoTo(target);

        public void ZoomTo(ZoomMode mode) => shell.Controller.ZoomTo(mode);

        public void ZoomBy(double factor) => shell.Controller.ZoomBy(factor);

        public void SetLayout(PageLayoutOptions options) => shell.Controller.SetLayoutOptions(options);

        public void Reveal(int pageIndex, PdfRectangle area) => shell.Controller.Reveal(pageIndex, area);
    }
}
