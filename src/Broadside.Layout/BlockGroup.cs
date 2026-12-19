using System.Globalization;
using Broadside.Diagnostics;

namespace Broadside.Layout.Flow;

/// <summary>
/// Blocks laid out one after the other as a unit: optionally kept on one page (<see cref="KeepTogether"/>) and optionally tagged as one
/// grouping element (<see cref="IsTagged"/>). By default the group adds no structure element, so its blocks are tagged as if they stood
/// in the flow directly.
/// </summary>
/// <remarks>ISO 32000-2 §14.8.4.4 (grouping structure types: a tagged group is a <c>Div</c> unless <see cref="FlowBlock.StructureType"/>
/// says otherwise) and §7.7.3.3 (pagination).</remarks>
public sealed class BlockGroup : FlowBlock
{
    /// <summary>The deepest nesting of groups and columns accepted.</summary>
    internal const int MaxDepth = 64;

    [ThreadStatic]
    private static int _depth;

    /// <summary>Creates a group of <paramref name="blocks"/>, structure type <c>Div</c> when tagged.</summary>
    /// <param name="blocks">The blocks, in order.</param>
    /// <exception cref="ArgumentNullException"><paramref name="blocks"/> or one of them is null.</exception>
    public BlockGroup(params IEnumerable<FlowBlock> blocks)
        : base("Div")
    {
        Blocks = Copy(blocks, nameof(blocks));
    }

    /// <summary>The blocks, in order.</summary>
    public IReadOnlyList<FlowBlock> Blocks { get; }

    /// <summary>
    /// Gets a value indicating whether the group stays on one page: when it does not fit below the cursor but fits on a new page, the page
    /// breaks before it. A group taller than a page breaks across pages anyway and records <see cref="LayoutDiagnostics.KeepTogetherTooTall"/>.
    /// </summary>
    public bool KeepTogether { get; init; }

    /// <summary>Gets a value indicating whether the group is tagged as one element of <see cref="FlowBlock.StructureType"/> holding its blocks;
    /// false (the default) adds no element.</summary>
    public bool IsTagged { get; init; }

    /// <summary>How far the group's blocks are indented from the left, in points (a Markdown block quote); 0 by default.</summary>
    internal double Indent { get; init; }

    /// <summary>How far the group's blocks are indented from the right, in points; 0 by default.</summary>
    internal double RightIndent { get; init; }

    /// <summary>The border, background and padding drawn around the group's blocks, or null for none.</summary>
    internal BoxDecoration? Decoration { get; init; }

    /// <summary>The width of the group's border box in points, or NaN for the width of the area it is laid out in.</summary>
    internal double Width { get; init; } = double.NaN;

    /// <summary>The least width of the border box in points; it wins over <see cref="MaxWidth"/>.</summary>
    internal double MinWidth { get; init; }

    /// <summary>The greatest width of the border box in points; infinity for none.</summary>
    internal double MaxWidth { get; init; } = double.PositiveInfinity;

    /// <summary>The least height of the border box in points, across all the pages it spans.</summary>
    internal double MinHeight { get; init; }

    /// <summary>The greatest height of the border box in points, for a box on one page; infinity for none.</summary>
    internal double MaxHeight { get; init; } = double.PositiveInfinity;

    /// <summary>Gets whether the group is laid out as a box: decorated, sized, or both.</summary>
    private bool IsBox => Decoration is not null || !double.IsNaN(Width) || MinWidth > 0 || MaxWidth < double.PositiveInfinity || MinHeight > 0
        || MaxHeight < double.PositiveInfinity;

    internal override void ValidateVertical(int index)
    {
        foreach (FlowBlock block in Blocks)
        {
            block.ValidateVertical(index);
        }
    }

    internal override void Validate(int index)
    {
        _depth++;
        try
        {
            if (_depth > MaxDepth)
            {
                throw new ArgumentException($"The group of block {index} nests more than {MaxDepth} levels deep (or contains itself).");
            }

            foreach (FlowBlock block in Blocks)
            {
                block.Validate(index);
            }
        }
        finally
        {
            _depth--;
        }
    }

