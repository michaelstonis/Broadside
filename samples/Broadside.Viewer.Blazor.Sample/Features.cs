using System.Reflection;
using Broadside.Viewer.Blazor;

namespace Broadside.Viewer.Blazor.Sample;

/// <summary>
/// A viewer feature the demo points visitors at (the "New in 1.1" panel and the gallery's feature list): what it is, where it lives
/// in the demo, and how to try it.
/// </summary>
/// <param name="Id">A short identifier (the entry's <c>data-feature</c> attribute).</param>
/// <param name="Title">What the list shows.</param>
/// <param name="Description">One or two sentences on what the feature does.</param>
/// <param name="Where">Where the feature's controls are in the demo.</param>
/// <param name="File">The gallery document that shows the feature best, or null to keep the open document.</param>
/// <param name="Panel">The panel to open (its name in lower case; "none" closes the sheet), or null to stay.</param>
/// <param name="Start">Turns the feature on once the viewer shows the document (a mode, a tool, a search), or null.</param>
public sealed record DemoFeature(
    string Id,
    string Title,
    string Description,
    string Where,
    string? File = null,
    string? Panel = null,
    Func<Demo, PdfViewer, Task>? Start = null);

/// <summary>The viewer features added in Broadside 1.1, in the order the demo lists them.</summary>
public static class DemoFeatures
{
    /// <summary>Gets the Broadside version the demo runs (the core assembly's informational version, without the commit).</summary>
    public static string Version { get; } = ReadVersion(out _);

    /// <summary>Gets the commit the demo was built from, or an empty string.</summary>
    public static string Commit { get; } = ReadCommit();

    /// <summary>The features, each with the document and panel that show it.</summary>
    public static readonly DemoFeature[] All =
    [
        new("toolbar", "Toolbar and side panels",
            "PdfToolbar renders the headless ViewerToolbar model: the same commands in every Broadside viewer. PdfSidebar shows thumbnails, outline, search, attachments, layers and comments.",
            "View panel: Toolbar and Sidebar.", Panel: "view"),
        new("undo", "Undo and redo",
            "Every edit made in the viewer (annotations, pages, fields, content, redaction marks) is one step of its edit history.",
            "↶ and ↷ in the top bar (PdfToolbar's edit.undo and edit.redo), or Ctrl+Z and Ctrl+Y. Add a note to try it.",
            Panel: "annotate"),
        new("organizer", "Page organizer",
            "Drag thumbnails to reorder, rotate, delete, insert blank pages or pages from another PDF, and extract a selection. Page labels follow the edits.",
            "Pages panel: Organize pages. This board pack labels its pages Cover, 1-1, 1-2 and so on.",
            "documents/board-pack.pdf", "pages", static (demo, _) =>
            {
                demo.OrganizePages = true;
                return Task.CompletedTask;
            }),
        new("form-designer", "Form designer",
            "Place text fields, check boxes, radio buttons, choices, buttons and signature fields, then move, resize and edit their properties.",
            "Form panel: Design. Pick a field kind and drag on the page; select a field to edit it.",
            "documents/application-form.pdf", "form", static (_, viewer) =>
            {
                viewer.FormDesigner?.IsDesigning = true;
                return Task.CompletedTask;
            }),
        new("content-editing", "Content editing",
            "Select, move, resize and delete the page's own text, images and paths; double-click text to replace it, or insert new text.",
            "Annotate panel: Edit page content. Drag an item or its handles; Delete removes it.",
            "documents/newsletter.pdf", "annotate", static (_, viewer) =>
            {
                viewer.ContentEditing?.IsEditing = true;
                return Task.CompletedTask;
            }),
        new("signed-warning", "Editing a signed document",
            "The first change to a signed document's content asks first: changing it invalidates the signatures.",
            "Annotate panel: Edit page content, then drag any item on this signed agreement.",
            "documents/contract-signed.pdf", "annotate", static (_, viewer) =>
            {
                viewer.ContentEditing?.IsEditing = true;
                return Task.CompletedTask;
            }),
        new("reading-mode", "Reading mode",
            "The page's content reflowed as semantic HTML (headings, paragraphs, lists, tables, figures and links) that fits a phone's width.",
            "View panel: Reading mode, or the ¶ button of the toolbar there.",
            "documents/novel-hardback.pdf", "none", static (_, viewer) =>
            {
                ((IReflowViewer)viewer).ViewMode = ViewMode.Reflow;
                return Task.CompletedTask;
            }),
        new("measure", "Measurement",
            "Distance, perimeter and area at the drawing's scale, with a live readout while you draw. Calibrate from a line of known length.",
            "Annotate panel: Measure. Pick a tool and click on the page; double-click ends a perimeter or an area.",
            "documents/contour-map.pdf", "annotate", static (_, viewer) =>
            {
                viewer.MeasureTools?.Active = MeasureToolKind.Distance;
                return Task.CompletedTask;
            }),
        new("redaction", "Redaction",
            "Mark areas, text or every search result, preview the result, and apply it with a confirmation: the content under the marks leaves the file.",
            "Search panel: Mark all for redaction; Annotate panel: Preview and Apply redactions.",
            "documents/invoice-colourful.pdf", "search", static (_, viewer) =>
            {
                viewer.Search?.Search("Invoice");
                return Task.CompletedTask;
            }),
        new("data-exchange", "XFDF and FDF",
            "Export the comments or the form data as XFDF or FDF, and import them into another copy; an import undoes in one step.",
            "Documents panel: Viewer file commands, and the Form panel: Import and export.",
            "documents/paper-reviewed.pdf", "open"),
        new("localization", "Languages and themes",
            "The viewer's text in seven draft translations (German, Spanish, French, Italian, Japanese, Korean, Brazilian Portuguese), laid out right to left for Arabic, and a light, dark or high-contrast theme.",
            "View panel: Language and theme.", Panel: "view"),
        new("compare", "Compare documents",
            "Two revisions side by side or overlaid, scrolled together, with every inserted, deleted and replaced passage listed and highlighted.",
            "View panel: Compare two revisions. Close the comparison from the bar above it.", Panel: "none"),
    ];

    private static string ReadVersion(out string full)
    {
        full = typeof(PdfDocument).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? typeof(PdfDocument).Assembly.GetName().Version?.ToString()
            ?? "";
        int plus = full.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? full : full[..plus];
    }

    private static string ReadCommit()
    {
        _ = ReadVersion(out string full);
        int plus = full.IndexOf('+', StringComparison.Ordinal);
        string commit = plus < 0 ? "" : full[(plus + 1)..];
        return commit.Length > 8 ? commit[..8] : commit;
    }
}
