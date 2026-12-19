namespace Broadside.Viewer;

/// <summary>What the framework-neutral <see cref="ViewerController"/> asks of the view that hosts it (a shell's <c>PdfView</c>, or a test).</summary>
internal interface IViewerHost
{
    /// <summary>Asks for <see cref="ViewerController.Frame"/> to run soon (on the UI thread).</summary>
    void RequestFrame();

    /// <summary>A new frame was composed: redraw the view.</summary>
    void RequestPaint();

    void StateChanged(PdfViewState state);

    void ActionRequested(ViewerActionEventArgs e);

    void Error(Exception exception);

    /// <summary>The form-field editor opens, changes field, or closes (<see langword="null"/>).</summary>
    void EditorChanged(FieldEditor? editor);

    /// <summary>The open editor's widget moved on screen (device-independent units from the view's top-left).</summary>
    void EditorMoved(double x, double y, double width, double height);

    /// <summary>The accessibility tree changed: rebuild (pages loaded, children changed) or move the semantic focus.</summary>
    void AccessibilityChanged(AccessibilityChange change);

    /// <summary>Puts copied text on the clipboard.</summary>
    void CopyText(string text);
}
