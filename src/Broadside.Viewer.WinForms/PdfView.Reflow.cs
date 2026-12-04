using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using System.Windows.Forms.Layout;

namespace Broadside.Viewer.WinForms;

/// <content>
/// The reading mode (issue #693): the document's text as native labels in one column that wraps to the view, in a scrolling list
/// whose pages are read as it scrolls to them. Windows Forms wraps the text, scales it and exposes it to accessibility clients.
/// </content>
public sealed partial class PdfView : IReflowViewer
{
    private readonly ReflowList _reflowHost;
    private readonly Dictionary<(int Page, int Block), TileImage?> _reflowFigures = [];
    private readonly Dictionary<(float Size, FontStyle Style), Font> _reflowFonts = [];
    private readonly ToolTip _reflowTips = new();
    private ReflowFlow? _reflow;
    private int _reflowRow;
    private ViewMode _viewMode;
    private double _reflowTextScale = 1;

    /// <summary>
    /// Gets or sets how the document is shown: as pages (the default) or reflowed in the reading mode, keeping the reader's place. The
    /// toolbar's <see cref="ViewerCommandIds.ReadingMode"/> command switches it too.
    /// </summary>
    /// <remarks>Issue #693; ISO 32000-2 §14.8.1. The reading mode is in beta.</remarks>
    [Category("Appearance")]
    [DefaultValue(ViewMode.Pages)]
    public ViewMode ViewMode
    {
        get => _viewMode;
        set
        {
            if (_viewMode != value)
            {
                _viewMode = value;
                _ = SwitchModeAsync(value);
            }
        }
    }

    /// <summary>
    /// Gets or sets the size of the reading mode's text relative to the system's message box font (which follows the system's text
    /// scale): 1 by default, 0.5 to 4. In the reading mode the zoom commands change it.
    /// </summary>
    [Category("Appearance")]
    [DefaultValue(typeof(double), "1")] // not a double literal: the API docs extractor cannot serialize one
    public double ReflowTextScale
    {
        get => _reflowTextScale;
        set
        {
            double scale = ReflowFlow.ClampScale(value);
            if (scale != _reflowTextScale)
            {
                _reflowTextScale = scale;
                RestyleReflow();
            }
        }
    }

    /// <summary>Gets the reading mode's list (tests).</summary>
    internal Panel ReflowHost => _reflowHost;

    /// <summary>Gets the reading mode's rows (tests).</summary>
    internal IReadOnlyList<ReflowItem> ReflowItems => (IReadOnlyList<ReflowItem>?)_reflow?.Items ?? [];

    private bool Reflowing => _viewMode == ViewMode.Reflow;

    private int ReflowPage => _reflow?.PageOf(_reflowRow) is >= 0 and int page ? page : State.PageIndex;

    /// <summary>Builds the control of one row of the reading mode: a page heading or placeholder, or a block.</summary>
    /// <param name="item">The row.</param>
    /// <returns>The control.</returns>
    internal Control BuildReflowRow(ReflowItem item)
    {
        ThemeColors colors = ThemeColors.For(ActiveTheme);
        float size = (SystemFonts.MessageBoxFont?.SizeInPoints ?? 9) * (float)ReflowTextScale;
        if (item.Block is not { } block)
        {
            return new Label
            {
                Text = item.IsRead ? LocalText("reflow.page", item.PageIndex + 1) : LocalText("reflow.loading", item.PageIndex + 1),
                Font = ReflowFont(size * 0.75f, FontStyle.Regular),
                ForeColor = Blend(colors.ChromeText.Color, colors.Chrome.Color, 0.7),
                Margin = Scaled(16, 16, 16, 4),
                MinimumSize = new Size(0, item.IsRead ? 0 : Scaled(400)),
                UseMnemonic = false,
            };
        }

        return block.Kind switch
        {
            ReflowBlockKind.Table => BuildTable(block, size),
            ReflowBlockKind.Figure or ReflowBlockKind.PageImage => BuildFigure(block, size),
            _ => BuildText(block, size, colors),
        };
    }

