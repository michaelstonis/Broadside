using System.Diagnostics;
using Broadside.Forms;
using Broadside.Graphics;
using Broadside.Rendering;

namespace Broadside.Viewer;

/// <summary>
/// A shell's logic, free of any UI framework type: it maps pointers (mouse, touch, pen), the wheel and key names onto the viewer core
/// (<see cref="InputModel"/>, <see cref="TextSelection"/>, <see cref="AnnotationLayer"/>, <see cref="AccessibilityBridge"/>,
/// <see cref="DocumentSearch"/>) and composes frames from the <see cref="TileScheduler"/>'s tiles for the view.
/// </summary>
/// <remarks>
/// One controller for the shells (#851). This file holds the members every shell but the Blazor one compiles unchanged: the state, the
/// navigation and zoom commands, the form-field editor's commits, the page loading, the viewport report and the coordinate
/// conversions. What a shell does its own way (how it opens a document, routes pointers and keys, composes and presents a frame,
/// and closes) is in another part of this class: <c>ViewerController.Frames.cs</c> beside this file for the WPF and Windows Forms
/// shells, and the shell's own <c>ViewerController.cs</c> for the WinUI, Uno, .NET MAUI and Avalonia shells. The file is compiled
/// into each shell's assembly, where the shell's namespace is imported, so <c>IViewerHost</c>, <c>PdfViewState</c> and the frame are
/// that shell's. The input model owns the gestures (#213); this class only routes pointers to the annotation layer, the text
/// selection or the input model. Pointer coordinates arrive in device-independent units; frames are in device pixels. All members
/// run on the UI thread.
/// </remarks>
internal sealed partial class ViewerController : IDisposable
{
    // The kinds of compare change drawn, in drawing order: whole pages under the words on them (#680).
    private static readonly CompareChangeKind[] CompareKinds =
    [
        CompareChangeKind.PageInserted, CompareChangeKind.PageDeleted, CompareChangeKind.VisualOnly,
        CompareChangeKind.Replaced, CompareChangeKind.Inserted, CompareChangeKind.Deleted,
    ];

    internal static readonly TimeSpan FrameBudget = TimeSpan.FromMilliseconds(8);
    internal static readonly TimeSpan LongPress = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan IdleFrame = TimeSpan.FromMilliseconds(4);
    private static readonly TimeSpan RelayoutInterval = TimeSpan.FromMilliseconds(250);
    private const double TouchSlop = 10;
    private const double HandleReach = 28;
    private const double HandleRadius = 7;
    private const DisplayLayers OverlayLayers = DisplayLayers.Annotations | DisplayLayers.FormFields;
    private const DisplayLayers AllLayers = DisplayLayers.Content | OverlayLayers;

    private readonly IViewerHost _host;
    private readonly SynchronizationContext? _ui;
    private int _wakePosted;
    private readonly TimeProvider _time;
    private readonly CancellationTokenSource _closing = new();
    private readonly HashSet<int> _requested = [];
    private readonly List<int> _accessiblePages = [];
    private FramePart[] _parts = new FramePart[64];
    private VisiblePage[] _visible = new VisiblePage[8];
    private Quad[] _quads = new Quad[64];
    private DocumentComparison? _comparison; // a compare view's highlights over this view's pages (#680)
    private DocumentSide _comparisonSide;
    private double _width;
    private double _height;
    private double _ratio = 1;
    private DocumentSession? _session;
    private bool _ownsSession;
    private int _generation;
    private PageMetrics[] _metrics = [];
    private bool _metricsDirty;
    private long _lastRelayout;
    private PageLayoutOptions? _layoutOptions;
    private TileScheduler? _scheduler;
    private ProgressiveZoom? _zoom;
    private InputModel? _input;
    private TextSelection? _selection;
    private AnnotationLayer? _annotations;
    private AnnotationTools? _tools;
    private MeasureTools? _measure;
    private FormDesigner? _designer;
    private long _designPointer = -1;
    private ContentEditing? _content;
    private readonly LayoutRectangle[] _contentHandles = new LayoutRectangle[ContentEditing.HandleCount];
    private long _toolPointer = -1;
    private SigningFlow? _signing;
    private long? _placementPointer;
    private FormFilling? _filling;
    private AccessibilityBridge? _bridge;
    private DocumentSearch? _search;
    private ColorFilter? _colorFilter;
    private bool _showAnnotations = true;
    private bool _interacted;
    private bool _frameRequested;
    private PointerMode _mode;
    private int _panPointers;
    private long _selectPointer = -1;
    private FieldEditor? _editor;
    private LayoutRectangle _editorBounds;
    private PdfViewState _state;
    private Viewport _reportedViewport;
    private PageLayout? _reportedLayout;
    private double _reportedRatio;
    private bool _pagesHidden;
    private int _pendingLoads;
    private bool _keyboardFocus;
    private bool _mouseHover;
    private bool _disposed;

