using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using Broadside.Rendering;
using TileBitmap = Broadside.Rendering.Bitmap;

namespace Broadside.Viewer.WinForms;

/// <summary>
/// A page organizer for a <see cref="PdfView"/>'s document: a grid of page thumbnails where pages are selected, reordered by drag and
/// drop or the keyboard, rotated, deleted and inserted, over the viewer core's <see cref="PageOrganizer"/>. Every change is one step of
/// the view's edit history, so Ctrl+Z on the view undoes it, and the view lays its pages out again after each one.
/// </summary>
/// <remarks>
/// <para>
/// ISO 32000-2 §7.7.3 (the page tree), Table 31 (<c>Rotate</c>), §14.11.2 (the thumbnails show each page's displayed region). Issue #654.
/// </para>
/// <para>
/// A click selects a page, Ctrl with a click adds or removes one, Shift with a click selects a range. The arrow keys, Home and End move
/// the selection (with Shift they extend it), Ctrl with an arrow key moves the selected pages, Delete and Backspace delete them
/// (<see cref="PageOrganizer.HandleKey"/>). Dragging a thumbnail moves the selected pages to the gap under the pointer. Hovering a
/// thumbnail shows its rotate button; the "+" between thumbnails inserts a blank page there. "Insert from file" raises
/// <see cref="OpenRequested"/> for the app to supply the file. Dragging near the top or bottom edge scrolls the grid. Each thumbnail
/// shows its page label (ISO 32000-2 §12.4.2). A change the organizer warns of (<see cref="PageOrganizer.Warning"/>: it invalidates
/// the document's signatures, or deletes pages of a tagged document) shows its message above the grid until it is dismissed.
/// </para>
/// <para>
/// The thumbnails come from <see cref="PageThumbnails"/> (each page replayed from the session's shared display-list cache, after the
/// view's own tiles), are drawn only while the control has a window, and are drawn again for the pages a change touched; a page that
/// only moved keeps its thumbnail.
/// </para>
/// </remarks>
[ToolboxItem(true)]
public sealed class PdfPageOrganizer : UserControl
{
    private const int ThumbnailPixels = 160;
    private const int ThumbnailWidth = 120;
    private const int ThumbnailHeight = 150;
    private const int GapWidth = 18;
    private const int DragThreshold = 4;

    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly FlowLayoutPanel _grid = new() { Dock = DockStyle.Fill, AutoScroll = true, WrapContents = true, FlowDirection = FlowDirection.LeftToRight };
    private readonly ToolStrip _commands = new() { GripStyle = ToolStripGripStyle.Hidden, Dock = DockStyle.Top, Name = "organizer-commands" };
    private readonly TableLayoutPanel _warning = new() { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Visible = false, Padding = new Padding(6, 4, 6, 4) };
    private readonly Label _warningText = new() { AutoSize = true, Anchor = AnchorStyles.Left, UseMnemonic = false, Name = "organizer-warning" };
    private readonly Button _dismiss;
    private readonly System.Windows.Forms.Timer _autoScroll = new() { Interval = 30 };
    private readonly ToolStripButton _rotateLeft;
    private readonly ToolStripButton _rotateRight;
    private readonly ToolStripButton _delete;
    private readonly ToolStripButton _insertBlank;
    private readonly ToolStripButton _insertFile;
    private readonly ToolTip _tips = new();
    private readonly List<Thumbnail> _thumbnails = [];
    private readonly List<Button> _gaps = [];
    private PdfView? _viewer;
    private ColorFilter? _filter;
    private CancellationTokenSource? _work;
    private int _generation;
    private Press? _press;
    private int _dropGap = -1;
    private Point _dragPoint; // the pointer during a drag, in the grid's viewport

    /// <summary>Initializes a new instance of the <see cref="PdfPageOrganizer"/> class; set <see cref="Viewer"/> to the view whose document it organizes.</summary>
    public PdfPageOrganizer()
    {
        SetStyle(ControlStyles.Selectable, true);
        TabStop = true;
        _rotateLeft = CommandButton("organizer.rotate-left", () => RotateSelected(-1));
        _rotateRight = CommandButton("organizer.rotate-right", () => RotateSelected(1));
        _delete = CommandButton("organizer.delete", () => DeleteSelected());
        _insertBlank = CommandButton("organizer.insert-blank", () => InsertBlank(InsertionPoint()));
        _insertFile = CommandButton("organizer.insert-file", () => _ = InsertFromFileAsync(InsertionPoint()));
        _commands.Items.AddRange([_rotateLeft, _rotateRight, _delete, _insertBlank, _insertFile]);
        _dismiss = new Button { Name = "organizer.dismiss-warning", AutoSize = true, TabStop = false, Anchor = AnchorStyles.Right };
        _dismiss.Click += (_, _) => ShowWarning(null);
        _warning.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        _warning.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _warning.Controls.Add(_warningText, 0, 0);
        _warning.Controls.Add(_dismiss, 1, 0);
        _autoScroll.Tick += (_, _) => AutoScrollTick();

        // Docked in reverse order: the commands on top, the warning under them, the grid in the rest.
        Controls.Add(_grid);
        Controls.Add(_warning);
        Controls.Add(_commands);
        Localize();
        UpdateCommands();
    }