    /// <summary>Follows a link of the reading mode as a click does: a page of the document, or an address raised as <see cref="ActionRequested"/>.</summary>
    /// <param name="link">The link.</param>
    internal void FollowReflowLink(LinkLabel.Link link)
    {
        ArgumentNullException.ThrowIfNull(link);
        switch (link.LinkData)
        {
            case int page:
                ReflowGoToPage(page);
                break;
            case ViewerActionEventArgs action:
                ActionRequested?.Invoke(this, action);
                break;
        }
    }

    private LinkLabel BuildText(ReflowBlock block, float size, ThemeColors colors)
    {
        // The block's runs in one label: links to pages and addresses are its links; a run linking nowhere it can follow is shown as
        // a disabled link in the link color. A label has one font, so the block is bold or italic when all its runs are.
        bool heading = block.Kind == ReflowBlockKind.Heading;
        bool bold = heading || (block.Spans.Count > 0 && block.Spans.All(static span => span.IsBold));
        bool italic = block.Spans.Count > 0 && block.Spans.All(static span => span.IsItalic);
        FontStyle style = (bold ? FontStyle.Bold : FontStyle.Regular) | (italic ? FontStyle.Italic : FontStyle.Regular);
        Color accent = Opaque(colors.Accent.Color);
        var label = new LinkLabel
        {
            Font = ReflowFont(size * (float)ReflowFlow.SizeFactor(block), style),
            Margin = Scaled(16 + (block.Kind == ReflowBlockKind.ListItem ? (block.Level - 1) * 20 : 0), 4, 16, 4),
            UseMnemonic = false,
            LinkBehavior = LinkBehavior.AlwaysUnderline,
            LinkColor = accent,
            ActiveLinkColor = accent,
            VisitedLinkColor = accent,
            DisabledLinkColor = accent,
            AccessibleRole = heading ? System.Windows.Forms.AccessibleRole.Grouping : System.Windows.Forms.AccessibleRole.StaticText,
        };

        var text = new StringBuilder(block.Text.Length);
        var links = new List<LinkLabel.Link>();
        var tips = new List<string>();
        IDocumentViewer viewer = this;
        foreach (ReflowSpan span in block.Spans)
        {
            int start = text.Length;
            text.Append(block.Text, span.Start, span.Length);
            if (span.Target is { } target)
            {
                links.Add(new LinkLabel.Link(start, span.Length, target.PageIndex));
            }
            else if (ReflowFlow.LinkAction(span) is { } action)
            {
                // An address: raised as ActionRequested, as the page view raises the same link (issue #808); the app opens it.
                string tip = ReflowFlow.LinkTip(span, viewer.Strings, viewer.Culture);
                links.Add(new LinkLabel.Link(start, span.Length, action) { Description = tip });
                tips.Add(tip);
            }
            else if (span.Link is not null)
            {
                links.Add(new LinkLabel.Link(start, span.Length) { Enabled = false });
            }
        }

        label.Text = text.ToString();
        label.Links.Clear(); // a new label links its whole text
        foreach (LinkLabel.Link link in links)
        {
            label.Links.Add(link);
        }

        if (heading)
        {
            label.AccessibleDescription = LocalText("a11y.role.headingLevel", Math.Clamp(block.Level, 1, 9));
        }

        if (tips.Count > 0)
        {
            _reflowTips.SetToolTip(label, string.Join(Environment.NewLine, tips));
        }

        label.LinkClicked += (_, e) => FollowReflowLink(e.Link!);
        return label;
    }

    private ReflowTable BuildTable(ReflowBlock block, float size)
    {
        IReadOnlyList<IReadOnlyList<string>> rows = block.TableCells ?? [];
        int columns = rows.Count == 0 ? 0 : rows.Max(static row => row.Count);
        var grid = new TableLayoutPanel
        {
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            ColumnCount = Math.Max(columns, 1),
            RowCount = Math.Max(rows.Count, 1),
            Margin = Padding.Empty,
            AccessibleRole = System.Windows.Forms.AccessibleRole.Table,
        };
        Font font = ReflowFont(size, FontStyle.Regular);
        for (int row = 0; row < rows.Count; row++)
        {
            for (int column = 0; column < rows[row].Count; column++)
            {
                grid.Controls.Add(
                    new Label { Text = rows[row][column], Font = font, AutoSize = true, Margin = Scaled(0, 2, 12, 2), UseMnemonic = false, AccessibleRole = System.Windows.Forms.AccessibleRole.Cell },
                    column,
                    row);
            }
        }

        // A table wider than the view scrolls sideways.
        return new ReflowTable(grid) { Margin = Scaled(16, 4, 16, 4) };
    }

