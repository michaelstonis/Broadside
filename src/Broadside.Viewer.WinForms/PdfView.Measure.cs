using System.ComponentModel;
using System.Windows.Forms;

namespace Broadside.Viewer.WinForms;

/// <content>The measurement tools (#667) and their calibration prompt: a modal box over the view's form that reads a length and a unit.</content>
public sealed partial class PdfView
{
    /// <summary>
    /// Gets the measurement tools of the open document, or null: set <see cref="MeasureTools.Active"/> to measure a distance, perimeter
    /// or area at the drawing's scale, or call <see cref="MeasureTools.BeginCalibration"/>; the view asks for the calibration line's real
    /// length with its own dialog unless <see cref="MeasureTools.CalibrationRequested"/> answers (#667).
    /// </summary>
    /// <remarks>ISO 32000-2 §12.9.</remarks>
    [Browsable(false)]
    public MeasureTools? MeasureTools => Controller.Measure;

    private Task<MeasureScale?> AskForCalibrationAsync(MeasureCalibrationEventArgs request)
    {
        if (MeasureTools is not { } measure)
        {
            return Task.FromResult<MeasureScale?>(null);
        }

        using var dialog = new CalibrationDialog(request, this);
        // The prompt is asked on the UI thread once the line is drawn; the box is modal there, as the WPF shell's is.
#pragma warning disable CA1849
        DialogResult answer = dialog.ShowDialog(FindForm());
#pragma warning restore CA1849
        if (answer != DialogResult.OK || dialog.Length is not { } length)
        {
            return Task.FromResult<MeasureScale?>(null);
        }

        return Task.FromResult<MeasureScale?>(measure.Calibrate(request.PageIndex, request.Start, request.End, length.Value, length.Unit));
    }
}
