using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;
using TileBitmap = Broadside.Rendering.Bitmap;

namespace Broadside.Viewer.WinForms;

/// <summary>
/// A compare view (issue #680): two <see cref="PdfView"/>s showing an original and its revision side by side (stacked on a narrow
/// control), scrolled and zoomed together through the comparison's page pairs, with the changed text highlighted on both sides, a
/// list of the changes to step through, and an overlay mode that draws both pages of a pair in one image, the original red and the
/// revision cyan, with an opacity slider.
/// </summary>
/// <remarks>
/// Not a spec feature; the comparison is <see cref="DocumentComparison"/>'s. Call <see cref="CompareAsync"/> with two open sessions
/// (the view does not close them) or <see cref="CompareFilesAsync"/> with two paths (the view opens, owns and closes them, each with
/// half its usual concurrency, since two documents are open). Disposing the control releases everything. Every text comes from
/// <see cref="ViewerStrings"/> (keys <c>compare.*</c>) and every color from the views' <see cref="ViewerTheme"/>.
/// </remarks>
[ToolboxItem(true)]
public sealed class PdfCompareView : UserControl
{
    /// <summary>The width under which the two views are stacked instead of side by side, in device-independent pixels.</summary>
    public const double NarrowWidth = 640;

    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly TableLayoutPanel _views = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _originalCell = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Panel _revisedCell = new() { Dock = DockStyle.Fill, Margin = Padding.Empty };
    private readonly Label _originalPlaceholder;
    private readonly Label _revisedPlaceholder;
    private readonly PictureBox _overlayImage = new() { SizeMode = PictureBoxSizeMode.AutoSize, Name = "compare-overlay-image" };
    private readonly Panel _overlay = new() { Dock = DockStyle.Fill, AutoScroll = true, Visible = false, Margin = Padding.Empty };
    private readonly FlowLayoutPanel _changes = new() { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true };
    private readonly Label _status = new() { AutoSize = true, Name = "compare-status", Anchor = AnchorStyles.Left, UseMnemonic = false };
    private readonly TrackBar _opacity = new() { Minimum = 0, Maximum = 100, SmallChange = 5, LargeChange = 10, Value = 100, Width = 120, TickStyle = TickStyle.None, AutoSize = false, Height = 24, Name = "compare-opacity" };
    private readonly Button _sideBySide;
    private readonly Button _overlayButton;
    private readonly Button _previous;
    private readonly Button _next;
    private readonly Label _opacityLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly Label _changesHeading = new() { AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(4) };
    private readonly ToolTip _tips = new();
    private Font? _bold;
    private DocumentSession? _ownedOriginal;
    private DocumentSession? _ownedRevised;
    private CompareOverlay? _overlayRenderer;
    private CancellationTokenSource? _overlayRender;
    private int _listedChanges = -1;
    private bool _stacked;
    private bool _refreshPosted;
    private bool _disposed;
    private CompareMode _mode;
    private ViewerOptions? _options;

    /// <summary>Creates an empty compare view; call <see cref="CompareAsync"/>.</summary>
    public PdfCompareView()
    {
        OriginalView.Dock = DockStyle.Fill;
        OriginalView.Name = "compare-original";
        RevisedView.Dock = DockStyle.Fill;
        RevisedView.Name = "compare-revised";
        _originalPlaceholder = Placeholder("compare-original-placeholder");
        _revisedPlaceholder = Placeholder("compare-revised-placeholder");
        // Docked in reverse order: the placeholder takes the top, the view the rest.
        _originalCell.Controls.Add(OriginalView);
        _originalCell.Controls.Add(_originalPlaceholder);
        _revisedCell.Controls.Add(RevisedView);
        _revisedCell.Controls.Add(_revisedPlaceholder);
        _overlay.Controls.Add(_overlayImage);

        _sideBySide = ToolButton("compare-side-by-side", () => Mode = CompareMode.SideBySide);
        _overlayButton = ToolButton("compare-overlay", () => Mode = CompareMode.Overlay);
        _previous = ToolButton("compare-previous", () => PreviousChange());
        _next = ToolButton("compare-next", () => NextChange());
        _opacity.ValueChanged += (_, _) => OverlayOpacity = _opacity.Value / 100.0;
        var toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Padding = new Padding(4) };
        foreach (Control item in new Control[] { _sideBySide, _overlayButton, _previous, _next, _status, _opacityLabel, _opacity })
        {
            item.Margin = new Padding(0, 0, 6, 0);
            toolbar.Controls.Add(item);
        }

