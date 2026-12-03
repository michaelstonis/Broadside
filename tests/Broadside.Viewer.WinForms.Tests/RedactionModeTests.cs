using Broadside.Annotations;
using Broadside.Fonts;
using Broadside.Graphics;

namespace Broadside.Viewer.WinForms.Tests;

/// <summary>The Windows Forms shell's redaction mode (#653): the Redact tool marks a drag, the preview redraws, and applying opens the redacted file in place.</summary>
public sealed class RedactionModeTests
{
    [Fact]
    public void A_redact_drag_marks_the_area_previews_and_applies_in_place() => UiThread.Run(async () =>
    {
        using Shell shell = await Shell.OpenAsync(TextDocument());
        AnnotationTools tools = shell.Controller.Tools!;
        RedactionSession redaction = shell.Controller.Redaction!;
        Assert.Same(redaction, tools.Redaction);
        tools.Active = AnnotationToolKind.Redact;
        (double x0, double y0) = shell.ToView(0, 68, 718);
        (double x1, double y1) = shell.ToView(0, 105, 692);
        shell.Controller.PointerDown(1, PointerKind.Mouse, x0, y0, 1, InputModifiers.None);
        shell.Controller.PointerMove(1, x1, y1);
        shell.Controller.PointerUp(1, x1, y1);
        RedactionMark mark = Assert.Single(redaction.Marks);
        Assert.IsType<PdfRedactAnnotation>(shell.Controller.Annotations!.GetAnnotation(mark.Target));
        Assert.Equal(AnnotationToolKind.None, tools.Active);

        redaction.IsPreviewing = true;
        await shell.SettleAsync();
        Assert.True(shell.Controller.Session!.Document.Pages[0].ExtractText().Text.Contains("Secret Public", StringComparison.Ordinal)); // nothing removed yet

        using var output = new MemoryStream();
        RedactionResult result = await shell.Controller.ApplyRedactionsAsync(output, Shell.Options(), CancellationToken.None);
        await shell.SettleAsync();
        Assert.Equal("1 page redacted", result.Summary);
        Assert.True(output.Length > 0);
        string text = shell.Controller.Session!.Document.Pages[0].ExtractText().Text;
        Assert.DoesNotContain("Secret Public", text, StringComparison.Ordinal);
        Assert.Contains("Public", text, StringComparison.Ordinal);
        Assert.Contains("Keep Secret", text, StringComparison.Ordinal);
        Assert.Empty(shell.Controller.Redaction!.Marks);
    });

    [Fact]
    public void The_view_asks_before_applying_and_shows_the_redacted_file_once_confirmed() => Sta.Run(async () =>
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        await using DocumentSession session = DocumentSession.Open(TextDocument(), Shell.Options());
        using ViewHost host = await ViewHost.ShowAsync(session);
        PdfView view = host.View;
        await view.Annotations!.ReadPageAsync(0, token);
        Assert.NotNull(view.Redaction!.MarkArea(0, new PdfRectangle(68, 692, 105, 718)));
        var asked = new List<RedactionConfirmation>();
        bool answer = false;
        view.RedactionConfirmationRequested += (_, e) =>
        {
            asked.Add(e.Confirmation);
            e.Confirmed = answer;
        };

        // Declined: nothing is written and the document stays.
        using var declined = new MemoryStream();
        Assert.Null(await view.ApplyRedactionsAsync(declined, token));
        Assert.Equal(0, declined.Length);
        Assert.Same(session, view.CurrentSession);

        // Confirmed: the redacted file replaces the document in the view.
        answer = true;
        using var output = new MemoryStream();
        RedactionResult? result = await view.ApplyRedactionsAsync(output, token);
        await host.SettleAsync();
        Assert.NotNull(result);
        Assert.Equal(2, asked.Count);
        Assert.Equal(1, asked[0].MarkCount);
        Assert.True(output.Length > 0);
        Assert.NotSame(session, view.CurrentSession);
        Assert.DoesNotContain("Secret Public", view.CurrentSession!.Document.Pages[0].ExtractText().Text, StringComparison.Ordinal);
    });

    private static byte[] TextDocument()
    {
        using PdfDocument document = PdfDocument.Create();
        using (PdfCanvas canvas = document.Pages[0].CreateCanvas())
        {
            foreach ((double y, string line) in new[] { (700.0, "Secret Public"), (600.0, "Keep Secret") })
            {
                canvas.BeginText();
                canvas.SetFont(document.GetStandard14Font(Standard14Font.Helvetica), 12);
                canvas.MoveText(72, y);
                canvas.ShowText(line);
                canvas.EndText();
            }
        }

        using var stream = new MemoryStream();
        document.Save(stream);
        return stream.ToArray();
    }
}
