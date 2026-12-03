using Broadside.Annotations;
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
}
