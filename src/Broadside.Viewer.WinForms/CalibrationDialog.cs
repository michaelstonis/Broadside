using System.Drawing;
using System.Windows.Forms;

namespace Broadside.Viewer.WinForms;

/// <summary>
/// The modal box a <see cref="PdfView"/> shows after a calibration line is drawn (#667): the line's length at the current scale, a
/// field for its real length and unit (such as <c>10 ft</c>), OK and Cancel. OK with text that is not a length says so and stays open.
/// </summary>
/// <remarks>ISO 32000-2 §12.9.1.</remarks>
internal sealed class CalibrationDialog : Form
{
    private readonly IDocumentViewer _viewer;

    public CalibrationDialog(MeasureCalibrationEventArgs request, IDocumentViewer viewer)
    {
        _viewer = viewer;
        Text = viewer.GetText("measure.calibrate.title");
        RightToLeft = viewer.IsRightToLeft() ? RightToLeft.Yes : RightToLeft.No;
        RightToLeftLayout = viewer.IsRightToLeft();
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(12);

        Message = new Label
        {
            Text = viewer.GetText("measure.calibrate.message", request.Measured),
            AutoSize = true,
            MaximumSize = new Size(360, 0),
            Margin = new Padding(0, 0, 0, 8),
            UseMnemonic = false,
        };
        Box = new TextBox { Width = 260, AccessibleName = viewer.GetText("measure.calibrate.box.name"), Margin = new Padding(0) };
        var ok = new Button { Text = viewer.GetText("common.ok"), AutoSize = true };
        ok.Click += (_, _) => Accept();
        var cancel = new Button { Text = viewer.GetText("common.cancel"), AutoSize = true, DialogResult = DialogResult.Cancel, Margin = new Padding(8, 0, 0, 0) };
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 12, 0, 0), WrapContents = false };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(ok);

        var root = new TableLayoutPanel { ColumnCount = 1, RowCount = 3, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        root.Controls.Add(Message, 0, 0);
        root.Controls.Add(Box, 0, 1);
        root.Controls.Add(buttons, 0, 2);
        Controls.Add(root);
        AcceptButton = ok;
        CancelButton = cancel;
        Shown += (_, _) => Box.Focus();
    }

    /// <summary>Gets the message (tests).</summary>
    internal Label Message { get; }

    /// <summary>Gets the length field (tests).</summary>
    internal TextBox Box { get; }

    /// <summary>Gets the length and unit OK accepted, or null.</summary>
    internal (double Value, string Unit)? Length { get; private set; }

    /// <summary>Reads the field as OK does: a length closes the dialog, anything else shows why and keeps it open.</summary>
    internal bool Accept()
    {
        if (!MeasureScale.TryParseLength(Box.Text, _viewer.Culture, out double length, out string unit))
        {
            Message.Text = _viewer.GetText("measure.calibrate.invalid");
            return false;
        }

        Length = (length, unit);
        if (Visible)
        {
            DialogResult = DialogResult.OK;
        }

        return true;
    }
}