    /// <summary>Raised by <see cref="InsertFromFileAsync"/> for the app to supply the file to insert: set <see cref="PageOpenRequestedEventArgs.File"/>.</summary>
    [Category("Action")]
    public event EventHandler<PageOpenRequestedEventArgs>? OpenRequested;

    /// <summary>Gets or sets the view whose document the organizer shows and edits.</summary>
    [Browsable(false)]
    [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
    public PdfView? Viewer
    {
        get => _viewer;
        set
        {
            if (!ReferenceEquals(_viewer, value))
            {
                PdfView? old = _viewer;
                _viewer = value;
                Attach(old, value);
            }
        }
    }

    /// <summary>Gets the page organizer of the view's open document, or <see langword="null"/> while no document is open.</summary>
    [Browsable(false)]
    public PageOrganizer? Organizer { get; private set; }

    internal IReadOnlyList<Control> Thumbnails => [.. _thumbnails.Select(thumbnail => thumbnail.Frame)];

    internal IReadOnlyList<Button> Gaps => _gaps;

    internal IReadOnlyList<Button> RotateButtons => [.. _thumbnails.Select(thumbnail => thumbnail.Rotate)];

    internal int RenderedCount => _thumbnails.Count(thumbnail => thumbnail.Image.Image is not null && !thumbnail.Stale);

    internal int DropGap => _dropGap;

    internal IReadOnlyList<string> Labels => [.. _thumbnails.Select(thumbnail => thumbnail.Label)];

    /// <summary>Gets the warning shown above the grid, or <see langword="null"/>.</summary>
    internal string? WarningText => _warning.Visible ? _warningText.Text : null;

    /// <summary>Gets the grid the thumbnails are laid out in (the pointer methods take its content's coordinates).</summary>
    internal FlowLayoutPanel ThumbnailGrid => _grid;

    /// <summary>Gets how far the grid is scrolled down.</summary>
    internal int ScrollOffset => -_grid.AutoScrollPosition.Y;

    /// <summary>Gets how far the grid can scroll down.</summary>
    internal int ScrollableHeight => Math.Max(0, _grid.DisplayRectangle.Height - _grid.ClientSize.Height);

    internal bool AutoScrolling => _autoScroll.Enabled;

    /// <summary>Gets how many thumbnails a row of the grid shows, as the up and down keys step.</summary>
    internal int Columns
    {
        get
        {
            if (_thumbnails.Count == 0)
            {
                return 1;
            }

            int top = CellBounds(_thumbnails[0]).Top;
            return Math.Max(1, _thumbnails.TakeWhile(thumbnail => CellBounds(thumbnail).Top == top).Count());
        }
    }

    /// <summary>Rotates the selected pages, as the rotate commands do.</summary>
    /// <param name="quarterTurns">Quarter turns clockwise (negative turns counterclockwise).</param>
    /// <returns>Whether pages were rotated: <see langword="false"/> without a selection or a document that can be edited.</returns>
    /// <remarks>ISO 32000-2 §7.7.3.3, Table 31 (<c>Rotate</c>).</remarks>
    public bool RotateSelected(int quarterTurns) =>
        Organizer is { CanEdit: true, Selected.Count: > 0 } organizer && organizer.Rotate([.. organizer.Selected.Order()], quarterTurns);

    /// <summary>Deletes the selected pages, as the delete command and the Delete key do.</summary>
    /// <returns>Whether pages were deleted: <see langword="false"/> without a selection, or when the change was refused.</returns>
    /// <remarks>ISO 32000-2 §7.7.3.</remarks>
    public bool DeleteSelected() =>
        Organizer is { CanEdit: true, Selected.Count: > 0 } organizer && organizer.Delete([.. organizer.Selected.Order()]);

    /// <summary>Inserts a blank page, as the "+" between thumbnails does; it takes the size of the page before it.</summary>
    /// <param name="atIndex">The new page's index: 0 before the first page, the page count after the last.</param>
    /// <returns>The new page's index, or -1 without a document that can be edited or when the change was refused.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="atIndex"/> is negative or greater than the page count.</exception>
    /// <remarks>ISO 32000-2 §7.7.3.3, Table 31.</remarks>
    public int InsertBlank(int atIndex) => Organizer is { CanEdit: true } organizer ? organizer.InsertBlank(atIndex) : -1;

    /// <summary>
    /// Inserts every page of a file the app supplies, as "Insert from file" does: raises <see cref="OpenRequested"/>, awaits the stream
    /// the app sets, inserts its pages and disposes it. Nothing happens when no handler supplies a file (the picker was canceled).
    /// </summary>
    /// <param name="atIndex">Where the first page goes: 0 before the first page, the page count after the last.</param>
    /// <param name="cancellationToken">Cancels reading the file the app gave.</param>
    /// <returns>A task that completes when the pages are inserted.</returns>
    /// <remarks>ISO 32000-2 §7.5 and §7.7.3 (<see cref="PageOrganizer.InsertFileAsync"/>).</remarks>
    public async Task InsertFromFileAsync(int atIndex, CancellationToken cancellationToken = default)
    {
        if (Organizer is not { CanEdit: true } organizer)
        {
            return;
        }

        var request = new PageOpenRequestedEventArgs(atIndex);
        OpenRequested?.Invoke(this, request);
        if (request.File is not { } pending || await pending.ConfigureAwait(true) is not { } stream)
        {
            return;
        }

        await using (stream.ConfigureAwait(true))
        {
            if (ReferenceEquals(Organizer, organizer) && organizer.CanEdit)
            {
                await organizer.InsertFileAsync(stream, Math.Min(atIndex, organizer.PageCount), cancellationToken).ConfigureAwait(true);
            }
        }
    }

    /// <summary>Hands a key to the organizer (the key handler; tests call it directly).</summary>
    internal bool HandleKey(Keys key, Keys modifiers)
    {
        InputKey input = key switch
        {
            Keys.Left => InputKey.ArrowLeft,
            Keys.Right => InputKey.ArrowRight,
            Keys.Up => InputKey.ArrowUp,
            Keys.Down => InputKey.ArrowDown,
            Keys.Home => InputKey.Home,
            Keys.End => InputKey.End,
            Keys.Delete => InputKey.Delete,
            Keys.Back => InputKey.Backspace,
            _ => InputKey.None,
        };
        return input != InputKey.None && Organizer is { } organizer && organizer.HandleKey(input, KeyNames.Modifiers(modifiers), Columns);
    }

    /// <summary>A left button press on a page's thumbnail (the mouse handler; tests call it directly): selects the page.</summary>
    internal void PressThumbnail(int page, Point inGrid, Keys modifiers)
    {
        if (Organizer is not { } organizer || (uint)page >= (uint)organizer.PageCount)
        {
            return;
        }

        bool extend = (modifiers & Keys.Control) != 0;
        bool range = (modifiers & Keys.Shift) != 0;
        bool deferred = !extend && !range && organizer.Selected.Contains(page);
        if (!deferred)
        {
            organizer.Select(page, extend, range);
        }

        _press = new Press(page, inGrid, deferred);
    }

    /// <summary>The pointer moved with the button held: past a few pixels it drags, and the gap under it shows the drop point.</summary>
    internal void DragThumbnail(Point inGrid)
    {
        if (_press is not { } press)
        {
            return;
        }

        if (!press.Dragging && Math.Abs(inGrid.X - press.Start.X) < DragThreshold && Math.Abs(inGrid.Y - press.Start.Y) < DragThreshold)
        {
            return;
        }

        press.Dragging = true;
        ShowDrop(GapAt(inGrid));
        _dragPoint = new Point(inGrid.X, inGrid.Y - ScrollOffset); // the grid's content scrolls in its viewport
        if (!_autoScroll.Enabled && PageOrganizer.GetAutoScrollStep(_dragPoint.Y, _grid.ClientSize.Height) != 0)
        {
            _autoScroll.Start();
        }
    }

    /// <summary>
    /// One step of the scrolling a drag near the top or bottom edge does (the timer runs it while the pointer stays there): scrolls the
    /// grid, then shows the gap now under the pointer. Stops the timer once the pointer leaves the edge or the drag ends.
    /// </summary>
    /// <returns>Whether the grid scrolled.</returns>
    internal bool AutoScrollTick()
    {
        double step = _press is { Dragging: true } ? PageOrganizer.GetAutoScrollStep(_dragPoint.Y, _grid.ClientSize.Height) : 0;
        int offset = ScrollOffset;
        int top = (int)Math.Clamp(Math.Round(offset + step), 0, ScrollableHeight);
        if (step == 0 || top == offset)
        {
            _autoScroll.Stop();
            return false;
        }

        _grid.AutoScrollPosition = new Point(-_grid.AutoScrollPosition.X, top);
        ShowDrop(GapAt(new Point(_dragPoint.X, _dragPoint.Y + ScrollOffset)));
        return true;
    }

    /// <summary>The button was released: a drag moves the pages to the gap under the pointer, a click on a selected page selects it alone.</summary>
    internal void ReleaseThumbnail(Point inGrid)
    {
        if (_press is not { } press)
        {
            return;
        }

        _press = null;
        _autoScroll.Stop();
        ShowDrop(-1);
        if (Organizer is not { } organizer || press.Page >= organizer.PageCount)
        {
            return;
        }

        if (press.Dragging)
        {
            int[] pages = organizer.Selected.Contains(press.Page) ? [.. organizer.Selected.Order()] : [press.Page];
            if (organizer.CanEdit)
            {
                organizer.Move(pages, GapAt(inGrid));
            }
        }
        else if (press.Deferred)
        {
            organizer.Select(press.Page);
        }
    }

    /// <summary>The gap (0 before the first page, the page count after the last) nearest a point in the grid's content coordinates.</summary>
    internal int GapAt(Point point)
    {
        if (_thumbnails.Count == 0)
        {
            return 0;
        }

        // The row nearest the point, then the first thumbnail in it whose center is past the point in the reading direction.
        int Distance(Rectangle bounds) => point.Y < bounds.Top ? bounds.Top - point.Y : point.Y > bounds.Bottom ? point.Y - bounds.Bottom : 0;
        int rowTop = CellBounds(_thumbnails.MinBy(thumbnail => Distance(CellBounds(thumbnail)))!).Top;
        bool rightToLeft = _grid.RightToLeft == RightToLeft.Yes;
        int last = -1;
        foreach (Thumbnail thumbnail in _thumbnails)
        {
            if (CellBounds(thumbnail).Top != rowTop)
            {
                continue;
            }

            Rectangle frame = FrameBounds(thumbnail);
            int center = frame.Left + (frame.Width / 2);
            if (rightToLeft ? point.X > center : point.X < center)
            {
                return thumbnail.PageIndex;
            }

            last = thumbnail.PageIndex;
        }

        return last + 1;
    }

    /// <summary>Gets a page thumbnail's bounds in the grid's content coordinates.</summary>
    internal Rectangle FrameBounds(int page) => FrameBounds(_thumbnails[page]);

    /// <inheritdoc/>
    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        if (HandleKey(keyData & Keys.KeyCode, keyData & Keys.Modifiers))
        {
            return true;
        }

        return base.ProcessCmdKey(ref msg, keyData);
    }