    private ReflowFigure BuildFigure(ReflowBlock block, float size)
    {
        IDocumentViewer viewer = this;
        string name = block.Kind == ReflowBlockKind.PageImage ? LocalText("reflow.page", block.PageIndex + 1) : block.AlternateText ?? LocalText("reflow.figure");
        Label? notice = block.Kind == ReflowBlockKind.PageImage
            ? new Label { Text = ReflowFlow.Notice(block, viewer.Strings, viewer.Culture), Font = ReflowFont(size * 0.875f, FontStyle.Regular), UseMnemonic = false }
            : null;
        var figure = new ReflowFigure(name, notice) { Margin = Scaled(16, 8, 16, 8) };
        (int, int) key = (block.PageIndex, block.Index);
        if (_reflowFigures.TryGetValue(key, out TileImage? image))
        {
            figure.Image = image?.Image;
        }
        else
        {
            _reflowFigures[key] = null;
            _ = DrawFigureAsync(block);
        }

        return figure;
    }

    private async Task DrawFigureAsync(ReflowBlock block)
    {
        if (_reflow?.Document is not { } document)
        {
            return;
        }

        try
        {
            double ratio = Controller.PixelRatio;
            double width = Math.Clamp(_reflowHost.ClientSize.Width > 0 ? _reflowHost.ClientSize.Width - (32 * ratio) : 480 * ratio, 64, 2048);
            using Broadside.Rendering.Bitmap pixels = await document.RenderFigureAsync(block, width).ConfigureAwait(true);
            var image = (TileImage)FrameRenderer.CreateImage(pixels);
            if (ReferenceEquals(document, _reflow?.Document))
            {
                _reflowFigures[(block.PageIndex, block.Index)] = image;
                _reflowHost.ShowFigure(block, image.Image);
            }
        }
#pragma warning disable CA1031 // a figure that cannot be drawn keeps its name
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Error?.Invoke(this, new PdfViewErrorEventArgs(exception));
        }
    }

    /// <summary>Switches between the pages and the reading mode, keeping the reader's place.</summary>
    private async Task SwitchModeAsync(ViewMode mode)
    {
        Controller.SetPagesHidden(mode == ViewMode.Reflow); // the next frame reports that the page geometry went or came back (#817)
        if (mode == ViewMode.Reflow)
        {
            if (_reflow is null)
            {
                _reflow = new ReflowFlow(OnReflowPageRead);
                _reflowHost.Bind(_reflow.Items);
            }

            _reflowHost.Visible = true;
            _reflowHost.BringToFront();
            RestyleReflow();
            await EnterReflowAsync().ConfigureAwait(true);
        }
        else
        {
            _reflowHost.Visible = false;
            if (_reflow is { } flow && (uint)_reflowRow < (uint)flow.Items.Count && flow.Items[_reflowRow] is { Block.Bounds: { } bounds } row)
            {
                Controller.GoTo(new ViewTarget(row.PageIndex, PdfDestinationView.Xyz, null, bounds.Top, null, null, null));
            }
            else if (_reflow?.PageOf(_reflowRow) is >= 0 and int page)
            {
                Controller.GoToPage(page);
            }

            Focus();
        }

        _viewChanged?.Invoke(this, EventArgs.Empty);
    }

    private async Task EnterReflowAsync()
    {
        if (_reflow is not { } flow || CurrentSession is not { } session)
        {
            return;
        }

        (int page, PdfRectangle? area) = Controller.Zoom is { } zoom ? ReflowFlow.VisibleArea(zoom.Layout, zoom.Viewport) : (State.PageIndex, null);
        int block = await flow.EnterAsync(session, page, area).ConfigureAwait(true);
        _reflowRow = Math.Max(0, flow.IndexOf(page, block));
        if (_reflowRow < flow.Items.Count)
        {
            _reflowHost.ScrollTo(_reflowRow);
        }
    }

    /// <summary>The theme, the text scale or the culture changed: the rows are built again.</summary>
    private void RestyleReflow()
    {
        ThemeColors colors = ThemeColors.For(ActiveTheme);
        _reflowHost.BackColor = Opaque(colors.Chrome.Color);
        _reflowHost.ForeColor = Opaque(colors.ChromeText.Color);
        _reflowHost.RightToLeft = ((IDocumentViewer)this).IsRightToLeft() ? RightToLeft.Yes : RightToLeft.No;
        _reflowHost.AccessibleName = LocalText("reflow.name");
        if (_reflowHost.Visible)
        {
            // The rows hold the fonts of the old size; they are disposed with them.
            Font[] fonts = [.. _reflowFonts.Values];
            _reflowFonts.Clear();
            _reflowHost.Rebuild();
            foreach (Font font in fonts)
            {
                font.Dispose();
            }
        }

        _viewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnReflowPageRead(int pageIndex)
    {
        if (pageIndex < 0)
        {
            _reflowFigures.Clear(); // the pages changed
        }
    }

    /// <summary>The view shows another document: the reading mode follows it.</summary>
    private void FollowReflowSession()
    {
        if (_reflow?.Document is { } document && !ReferenceEquals(document.Session, CurrentSession))
        {
            _reflowFigures.Clear();
            _reflow.Detach();
            if (Reflowing)
            {
                _ = EnterReflowAsync();
            }
        }
    }

    private void OnReflowScrolled()
    {
        int first = _reflowHost.FirstVisibleRow();
        if (first >= 0 && first != _reflowRow && _reflow is { } flow)
        {
            _reflowRow = first;
            flow.Request(flow.PageOf(first));
            _viewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private bool ReflowGoToPage(int pageIndex)
    {
        if (!Reflowing || _reflow is not { } flow || (uint)pageIndex >= (uint)flow.PageCount)
        {
            return false;
        }

        flow.Request(pageIndex);
        _reflowRow = flow.IndexOf(pageIndex, 0);
        if (_reflowRow >= 0)
        {
            _reflowHost.ScrollTo(_reflowRow);
        }

        _viewChanged?.Invoke(this, EventArgs.Empty);
        return true;
    }

    private void DisposeReflow()
    {
        _reflow?.Dispose();
        _reflowTips.Dispose();
        foreach (Font font in _reflowFonts.Values)
        {
            font.Dispose();
        }

        _reflowFonts.Clear();
    }

    // The reading mode's fonts: the system's message box face at a size and style, one per size and style while the rows hold them.
    private Font ReflowFont(float size, FontStyle style)
    {
        size = MathF.Round(Math.Max(size, 1), 2);
        if (!_reflowFonts.TryGetValue((size, style), out Font? font))
        {
            FontFamily family = (SystemFonts.MessageBoxFont ?? DefaultFont).FontFamily;
            font = new Font(family, size, family.IsStyleAvailable(style) ? style : FontStyle.Regular, GraphicsUnit.Point);
            _reflowFonts[(size, style)] = font;
        }

        return font;
    }

    // Device-independent margins in the view's device pixels.
    private Padding Scaled(int left, int top, int right, int bottom) => new(Scaled(left), Scaled(top), Scaled(right), Scaled(bottom));

    private int Scaled(int units) => (int)Math.Round(units * (DeviceDpi > 0 ? DeviceDpi / 96.0 : 1));

    private static Color Opaque(Color color) => Color.FromArgb(255, color);

    // A color over a background at an opacity, as an opaque color (a label's text cannot be translucent).
    private static Color Blend(Color color, Color background, double opacity) => Color.FromArgb(
        (int)Math.Round((color.R * opacity) + (background.R * (1 - opacity))),
        (int)Math.Round((color.G * opacity) + (background.G * (1 - opacity))),
        (int)Math.Round((color.B * opacity) + (background.B * (1 - opacity))));

    /// <summary>
    /// The reading mode's list: a scrolling panel of rows the view builds, one per row of the flow, laid out in one column as wide as
    /// the panel. The flow's changes insert, replace and remove rows in place; rows keep their measured height until the width changes.
    /// </summary>
    internal sealed class ReflowList : Panel
    {
        private readonly PdfView _owner;
        private readonly List<Control> _rows = [];
        private readonly Dictionary<Control, (int Width, int Height)> _heights = [];
        private readonly RowLayout _layout = new();
        private ObservableCollection<ReflowItem>? _items;
        private int[] _tops = [];
        private int[] _bottoms = [];

        public ReflowList(PdfView owner)
        {
            _owner = owner;
            Visible = false;
            Dock = DockStyle.Fill;
            AutoScroll = true;
            DoubleBuffered = true;
            AccessibleRole = System.Windows.Forms.AccessibleRole.List;
        }

        public override LayoutEngine LayoutEngine => _layout;

        /// <summary>Gets the rows, in the flow's order (tests).</summary>
        public IReadOnlyList<Control> Rows => _rows;

        /// <summary>Follows the flow's rows.</summary>
        public void Bind(ObservableCollection<ReflowItem> items)
        {
            _items = items;
            items.CollectionChanged += OnItemsChanged;
            Rebuild();
        }

        /// <summary>Builds every row again (the theme, the text scale or the culture changed).</summary>
        public void Rebuild()
        {
            SuspendLayout();
            try
            {
                foreach (Control row in _rows)
                {
                    Controls.Remove(row);
                    row.Dispose();
                }

                _rows.Clear();
                _heights.Clear();
                if (_items is { } items)
                {
                    foreach (ReflowItem item in items)
                    {
                        Insert(_rows.Count, item);
                    }
                }
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        /// <summary>Shows a figure's image once it is drawn.</summary>
        public void ShowFigure(ReflowBlock block, System.Drawing.Image image)
        {
            if (_items is not { } items)
            {
                return;
            }

            for (int row = 0; row < items.Count && row < _rows.Count; row++)
            {
                if (ReferenceEquals(items[row].Block, block) && _rows[row] is ReflowFigure figure)
                {
                    figure.Image = image;
                    _heights.Remove(figure);
                    PerformLayout();
                    return;
                }
            }
        }

        /// <summary>Scrolls a row to the top.</summary>
        public void ScrollTo(int row)
        {
            if ((uint)row >= (uint)_rows.Count)
            {
                return;
            }

            PerformLayout();
            if (row < _tops.Length)
            {
                AutoScrollPosition = new Point(0, _tops[row]);
            }
        }

        /// <summary>The first row whose bottom is in view.</summary>
        public int FirstVisibleRow()
        {
            int offset = -AutoScrollPosition.Y;
            int low = 0;
            int high = _bottoms.Length - 1;
            int found = -1;
            while (low <= high)
            {
                int middle = (low + high) >>> 1;
                if (_bottoms[middle] > offset)
                {
                    found = middle;
                    high = middle - 1;
                }
                else
                {
                    low = middle + 1;
                }
            }

            return found;
        }

        protected override void OnScroll(ScrollEventArgs se)
        {
            base.OnScroll(se);
            _owner.OnReflowScrolled();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            _owner.OnReflowScrolled();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            PerformLayout();
        }

        private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            SuspendLayout();
            try
            {
                switch (e.Action)
                {
                    case NotifyCollectionChangedAction.Add when e.NewItems is { } added:
                        for (int i = 0; i < added.Count; i++)
                        {
                            Insert(e.NewStartingIndex + i, (ReflowItem)added[i]!);
                        }

                        break;
                    case NotifyCollectionChangedAction.Replace when e.NewItems is { } replaced:
                        for (int i = 0; i < replaced.Count; i++)
                        {
                            RemoveAt(e.NewStartingIndex + i);
                            Insert(e.NewStartingIndex + i, (ReflowItem)replaced[i]!);
                        }

                        break;
                    case NotifyCollectionChangedAction.Remove when e.OldItems is { } removed:
                        for (int i = 0; i < removed.Count; i++)
                        {
                            RemoveAt(e.OldStartingIndex);
                        }

                        break;
                    default:
                        Rebuild();
                        break;
                }
            }
            finally
            {
                ResumeLayout(true);
            }
        }

        private void Insert(int index, ReflowItem item)
        {
            Control row = _owner.BuildReflowRow(item);
            _rows.Insert(Math.Clamp(index, 0, _rows.Count), row);
            Controls.Add(row);
        }

        private void RemoveAt(int index)
        {
            if ((uint)index >= (uint)_rows.Count)
            {
                return;
            }

            Control row = _rows[index];
            _rows.RemoveAt(index);
            _heights.Remove(row);
            Controls.Remove(row);
            row.Dispose();
        }

        // A row's height at a width: measured once per width.
        private int RowHeight(Control row, int width)
        {
            if (_heights.TryGetValue(row, out (int Width, int Height) known) && known.Width == width)
            {
                return known.Height;
            }

            int height = row switch
            {
                ReflowTable table => table.Measure(width),
                ReflowFigure figure => figure.Measure(width),
                _ => row.GetPreferredSize(new Size(width, 0)).Height,
            };
            height = Math.Max(height, row.MinimumSize.Height);
            _heights[row] = (width, height);
            return height;
        }

        // Lays the rows out in one column as wide as the panel, from the top of the scrolled display rectangle.
        private void Arrange()
        {
            Rectangle display = DisplayRectangle;
            int width = Math.Max(1, ClientSize.Width);
            bool rightToLeft = RightToLeft == RightToLeft.Yes;
            if (_tops.Length != _rows.Count)
            {
                _tops = new int[_rows.Count];
                _bottoms = new int[_rows.Count];
            }

            int y = 0;
            for (int index = 0; index < _rows.Count; index++)
            {
                Control row = _rows[index];
                Padding margin = row.Margin;
                int rowWidth = Math.Max(1, width - margin.Horizontal);
                int height = RowHeight(row, rowWidth);
                _tops[index] = y;
                row.SetBounds(rightToLeft ? margin.Right : margin.Left, display.Y + y + margin.Top, rowWidth, height);
                y += margin.Vertical + height;
                _bottoms[index] = y;
            }

            AutoScrollMinSize = new Size(0, y);
        }

        private sealed class RowLayout : LayoutEngine
        {
            public override bool Layout(object container, LayoutEventArgs layoutEventArgs)
            {
                ((ReflowList)container).Arrange();
                return false;
            }
        }
    }

    /// <summary>A table of the reading mode: its cells in a grid that scrolls sideways when it is wider than the view.</summary>
    internal sealed class ReflowTable : Panel
    {
        public ReflowTable(TableLayoutPanel grid)
        {
            Grid = grid;
            AutoScroll = true;
            AccessibleRole = System.Windows.Forms.AccessibleRole.Table;
            Controls.Add(grid);
        }

        /// <summary>Gets the grid of cells (tests).</summary>
        public TableLayoutPanel Grid { get; }

        public int Measure(int width)
        {
            Size size = Grid.GetPreferredSize(Size.Empty);
            return size.Height + (size.Width > width ? SystemInformation.HorizontalScrollBarHeight : 0);
        }
    }

    /// <summary>A figure of the reading mode: its image, no wider than the view, and the note of a page shown as an image.</summary>
    internal sealed class ReflowFigure : Panel
    {
        private readonly PictureBox _picture;
        private readonly Label? _notice;

        public ReflowFigure(string name, Label? notice)
        {
            _picture = new PictureBox { SizeMode = PictureBoxSizeMode.Zoom, AccessibleName = name, AccessibleRole = System.Windows.Forms.AccessibleRole.Graphic, Size = Size.Empty };
            _notice = notice;
            AccessibleName = name;
            Controls.Add(_picture);
            if (notice is not null)
            {
                Controls.Add(notice);
            }
        }

        /// <summary>Gets or sets the figure's image.</summary>
        [DesignerSerializationVisibility(DesignerSerializationVisibility.Hidden)]
        public System.Drawing.Image? Image
        {
            get => _picture.Image;
            set => _picture.Image = value;
        }

        /// <summary>Gets the image's box (tests).</summary>
        public PictureBox Picture => _picture;

        public int Measure(int width)
        {
            int pictureWidth = 0;
            int pictureHeight = 0;
            if (_picture.Image is { Width: > 0 } image)
            {
                pictureWidth = Math.Min(image.Width, width);
                pictureHeight = (int)Math.Round(image.Height * (pictureWidth / (double)image.Width));
            }

            bool rightToLeft = RightToLeft == RightToLeft.Yes;
            _picture.SetBounds(rightToLeft ? width - pictureWidth : 0, 0, pictureWidth, pictureHeight);
            int height = pictureHeight;
            if (_notice is not null)
            {
                int noticeHeight = _notice.GetPreferredSize(new Size(width, 0)).Height;
                _notice.SetBounds(0, height, width, noticeHeight);
                height += noticeHeight;
            }

            return height;
        }
    }
}
