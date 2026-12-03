using System.ComponentModel;
using System.Windows.Forms;

namespace Broadside.Viewer.WinForms;

/// <content>The redaction mode (#653): marks made with the Redact tool or the search panel, a preview, and applying them with a confirmation, the redacted file opened in place.</content>
public sealed partial class PdfView
{
    /// <summary>
    /// Raised before redaction marks are applied: answer with <see cref="RedactionConfirmationEventArgs.Confirmed"/>, or with
    /// <see cref="RedactionConfirmationEventArgs.PendingConfirmation"/> for the app's own dialog. With no handler the view asks with
    /// a message box over the view's form, which states that applying cannot be undone, the pages affected, and the signature and form-field warnings.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.5.6.23.</remarks>
    [Category("Action")]
    public event EventHandler<RedactionConfirmationEventArgs>? RedactionConfirmationRequested;

    /// <summary>
    /// Gets the redaction mode of the open document, or <see langword="null"/> while nothing is open: the marks, their style and the
    /// preview (<see cref="RedactionSession.IsPreviewing"/>). The <see cref="AnnotationToolKind.Redact"/> tool marks through it.
    /// </summary>
    /// <remarks>ISO 32000-2 §12.5.6.23.</remarks>
    [Browsable(false)]
    public RedactionSession? Redaction => Controller.Redaction;

    /// <summary>
    /// Asks for confirmation, then applies every redaction mark: the content under them is removed, the redacted file is written to
    /// <paramref name="output"/> as a full save, and the view shows it in place of the document, at the same page and zoom. Applying
    /// cannot be undone. A failure is raised as <see cref="Error"/> and leaves the document as it was.
    /// </summary>
    /// <param name="output">The stream the redacted file is written to (the app saves it where the user chooses).</param>
    /// <param name="cancellationToken">Cancels the save.</param>
    /// <returns>What was removed, or <see langword="null"/> when there were no marks, the user declined, or applying failed.</returns>
    /// <remarks>ISO 32000-2 §12.5.6.23 and §7.5.6: never an incremental update, which would keep the removed content in the file.</remarks>
    public async Task<RedactionResult?> ApplyRedactionsAsync(Stream output, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (Redaction is not { } redaction)
        {
            return null;
        }

        try
        {
            RedactionConfirmation confirmation = redaction.GetConfirmation();
            if (confirmation.MarkCount == 0 || !await ConfirmRedactionAsync(confirmation).ConfigureAwait(true))
            {
                return null;
            }

            ++_openGeneration;
            return await Controller.ApplyRedactionsAsync(output, Options, cancellationToken).ConfigureAwait(true);
        }
#pragma warning disable CA1031 // the host hears why the redaction was not applied
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            Error?.Invoke(this, new PdfViewErrorEventArgs(exception));
            return null;
        }
    }

    private async Task<bool> ConfirmRedactionAsync(RedactionConfirmation confirmation)
    {
        if (RedactionConfirmationRequested is { } requested)
        {
            var e = new RedactionConfirmationEventArgs(confirmation);
            requested(this, e);
            return e.PendingConfirmation is { } pending ? await pending.ConfigureAwait(true) : e.Confirmed;
        }

        IDocumentViewer viewer = this;
        return AskOkCancel(confirmation.MessageFor(viewer.Strings, viewer.Culture), confirmation.TitleFor(viewer.Strings, viewer.Culture));
    }

    // A warning message box over the view's form, Cancel being the default: whether the user chose OK.
    private bool AskOkCancel(string message, string title)
    {
        MessageBoxOptions flow = ((IDocumentViewer)this).IsRightToLeft() ? MessageBoxOptions.RtlReading | MessageBoxOptions.RightAlign : 0;
        DialogResult answer = MessageBox.Show(FindForm(), message, title, MessageBoxButtons.OKCancel, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2, flow);
        return answer == DialogResult.OK;
    }
}
