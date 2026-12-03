using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Broadside.Graphics;

namespace Broadside.Viewer.WinForms;

/// <summary>How a <see cref="SignatureDialog"/> ended.</summary>
public enum SignatureDialogResult
{
    /// <summary>Canceled: nothing is placed or signed.</summary>
    Canceled,

    /// <summary><see cref="SignatureDialogModel.ElectronicLabel"/>: the signature is placed as an annotation.</summary>
    Electronic,

    /// <summary><see cref="SignatureDialogModel.DigitalLabel"/>: the document is signed with a certificate.</summary>
    Digital,
}

/// <summary>
/// The signature dialog of a <see cref="PdfView"/> (#639): Draw, Type and Image tabs over a <see cref="SignatureDialogModel"/>, a
/// reason and a location, and the two ways to finish, an electronic signature placed as an annotation or a digital one made with a
/// certificate. <see cref="PdfView.ShowSignatureDialog"/> shows it and carries out the result.
/// </summary>
/// <remarks>ISO 32000-2 §12.7.5.5, §12.5.6.13 and §12.8.1. The Image tab reads a PNG file through the standard open-file dialog.</remarks>
public sealed class SignatureDialog : Form
{
    private readonly TextBox _name = new() { Width = 260 };
    private readonly Label _preview = new() { AutoSize = true, Font = new Font("Segoe Script", 24, FontStyle.Italic), Margin = new Padding(0, 8, 0, 0) };
    private readonly Label _imageStatus = new() { AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
    private SignatureDialogResult _result;

    /// <summary>Initializes a new instance of the <see cref="SignatureDialog"/> class.</summary>
    /// <param name="model">The dialog's state.</param>
    public SignatureDialog(SignatureDialogModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Model = model;
        Text = LocalText("signing.title");
        bool rightToLeft = ViewerStrings.IsRightToLeft(Culture);
        RightToLeft = rightToLeft ? RightToLeft.Yes : RightToLeft.No;
        RightToLeftLayout = rightToLeft;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = false;
        MaximizeBox = false;
        ShowInTaskbar = false;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        AutoScaleMode = AutoScaleMode.Dpi;
        Padding = new Padding(12);

        Pad = new SignaturePadControl(model.Pad) { AccessibleName = LocalText("signing.pad.name"), Margin = new Padding(0) };
        var clear = new Button { Text = LocalText("common.clear"), AutoSize = true, Margin = new Padding(0, 8, 0, 0) };
        clear.Click += (_, _) => Model.Clear();
        FlowLayoutPanel draw = Column(Pad, clear);

        _name.AccessibleName = LocalText("signing.typedName.name");
        _name.TextChanged += (_, _) => Model.TypedName = _name.Text;
        FlowLayoutPanel type = Column(new Label { Text = LocalText("signing.name"), AutoSize = true }, _name, _preview);

        var choose = new Button { Text = LocalText("signing.chooseImage"), AutoSize = true };
        choose.Click += (_, _) => ChooseImage();
        FlowLayoutPanel image = Column(choose, _imageStatus);

        Tabs = new TabControl { Margin = new Padding(0, 0, 0, 8) };
        Tabs.TabPages.Add(Page(LocalText("signing.tab.draw"), draw));
        Tabs.TabPages.Add(Page(LocalText("signing.tab.type"), type));
        Tabs.TabPages.Add(Page(LocalText("signing.tab.image"), image));
        Tabs.SelectedIndexChanged += (_, _) => Model.Kind = (SignatureInputKind)Tabs.SelectedIndex;

        var reason = new TextBox { Width = 200, Text = model.Reason ?? string.Empty, AccessibleName = LocalText("signing.reason") };
        reason.TextChanged += (_, _) => Model.Reason = string.IsNullOrWhiteSpace(reason.Text) ? null : reason.Text;
        var location = new TextBox { Width = 200, Text = model.Location ?? string.Empty, AccessibleName = LocalText("signing.location") };
        location.TextChanged += (_, _) => Model.Location = string.IsNullOrWhiteSpace(location.Text) ? null : location.Text;
        var details = new TableLayoutPanel { ColumnCount = 2, RowCount = 2, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        details.Controls.Add(Caption(LocalText("signing.reason")), 0, 0);
        details.Controls.Add(reason, 1, 0);
        details.Controls.Add(Caption(LocalText("signing.location")), 0, 1);
        details.Controls.Add(location, 1, 1);

        ElectronicButton = new Button { Text = LocalText("signing.electronic"), AutoSize = true };
        ElectronicButton.Click += (_, _) => Finish(SignatureDialogResult.Electronic);
        DigitalButton = new Button { Text = LocalText("signing.digital"), AutoSize = true, Margin = new Padding(8, 0, 0, 0) };
        DigitalButton.Click += (_, _) => Finish(SignatureDialogResult.Digital);
        var cancel = new Button { Text = LocalText("common.cancel"), AutoSize = true, Margin = new Padding(8, 0, 0, 0), DialogResult = DialogResult.Cancel };
        cancel.Click += (_, _) => Finish(SignatureDialogResult.Canceled);
        var buttons = new FlowLayoutPanel { FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(DigitalButton);
        buttons.Controls.Add(ElectronicButton);

        var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        if (model.Field is { } field)
        {
            root.Controls.Add(new Label { Text = LocalText("signing.field", field.Name), AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
        }

        root.Controls.Add(Tabs);
        root.Controls.Add(details);
        root.Controls.Add(buttons);
        Controls.Add(root);
        AcceptButton = ElectronicButton;
        CancelButton = cancel;

        Model.Changed += (_, _) => Sync();
        Tabs.SelectedIndex = (int)model.Kind;
        Sync();
    }

    /// <summary>Raised when the dialog ends, with how; the dialog then closes if it is shown.</summary>
    public event EventHandler? Completed;

    /// <summary>Gets the dialog's state.</summary>
    public SignatureDialogModel Model { get; }

    /// <summary>Gets how the dialog ended (<see cref="SignatureDialogResult.Canceled"/> until it does).</summary>
    public SignatureDialogResult Result => _result;

    /// <summary>Gets the Draw, Type and Image tabs (tests).</summary>
    internal TabControl Tabs { get; }

    /// <summary>Gets the electronic signature button (tests).</summary>
    internal Button ElectronicButton { get; }

    /// <summary>Gets the digital signature button (tests).</summary>
    internal Button DigitalButton { get; }

    /// <summary>Gets the drawing area (tests).</summary>
    internal Control Pad { get; }

    private System.Globalization.CultureInfo Culture => Model.Flow.Session.Culture ?? System.Globalization.CultureInfo.CurrentUICulture;

    /// <summary>Ends the dialog as a button does (tests and the buttons).</summary>
    internal void Finish(SignatureDialogResult result)
    {
        if (result == SignatureDialogResult.Electronic && !Model.CanAddElectronic || result == SignatureDialogResult.Digital && !Model.CanSignDigitally)
        {
            return;
        }

        _result = result;
        Completed?.Invoke(this, EventArgs.Empty);
        if (Visible)
        {
            DialogResult = result == SignatureDialogResult.Canceled ? DialogResult.Cancel : DialogResult.OK;
        }
    }

    // Shows the model's state: the strokes, the typed name, the image and which finishes are possible.
    private void Sync()
    {
        Pad.Invalidate();
        _preview.Text = Model.TypedName;
        if (_name.Text != Model.TypedName)
        {
            _name.Text = Model.TypedName;
        }

        if (Model.Image is null)
        {
            _imageStatus.Text = LocalText("signing.noImage");
        }

        ElectronicButton.Enabled = Model.CanAddElectronic;
        DigitalButton.Enabled = Model.CanSignDigitally;
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _preview.Font.Dispose();
        }

        base.Dispose(disposing);
    }

    // The dialog's text in the session's table and culture (#665).
    private string LocalText(string key, params ReadOnlySpan<object?> arguments) => ViewerStrings.Resolve(Model.Flow.Session.Strings, key, Culture, arguments);

    private static FlowLayoutPanel Column(params Control[] children)
    {
        var column = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(8) };
        column.Controls.AddRange(children);
        return column;
    }

    private static TabPage Page(string header, Control content)
    {
        var page = new TabPage(header) { UseVisualStyleBackColor = true };
        page.Controls.Add(content);
        return page;
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 8, 4) };

    private void ChooseImage()
    {
        using var picker = new OpenFileDialog { Filter = LocalText("signing.imageFilter"), Title = LocalText("signing.chooseImage.title") };
        if (picker.ShowDialog(this) == DialogResult.OK)
        {
            Model.Image = File.ReadAllBytes(picker.FileName);
            _imageStatus.Text = Path.GetFileName(picker.FileName);
        }
    }

    /// <summary>The drawing area: strokes drawn with the mouse or a pen (promoted to mouse input), painted from the pad's strokes.</summary>
    private sealed class SignaturePadControl : Control
    {
        private readonly SignaturePad _pad;

        public SignaturePadControl(SignaturePad pad)
        {
            _pad = pad;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Color.White;
            Cursor = Cursors.Cross;
            AccessibleRole = System.Windows.Forms.AccessibleRole.Graphic;
        }

        // The pad's units are device-independent; the control is in device pixels.
        private double PadScale => DeviceDpi > 0 ? DeviceDpi / 96.0 : 1;

        protected override Size DefaultSize => new((int)Math.Ceiling(_pad.Width) + 2, (int)Math.Ceiling(_pad.Height) + 2);

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Size = new Size((int)Math.Ceiling(_pad.Width * PadScale) + 2, (int)Math.Ceiling(_pad.Height * PadScale) + 2);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left)
            {
                Capture = true;
                _pad.PointerDown(e.X / PadScale, e.Y / PadScale);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_pad.IsDrawing)
            {
                _pad.PointerMove(e.X / PadScale, e.Y / PadScale);
            }
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            _pad.PointerUp();
            Capture = false;
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (!Capture)
            {
                _pad.PointerUp();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            System.Drawing.Graphics graphics = e.Graphics;
            graphics.Clear(BackColor);
            graphics.DrawRectangle(SystemPens.ControlDark, 0, 0, Width - 1, Height - 1);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = (float)PadScale;
            using var pen = new Pen(Color.Navy, (float)(_pad.StrokeWidth * scale)) { LineJoin = System.Drawing.Drawing2D.LineJoin.Round, StartCap = System.Drawing.Drawing2D.LineCap.Round, EndCap = System.Drawing.Drawing2D.LineCap.Round };
            foreach (IReadOnlyList<PathPoint> stroke in _pad.Strokes)
            {
                if (stroke.Count == 1)
                {
                    float radius = pen.Width / 2;
                    graphics.FillEllipse(Brushes.Navy, ((float)stroke[0].X * scale) - radius, ((float)stroke[0].Y * scale) - radius, pen.Width, pen.Width);
                    continue;
                }

                var points = new PointF[stroke.Count];
                for (int i = 0; i < stroke.Count; i++)
                {
                    points[i] = new PointF((float)stroke[i].X * scale, (float)stroke[i].Y * scale);
                }

                graphics.DrawLines(pen, points);
            }
        }
    }
}