    // Touch: a press that stays put on text turns into a word selection after LongPress.
    private long _pressId = -1;
    private long _pressTime;
    private double _pressX;
    private double _pressY;
    private bool _pressOnText;

    // Selection handles (touch), in DIPs; valid after a frame drew them.
    private bool _handlesShown;

    private enum PointerMode
    {
        None,
        Pan,
        Select,
        Handle,
        Annotation,
        Tool,
        Design,
        Content,
    }

    public bool AllowAnnotationEditing { get; set; }

    /// <summary>Receives the tile scheduler's trace (diagnostics and tests); set before opening.</summary>
    public Action<TileSchedulerEvent>? SchedulerObserver { get; set; }

    public DocumentSession? Session => _session;

    public TextSelection? Selection => _selection;

    public DocumentSearch? Search => _search;

    public AnnotationLayer? Annotations => _annotations;

    /// <summary>The annotation tools of the open document (#637): pointer input goes to them first while one is active.</summary>
    public AnnotationTools? Tools => _tools;

    /// <summary>The form designer of the open document (#678): pointer and key input go to it first while it designs.</summary>
    public FormDesigner? Designer => _designer;

    /// <summary>The measurement tools of the open document (#667): they draw through <see cref="Tools"/>, so pointer input reaches them the same way.</summary>
    public MeasureTools? Measure => _measure;

    /// <summary>What the measurement tools ask for a calibration line's real length (the view's dialog), set on each document's tools.</summary>
    public Func<MeasureCalibrationEventArgs, Task<MeasureScale?>>? CalibrationPrompt { get; set; }
    /// <summary>Gets the content-editing mode (#679): set <see cref="Viewer.ContentEditing.IsEditing"/> to edit text, images and paths in place.</summary>
    public ContentEditing? ContentEditing => _content;

    /// <summary>Gets the signing flow of the open document (#639), or null.</summary>
    public SigningFlow? Signing => _signing;

    /// <summary>Raised when the user activates an unsigned signature field: the view opens its signature dialog (#639).</summary>
    public event EventHandler<SignaturePlacementEventArgs>? SignatureFieldRequested;

    /// <summary>Raised before the first change to a signed document's content (#807): the view asks the user, or its app does.</summary>
    public event EventHandler<SignedDocumentEditingEventArgs>? SignedDocumentEditing;

    /// <summary>Raised when a placement the signature dialog started ends on a page (#639).</summary>
    public event EventHandler<SignaturePlacementEventArgs>? SignaturePlaced;

    /// <summary>
    /// Raised after a frame that shows the pages somewhere else than the frame before it (#817): the viewport, the page layout or
    /// the open document changed, so <see cref="TryGetPagePoint"/> and <see cref="TryGetPageTransform"/> may answer differently.
    /// </summary>
    public event EventHandler? ViewportChanged;

    /// <summary>The form filling of the open document (#218): Tab order, one commit per edit through the form API.</summary>
    public FormFilling? Forms => _filling;

    public AccessibilityBridge? Bridge => _bridge;

    public InputModel? Input => _input;

    public ProgressiveZoom? Zoom => _zoom;

    public TileScheduler? Scheduler => _scheduler;

    public FieldEditor? Editor => _editor;

    public IReadOnlyList<int> AccessiblePages => _accessiblePages;

    public PdfViewState State => _state;

    /// <summary>Whether visible pages' text, links and accessibility nodes are still loading.</summary>
    internal bool IsLoadingPages => _pendingLoads > 0;

