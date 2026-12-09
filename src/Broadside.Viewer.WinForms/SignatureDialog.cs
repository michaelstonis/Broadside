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
    private readonly TextBox _idName = new() { Width = 260 };
    private readonly TextBox _idEmail = new() { Width = 260 };
    private readonly ComboBox _idKeyType = new() { Width = 260, DropDownStyle = ComboBoxStyle.DropDownList };
    private readonly TextBox _idPassword = new() { Width = 260, UseSystemPasswordChar = true };
    private readonly TextBox _idConfirm = new() { Width = 260, UseSystemPasswordChar = true };
    private readonly Label _idProblem = new() { AutoSize = true, MaximumSize = new Size(360, 0), Margin = new Padding(0, 4, 0, 4), UseMnemonic = false };
    private readonly Label _idStatus = new() { AutoSize = true, Margin = new Padding(0, 0, 0, 8), Visible = false, UseMnemonic = false };
    private readonly Panel _idPanel = new() { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, BorderStyle = BorderStyle.FixedSingle, Padding = new Padding(8), Margin = new Padding(0, 0, 0, 8), Visible = false };
    private Font? _idTitleFont;
    private string? _idError;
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

        CreateIdButton = new Button { Text = LocalText("signing.createId"), AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        CreateIdButton.Click += (_, _) => _idPanel.Visible = !_idPanel.Visible;
        CreateIdSaveButton = new Button { Text = LocalText("digitalId.create"), AutoSize = true, Anchor = AnchorStyles.Right };
        CreateIdSaveButton.Click += async (_, _) => await CreateDigitalIdAsync().ConfigureAwait(true);
        _idPanel.Controls.Add(BuildDigitalIdForm());

        var root = new TableLayoutPanel { ColumnCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill };
        if (model.Field is { } field)
        {
            root.Controls.Add(new Label { Text = LocalText("signing.field", field.Name), AutoSize = true, Margin = new Padding(0, 0, 0, 8) });
        }

        root.Controls.Add(Tabs);
        root.Controls.Add(details);
        root.Controls.Add(CreateIdButton);
        root.Controls.Add(_idPanel);
        root.Controls.Add(_idStatus);
        root.Controls.Add(buttons);
        Controls.Add(root);
        AcceptButton = ElectronicButton;
        CancelButton = cancel;

        Model.Changed += (_, _) => Sync();
        FormClosed += (_, _) => Model.DigitalIdForm.ClearPasswords();
        Tabs.SelectedIndex = (int)model.Kind;
        ViewTheme = ViewerTheme.Light;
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

    /// <summary>Gets the button that shows the "create digital ID" form (tests).</summary>
    internal Button CreateIdButton { get; }

    /// <summary>Gets the form's button that creates and saves the ID (tests).</summary>
    internal Button CreateIdSaveButton { get; }

    /// <summary>Gets the "create digital ID" form (tests).</summary>
    internal Panel DigitalIdPanel => _idPanel;

    /// <summary>Gets the line that names the created digital ID (tests).</summary>
    internal Label DigitalIdStatus => _idStatus;

    /// <summary>Gets the line that says what is wrong with the form (tests).</summary>
    internal Label DigitalIdProblem => _idProblem;

    /// <summary>
    /// Gets or sets what picks the file a new digital ID is saved to, given the suggested name, and opens it for writing; <see langword="null"/>
    /// shows the standard save-file dialog (tests replace it).
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal Func<string, Task<Stream?>>? DigitalIdSavePicker { get; set; }

    /// <summary>Sets the view's colors, which the "create digital ID" form is drawn with (#665).</summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    internal ViewerTheme ViewTheme
    {
        set
        {
            _idPanel.BackColor = ThemeColors.ToColor(ViewerTheme.WithAlpha(value.Chrome, 0xFF));
            _idPanel.ForeColor = ThemeColors.ToColor(ViewerTheme.WithAlpha(value.ChromeText, 0xFF));
        }
    }

    /// <summary>
    /// Creates the digital ID the form describes and saves it, password-protected, to the file the user picks (<see cref="SignatureDialogModel.CreateDigitalIdAsync"/>);
    /// the password boxes are cleared whatever happens. A failure is shown in the form.
    /// </summary>
    internal async Task CreateDigitalIdAsync()
    {
        DigitalIdDialogModel form = Model.DigitalIdForm;
        if (!Model.CanCreateDigitalId || !form.CanCreate)
        {
            return;
        }

        _idError = null;
        try
        {
            Stream? output = await (DigitalIdSavePicker ?? PickDigitalIdFile)(form.SuggestedFileName).ConfigureAwait(true);
            if (output is null)
            {
                return;
            }

            await using (output.ConfigureAwait(true))
            {
                _idProblem.Text = LocalText("digitalId.creating");
                await Model.CreateDigitalIdAsync(output).ConfigureAwait(true);
            }

            _idPanel.Visible = false;
        }
#pragma warning disable CA1031 // the user hears why the ID was not created
        catch (Exception exception) when (exception is not OperationCanceledException)
#pragma warning restore CA1031
        {
            _idError = LocalText("digitalId.error", exception.Message);
        }
        finally
        {
            _idPassword.Clear();
            _idConfirm.Clear();
            form.ClearPasswords();
            Sync();
        }
    }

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

        CreateIdButton.Visible = Model.CanCreateDigitalId;
        if (!Model.CanCreateDigitalId)
        {
            _idPanel.Visible = false;
        }

        DigitalIdDialogModel form = Model.DigitalIdForm;
        if (_idName.Text != form.Name)
        {
            _idName.Text = form.Name;
        }

        if (_idEmail.Text != form.Email)
        {
            _idEmail.Text = form.Email;
        }

        CreateIdSaveButton.Enabled = form.CanCreate;
        if (!form.IsCreating)
        {
            _idProblem.Text = _idError ?? (form.Problem is { } problem ? LocalText(problem, DigitalIdDialogModel.MinimumPasswordLength) : string.Empty);
        }

        _idStatus.Visible = Model.DigitalId is not null;
        _idStatus.Text = Model.DigitalId is { } id ? LocalText("signing.digitalId", id.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, forIssuer: false)) : string.Empty;
        ElectronicButton.Enabled = Model.CanAddElectronic;
        DigitalButton.Enabled = Model.CanSignDigitally;
    }

    /// <inheritdoc/>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _preview.Font.Dispose();
            _idTitleFont?.Dispose();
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

    private FlowLayoutPanel BuildDigitalIdForm()
    {
        DigitalIdDialogModel form = Model.DigitalIdForm;
        _idName.TextChanged += (_, _) => form.Name = _idName.Text;
        _idEmail.TextChanged += (_, _) => form.Email = _idEmail.Text;
        _idPassword.TextChanged += (_, _) => form.SetPassword(_idPassword.Text);
        _idConfirm.TextChanged += (_, _) => form.SetConfirmation(_idConfirm.Text);
        Broadside.Signatures.PdfDigitalIdKeyType[] keyTypes = [.. DigitalIdDialogModel.KeyTypes];
        foreach (Broadside.Signatures.PdfDigitalIdKeyType keyType in keyTypes)
        {
            _idKeyType.Items.Add(LocalText(DigitalIdDialogModel.KeyTypeText(keyType)));
        }

        _idKeyType.SelectedIndex = Math.Max(0, Array.IndexOf(keyTypes, form.KeyType));
        _idKeyType.SelectedIndexChanged += (_, _) =>
        {
            if ((uint)_idKeyType.SelectedIndex < (uint)keyTypes.Length)
            {
                form.KeyType = keyTypes[_idKeyType.SelectedIndex];
            }
        };

        _idTitleFont = new Font(DefaultFont, FontStyle.Bold);
        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Margin = new Padding(0) };
        panel.Controls.Add(new Label { Text = LocalText("digitalId.title"), AutoSize = true, Font = _idTitleFont });
        panel.Controls.Add(new Label { Text = LocalText("digitalId.hint"), AutoSize = true, MaximumSize = new Size(360, 0), Margin = new Padding(0, 4, 0, 4) });
        AddField("digitalId.name", _idName);
        AddField("digitalId.email", _idEmail);
        AddField("digitalId.keyType", _idKeyType);
        AddField("digitalId.password", _idPassword);
        AddField("digitalId.confirm", _idConfirm);
        panel.Controls.Add(_idProblem);
        panel.Controls.Add(CreateIdSaveButton);
        return panel;

        void AddField(string key, Control control)
        {
            string label = LocalText(key);
            control.AccessibleName = label;
            panel.Controls.Add(new Label { Text = label, AutoSize = true, Margin = new Padding(0, 4, 0, 0) });
            panel.Controls.Add(control);
        }
    }

    private Task<Stream?> PickDigitalIdFile(string suggested)
    {
        using var picker = new SaveFileDialog
        {
            Filter = LocalText("digitalId.filter"),
            Title = LocalText("digitalId.saveTitle"),
            FileName = suggested,
            DefaultExt = DigitalIdDialogModel.FileExtension.TrimStart('.'),
            OverwritePrompt = true,
        };
        return Task.FromResult<Stream?>(picker.ShowDialog(this) == DialogResult.OK ? File.Create(picker.FileName) : null);
    }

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

        // The base constructor asks before the pad is set.
        protected override Size DefaultSize => _pad is null ? new Size(402, 152) : new((int)Math.Ceiling(_pad.Width) + 2, (int)Math.Ceiling(_pad.Height) + 2);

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