    /// <inheritdoc/>
    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        _ = RenderAsync();
    }

    /// <inheritdoc/>
    protected override void OnHandleDestroyed(EventArgs e)
    {
        Cancel();
        base.OnHandleDestroyed(e);
    }

    /// <inheritdoc/>
    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        _warningText.MaximumSize = new Size(Math.Max(1, ClientSize.Width - _dismiss.Width - 32), 0);
    }

    /// <summary>Detaches the organizer from its view and stops drawing thumbnails; the document is left as it is.</summary>
    /// <param name="disposing">Whether managed resources are released.</param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Viewer = null;
            Bind(null);
            _work?.Dispose();
            _autoScroll.Dispose();
            _tips.Dispose();
        }

        base.Dispose(disposing);
    }

    // The theme's colors: the view's theme, or the light one while no view is set (#665).
    private ThemeColors Theme => ThemeColors.For(_viewer?.ActiveTheme ?? ViewerTheme.Light);

    private string LocalText(string key, params ReadOnlySpan<object?> arguments) =>
        _viewer is { } view ? view.LocalText(key, arguments) : ViewerStrings.Resolve(null, key, null, arguments);

    private static Color Opaque(Color color) => Color.FromArgb(255, color);

    // A translucent color over an opaque one.
    private static Color Over(Color color, Color background)
    {
        double alpha = color.A / 255.0;
        return Color.FromArgb(
            (int)Math.Round((color.R * alpha) + (background.R * (1 - alpha))),
            (int)Math.Round((color.G * alpha) + (background.G * (1 - alpha))),
            (int)Math.Round((color.B * alpha) + (background.B * (1 - alpha))));
    }

    private static ToolStripButton CommandButton(string id, Action run)
    {
        var button = new ToolStripButton { Name = id, DisplayStyle = ToolStripItemDisplayStyle.Text };
        button.Click += (_, _) => run();
        return button;
    }

    // Labels the commands and the regions in the view's language, and lays them out in its reading direction (#665).
    private void Localize()
    {
        Label(_rotateLeft, "↺", "organizer.rotateLeft");
        Label(_rotateRight, "↻", "organizer.rotateRight");
        Label(_delete, LocalText("common.delete"), "organizer.delete.name");
        Label(_insertBlank, LocalText("organizer.insertBlank"), "organizer.insertBlank.name");
        Label(_insertFile, LocalText("organizer.insertFile"), "organizer.insertFile.name");
        _commands.AccessibleName = LocalText("organizer.commands.name");
        _grid.AccessibleName = LocalText("organizer.pages.name");
        AccessibleName = LocalText("organizer.name");
        string dismiss = LocalText("organizer.dismissWarning.name");
        _dismiss.Text = "✕";
        _dismiss.AccessibleName = dismiss;
        _tips.SetToolTip(_dismiss, dismiss);
        ThemeColors theme = Theme;
        _warning.BackColor = Opaque(theme.Chrome.Color); // the warning banner in the view's theme (#665)
        _warningText.ForeColor = Opaque(theme.ChromeText.Color);
        OnLabelsChanged(null, EventArgs.Empty); // the thumbnails' and gaps' names in the new language
        bool rightToLeft = _viewer is IDocumentViewer viewer && viewer.IsRightToLeft();
        SidebarKit.SetRightToLeft(_commands, rightToLeft);
        SidebarKit.SetRightToLeft(_warning, rightToLeft);
        SidebarKit.Follow(this, _viewer);

        void Label(ToolStripButton button, string content, string nameKey)
        {
            string name = LocalText(nameKey);
            button.Text = content;
            button.ToolTipText = name;
            button.AccessibleName = name;
        }
    }

    private string Number(int pageIndex) => (pageIndex + 1).ToString(_viewer is IDocumentViewer viewer ? viewer.Culture : CultureInfo.CurrentUICulture);

    private string LabelOf(int pageIndex) => Organizer?.GetPageLabel(pageIndex) ?? Number(pageIndex);

    private Rectangle CellBounds(Thumbnail thumbnail)
    {
        Rectangle cell = thumbnail.Cell.Bounds;
        cell.Offset(0, ScrollOffset);
        return cell;
    }

    private Rectangle FrameBounds(Thumbnail thumbnail)
    {
        Rectangle frame = thumbnail.Frame.Bounds;
        Rectangle cell = CellBounds(thumbnail);
        frame.Offset(cell.Location);
        return frame;
    }

    // A point over a thumbnail's control in the grid's content coordinates.
    private Point InGrid(Control control, Point at)
    {
        Point client = _grid.PointToClient(control.PointToScreen(at));
        return new Point(client.X, client.Y + ScrollOffset);
    }

    // The gap new pages go in: after the focused page, or after the last one.
    private int InsertionPoint() =>
        Organizer is not { } organizer ? 0 : organizer.FocusedPage >= 0 && organizer.FocusedPage < organizer.PageCount ? organizer.FocusedPage + 1 : organizer.PageCount;

    private void Attach(PdfView? old, PdfView? view)
    {
        if (old is not null)
        {
            old.StateChanged -= OnViewStateChanged;
            ((IDocumentViewer)old).ViewChanged -= OnViewChanged;
            old.ThemeChanged -= OnThemeChanged;
        }

        if (view is not null)
        {
            view.StateChanged += OnViewStateChanged;
            ((IDocumentViewer)view).ViewChanged += OnViewChanged;
            view.ThemeChanged += OnThemeChanged;
        }

        _filter = view?.ColorFilter;
        Localize();
        Sync();
    }

    private void OnViewStateChanged(object? sender, PdfViewStateChangedEventArgs e) => Sync();

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        Localize();
        UpdateSelection();
    }

    // Thumbnails are drawn with the session's color filter: a change draws them again, after the view has applied it.
    private void OnViewChanged(object? sender, EventArgs e)
    {
        if (_viewer is not { } view || view.ColorFilter == _filter)
        {
            return;
        }

        _filter = view.ColorFilter;
        _generation++; // a thumbnail still on its way has the old colors
        Localize(); // the theme follows dark mode
        foreach (Thumbnail thumbnail in _thumbnails)
        {
            thumbnail.Stale = true;
        }

        Post(() => _ = RenderAsync());
    }

    // A new document (or none): a new organizer over it, with the view's edit history.
    private void Sync()
    {
        PdfView? view = _viewer;
        DocumentSession? session = view is { State.IsLoading: false } ? view.CurrentSession : null;
        if (ReferenceEquals(session, Organizer?.Session))
        {
            return;
        }

        Bind(session is null ? null : new PageOrganizer(session, view!.Annotations?.History));
    }

    private void Bind(PageOrganizer? organizer)
    {
        Cancel();
        if (Organizer is { } old)
        {
            old.PagesChanged -= OnPagesChanged;
            old.SelectionChanged -= OnSelectionChanged;
            old.LabelsChanged -= OnLabelsChanged;
            old.Warning -= OnWarning;
            old.Dispose();
        }

        Organizer = organizer;
        organizer?.PagesChanged += OnPagesChanged;
        organizer?.SelectionChanged += OnSelectionChanged;
        organizer?.LabelsChanged += OnLabelsChanged;
        organizer?.Warning += OnWarning;
        ShowWarning(null);
        Rebuild(new Thumbnail?[organizer?.PageCount ?? 0]);
        _ = RenderAsync();
    }

    // Pages moved, rotated, came or went: thumbnails follow their pages, and a page whose rotation changed (or that is new) is drawn again.
    private void OnPagesChanged(object? sender, PagesChangedEventArgs e)
    {
        Cancel();
        var kept = new Thumbnail?[e.PageCount];
        for (int old = 0; old < _thumbnails.Count; old++)
        {
            int index = old < e.OldToNew.Count ? e.OldToNew[old] : -1;
            if ((uint)index < (uint)kept.Length)
            {
                kept[index] = _thumbnails[old];
            }
        }

        DocumentSession session = Organizer!.Session;
        for (int index = 0; index < kept.Length; index++)
        {
            if (kept[index] is { } thumbnail)
            {
                thumbnail.Stale |= !session.TryGetPageMetrics(index, out PageMetrics metrics) || metrics.Rotation != thumbnail.Rotation;
            }
        }

        Rebuild(kept);
        _ = RenderAsync();
    }

    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        UpdateSelection();
        UpdateCommands();
    }

    // The labels were read (again): every thumbnail and gap shows and names its page by its label.
    private void OnLabelsChanged(object? sender, EventArgs e)
    {
        for (int index = 0; index < _thumbnails.Count; index++)
        {
            _thumbnails[index].SetLabel(LabelOf(index));
        }

        NameGaps();
    }

    private void OnWarning(object? sender, PageOrganizerWarningEventArgs e) => ShowWarning(e.Message);

    private void ShowWarning(string? message)
    {
        _warningText.Text = message ?? string.Empty;
        _warning.Visible = message is not null;
        if (message is not null && IsHandleCreated)
        {
            // Screen readers announce the message, after what they are saying (a polite live region in the other shells).
            _warningText.AccessibilityObject.RaiseAutomationNotification(
                System.Windows.Forms.Automation.AutomationNotificationKind.Other,
                System.Windows.Forms.Automation.AutomationNotificationProcessing.All,
                message);
        }
    }

    private void NameGaps()
    {
        for (int index = 0; index < _gaps.Count; index++)
        {
            string gapName = index < _thumbnails.Count ? LocalText("organizer.gap.before", LabelOf(index)) : LocalText("organizer.gap.end");
            _gaps[index].AccessibleName = gapName;
            _tips.SetToolTip(_gaps[index], gapName);
        }
    }

    private Button CreateGap(int gapIndex)
    {
        var gap = new Button
        {
            Text = "+",
            Size = new Size(Scaled(GapWidth), Scaled(ThumbnailHeight)),
            Margin = Padding.Empty,
            FlatStyle = FlatStyle.Flat,
            TabStop = false,
            UseMnemonic = false,
        };
        gap.FlatAppearance.BorderSize = 0;
        gap.Click += (_, _) => InsertBlank(gapIndex);
        return gap;
    }

    private void Rebuild(Thumbnail?[] pages)
    {
        _generation++;
        _grid.SuspendLayout();
        try
        {
            var reused = new HashSet<Thumbnail>(pages.OfType<Thumbnail>());
            foreach (Thumbnail thumbnail in _thumbnails)
            {
                thumbnail.Cell.Controls.Remove(thumbnail.Gap);
                if (!reused.Contains(thumbnail))
                {
                    thumbnail.Cell.Dispose();
                }
            }

            foreach (Button gap in _gaps)
            {
                gap.Dispose();
            }

            _thumbnails.Clear();
            _gaps.Clear();
            _grid.Controls.Clear();
            _press = null;
            _dropGap = -1;
            _autoScroll.Stop();
            for (int index = 0; index <= pages.Length; index++)
            {
                Button gap = CreateGap(index);
                _gaps.Add(gap);
                if (index == pages.Length)
                {
                    _grid.Controls.Add(gap);
                    break;
                }

                Thumbnail thumbnail = pages[index] ?? new Thumbnail(this);
                thumbnail.Bind(index, LabelOf(index), gap);
                _thumbnails.Add(thumbnail);
                _grid.Controls.Add(thumbnail.Cell);
            }
        }
        finally
        {
            _grid.ResumeLayout(true);
        }

        NameGaps();
        UpdateSelection();
        UpdateCommands();
    }

    private void UpdateSelection()
    {
        PageOrganizer? organizer = Organizer;
        ThemeColors theme = Theme;
        Color background = _grid.BackColor;
        Color tint = Over(ThemeColors.ToColor(ViewerTheme.WithAlpha(theme.Theme.Focus, 0x40)), background);
        foreach (Thumbnail thumbnail in _thumbnails)
        {
            bool selected = organizer?.Selected.Contains(thumbnail.PageIndex) == true;
            thumbnail.Frame.BackColor = selected ? tint : background;
            thumbnail.Frame.IsFocusedPage = organizer?.FocusedPage == thumbnail.PageIndex;
            thumbnail.Frame.FocusColor = Opaque(theme.Focus.Color);
            thumbnail.Frame.AccessibleDescription = selected ? LocalText("organizer.selected") : string.Empty;
            thumbnail.Frame.Invalidate();
        }
    }

    private void UpdateCommands()
    {
        bool editable = Organizer is { CanEdit: true };
        bool selection = editable && Organizer!.Selected.Count > 0;
        _rotateLeft.Enabled = _rotateRight.Enabled = _delete.Enabled = selection;
        _insertBlank.Enabled = _insertFile.Enabled = editable;
        foreach (Button gap in _gaps)
        {
            gap.Enabled = editable;
        }
    }

    private void ShowDrop(int gap)
    {
        if (gap == _dropGap)
        {
            return;
        }

        if ((uint)_dropGap < (uint)_gaps.Count)
        {
            _gaps[_dropGap].BackColor = _grid.BackColor;
        }

        _dropGap = gap;
        if ((uint)gap < (uint)_gaps.Count)
        {
            _gaps[gap].BackColor = Opaque(Theme.Focus.Color);
        }
    }

    private int Scaled(int units) => (int)Math.Round(units * (DeviceDpi > 0 ? DeviceDpi / 96.0 : 1));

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

    // ---- Thumbnails ----

    private async Task RenderAsync()
    {
        Cancel();
        if (!IsHandleCreated || Organizer is not { } organizer || _thumbnails.Count == 0)
        {
            return;
        }

        DocumentSession session = organizer.Session;
        int count = _thumbnails.Count;
        int first = Math.Clamp(organizer.FocusedPage >= 0 ? organizer.FocusedPage : _viewer?.State.PageIndex ?? 0, 0, count - 1);
        int[] order = [.. Enumerable.Range(0, count).Select(n => (first + n) % count).Where(page => _thumbnails[page].Stale)];
        if (order.Length == 0)
        {
            return;
        }

        var work = new CancellationTokenSource();
        _work = work;
        var thumbnails = new PageThumbnails(session, new ThumbnailSurface(this, _generation), new ThumbnailOptions().WithSize(ThumbnailPixels));
        try
        {
            await thumbnails.RenderAsync(order, work.Token).ConfigureAwait(true);
        }
        catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
        {
        }
#pragma warning disable CA1031 // a page that cannot be drawn keeps its placeholder
        catch (Exception)
#pragma warning restore CA1031
        {
        }
        finally
        {
            if (ReferenceEquals(_work, work))
            {
                _work = null;
            }

            work.Dispose();
        }
    }

    private void Cancel()
    {
        if (_work is { } work)
        {
            _work = null;
            work.Cancel();
        }
    }

    private void Apply(int generation, int pageIndex, TileImage image)
    {
        if (IsDisposed || generation != _generation || (uint)pageIndex >= (uint)_thumbnails.Count || Organizer is not { } organizer)
        {
            return;
        }

        Thumbnail thumbnail = _thumbnails[pageIndex];
        thumbnail.Rotation = organizer.Session.TryGetPageMetrics(pageIndex, out PageMetrics metrics) ? metrics.Rotation : -1;
        thumbnail.SetImage(image);
        thumbnail.Stale = false;
    }

    /// <summary>Turns each finished thumbnail (on a worker in a background session) into a GDI+ bitmap and hands it to the UI thread.</summary>
    private sealed class ThumbnailSurface(PdfPageOrganizer owner, int generation) : IRenderSurface
    {
        public void Present(Tile tile, TileBitmap pixels)
        {
            if (pixels.Width <= 0 || pixels.Height <= 0)
            {
                return;
            }

            var image = (TileImage)FrameRenderer.CreateImage(pixels);
            int page = tile.PageIndex;
            owner.Post(() => owner.Apply(generation, page, image));
        }
    }

    private sealed class Press(int page, Point start, bool deferred)
    {
        public int Page { get; } = page;

        public Point Start { get; } = start;

        public bool Deferred { get; } = deferred;

        public bool Dragging { get; set; }
    }

    /// <summary>A thumbnail's frame: its background shows the selection, a border in the focus color shows the focused page.</summary>
    internal sealed class ThumbnailFrame : Panel
    {
        public ThumbnailFrame()
        {
            DoubleBuffered = true;
            AccessibleRole = System.Windows.Forms.AccessibleRole.ListItem;
        }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public bool IsFocusedPage { get; set; }

        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public Color FocusColor { get; set; }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (IsFocusedPage)
            {
                using var pen = new Pen(FocusColor, 2);
                e.Graphics.DrawRectangle(pen, 1, 1, Width - 2, Height - 2);
            }
        }
    }

    /// <summary>One page of the grid: its "+" gap and its thumbnail (the image, the page label, the rotate button shown on hover).</summary>
    private sealed class Thumbnail
    {
        private readonly Label _label = new() { Dock = DockStyle.Bottom, TextAlign = ContentAlignment.MiddleCenter, AutoSize = false, Height = 18, UseMnemonic = false };
        private readonly PdfPageOrganizer _owner;

        public Thumbnail(PdfPageOrganizer owner)
        {
            _owner = owner;
            Image = new PictureBox { Dock = DockStyle.Fill, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Opaque(owner.Theme.Background.Color) };
            Rotate = new Button { Text = "↻", AutoSize = true, Visible = false, TabStop = false, UseMnemonic = false, Anchor = AnchorStyles.Top | AnchorStyles.Right };
            Rotate.Click += (_, _) =>
            {
                if (owner.Organizer is { CanEdit: true } organizer)
                {
                    organizer.Rotate([PageIndex], 1);
                }
            };
            Frame = new ThumbnailFrame
            {
                Size = new Size(owner.Scaled(ThumbnailWidth), owner.Scaled(ThumbnailHeight)),
                Padding = new Padding(4),
                Margin = Padding.Empty,
            };

            // Docked in reverse order: the label at the bottom, the image in the rest; the rotate button floats at the top right.
            Frame.Controls.Add(Image);
            Frame.Controls.Add(_label);
            Frame.Controls.Add(Rotate);
            Rotate.Location = new Point(Frame.Width - Rotate.Width - 4, 4);
            Rotate.BringToFront();
            foreach (Control part in new Control[] { Frame, Image, _label })
            {
                part.MouseEnter += (_, _) => Rotate.Visible = true;
                part.MouseLeave += (_, _) => Rotate.Visible = Frame.ClientRectangle.Contains(Frame.PointToClient(Cursor.Position));
                part.MouseDown += (_, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        owner.Focus();
                        owner.PressThumbnail(PageIndex, owner.InGrid(part, e.Location), Control.ModifierKeys);
                        part.Capture = true;
                    }
                };
                part.MouseMove += (_, e) =>
                {
                    if ((e.Button & MouseButtons.Left) != 0)
                    {
                        owner.DragThumbnail(owner.InGrid(part, e.Location));
                    }
                };
                part.MouseUp += (_, e) =>
                {
                    if (e.Button == MouseButtons.Left)
                    {
                        owner.ReleaseThumbnail(owner.InGrid(part, e.Location));
                        part.Capture = false;
                    }
                };
                part.MouseCaptureChanged += (_, _) =>
                {
                    if (!part.Capture)
                    {
                        owner._autoScroll.Stop();
                        owner.ShowDrop(-1);
                    }
                };
            }

            Cell.Controls.Add(Frame);
        }

        public FlowLayoutPanel Cell { get; } = new() { FlowDirection = FlowDirection.LeftToRight, WrapContents = false, AutoSize = true, Margin = new Padding(2) };

        public ThumbnailFrame Frame { get; }

        public PictureBox Image { get; }

        public Button Rotate { get; }

        public Button? Gap { get; private set; }

        public int PageIndex { get; private set; }

        public string Label => _label.Text;

        /// <summary>Gets or sets whether the image is missing or out of date (a placeholder until the page is drawn again).</summary>
        public bool Stale { get; set; } = true;

        /// <summary>Gets or sets the page's rotation when its image was drawn.</summary>
        public int Rotation { get; set; } = -1;

        public void Bind(int pageIndex, string label, Button gap)
        {
            PageIndex = pageIndex;
            Gap = gap;
            Cell.Controls.Add(gap);
            Cell.Controls.SetChildIndex(gap, 0); // the gap before the thumbnail
            SetLabel(label);
            Rotate.Visible = false;
        }

        public void SetLabel(string label)
        {
            _label.Text = label;
            Frame.AccessibleName = _owner.LocalText("a11y.page", label);
            string rotate = _owner.LocalText("organizer.rotatePage.name", label);
            Rotate.AccessibleName = rotate;
            _owner._tips.SetToolTip(Rotate, _owner.LocalText("organizer.rotate.toolTip"));
        }

        public void SetImage(TileImage image)
        {
            Image.Tag = image; // keeps the bitmap's memory pressure reported while it is shown
            Image.Image = image.Image;
        }
    }
}