    public double PixelRatio => _ratio;

    public void SetShowAnnotations(bool show)
    {
        _showAnnotations = show;
        if (!show)
        {
            Surface.ExpireStale(all: true);
        }

        _scheduler?.SetLayers(show ? AllLayers : DisplayLayers.Content);
        Wake();
    }

    /// <summary>
    /// Sets the color filter of the open document and of those opened later; null keeps each session's own. A change draws every
    /// tile again from the cached display lists (spec #33 viewer capability 9, #219).
    /// </summary>
    public void SetColorFilter(ColorFilter? filter)
    {
        _colorFilter = filter;
        if (filter is { } value && _session is { } session && session.ColorFilter != value)
        {
            session.ColorFilter = value;
            Redraw();
        }
    }

    public void SetLayoutOptions(PageLayoutOptions? options)
    {
        if (Same(options, _layoutOptions))
        {
            return;
        }

        _layoutOptions = CopyLayout(options);
        if (_scheduler is null || _zoom is null || _input is null)
        {
            return;
        }

        int page = _input.CurrentPage;
        PageLayout layout = PageLayout.Create(_metrics, _layoutOptions);
        _scheduler.SetLayout(layout);
        Viewport viewport = _zoom.Viewport;
        double zoom = layout.GetZoom(ZoomMode.FitWidth, viewport.Width, viewport.Height, page, _input.ActualSize);
        _zoom.SetViewport(layout.Clamp(layout.ScrollTo(viewport with { Zoom = zoom }, page)));
        Wake();
    }

    // ---- Navigation ----

    /// <summary>
    /// Signs the open document digitally and opens the signed file in its place, at the same page and zoom (#639). A failure (the
    /// signer's, or a refusal) is thrown with the document unchanged; the view reports it through its Error event.
    /// </summary>
    public async Task SignAsync(Broadside.Signatures.IPdfSigner signer, SigningRequest request, ViewerOptions? options, CancellationToken cancellationToken)
    {
        SigningFlow signing = _signing ?? throw new InvalidOperationException("No document is open.");
        (int page, double zoom) = (_state.PageIndex, _state.Zoom);
        byte[] signed;
        using (var output = new System.IO.MemoryStream())
        {
            await signing.SignAsync(output, signer, request, cancellationToken).ConfigureAwait(true);
            signed = output.ToArray();
        }

        await OpenAsync(_ => Task.FromResult(DocumentSession.Open(signed, options ?? new ViewerOptions())), ownsSession: true, _layoutOptions).ConfigureAwait(true);
        GoToPage(page);
        if (zoom > 0 && _state.Zoom > 0 && Math.Abs(zoom - _state.Zoom) > 1e-9)
        {
            ZoomBy(zoom / _state.Zoom);
        }
    }

    /// <summary>The redaction mode of the open document (#653): the tools' Redact tool and the search panel mark through it.</summary>
    public RedactionSession? Redaction => _tools?.Redaction;

    /// <summary>
    /// Applies the redaction marks, writes the redacted file to <paramref name="output"/> (a full save, never an incremental update) and
    /// opens it in place of the document, at the same page and zoom (#653). A failure is thrown with nothing opened.
    /// </summary>
    public async Task<RedactionResult> ApplyRedactionsAsync(System.IO.Stream output, ViewerOptions? options, CancellationToken cancellationToken)
    {
        RedactionSession redaction = Redaction ?? throw new InvalidOperationException("No document is open.");
        (int page, double zoom) = (_state.PageIndex, _state.Zoom);
        byte[] redacted;
        RedactionResult result;
        using (var file = new System.IO.MemoryStream())
        {
            result = await redaction.ApplyAsync(file, cancellationToken).ConfigureAwait(true);
            redacted = file.ToArray();
        }

        await output.WriteAsync(redacted, cancellationToken).ConfigureAwait(true);
        await OpenAsync(_ => Task.FromResult(DocumentSession.Open(redacted, options ?? new ViewerOptions())), ownsSession: true, _layoutOptions).ConfigureAwait(true);
        GoToPage(page);
        if (zoom > 0 && _state.Zoom > 0 && Math.Abs(zoom - _state.Zoom) > 1e-9)
        {
            ZoomBy(zoom / _state.Zoom);
        }

        return result;
    }