        var list = new Panel { Dock = DockStyle.Right, Width = 260 };
        list.Controls.Add(_changes);
        list.Controls.Add(_changesHeading);
        _changes.SizeChanged += (_, _) => StretchChanges();

        Controls.Add(_views);
        Controls.Add(list);
        Controls.Add(toolbar);
        OriginalView.StateChanged += (_, _) => UpdatePlaceholders();
        RevisedView.StateChanged += (_, _) => UpdatePlaceholders();
        LayoutViews(stacked: false);
        ApplyText();
    }

    /// <summary>Raised on the UI thread when the comparison starts, as changes arrive, and when the current change or the mode changes.</summary>
    [Category("Behavior")]
    public event EventHandler? ComparisonChanged;

    /// <summary>Gets the view showing the original.</summary>
    [Browsable(false)]
    public PdfView OriginalView { get; } = new();

    /// <summary>Gets the view showing the revision.</summary>
    [Browsable(false)]
    public PdfView RevisedView { get; } = new();

    /// <summary>Gets the comparison shown, or <see langword="null"/> before <see cref="CompareAsync"/>.</summary>
    [Browsable(false)]
    public DocumentComparison? Comparison { get; private set; }

    /// <summary>Gets what keeps the two views on paired pages at the same zoom, or <see langword="null"/> before a comparison.</summary>
    [Browsable(false)]
    public CompareViewSync? Sync { get; private set; }

    /// <summary>Gets the change last stepped to or picked from the list, or <see langword="null"/>.</summary>
    [Browsable(false)]
    public CompareChange? CurrentChange { get; private set; }

    /// <summary>Gets or sets the options sessions opened from paths use, and the views' text, culture and theme.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public ViewerOptions? Options
    {
        get => _options;
        set
        {
            _options = value;
            OriginalView.Options = value;
            RevisedView.Options = value;
            ApplyText();
        }
    }

    /// <summary>Gets or sets what the next comparison compares; <see langword="null"/> for the defaults.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public CompareOptions? CompareOptions { get; set; }

    /// <summary>Gets or sets how the documents are shown. Default <see cref="CompareMode.SideBySide"/>.</summary>
    [Category("Appearance")]
    [DefaultValue(CompareMode.SideBySide)]
    public CompareMode Mode
    {
        get => _mode;
        set
        {
            if (_mode == value)
            {
                return;
            }

            _mode = value;
            ShowMode();
            if (value == CompareMode.Overlay)
            {
                _ = RenderOverlayAsync();
            }

            ComparisonChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Gets or sets how strongly the revision shows in overlay mode, from 0 to 1. Default 1.</summary>
    [Category("Appearance")]
    [DefaultValue(typeof(double), "1")] // not a double literal: the API docs extractor cannot serialize one
    public double OverlayOpacity
    {
        get => _overlayRenderer?.Opacity ?? _opacity.Value / 100.0;
        set
        {
            double opacity = Math.Clamp(value, 0, 1);
            int position = (int)Math.Round(opacity * 100);
            if (_opacity.Value != position)
            {
                _opacity.Value = position;
            }

            if (_overlayRenderer is { } renderer && renderer.Opacity != opacity)
            {
                renderer.Opacity = opacity;
                _ = RenderOverlayAsync();
            }
        }
    }

    /// <summary>Gets the image overlay mode drew last, or <see langword="null"/>.</summary>
    [Browsable(false)]
    public System.Drawing.Image? OverlayImage => _overlayImage.Image;

    /// <summary>Compares two open documents and shows them; the view leaves the sessions open.</summary>
    /// <param name="original">The original.</param>
    /// <param name="revised">The revision.</param>
    /// <param name="cancellationToken">Stops the comparison.</param>
    /// <returns>A task that completes once the pages are aligned (the changes keep arriving).</returns>
    public async Task CompareAsync(DocumentSession original, DocumentSession revised, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(original);
        ArgumentNullException.ThrowIfNull(revised);
        Reset();
        OriginalView.Session = original;
        RevisedView.Session = revised;
        DocumentComparison comparison = await DocumentComparison.CreateAsync(original, revised, CompareOptions, cancellationToken).ConfigureAwait(true);
        Comparison = comparison;
        _overlayRenderer = new CompareOverlay(comparison) { Opacity = _opacity.Value / 100.0 };
        OriginalView.Controller.SetComparison(comparison, DocumentSide.Original, ViewTheme);
        RevisedView.Controller.SetComparison(comparison, DocumentSide.Revised, ViewTheme);
        Sync = new CompareViewSync(comparison, OriginalView, RevisedView);
        comparison.Changed += OnComparisonChanged;
        RefreshComparison();
        if (_mode == CompareMode.Overlay)
        {
            await RenderOverlayAsync().ConfigureAwait(true);
        }
    }

    /// <summary>Opens two documents, compares them and shows them; the view closes them when it compares again or is disposed.</summary>
    /// <param name="originalPath">The original's file.</param>
    /// <param name="revisedPath">The revision's file.</param>
    /// <param name="cancellationToken">Stops the opening and the comparison.</param>
    /// <returns>A task that completes once the pages are aligned.</returns>
    public async Task CompareFilesAsync(string originalPath, string revisedPath, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(originalPath);
        ArgumentNullException.ThrowIfNull(revisedPath);
        ViewerOptions options = Options ?? new ViewerOptions();
        int concurrency = options.MaxConcurrency;
        options.WithMaxConcurrency(Math.Max(1, concurrency / 2)); // two documents open at once: half the tile budget each
        DocumentSession original, revised;
        try
        {
            original = await DocumentSession.OpenAsync(originalPath, options, cancellationToken).ConfigureAwait(true);
            try
            {
                revised = await DocumentSession.OpenAsync(revisedPath, options, cancellationToken).ConfigureAwait(true);
            }
            catch
            {
                await original.DisposeAsync().ConfigureAwait(true);
                throw;
            }
        }
        finally
        {
            options.WithMaxConcurrency(concurrency);
        }

        await CompareAsync(original, revised, cancellationToken).ConfigureAwait(true);
        _ownedOriginal = original;
        _ownedRevised = revised;
    }

    /// <summary>Steps to the next change and shows it in both views.</summary>
    /// <returns>The change, or <see langword="null"/> when there is none after the current one.</returns>
    public CompareChange? NextChange() => GoTo(Comparison?.Next(CurrentChange));

    /// <summary>Steps to the previous change and shows it in both views.</summary>
    /// <returns>The change, or <see langword="null"/> when there is none before the current one.</returns>
    public CompareChange? PreviousChange() => GoTo(Comparison?.Previous(CurrentChange));

    /// <summary>Shows a change in both views and makes it current.</summary>
    /// <param name="change">The change; <see langword="null"/> does nothing.</param>
    /// <returns><paramref name="change"/>.</returns>
    public CompareChange? GoTo(CompareChange? change)
    {
        if (change is null || Sync is null)
        {
            return null;
        }

        CurrentChange = change;
        Sync.Reveal(change);
        UpdatePlaceholders();
        RebuildList(force: true);
        if (_mode == CompareMode.Overlay)
        {
            _ = RenderOverlayAsync();
        }

        ComparisonChanged?.Invoke(this, EventArgs.Empty);
        return change;
    }

    /// <summary>Gets the change list's buttons (tests).</summary>
    internal IReadOnlyList<Control> ChangeItems => [.. _changes.Controls.Cast<Control>()];

    /// <summary>Gets the status text (tests).</summary>
    internal string StatusText => _status.Text;

    /// <summary>Gets whether the views are stacked (tests).</summary>
    internal bool IsStacked => _stacked;

    /// <inheritdoc/>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        bool stacked = Width < NarrowWidth * (DeviceDpi > 0 ? DeviceDpi / 96.0 : 1);
        if (stacked != _stacked)
        {
            LayoutViews(stacked);
        }
    }

    /// <summary>Stops the comparison, closes the sessions the view opened and disposes both views.</summary>
    /// <param name="disposing">Whether managed resources are released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && !_disposed)
        {
            _disposed = true;
            Reset();
            _overlayRender?.Dispose();
            _tips.Dispose();
            _bold?.Dispose();
        }

        base.Dispose(disposing); // disposes both views with the other children
    }

    private ViewerTheme ViewTheme => ViewerTheme.Resolve(Options?.Theme, OriginalView.ColorFilter == Broadside.Rendering.ColorFilter.DarkMode);

    private static Button ToolButton(string automationId, Action click)
    {
        var button = new Button { Name = automationId, AutoSize = true, UseMnemonic = false };
        button.Click += (_, _) => click();
        return button;
    }

    private static Label Placeholder(string automationId) => new()
    {
        Name = automationId,
        Visible = false,
        Dock = DockStyle.Top,
        AutoSize = false,
        Height = 32,
        TextAlign = ContentAlignment.MiddleCenter,
        UseMnemonic = false,
    };

    private void Reset()
    {
        _overlayRender?.Cancel();
        if (Comparison is { } old)
        {
            old.Changed -= OnComparisonChanged;
            old.Dispose();
        }

        Sync?.Dispose();
        Sync = null;
        Comparison = null;
        CurrentChange = null;
        _overlayRenderer = null;
        _listedChanges = -1;
        OriginalView.Controller.SetComparison(null, DocumentSide.Original, ViewTheme);
        RevisedView.Controller.SetComparison(null, DocumentSide.Revised, ViewTheme);
        _ownedOriginal?.Dispose();
        _ownedRevised?.Dispose();
        _ownedOriginal = null;
        _ownedRevised = null;
    }

    private void ShowMode()
    {
        bool overlay = _mode == CompareMode.Overlay;
        _originalCell.Visible = !overlay;
        _revisedCell.Visible = !overlay;
        _overlay.Visible = overlay;
        _opacity.Visible = overlay;
        _opacityLabel.Visible = overlay;
    }

    private void LayoutViews(bool stacked)
    {
        _stacked = stacked;
        _views.SuspendLayout();
        _views.Controls.Clear();
        _views.ColumnStyles.Clear();
        _views.RowStyles.Clear();
        _views.ColumnCount = stacked ? 1 : 2;
        _views.RowCount = stacked ? 2 : 1;
        for (int i = 0; i < 2; i++)
        {
            if (stacked)
            {
                _views.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            }
            else
            {
                _views.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            }
        }

        if (stacked)
        {
            _views.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        }
        else
        {
            _views.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        }

        _views.Controls.Add(_originalCell, 0, 0);
        _views.Controls.Add(_revisedCell, stacked ? 0 : 1, stacked ? 1 : 0);
        _views.Controls.Add(_overlay, 0, 0);
        _views.SetColumnSpan(_overlay, stacked ? 1 : 2);
        _views.SetRowSpan(_overlay, stacked ? 2 : 1);
        _views.ResumeLayout(true);
    }

    private void OnComparisonChanged(object? sender, EventArgs e)
    {
        // Raised on a worker: repaint the highlights now (any thread), and refresh the list once on the UI thread.
        OriginalView.Controller.RepaintOverlays();
        RevisedView.Controller.RepaintOverlays();
        if (!_refreshPosted)
        {
            _refreshPosted = true;
            Post(() =>
            {
                _refreshPosted = false;
                RefreshComparison();
            });
        }
    }

    private void Post(Action action)
    {
        if (_ui is null || SynchronizationContext.Current == _ui)
        {
            action();
        }
        else
        {
            _ui.Post(static state => ((Action)state!)(), action);
        }
    }

    private void RefreshComparison()
    {
        if (_disposed || Comparison is not { } comparison)
        {
            return;
        }

        int count = comparison.Changes.Count;
        _status.Text = comparison.IsComplete ? LocalText("compare.status.done", count) : LocalText("compare.status.comparing", count);
        RebuildList(force: false);
        UpdatePlaceholders();
        ComparisonChanged?.Invoke(this, EventArgs.Empty);
    }

    private void RebuildList(bool force)
    {
        if (Comparison is not { } comparison)
        {
            return;
        }

        IReadOnlyList<CompareChange> changes = comparison.Changes;
        if (!force && changes.Count == _listedChanges)
        {
            return;
        }

        _listedChanges = changes.Count;
        _changes.SuspendLayout();
        foreach (Control old in _changes.Controls.Cast<Control>().ToArray())
        {
            _changes.Controls.Remove(old);
            old.Dispose();
        }

        if (changes.Count == 0)
        {
            ViewerTheme emptyTheme = ViewTheme;
            _changes.Controls.Add(new Label
            {
                Text = LocalText("compare.changes.empty"),
                Name = "compare-changes-empty",
                AutoSize = true,
                MaximumSize = new Size(Math.Max(1, _changes.ClientSize.Width - 8), 0),
                ForeColor = Blend(emptyTheme.ChromeText, emptyTheme.Chrome, 0.7),
                UseMnemonic = false,
            });
            _changes.ResumeLayout(true);
            return;
        }

        ViewerTheme theme = ViewTheme;
        _bold ??= new Font(Font, FontStyle.Bold);
        foreach (CompareChange change in changes)
        {
            CompareChange item = change;
            string label = comparison.Describe(change);
            Color mark = ThemeColors.ToColor(ViewerTheme.WithAlpha(theme.GetCompareColor(change.Kind), 0xFF));
            var button = new Button
            {
                Text = label,
                Name = "compare-change",
                AccessibleName = label,
                AutoEllipsis = true,
                UseMnemonic = false,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(6, 0, 0, 0),
                Margin = new Padding(0, 0, 0, 2),
                Height = 28,
                Font = ReferenceEquals(change, CurrentChange) ? _bold : Font,
            };
            button.Paint += (_, e) =>
            {
                // The change's kind as a bar along the leading edge, in the theme's compare color.
                using var brush = new SolidBrush(mark);
                e.Graphics.FillRectangle(brush, RightToLeft == RightToLeft.Yes ? button.Width - 4 : 0, 0, 4, button.Height);
            };
            button.Click += (_, _) => GoTo(item);
            _tips.SetToolTip(button, label);
            _changes.Controls.Add(button);
        }

        StretchChanges();
        _changes.ResumeLayout(true);
    }

    // The change buttons fill the list's width.
    private void StretchChanges()
    {
        int width = Math.Max(1, _changes.ClientSize.Width - _changes.Padding.Horizontal - SystemInformation.VerticalScrollBarWidth);
        foreach (Control control in _changes.Controls)
        {
            if (control is Button)
            {
                control.Width = width;
            }
        }
    }

    private void UpdatePlaceholders()
    {
        _originalPlaceholder.Visible = Unpaired(DocumentSide.Revised, RevisedView);
        _revisedPlaceholder.Visible = Unpaired(DocumentSide.Original, OriginalView);

        // A page the other side does not have: the other view shows the nearest pair before it, under a placeholder.
        bool Unpaired(DocumentSide side, IDocumentViewer view)
        {
            if (Comparison is not { } comparison || view.PageCount == 0)
            {
                return false;
            }

            int pair = comparison.GetPairIndex(side, view.PageIndex);
            return pair >= 0 && pair < comparison.Pages.Count
                && (side == DocumentSide.Original ? comparison.Pages[pair].RevisedPage : comparison.Pages[pair].OriginalPage) is null;
        }
    }

    private async Task RenderOverlayAsync()
    {
        if (_overlayRenderer is not { } renderer || Comparison is not { } comparison || comparison.Pages.Count == 0)
        {
            return;
        }

        if (_overlayRender is { } previous)
        {
            await previous.CancelAsync().ConfigureAwait(true);
        }

        var render = new CancellationTokenSource();
        _overlayRender = render;
        int pair = CurrentChange is { } change
            ? comparison.GetPairIndex(change.RevisedPage is not null ? DocumentSide.Revised : DocumentSide.Original, change.RevisedPage ?? change.OriginalPage ?? 0)
            : comparison.GetPairIndex(DocumentSide.Original, ((IDocumentViewer)OriginalView).PageIndex);
        pair = Math.Max(0, pair);
        PagePair pages = comparison.Pages[pair];
        DocumentSession session = pages.OriginalPage is null ? comparison.Revised : comparison.Original;
        try
        {
            PageMetrics metrics = await session.GetPageMetricsAsync(pages.OriginalPage ?? pages.RevisedPage ?? 0, render.Token).ConfigureAwait(true);
            double ratio = DeviceDpi > 0 ? DeviceDpi / 96.0 : 1;
            double width = Math.Max(_views.ClientSize.Width / ratio, 200);
            double scale = Math.Clamp((width - 16) / Math.Max(metrics.Width, 1), 0.1, 4) * ratio;
            var surface = new ImageSurface();
            await renderer.RenderPageAsync(pair, scale, surface, render.Token).ConfigureAwait(true);
            if (!render.IsCancellationRequested && surface.Image is { } image)
            {
                _overlayImage.Tag = image; // keeps the bitmap's memory pressure reported while it is shown
                _overlayImage.Image = image.Image;
                ComparisonChanged?.Invoke(this, EventArgs.Empty);
            }
        }
        catch (OperationCanceledException) when (render.IsCancellationRequested)
        {
            // A newer render replaced this one.
        }
    }

    private void ApplyText()
    {
        SetLabel(_sideBySide, "compare.sideBySide");
        SetLabel(_overlayButton, "compare.overlay");
        SetLabel(_previous, "compare.previous");
        SetLabel(_next, "compare.next");
        _opacityLabel.Text = LocalText("compare.opacity");
        _opacity.AccessibleName = LocalText("compare.opacity");
        _changesHeading.Text = LocalText("compare.changes");
        _originalPlaceholder.Text = LocalText("compare.noPage");
        _revisedPlaceholder.Text = LocalText("compare.noPage");
        OriginalView.AccessibleName = LocalText("compare.original");
        RevisedView.AccessibleName = LocalText("compare.revised");
        ViewerTheme theme = ViewTheme;
        foreach (Label placeholder in new[] { _originalPlaceholder, _revisedPlaceholder })
        {
            placeholder.ForeColor = ThemeColors.ToColor(ViewerTheme.WithAlpha(theme.ChromeText, 0xFF));
            placeholder.BackColor = ThemeColors.ToColor(ViewerTheme.WithAlpha(theme.Chrome, 0xFF));
        }

        ShowMode();
        bool rightToLeft = ViewerStrings.IsRightToLeft(((IDocumentViewer)OriginalView).Culture);
        RightToLeft = rightToLeft ? RightToLeft.Yes : RightToLeft.No;
        OriginalView.RightToLeft = RightToLeft.No; // pages are never mirrored
        RevisedView.RightToLeft = RightToLeft.No;
        RebuildList(force: true);
    }

    private string LocalText(string key, params ReadOnlySpan<object?> arguments) => ((IDocumentViewer)OriginalView).GetText(key, arguments);

    private void SetLabel(Button button, string key)
    {
        button.Text = LocalText(key);
        button.AccessibleName = LocalText(key);
    }

    // A color over a background at an opacity, as an opaque color.
    private static Color Blend(uint color, uint background, double opacity)
    {
        Color top = ThemeColors.ToColor(color);
        Color under = ThemeColors.ToColor(background);
        return Color.FromArgb(
            (int)Math.Round((top.R * opacity) + (under.R * (1 - opacity))),
            (int)Math.Round((top.G * opacity) + (under.G * (1 - opacity))),
            (int)Math.Round((top.B * opacity) + (under.B * (1 - opacity))));
    }

    /// <summary>Takes an overlay render into a GDI+ bitmap.</summary>
    private sealed class ImageSurface : IRenderSurface
    {
        public TileImage? Image { get; private set; }

        public void Present(Tile tile, TileBitmap pixels) => Image = (TileImage)FrameRenderer.CreateImage(pixels);
    }
}
