using System.Security.Cryptography.X509Certificates;
using Broadside.Annotations;
using Broadside.Signatures;
using Color = System.Drawing.Color;

namespace Broadside.Viewer.WinForms.Tests;

/// <summary>The Windows Forms signature dialog on an STA thread, over its model (#639).</summary>
public sealed partial class SignatureDialogTests
{
    [Fact]
    public void The_dialog_offers_three_tabs_draws_the_pad_and_enables_each_finish_only_when_it_can() => Sta.Run(async () =>
    {
        using Shell shell = await Shell.OpenAsync(SignableDocument());
        await shell.Controller.Annotations!.ReadPageAsync(0, Token);
        using var dialog = new SignatureDialog(new SignatureDialogModel(shell.Controller.Signing!, new SignaturePlacement(0, new PdfRectangle(300, 100, 480, 160), null)));
        int completed = 0;
        dialog.Completed += (_, _) => completed++;
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Show(); // not modal: the test drives it

        Assert.Equal(["Draw", "Type", "Image"], dialog.Tabs.TabPages.Cast<TabPage>().Select(static tab => tab.Text));
        Assert.Equal((SignatureDialogModel.ElectronicLabel, SignatureDialogModel.DigitalLabel), (dialog.ElectronicButton.Text, dialog.DigitalButton.Text));
        Assert.False(dialog.ElectronicButton.Enabled); // nothing drawn yet
        Assert.True(dialog.DigitalButton.Enabled); // a digital signature may show the signer's details alone

        dialog.Tabs.SelectedIndex = 1;
        Assert.Equal(SignatureInputKind.Type, dialog.Model.Kind);
        dialog.Model.TypedName = "Ada Lovelace";
        Assert.True(dialog.ElectronicButton.Enabled);
        dialog.Tabs.SelectedIndex = 0;
        Assert.False(dialog.ElectronicButton.Enabled);
        dialog.Model.Pad.PointerDown(10, 10);
        dialog.Model.Pad.PointerMove(120, 60);
        dialog.Model.Pad.PointerUp();
        Assert.True(dialog.ElectronicButton.Enabled);

        // The stroke is painted on the pad, in the pad's units at the dialog's DPI.
        double scale = dialog.Pad.DeviceDpi / 96.0;
        using (var pixels = new System.Drawing.Bitmap(dialog.Pad.Width, dialog.Pad.Height))
        {
            dialog.Pad.DrawToBitmap(pixels, new System.Drawing.Rectangle(0, 0, pixels.Width, pixels.Height));
            Color ink = pixels.GetPixel((int)(65 * scale), (int)(35 * scale));
            Assert.True(ink.B > ink.R + 40 && ink.R < 160, $"the stroke's middle is {ink}");
            Assert.Equal(Color.White.ToArgb(), pixels.GetPixel((int)(300 * scale), (int)(120 * scale)).ToArgb());
        }

        dialog.ElectronicButton.PerformClick();
        Assert.Equal((1, SignatureDialogResult.Electronic), (completed, dialog.Result));
        AnnotationTarget placed = Assert.NotNull(dialog.Model.AddElectronic());
        Assert.IsType<PdfInkAnnotation>(shell.Controller.Annotations.GetAnnotation(placed));
        Assert.True(shell.Controller.KeyDown("z", InputModifiers.Control)); // undoable like any edit
        Assert.Equal(1, shell.Controller.Annotations.GetCount(0)); // the signature field's widget alone
    });

    [Fact]
    public void The_create_digital_id_form_is_opt_in_and_saves_a_password_protected_id_it_offers_as_the_signer() => Sta.Run(async () =>
    {
        using Shell shell = await Shell.OpenAsync(SignableDocument());
        var placement = new SignaturePlacement(0, FieldArea, "Approver");
        using (var plain = new SignatureDialog(new SignatureDialogModel(shell.Controller.Signing!, placement)))
        {
            plain.Show();
            Assert.False(plain.CreateIdButton.Visible);
        }

        using var dialog = new SignatureDialog(new SignatureDialogModel(shell.Controller.Signing!, placement) { CanCreateDigitalId = true });
        dialog.StartPosition = FormStartPosition.Manual;
        dialog.Show();
        MemoryStream? file = null;
        dialog.DigitalIdSavePicker = _ =>
        {
            file = new MemoryStream(); // the dialog closes it once the ID is written
#pragma warning disable CA2025 // the stream outlives the task: the dialog owns it
            return Task.FromResult<Stream?>(file);
#pragma warning restore CA2025
        };
        Assert.True(dialog.CreateIdButton.Visible);
        dialog.CreateIdButton.PerformClick();
        Assert.True(dialog.DigitalIdPanel.Visible);
        Assert.Equal("Enter a name.", dialog.DigitalIdProblem.Text);
        Assert.False(dialog.CreateIdSaveButton.Enabled);

        DigitalIdDialogModel form = dialog.Model.DigitalIdForm;
        form.Name = "Ada Lovelace";
        form.KeyType = PdfDigitalIdKeyType.EcdsaP256;
        form.SetPassword("correct horse");
        form.SetConfirmation("correct horse");
        Assert.True(dialog.CreateIdSaveButton.Enabled);
        await dialog.CreateDigitalIdAsync();

        Assert.False(dialog.DigitalIdPanel.Visible);
        Assert.Equal("Digital ID: Ada Lovelace", dialog.DigitalIdStatus.Text);
        using X509Certificate2 saved = X509CertificateLoader.LoadPkcs12(file!.ToArray(), "correct horse");
        Assert.Equal(saved.Thumbprint, dialog.Model.DigitalId!.Thumbprint);
        Assert.Same(dialog.Model.DigitalId, Assert.IsType<PdfCertificateSigner>(dialog.Model.CreateCertificateRequest().Signer).Certificate);
        dialog.Model.ReleaseDigitalId();
    });
}