    internal override ContentWidths MeasureWidths(FlowServices services)
    {
        ContentWidths widths = Widest(Blocks, services);
        if (IsBox)
        {
            BoxDecoration decoration = Decoration ?? BoxDecoration.None;
            double insets = decoration.InsetLeft + decoration.InsetRight;
            widths = double.IsNaN(Width) ? new(widths.Min + insets, widths.Max + insets) : new(Width, Width);
            widths = new(UsedWidth(widths.Min), UsedWidth(widths.Max));
        }

        double indents = Indent + RightIndent;
        return indents > 0 ? new(widths.Min + indents, widths.Max + indents) : widths;
    }

    internal override void LayOut(FlowContext context)
    {
        if (KeepTogether)
        {
            KeepOnOnePage(context);
        }

        if (IsTagged)
        {
            context.BeginBlock(this);
        }

        if (Indent > 0)
        {
            context.PushIndent(Indent);
        }

        if (RightIndent > 0)
        {
            context.PushRightIndent(RightIndent);
        }

        if (IsBox)
        {
            LayOutBox(context);
        }
        else
        {
            context.LayOutBlocks(Blocks);
        }

        if (RightIndent > 0)
        {
            context.PopRightIndent();
        }

        if (Indent > 0)
        {
            context.PopIndent();
        }

        if (IsTagged)
        {
            context.EndBlock();
        }
    }

    /// <summary>The widest least and preferred widths of <paramref name="blocks"/>.</summary>
    internal static ContentWidths Widest(IReadOnlyList<FlowBlock> blocks, FlowServices services)
    {
        double min = 0;
        double max = 0;
        foreach (FlowBlock block in blocks)
        {
            ContentWidths content = block.MeasureWidths(services);
            min = Math.Max(min, content.Min);
            max = Math.Max(max, content.Max);
        }

        return new(min, max);
    }

    /// <summary>Copies <paramref name="blocks"/>, refusing a null one.</summary>
    internal static FlowBlock[] Copy(IEnumerable<FlowBlock> blocks, string name)
    {
        ArgumentNullException.ThrowIfNull(blocks, name);
        FlowBlock[] array = [.. blocks];
        foreach (FlowBlock block in array)
        {
            ArgumentNullException.ThrowIfNull(block, name);
        }

        return array;
    }

    /// <summary><paramref name="width"/> limited by <see cref="MaxWidth"/> and then <see cref="MinWidth"/> (CSS 2.1 §10.4).</summary>
    private double UsedWidth(double width) => Math.Max(Math.Min(width, MaxWidth), MinWidth);

    /// <summary>The height the group takes from the cursor on one page of any size (its box with its decoration, when it is one).</summary>
    private double Height(FlowContext context, bool continuing)
    {
        if (!IsBox)
        {
            return context.MeasureHeight(Blocks, continuing);
        }

        BoxGeometry box = Geometry(context, indented: false);
        using var region = new FlowContext(context, box.ContentLeft, box.ContentRight, 0, [Unbounded], -1);
        region.Advance(0);
        region.LayOutBlocks(Blocks);
        region.ClearFloats();
        double height = box.Decoration.InsetTop + (region.Top - region.ContentBottom) + box.Decoration.InsetBottom;
        return Math.Max(Math.Min(height, MaxHeight), MinHeight);
    }

    /// <summary>The height of a virtual page that never breaks.</summary>
    private const double Unbounded = 1e9;

    /// <summary>
    /// Where the box and its content go across the area <paramref name="context"/> lays out in: the group's indents already pushed when
    /// <paramref name="indented"/>, else still to apply (measuring before the layout pushes them).
    /// </summary>
    private BoxGeometry Geometry(FlowContext context, bool indented)
    {
        BoxDecoration decoration = Decoration ?? BoxDecoration.None;
        double available = indented ? context.Width : context.Width - Indent - RightIndent;
        double width = UsedWidth(double.IsNaN(Width) ? available : Width);
        width = Math.Max(width, decoration.InsetLeft + decoration.InsetRight + 1);
        double x = indented ? context.Left : context.Left + Indent;
        double contentLeft = x + decoration.InsetLeft;
        return new BoxGeometry(decoration, x, width, contentLeft, Math.Max(contentLeft + 1, x + width - decoration.InsetRight));
    }