    public void GoToPage(int pageIndex)
    {
        _interacted = true;
        _input?.GoToPage(pageIndex);
        Wake();
    }

    public void NextPage()
    {
        _interacted = true;
        _input?.NextPage();
        Wake();
    }

    public void PreviousPage()
    {
        _interacted = true;
        _input?.PreviousPage();
        Wake();
    }

    public void ZoomTo(ZoomMode mode)
    {
        _interacted = true;
        _input?.ZoomTo(mode);
        Wake();
    }

    public void ZoomBy(double factor)
    {
        if (_zoom is not null)
        {
            _interacted = true;
            _zoom.ZoomBy(factor, _width * _ratio / 2, _height * _ratio / 2);
            Wake();
        }
    }

    /// <summary>Shows a resolved destination (an outline entry's target, a named destination): its page, zoom and position (#632).</summary>
    public void GoTo(ViewTarget target)
    {
        if (_zoom is not null && _input is not null)
        {
            _interacted = true;
            _zoom.SetViewport(target.GetViewport(_zoom.Layout, _input.Viewport, _input.ActualSize, _zoom.MinZoom, _zoom.MaxZoom));
            Wake();
        }
    }

    // ---- Input ----

    /// <summary>Sets the view's size in device-independent units and its pixels per unit. The first real size shows the top of page 1.</summary>
    public void Resize(double width, double height, double pixelRatio)
    {
        if (width <= 0 || height <= 0 || pixelRatio <= 0 || (width == _width && height == _height && pixelRatio == _ratio))
        {
            return;
        }

        bool fitWidth = _input is not null && _zoom is not null && IsAtFitWidth();
        _width = width;
        _height = height;
        _ratio = pixelRatio;
        if (_input is null || _zoom is null)
        {
            Wake();
            return;
        }

        _input.PixelRatio = pixelRatio;
        _input.Resize(width, height);
        if (!_interacted)
        {
            _zoom.SetViewport(InitialViewport(_zoom.Layout));
        }
        else if (fitWidth)
        {
            // Keep fit-width across a resize: the old tiles stay on screen, scaled, until sharp ones arrive.
            Viewport viewport = _zoom.Viewport;
            double zoom = _zoom.Layout.GetZoom(ZoomMode.FitWidth, viewport.Width, viewport.Height, _input.CurrentPage, _input.ActualSize);
            _zoom.ZoomTo(zoom, 0, 0);
        }

        Wake();
    }

    public void PointerCancel(long pointerId)
    {
        if (pointerId == _placementPointer)
        {
            _placementPointer = null;
            _signing?.CancelPlacement();
            return;
        }

        switch (_mode)
        {
            case PointerMode.Annotation:
                _annotations?.PointerCancel();
                _mode = PointerMode.None;
                break;
            case PointerMode.Content when pointerId == _toolPointer:
                _content?.PointerCancel();
                _mode = PointerMode.None;
                _toolPointer = -1;
                break;
            case PointerMode.Tool when pointerId == _toolPointer:
                _tools?.PointerCancel();
                _mode = PointerMode.None;
                _toolPointer = -1;
                break;
            case PointerMode.Design when pointerId == _designPointer:
                _designer?.PointerCancel();
                _mode = PointerMode.None;
                _designPointer = -1;
                break;
            case PointerMode.Pan:
                _input?.PointerCancel(pointerId);
                _pressId = pointerId == _pressId ? -1 : _pressId;
                if (--_panPointers <= 0)
                {
                    _mode = PointerMode.None;
                }

                break;
            case PointerMode.Select or PointerMode.Handle when pointerId == _selectPointer:
                _mode = PointerMode.None;
                _selectPointer = -1;
                break;
        }

        Wake();
    }

    public void Wheel(double deltaX, double deltaY, WheelDeltaMode mode, InputModifiers modifiers, double x, double y)
    {
        if (_input is null)
        {
            return;
        }

        _interacted = true;
        _input.Wheel(deltaX, deltaY, mode, modifiers, x, y);
        Wake();
    }