    /// <summary>
    /// Lays the group out as a box: its blocks in a region inside the border and padding, the decoration painted under them. A box that
    /// does not fit below the cursor is sliced across pages (CSS Fragmentation Level 3, <c>box-decoration-break: slice</c>): the blocks
    /// are measured on virtual pages as tall as the room left on this page and on fresh pages, then drawn one fragment per page, each on
    /// top of its part of the decoration. The page breaks first when not even the first line of the content fits below the cursor.
    /// </summary>
    private void LayOutBox(FlowContext context)
    {
        context.EnsureRoom(0);
        BoxGeometry box = Geometry(context, indented: true);
        BoxDecoration decoration = box.Decoration;
        double top = decoration.InsetTop;
        double bottom = decoration.InsetBottom;
        double[] heights;
        int fragments;
        double last;
        while (true)
        {
            double room = context.CursorY - context.Bottom;
            heights = [Math.Max(room - top - bottom, 1), Math.Max(context.NextPageHeight - bottom, 1)];
            using var region = new FlowContext(context, box.ContentLeft, box.ContentRight, 0, heights, -1);
            region.Advance(0);
            region.WatchAdvance();
            region.LayOutBlocks(Blocks);
            region.ClearFloats();
            fragments = region.PageCount;
            last = region.Top - region.ContentBottom;
            bool startsLater = region.FirstAdvancePage > 0 || (region.OverflowedFirstPage && fragments > 1);
            if (!context.AtPageTop && (startsLater || room - top - bottom <= 0))
            {
                // Not even the first line fits below the cursor: the box starts on the next page.
                context.BreakPage();
                continue;
            }

            break;
        }

        double drawn = 0;
        for (int fragment = 0; fragment < fragments; fragment++)
        {
            if (fragment > 0)
            {
                context.BreakPage();
            }

            bool openTop = fragment > 0;
            bool openBottom = fragment < fragments - 1;
            double boxTop = context.CursorY;
            double height;
            if (openBottom)
            {
                height = boxTop - context.Bottom;
            }
            else
            {
                height = (openTop ? 0 : top) + last + bottom;
                double total = drawn + height;
                double wanted = fragments == 1 ? Math.Max(Math.Min(total, MaxHeight), MinHeight) : Math.Max(total, MinHeight);
                if (wanted > total)
                {
                    // min-height: the box grows down to the bottom of the page at most; space below it is not worth a page of its own.
                    height = Math.Max(height, Math.Min(height + wanted - total, boxTop - context.Bottom));
                }
                else
                {
                    height += wanted - total;
                }
            }

            if (fragment == 0)
            {
                context.PlaceMarkersAtTop();
            }

            decoration.Paint(context, box.X, boxTop, box.Width, height, openTop, openBottom);
            using (var region = new FlowContext(context, box.ContentLeft, box.ContentRight, openTop ? boxTop : boxTop - top, heights, fragment))
            {
                region.Advance(0);
                region.LayOutBlocks(Blocks);
                region.ClearFloats();
            }

            context.Advance(height);
            drawn += height;
        }
    }

    /// <summary>A box's decoration, its left edge and border-box width, and the left and right edges of its content.</summary>
    private readonly record struct BoxGeometry(BoxDecoration Decoration, double X, double Width, double ContentLeft, double ContentRight);

    /// <summary>Breaks the page first when the group does not fit below the cursor but fits on a new page; records a diagnostic when it fits on no page.</summary>
    private void KeepOnOnePage(FlowContext context)
    {
        context.EnsureRoom(0);
        double page = context.Top - context.Bottom;
        if (!context.AtPageTop)
        {
            if (Height(context, continuing: true) <= context.CursorY - context.Bottom + 1e-9)
            {
                return;
            }

            page = context.NextPageHeight;
        }

        double height = Height(context, continuing: false);
        if (height <= page + 1e-9)
        {
            if (!context.AtPageTop)
            {
                context.BreakPage();
            }

            return;
        }

        if (context.Drawing)
        {
            context.Diagnostics.Add(new Diagnostic(
                LayoutDiagnostics.KeepTogetherTooTall.Name,
                DiagnosticSeverity.Warning,
                string.Create(CultureInfo.InvariantCulture, $"A group kept together is {height:0.##} points tall, taller than the {page:0.##}-point body of a page; it breaks across pages.")));
        }
    }
}