    /// <summary>A key press, named as DOM <c>KeyboardEvent.key</c> names it ("ArrowDown", "PageUp", " ", "a"); returns whether the viewer used it.</summary>
    public bool KeyDown(string key, InputModifiers modifiers)
    {
        if (key == "Escape" && _signing is { IsPlacing: true } placement)
        {
            placement.CancelPlacement(); // Escape abandons a signature placement (#639)
            return true;
        }

        ArgumentNullException.ThrowIfNull(key);
        if (_input is null)
        {
            return false;
        }

        bool shift = (modifiers & InputModifiers.Shift) != 0;
        bool command = (modifiers & (InputModifiers.Control | InputModifiers.Meta)) != 0;
        if (!command && _designer is { IsDesigning: true } designer && designer.KeyDown(DesignKey(key), modifiers))
        {
            // Arrows nudge the selected widget, Delete removes it, Escape steps back (#678).
            _interacted = true;
            Wake();
            return true;
        }

        bool handled = HandleKey(key, shift, command, modifiers);
        if (handled)
        {
            _interacted = true;
            Wake();
        }

        return handled;
    }

    /// <summary>
    /// The selected text (null when nothing is selected); pages the selection spans load first. A copy the document's closing
    /// overtakes while those pages load (another document opened, the view disposed) has nothing left to copy: it returns null rather
    /// than throwing into the host's click handler.
    /// </summary>
    public async Task<string?> GetSelectedTextAsync()
    {
        if (_selection is not { IsEmpty: false } selection)
        {
            return null;
        }

        try
        {
            return await selection.GetTextAsync(_closing.Token).ConfigureAwait(true);
        }
        catch (Exception exception) when ((exception is OperationCanceledException or ObjectDisposedException)
            && (!ReferenceEquals(selection, _selection) || _closing.IsCancellationRequested))
        {
            // The document closed under the copy and its session stopped the page loads.
            return null;
        }
    }

    /// <summary>
    /// Ends the edit of the editor's field (focus loss, Enter): the form filling writes it once through the form API when it differs
    /// from the field's value, which regenerates the field's appearance and redraws only its overlay tiles.
    /// </summary>
    public bool CommitFieldEdit()
    {
        if (_editor is { Kind: FieldEditorKind.ContentText })
        {
            // The block's text is replaced as one step of the edit history (#679).
            bool replaced = _content?.CommitTextEdit() is { Applied: true };
            Wake();
            return replaced;
        }

        if (_editor is { Kind: FieldEditorKind.FreeText })
        {
            // The free text's text goes to Contents as one step of the edit history (#752).
            bool committed = _tools?.CommitEdit() ?? false;
            Wake();
            return committed;
        }

        bool done = _filling?.Commit() ?? false;
        Wake();
        return done;
    }

    /// <summary>Sets the editor's text and ends the edit (the text a native editor holds when it closes).</summary>
    public bool CommitFieldText(string? text)
    {
        if (_editor is { Kind: FieldEditorKind.ContentText })
        {
            _content?.SetEditText(text ?? string.Empty);
            return CommitFieldEdit();
        }

        if (_editor is { Kind: FieldEditorKind.FreeText })
        {
            _tools?.SetEditText(text ?? string.Empty);
            return CommitFieldEdit();
        }

        if (_filling is null || _editor is null || _filling.Target != _editor.Target)
        {
            return false;
        }

        _filling.SetText(text ?? string.Empty);
        return CommitFieldEdit();
    }

    /// <summary>Picks option <paramref name="index"/> of the editor's choice field and ends the edit.</summary>
    public bool CommitFieldChoice(int index)
    {
        if (_filling is null || _editor is not { Kind: FieldEditorKind.Choice } editor || _filling.Target != editor.Target)
        {
            return false;
        }

        _filling.SetSelectedOptions([index]);
        return CommitFieldEdit();
    }

    /// <summary>Closes the editor (focus leaves the field).</summary>
    public void EndFieldEdit()
    {
        if (_annotations?.Focused is not null)
        {
            _annotations.Focus(null);
        }

        UpdateEditor();
        Wake();
    }

    private void WakeFromWorker()
    {
        Volatile.Write(ref _wakePosted, 0);
        Wake();
    }

    private void Wake()
    {
        if (!_frameRequested && !_disposed)
        {
            _frameRequested = true;
            _host.RequestFrame();
        }
    }

    private bool CheckLongPress()
    {
        if (_pressId < 0 || !_pressOnText || _mode != PointerMode.Pan || _panPointers != 1)
        {
            return false;
        }

        if (_time.GetElapsedTime(_pressTime) < LongPress)
        {
            return true;
        }

        long pointer = _pressId;
        _pressId = -1;
        if (!TryGetPagePoint(_pressX, _pressY, out PagePoint point))
        {
            return false;
        }

        // The press becomes a selection: the input model forgets the pointer (it never panned: it stayed inside the slop).
        _input!.PointerCancel(pointer);
        _panPointers = 0;
        _selection!.Begin(point, SelectionGranularity.Word);
        _selectPointer = pointer;
        _mode = PointerMode.Select;
        return false;
    }

    private void Relayout()
    {
        _metricsDirty = false;
        _lastRelayout = Stopwatch.GetTimestamp();
        PageLayout previous = _zoom!.Layout;
        PageLayout layout = PageLayout.Create(_metrics, _layoutOptions);
        _scheduler!.SetLayout(layout);
        _zoom.SetViewport(_interacted ? layout.Anchor(previous, _zoom.Viewport) : InitialViewport(layout));
    }

    private async Task SweepMetricsAsync(DocumentSession session, int generation)
    {
        for (int i = 1; i < _metrics.Length; i++)
        {
            PageMetrics metrics;
            try
            {
                metrics = await session.GetPageMetricsAsync(i, _closing.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
#pragma warning disable CA1031 // a page that cannot be read keeps its placeholder size; its tiles report the failure
            catch (Exception)
#pragma warning restore CA1031
            {
                continue;
            }

            if (generation != _generation)
            {
                return;
            }

            if (metrics != _metrics[i])
            {
                _metrics[i] = metrics;
                _metricsDirty = true;
                Wake();
            }
        }
    }

    private bool RequestPageLoad(in Viewport viewport, bool start)
    {
        PageLayout layout = _zoom!.Layout;
        int count = VisiblePages(layout, viewport);
        foreach (VisiblePage page in _visible.AsSpan(0, count))
        {
            if (_requested.Contains(page.PageIndex))
            {
                continue;
            }

            if (!start)
            {
                return true;
            }

            _requested.Add(page.PageIndex);
            _ = ReadPageAsync(page.PageIndex, _generation);
            start = false;
        }

        return false;
    }

    private void OnAccessibilityChange(AccessibilityChange change)
    {
        if (change.Kind != AccessibilityChangeKind.BoundsChanged)
        {
            _host.AccessibilityChanged(change);
        }
    }

    private void OnActionRequested(object? sender, ViewerActionEventArgs e)
    {
        // Destinations inside the document are followed; URIs, launches and scripts go to the host and are never performed here.
        if (e.Destination is { } destination && _zoom is not null && _input is not null)
        {
            _zoom.SetViewport(AnnotationLayer.GetDestinationViewport(destination, _zoom.Layout, _input.Viewport));
        }
        else if (e.PageIndex is int page && e.Uri is null)
        {
            _input?.GoToPage(page);
        }

        _host.ActionRequested(e);
        Wake();
    }

    private void OnToolsEditingChanged(object? sender, EventArgs e)
    {
        UpdateEditor();
        Wake();
    }

    private void PlaceEditor(in Viewport viewport)
    {
        if (_editor is { Kind: FieldEditorKind.ContentText, Content: { } block } && _content is { } content && _zoom is not null)
        {
            LayoutRectangle area = content.GetScreenRectangle(block, _zoom.Layout, viewport);
            if (area != _editorBounds)
            {
                _editorBounds = area;
                _host.EditorMoved(area.X / _ratio, area.Y / _ratio, area.Width / _ratio, area.Height / _ratio);
            }

            return;
        }

        if (_editor is null || _annotations is null || _annotations.GetCount(_editor.Target.PageIndex) <= _editor.Target.Index)
        {
            return;
        }

        LayoutRectangle box = _annotations.GetScreenRectangle(_editor.Target, _zoom!.Layout, viewport);
        if (box != _editorBounds)
        {
            _editorBounds = box;
            _host.EditorMoved(box.X / _ratio, box.Y / _ratio, box.Width / _ratio, box.Height / _ratio);
        }
    }

    private static InputKey DesignKey(string key) => key switch
    {
        "ArrowLeft" => InputKey.ArrowLeft,
        "ArrowRight" => InputKey.ArrowRight,
        "ArrowUp" => InputKey.ArrowUp,
        "ArrowDown" => InputKey.ArrowDown,
        "Delete" => InputKey.Delete,
        "Backspace" => InputKey.Backspace,
        "Escape" => InputKey.Escape,
        _ => InputKey.None,
    };

    private int VisiblePages(PageLayout layout, in Viewport viewport)
    {
        int count = layout.GetVisiblePages(viewport, _visible);
        if (count > _visible.Length)
        {
            _visible = new VisiblePage[count * 2];
            count = layout.GetVisiblePages(viewport, _visible);
        }

        return Math.Min(count, _visible.Length);
    }

    // Ctrl+Z (Cmd+Z) undoes the latest edit, Ctrl+Y and Ctrl+Shift+Z redo (#638); typing not yet committed is abandoned first.

    private bool UndoKey(bool redo)

    {

        if (_annotations?.History is not { } history)

        {

            return false;

        }


        if (!redo && _filling is { IsDirty: true } filling)

        {

            return filling.Cancel();

        }


        return redo ? history.Redo() : history.Undo();

    }

    private async Task CopyAsync()
    {
        try
        {
            string? text = await GetSelectedTextAsync().ConfigureAwait(true);
            if (!string.IsNullOrEmpty(text))
            {
                _host.CopyText(text);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static AccessibleNavigation? NavigationFor(char letter) => letter switch
    {
        'n' => AccessibleNavigation.Element,
        'h' => AccessibleNavigation.Heading,
        'd' => AccessibleNavigation.Landmark,
        't' => AccessibleNavigation.Table,
        'l' => AccessibleNavigation.List,
        'g' => AccessibleNavigation.Figure,
        'k' => AccessibleNavigation.Link,
        'f' => AccessibleNavigation.Control,
        'p' => AccessibleNavigation.Page,
        _ => null,
    };

    // ---- Helpers ----

    /// <summary>Fit-width at the top of page 1 (the content's top edge, padding included).</summary>
    private Viewport InitialViewport(PageLayout layout)
    {
        double width = Math.Max(_width, 1) * _ratio;
        double height = Math.Max(_height, 1) * _ratio;
        double zoom = layout.GetZoom(ZoomMode.FitWidth, width, height, 0, _ratio * 96 / 72);
        return layout.Clamp(new Viewport(0, 0, width, height, zoom));
    }

    private bool IsAtFitWidth()
    {
        Viewport viewport = _zoom!.Viewport;
        double fit = _zoom.Layout.GetZoom(ZoomMode.FitWidth, viewport.Width, viewport.Height, _input!.CurrentPage, _input.ActualSize);
        return Math.Abs(viewport.Zoom - fit) <= fit * 0.01;
    }

    /// <summary>The page point under a view point (DIPs), if a page is there.</summary>
    /// <summary>A view point on the page of the tools' gesture, on or off the page (the tools clamp it to the crop box).</summary>
    private PagePoint ToolPoint(int page, double x, double y) =>
        _zoom is not null && _input is not null ? _zoom.Layout.ViewportToPage(_input.Viewport, page, x * _ratio, y * _ratio) : new PagePoint(page, double.NaN, double.NaN);

    private void ToolMove(long pointerId, double x, double y)
    {
        if (_tools?.GesturePage is int page && (pointerId == _toolPointer || _mode == PointerMode.None))
        {
            _tools.PointerMove(ToolPoint(page, x, y));
        }
    }

    public bool TryGetPagePoint(double x, double y, out PagePoint point)
    {
        if (_zoom is null || _input is null)
        {
            point = default;
            return false;
        }

        return _zoom.Layout.TryGetPageAt(_input.Viewport, x * _ratio, y * _ratio, out point);
    }

    /// <summary>
    /// The transform from a page's default user space to device-independent units from the view's top-left (#817): the layout's
    /// transform to device pixels (<see cref="PageLayout.GetPageTransform"/>) over the pixel ratio.
    /// </summary>
    public bool TryGetPageTransform(int pageIndex, out Broadside.Graphics.Matrix transform)
    {
        if (_zoom is null || _input is null || (uint)pageIndex >= (uint)_zoom.Layout.PageCount)
        {
            transform = Broadside.Graphics.Matrix.Identity;
            return false;
        }

        Broadside.Graphics.Matrix pixels = _zoom.Layout.GetPageTransform(_input.Viewport, pageIndex);
        double scale = 1 / _ratio;
        transform = new Broadside.Graphics.Matrix(pixels.A * scale, pixels.B * scale, pixels.C * scale, pixels.D * scale, pixels.E * scale, pixels.F * scale);
        return true;
    }

    /// <summary>
    /// The view shows something else than the pages (its reading mode) or shows them again (#817): the pages have no geometry
    /// while they are hidden, and the next frame reports the change.
    /// </summary>
    public void SetPagesHidden(bool hidden)
    {
        if (hidden != _pagesHidden)
        {
            _pagesHidden = hidden;
            Wake();
        }
    }

    // Tells the view once per frame that the pages show somewhere else: another viewport (scroll, zoom, size), another pixel ratio
    // (the same device pixels are other view coordinates), another layout (page sizes arrived, the layout options or the pages
    // changed) or none (the document closed, or the view hid the pages). The frame was composed from what is passed here: when a
    // handler of the state report has since closed or replaced the document, moved the view, changed the pixel ratio or hidden the
    // pages, what the mapping answers is no longer what the frame shows, and the report waits for the frame that shows it.
    private void ReportViewport(in Viewport viewport, PageLayout? layout, double pixelRatio, bool hidden)
    {
        if (!ReferenceEquals(layout, _zoom?.Layout) || (_input is { } input && input.Viewport != viewport) || pixelRatio != _ratio || hidden != _pagesHidden)
        {
            return;
        }

        bool shown = layout is not null && !hidden;
        Viewport reported = shown ? viewport : default;
        layout = shown ? layout : null;
        double ratio = shown ? pixelRatio : 0;
        if (ReferenceEquals(layout, _reportedLayout) && reported == _reportedViewport && ratio == _reportedRatio)
        {
            return;
        }

        _reportedViewport = reported;
        _reportedLayout = layout;
        _reportedRatio = ratio;
        ViewportChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>A node's bounds in device-independent units from the view's top-left.</summary>
    public bool TryGetNodeBounds(AccessibleNode node, out LayoutRectangle bounds)
    {
        if (_bridge is not null && _bridge.TryGetBounds(node, out LayoutRectangle pixels))
        {
            bounds = new LayoutRectangle(pixels.X / _ratio, pixels.Y / _ratio, pixels.Width / _ratio, pixels.Height / _ratio);
            return true;
        }

        bounds = default;
        return false;
    }

    private bool IsOverText(in PagePoint point) =>
        _selection!.TryGetPage(point.PageIndex, out SelectableText? text) && text.GetGlyphAt(new PathPoint(point.X, point.Y)) >= 0;

    private static PageLayoutOptions? CopyLayout(PageLayoutOptions? options) =>
        options is null ? null : new PageLayoutOptions().WithMode(options.Mode).WithCover(options.ShowCover).WithGap(options.Gap).WithPadding(options.Padding).WithRotation(options.Rotation);

    private static bool Same(PageLayoutOptions? a, PageLayoutOptions? b)
    {
        a ??= new PageLayoutOptions();
        b ??= new PageLayoutOptions();
        return a.Mode == b.Mode && a.ShowCover == b.ShowCover && a.Gap == b.Gap && a.Padding == b.Padding && a.Rotation == b.Rotation;
    }

    private void SetState(PdfViewState state)
    {
        if (state != _state)
        {
            _state = state;
            _host.StateChanged(state);
        }
    }

    // ---- Lifetime ----

    /// <summary>Closes the open document (the view shows nothing).</summary>
    public void CloseDocument() => Close();
}
