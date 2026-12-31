using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;

namespace Ray2RCS;

public sealed class MainForm : Form
{
    [DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hWnd, int nCmdShow);

    private readonly UserSettings _settings;
    private ThemePalette _theme;

    // Menu strip & theme toggle items
    private readonly MenuStrip _menuStrip = new();
    private readonly ToolStripMenuItem _miViewLight = new("Light Display Mode");
    private readonly ToolStripMenuItem _miViewDark = new("Dark Display Mode");

    // Layout containers tracked for live theme switching
    private TableLayoutPanel _rootLayout = null!;
    private TableLayoutPanel _topPanel = null!;
    private Panel _sidebarHost = null!;
    private FlowLayoutPanel _sidebarStack = null!;
    private TableLayoutPanel _bottomBar = null!;
    private readonly List<Panel> _canvasCards = [];
    private readonly List<Label> _primaryLabels = [];
    private readonly List<Label> _mutedLabels = [];
    private readonly List<Label> _accentHeaders = [];
    private readonly List<Button> _secondaryButtons = [];

    // Top bar controls
    private readonly TextBox _txtInput = new();
    private readonly TextBox _txtOutput = new();
    private readonly Label _lblScanBadge = new();

    // Preview canvases
    private readonly DoubleBufferedPanel _planCanvas = new();
    private readonly DoubleBufferedPanel _elevCanvas = new();
    private Button _btnToggleElevAxis = null!;
    private Bitmap? _planBmp;
    private Bitmap? _elevBmp;
    private bool _elevShowYZ;

    // Viewport world-to-screen mapping state (in aligned meters)
    private double _fullMinX, _fullMaxX, _fullMinY, _fullMaxY, _fullMinZ, _fullMaxZ;
    private double _cropMinX, _cropMaxX, _cropMinY, _cropMaxY, _cropMinZ, _cropMaxZ;
    private bool _isCropped;

    private RectangleF _planPlotRect;
    private double _planScale, _planWorldX0, _planWorldY1;

    private RectangleF _elevPlotRect;
    private double _elevScale, _elevWorldH0, _elevWorldZ1;

    private enum DragHandle
    {
        None,
        PlanMinX, PlanMaxX, PlanMinY, PlanMaxY,
        PlanMinXMinY, PlanMaxXMinY, PlanMinXMaxY, PlanMaxXMaxY,
        PlanMoveInside,
        ElevMinZ, ElevMaxZ
    }
    private DragHandle _activeDrag = DragHandle.None;
    private Point _dragStartPt;
    private double _dragOrigMinX, _dragOrigMaxX, _dragOrigMinY, _dragOrigMaxY;

    // Sidebar controls
    private readonly ComboBox _cmbUnits = new();
    private readonly ComboBox _cmbOrigin = new();
    private readonly ComboBox _cmbEngine = new();
    private readonly CheckBox _chkLevel = new();
    private readonly CheckBox _chkSquare = new();
    private readonly CheckBox _chkNormals = new();
    private readonly NumericUpDown _numExtraRot = new();
    private readonly TrackBar _trkRoofCut = new();
    private readonly Label _lblRoofCutVal = new();
    private readonly Label _lblRotSummary = new();
    private readonly Label _lblCropSummary = new();

    // Bottom status & action controls
    private readonly Button _btnConvert = new();
    private readonly Button _btnOpenOutDir = new();
    private readonly ProgressBar _progress = new();
    private readonly Label _lblStatus = new();

    // Loaded scan state
    private ScanAnalysis? _analysis;
    private bool _suppressEvents;
    private CancellationTokenSource? _cts;

    public MainForm(string? initialInputPath = null)
    {
        _settings = AppConfig.LoadSettings();
        _theme = string.Equals(_settings.Theme, "light", StringComparison.OrdinalIgnoreCase)
            ? ThemePalette.Light
            : ThemePalette.Dark;

        Text = $"{AppInfo.AppName} v{AppInfo.Version} - Ray Studio to AutoCAD RCS Converter";
        MinimumSize = new Size(1140, 740);
        Size = new Size(1360, 860);
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        AllowDrop = true;
        KeyPreview = true;

        string iconPath = Path.Combine(AppConfig.AppRootDir, "icon.ico");
        if (File.Exists(iconPath))
        {
            try { Icon = new Icon(iconPath); } catch { }
        }

        BuildMenuBar();
        BuildLayout();
        WireEvents();
        ApplyTheme(_theme);

        Shown += (_, _) =>
        {
            ShowWindow(Handle, 1);
            Activate();
            if (!string.IsNullOrWhiteSpace(initialInputPath) &&
                (Directory.Exists(initialInputPath) || File.Exists(initialInputPath)))
            {
                LoadScanAsync(initialInputPath);
            }
        };
    }

    private void BuildMenuBar()
    {
        _menuStrip.Dock = DockStyle.Top;
        _menuStrip.Padding = new Padding(6, 2, 6, 2);

        // File Menu
        var mFile = new ToolStripMenuItem("&File");
        var miOpenFolder = new ToolStripMenuItem("Open Ray Studio Scan &Folder...", null, (_, _) => BrowseInputFolder())
        {
            ShortcutKeys = Keys.Control | Keys.O
        };
        var miOpenFile = new ToolStripMenuItem("Open Point Cloud &File (.ply, .pcd, .las)...", null, (_, _) => BrowseInputFile());
        var miSaveOut = new ToolStripMenuItem("Set &Output Point Cloud Path (Save As)...", null, (_, _) => BrowseOutputRcs())
        {
            ShortcutKeys = Keys.Control | Keys.S
        };
        var miCopyCli = new ToolStripMenuItem("&Copy CLI Command to Clipboard", null, (_, _) => CopyCliToClipboard());
        var miOpenDir = new ToolStripMenuItem("Open Output Folder in &Explorer", null, (_, _) => OpenOutputFolder());
        var miExit = new ToolStripMenuItem("E&xit", null, (_, _) => Close());
        mFile.DropDownItems.AddRange(
        [
            miOpenFolder, miOpenFile, miSaveOut,
            new ToolStripSeparator(),
            miCopyCli, miOpenDir,
            new ToolStripSeparator(),
            miExit
        ]);

        // View Menu
        var mView = new ToolStripMenuItem("&View");
        _miViewLight.Click += (_, _) => SetTheme(isLight: true);
        _miViewDark.Click += (_, _) => SetTheme(isLight: false);
        var miToggleElev = new ToolStripMenuItem("Toggle &Front / Side Elevation (X-Z / Y-Z)", null, (_, _) => ToggleElevationAxis());
        var miResetCrop = new ToolStripMenuItem("&Reset Crop to Full Cloud Extents", null, (_, _) => ResetCropToFull());
        mView.DropDownItems.AddRange(
        [
            _miViewLight,
            _miViewDark,
            new ToolStripSeparator(),
            miToggleElev,
            miResetCrop
        ]);

        // Help Menu
        var mHelp = new ToolStripMenuItem("&Help");
        var miGuideOverview = new ToolStripMenuItem("&Ray2RCS Complete User Guide...", null, (_, _) => OpenHelp(HelpTopic.OverviewAndWorkflow))
        {
            ShortcutKeys = Keys.F1
        };
        var miGuideRayStudio = new ToolStripMenuItem("Working with 3DMakerPro Eagle && &Ray Studio...", null, (_, _) => OpenHelp(HelpTopic.RayStudioBeginnerGuide));
        var miGuideAutoCad = new ToolStripMenuItem("Opening && Using Point Clouds in &AutoCAD...", null, (_, _) => OpenHelp(HelpTopic.AutoCadPointCloudGuide));
        var miGuideCli = new ToolStripMenuItem("&Command-Line (CLI) && Batch Automation Reference...", null, (_, _) => OpenHelp(HelpTopic.CliAndAutomation));
        var miAbout = new ToolStripMenuItem("&About Ray2RCS...", null, (_, _) => OpenAbout());
        mHelp.DropDownItems.AddRange(
        [
            miGuideOverview,
            miGuideRayStudio,
            miGuideAutoCad,
            miGuideCli,
            new ToolStripSeparator(),
            miAbout
        ]);

        _menuStrip.Items.AddRange([mFile, mView, mHelp]);
        MainMenuStrip = _menuStrip;
    }

    private void BuildLayout()
    {
        _rootLayout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(10, 6, 10, 10)
        };
        _rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        _rootLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        _rootLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // 1. Top I/O Panel
        _topPanel = new TableLayoutPanel
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            ColumnCount = 4,
            RowCount = 3,
            Padding = new Padding(12, 10, 12, 10),
            Margin = new Padding(0, 0, 0, 8)
        };
        _topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _topPanel.Controls.Add(MakeLabel("Ray Studio Folder / Cloud:", true), 0, 0);
        StyleTextBox(_txtInput, "Drop a Ray Studio scan folder here or click Browse Folder...");
        _topPanel.Controls.Add(_txtInput, 1, 0);

        var btnBrowseFolder = MakeSecondaryButton("Browse Folder...");
        btnBrowseFolder.Click += (_, _) => BrowseInputFolder();
        _topPanel.Controls.Add(btnBrowseFolder, 2, 0);

        var btnBrowseFile = MakeSecondaryButton("Browse File...");
        btnBrowseFile.Click += (_, _) => BrowseInputFile();
        _topPanel.Controls.Add(btnBrowseFile, 3, 0);

        _topPanel.Controls.Add(MakeLabel("Output Point Cloud:", true), 0, 1);
        StyleTextBox(_txtOutput, @"C:\Output\building_scan.rcs");
        _topPanel.Controls.Add(_txtOutput, 1, 1);

        var btnBrowseOut = MakeSecondaryButton("Save As...");
        btnBrowseOut.Click += (_, _) => BrowseOutputRcs();
        _topPanel.Controls.Add(btnBrowseOut, 2, 1);

        var btnReload = MakeSecondaryButton("Re-Analyze");
        btnReload.Click += (_, _) =>
        {
            if (!string.IsNullOrWhiteSpace(_txtInput.Text))
                LoadScanAsync(_txtInput.Text.Trim());
        };
        _topPanel.Controls.Add(btnReload, 3, 1);

        _lblScanBadge.AutoSize = true;
        _lblScanBadge.UseMnemonic = false;
        _lblScanBadge.Font = new Font("Segoe UI Semibold", 9.2f);
        _lblScanBadge.Text = "Ready - Load a Ray Studio scan folder (or .ply / .pcd / .las) to preview, square walls, crop, and export to .rcs";
        _lblScanBadge.Margin = new Padding(2, 6, 2, 0);
        _topPanel.Controls.Add(_lblScanBadge, 0, 2);
        _topPanel.SetColumnSpan(_lblScanBadge, 4);

        _rootLayout.Controls.Add(_topPanel, 0, 0);

        // 2. Center Workspace
        var centerGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 1,
            Margin = new Padding(0)
        };
        centerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        centerGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 364f));

        var previewGrid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Margin = new Padding(0, 0, 8, 0)
        };
        previewGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 64f));
        previewGrid.RowStyles.Add(new RowStyle(SizeType.Percent, 36f));

        var planContainer = WrapCanvasCard(
            "TOP-DOWN PLAN PREVIEW (X-Y)  -  Drag handles to crop XY; dotted grid verifies X & Y wall alignment",
            _planCanvas,
            rightHeaderButton: null);
        previewGrid.Controls.Add(planContainer, 0, 0);

        _btnToggleElevAxis = MakeSecondaryButton("Axis: X-Z (Front)");
        _btnToggleElevAxis.Padding = new Padding(6, 1, 6, 1);
        _btnToggleElevAxis.Font = new Font("Segoe UI", 8.5f);
        _btnToggleElevAxis.Click += (_, _) => ToggleElevationAxis();
        var elevContainer = WrapCanvasCard(
            "SIDE ELEVATION PREVIEW  -  Green line = Floor Z=0; drag horizontal bars to crop height (Z Min / Z Max)",
            _elevCanvas,
            _btnToggleElevAxis);
        previewGrid.Controls.Add(elevContainer, 0, 1);

        centerGrid.Controls.Add(previewGrid, 0, 0);
        centerGrid.Controls.Add(BuildSidebar(), 1, 0);
        _rootLayout.Controls.Add(centerGrid, 0, 1);

        // 3. Bottom Action & Progress Bar
        _bottomBar = new TableLayoutPanel
        {
            Dock = DockStyle.Bottom,
            AutoSize = true,
            ColumnCount = 3,
            RowCount = 2,
            Padding = new Padding(12, 10, 12, 10),
            Margin = new Padding(0, 8, 0, 0)
        };
        _bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        _bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        _bottomBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        _lblStatus.AutoSize = true;
        _lblStatus.UseMnemonic = false;
        _lblStatus.Text = "Idle.";
        _lblStatus.Anchor = AnchorStyles.Left;
        _primaryLabels.Add(_lblStatus);
        _bottomBar.Controls.Add(_lblStatus, 0, 0);

        _btnOpenOutDir.Text = "Open Output Folder";
        StyleButton(_btnOpenOutDir);
        _secondaryButtons.Add(_btnOpenOutDir);
        _btnOpenOutDir.Click += (_, _) => OpenOutputFolder();
        _bottomBar.Controls.Add(_btnOpenOutDir, 1, 0);

        _btnConvert.Text = "Convert to AutoCAD .RCS";
        StyleButton(_btnConvert);
        _btnConvert.Font = new Font("Segoe UI Semibold", 10f);
        _btnConvert.Padding = new Padding(16, 6, 16, 6);
        _btnConvert.Click += (_, _) => StartOrCancelConversion();
        _bottomBar.Controls.Add(_btnConvert, 2, 0);

        _progress.Dock = DockStyle.Fill;
        _progress.Height = 14;
        _progress.Minimum = 0;
        _progress.Maximum = 100;
        _progress.Margin = new Padding(0, 8, 0, 0);
        _bottomBar.Controls.Add(_progress, 0, 1);
        _bottomBar.SetColumnSpan(_progress, 3);

        _rootLayout.Controls.Add(_bottomBar, 0, 2);

        Controls.Add(_rootLayout);
        Controls.Add(_menuStrip);
    }

    private Panel BuildSidebar()
    {
        _sidebarHost = new Panel
        {
            Dock = DockStyle.Fill,
            AutoScroll = true,
            Padding = new Padding(12)
        };

        _sidebarStack = new FlowLayoutPanel
        {
            Dock = DockStyle.Top,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = true
        };

        int w = 328;

        _sidebarStack.Controls.Add(MakeSectionHeader("OUTPUT UNITS & ORIGIN", w));

        _sidebarStack.Controls.Add(MakeMutedCaption("Output Coordinate Units:"));
        _cmbUnits.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbUnits.Width = w;
        _cmbUnits.Items.AddRange(
        [
            "Inches (39.3701x - 1:1 Unitless / Inch CAD)",
            "Feet (3.2808x)",
            "Meters (1.0x Native)"
        ]);
        _cmbUnits.SelectedIndex = 0;
        _cmbUnits.Margin = new Padding(0, 2, 0, 8);
        _sidebarStack.Controls.Add(_cmbUnits);

        _sidebarStack.Controls.Add(MakeMutedCaption("Horizontal (X, Y) Origin Placement:"));
        _cmbOrigin.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbOrigin.Width = w;
        _cmbOrigin.Items.AddRange(
        [
            "Lower-Left Corner (X >= 0, Y >= 0, Floor Z = 0)",
            "Walk Start (Scanner Start XY, Floor Z = 0)",
            "Raw Unshifted XY (Floor Z = 0)"
        ]);
        _cmbOrigin.SelectedIndex = 0;
        _cmbOrigin.Margin = new Padding(0, 2, 0, 8);
        _sidebarStack.Controls.Add(_cmbOrigin);

        _sidebarStack.Controls.Add(MakeMutedCaption(".RCS Conversion Engine:"));
        _cmbEngine.DropDownStyle = ComboBoxStyle.DropDownList;
        _cmbEngine.Width = w;
        _cmbEngine.Items.AddRange(
        [
            "Auto (Autodesk SDK if found, else Built-in)",
            "Built-in Open-Source Engine (Standalone C#)",
            "Autodesk SDK (Requires AutoCAD / ReCap)"
        ]);
        _cmbEngine.SelectedIndex = 0;
        _cmbEngine.Margin = new Padding(0, 2, 0, 10);
        _sidebarStack.Controls.Add(_cmbEngine);

        _sidebarStack.Controls.Add(MakeSectionHeader("ALIGNMENT & SURFACE NORMALS", w));

        StyleCheck(_chkLevel, "Auto Floor-Level (Floor Normal -> +Z, Z = 0)", true, w);
        _sidebarStack.Controls.Add(_chkLevel);

        StyleCheck(_chkSquare, "Auto Wall-Square (Align Walls to X & Y)", true, w);
        _sidebarStack.Controls.Add(_chkSquare);

        StyleCheck(_chkNormals, "Include Surface Normals (AutoCAD Lighting)", true, w);
        _sidebarStack.Controls.Add(_chkNormals);

        _sidebarStack.Controls.Add(MakeMutedCaption("Quick Rotation & Fine Angle Offset (deg):"));
        var rotRow = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Margin = new Padding(0, 2, 0, 4)
        };
        var btnM90 = MakeSmallBtn("-90°");
        btnM90.Click += (_, _) => AdjustExtraRot(-90m);
        var btnP90 = MakeSmallBtn("+90°");
        btnP90.Click += (_, _) => AdjustExtraRot(90m);
        var btn180 = MakeSmallBtn("180°");
        btn180.Click += (_, _) => AdjustExtraRot(180m);
        var btnZero = MakeSmallBtn("0°");
        btnZero.Click += (_, _) => _numExtraRot.Value = 0m;

        _numExtraRot.DecimalPlaces = 2;
        _numExtraRot.Increment = 0.25m;
        _numExtraRot.Minimum = -360m;
        _numExtraRot.Maximum = 360m;
        _numExtraRot.Value = 0m;
        _numExtraRot.Width = 84;
        _numExtraRot.Margin = new Padding(4, 2, 0, 0);

        rotRow.Controls.AddRange([btnM90, btnP90, btn180, btnZero, _numExtraRot]);
        _sidebarStack.Controls.Add(rotRow);

        _lblRotSummary.AutoSize = true;
        _lblRotSummary.UseMnemonic = false;
        _lblRotSummary.Text = "Rotation: --";
        _lblRotSummary.Margin = new Padding(0, 2, 0, 10);
        _sidebarStack.Controls.Add(_lblRotSummary);

        _sidebarStack.Controls.Add(MakeSectionHeader("PREVIEW ROOF SLICE & CROP BOX", w));

        var roofHdr = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight, AutoSize = true, Margin = new Padding(0) };
        roofHdr.Controls.Add(MakeMutedCaption("Plan Preview Ceiling Cut (view only): "));
        _lblRoofCutVal.AutoSize = true;
        _lblRoofCutVal.UseMnemonic = false;
        _lblRoofCutVal.Text = "80%";
        roofHdr.Controls.Add(_lblRoofCutVal);
        _sidebarStack.Controls.Add(roofHdr);

        _trkRoofCut.Minimum = 15;
        _trkRoofCut.Maximum = 100;
        _trkRoofCut.Value = 80;
        _trkRoofCut.TickFrequency = 10;
        _trkRoofCut.Width = w;
        _trkRoofCut.Margin = new Padding(0, 0, 0, 6);
        _sidebarStack.Controls.Add(_trkRoofCut);

        var btnResetCrop = MakeSecondaryButton("Reset Crop to Full Cloud Extents");
        btnResetCrop.Width = w;
        btnResetCrop.Margin = new Padding(0, 2, 0, 6);
        btnResetCrop.Click += (_, _) => ResetCropToFull();
        _sidebarStack.Controls.Add(btnResetCrop);

        _lblCropSummary.Width = w;
        _lblCropSummary.Height = 152;
        _lblCropSummary.UseMnemonic = false;
        _lblCropSummary.Padding = new Padding(8);
        _lblCropSummary.Font = new Font("Consolas", 8.8f);
        _lblCropSummary.Text = "Export Bounds:\n  Load a scan to inspect bounds\n  and drag handles on Plan or\n  Elevation views to crop.";
        _sidebarStack.Controls.Add(_lblCropSummary);

        _sidebarHost.Controls.Add(_sidebarStack);
        return _sidebarHost;
    }

    private void SetTheme(bool isLight)
    {
        _theme = isLight ? ThemePalette.Light : ThemePalette.Dark;
        _settings.Theme = isLight ? "light" : "dark";
        AppConfig.SaveSettings(_settings);
        ApplyTheme(_theme);
    }

    private void ApplyTheme(ThemePalette t)
    {
        SuspendLayout();
        BackColor = t.WindowBg;
        ForeColor = t.TextPrimary;

        _menuStrip.BackColor = t.PanelBg;
        _menuStrip.ForeColor = t.TextPrimary;
        _menuStrip.Renderer = new ThemedMenuRenderer(t);
        foreach (ToolStripMenuItem topItem in _menuStrip.Items)
        {
            topItem.ForeColor = t.TextPrimary;
            foreach (ToolStripItem sub in topItem.DropDownItems)
            {
                sub.BackColor = t.PanelBg;
                sub.ForeColor = t.TextPrimary;
            }
        }
        _miViewLight.Checked = t.IsLight;
        _miViewDark.Checked = !t.IsLight;

        _rootLayout.BackColor = t.WindowBg;
        _topPanel.BackColor = t.PanelBg;
        _sidebarHost.BackColor = t.PanelBg;
        _sidebarStack.BackColor = t.PanelBg;
        _bottomBar.BackColor = t.PanelBg;
        _trkRoofCut.BackColor = t.PanelBg;

        foreach (var card in _canvasCards)
            card.BackColor = t.PanelBg;

        _planCanvas.BackColor = t.CanvasBg;
        _elevCanvas.BackColor = t.CanvasBg;

        foreach (var lbl in _primaryLabels) lbl.ForeColor = t.TextPrimary;
        foreach (var lbl in _mutedLabels) lbl.ForeColor = t.TextMuted;
        foreach (var lbl in _accentHeaders) lbl.ForeColor = t.AccentBlue;

        _lblScanBadge.ForeColor = t.AccentBlue;
        _lblRotSummary.ForeColor = t.AccentBlue;
        _lblRoofCutVal.ForeColor = t.AccentBlue;

        _lblCropSummary.BackColor = t.CardBg;
        _lblCropSummary.ForeColor = t.TextPrimary;

        foreach (TextBox tb in new[] { _txtInput, _txtOutput })
        {
            tb.BackColor = t.InputBg;
            tb.ForeColor = t.TextPrimary;
        }

        foreach (ComboBox cb in new[] { _cmbUnits, _cmbOrigin, _cmbEngine })
        {
            cb.BackColor = t.InputBg;
            cb.ForeColor = t.TextPrimary;
        }

        _numExtraRot.BackColor = t.InputBg;
        _numExtraRot.ForeColor = t.TextPrimary;

        foreach (CheckBox chk in new[] { _chkLevel, _chkSquare, _chkNormals })
            chk.ForeColor = t.TextPrimary;

        foreach (var b in _secondaryButtons)
        {
            b.BackColor = t.CardBg;
            b.ForeColor = t.TextPrimary;
            b.FlatAppearance.BorderColor = t.Border;
        }

        if (_cts == null)
        {
            _btnConvert.BackColor = t.PrimaryBtnBg;
            _btnConvert.ForeColor = t.PrimaryBtnText;
            _btnConvert.FlatAppearance.BorderColor = t.PrimaryBtnBg;
        }

        ResumeLayout(true);
        RebuildPreviews();
    }

    private void ToggleElevationAxis()
    {
        _elevShowYZ = !_elevShowYZ;
        _btnToggleElevAxis.Text = _elevShowYZ ? "Axis: Y-Z (Side)" : "Axis: X-Z (Front)";
        RebuildPreviews();
    }

    private void OpenHelp(HelpTopic topic)
    {
        using var dlg = new HelpDialog(_theme, topic);
        dlg.ShowDialog(this);
    }

    private void OpenAbout()
    {
        using var dlg = new AboutDialog(_theme);
        dlg.ShowDialog(this);
    }

    private void WireEvents()
    {
        DragEnter += (_, e) =>
        {
            if (e.Data?.GetDataPresent(DataFormats.FileDrop) == true)
                e.Effect = DragDropEffects.Copy;
        };
        DragDrop += (_, e) =>
        {
            if (e.Data?.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
                LoadScanAsync(files[0]);
        };

        _txtOutput.TextChanged += (_, _) =>
        {
            if (_cts == null)
                _btnConvert.Text = OpenCloudWriters.GetConvertButtonText(_txtOutput.Text);
        };
        _cmbUnits.SelectedIndexChanged += (_, _) => { if (!_suppressEvents) UpdateReadouts(); };
        _cmbOrigin.SelectedIndexChanged += (_, _) => { if (!_suppressEvents) { RebuildPreviews(); UpdateReadouts(); } };
        _chkLevel.CheckedChanged += (_, _) => { if (!_suppressEvents) RecomputeBoundsAndRedraw(resetCrop: true); };
        _chkSquare.CheckedChanged += (_, _) => { if (!_suppressEvents) RecomputeBoundsAndRedraw(resetCrop: true); };
        _chkNormals.CheckedChanged += (_, _) =>
        {
            if (_suppressEvents || _analysis == null) return;
            if (!string.IsNullOrWhiteSpace(_txtInput.Text))
                LoadScanAsync(_txtInput.Text.Trim(), preserveTransformSettings: true);
        };
        _numExtraRot.ValueChanged += (_, _) => { if (!_suppressEvents) RecomputeBoundsAndRedraw(resetCrop: true); };
        _trkRoofCut.Scroll += (_, _) =>
        {
            _lblRoofCutVal.Text = _trkRoofCut.Value == 100 ? "100% (Full Roof)" : $"{_trkRoofCut.Value}%";
            RebuildPreviews();
        };

        _planCanvas.Paint += OnPlanPaint;
        _planCanvas.Resize += (_, _) => RebuildPreviews();
        _planCanvas.MouseDown += OnPlanMouseDown;
        _planCanvas.MouseMove += OnPlanMouseMove;
        _planCanvas.MouseUp += (_, _) => _activeDrag = DragHandle.None;

        _elevCanvas.Paint += OnElevPaint;
        _elevCanvas.Resize += (_, _) => RebuildPreviews();
        _elevCanvas.MouseDown += OnElevMouseDown;
        _elevCanvas.MouseMove += OnElevMouseMove;
        _elevCanvas.MouseUp += (_, _) => _activeDrag = DragHandle.None;
    }

    private void AdjustExtraRot(decimal delta)
    {
        decimal v = _numExtraRot.Value + delta;
        while (v > 180m) v -= 360m;
        while (v <= -180m) v += 360m;
        _numExtraRot.Value = v;
    }

    private void BrowseInputFolder()
    {
        using var dlg = new FolderBrowserDialog
        {
            Description = "Select a Ray Studio Scan Folder (or shading subfolder)",
            InitialDirectory = AppConfig.GetInitialScansDir(_settings)
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _settings.LastScansDir = Path.GetDirectoryName(dlg.SelectedPath) ?? dlg.SelectedPath;
            AppConfig.SaveSettings(_settings);
            LoadScanAsync(dlg.SelectedPath);
        }
    }

    private void BrowseInputFile()
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Select Point Cloud (.ply, .pcd, .las)",
            Filter = "Point Clouds (*.ply;*.pcd;*.las)|*.ply;*.pcd;*.las|All Files (*.*)|*.*",
            InitialDirectory = AppConfig.GetInitialScansDir(_settings)
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _settings.LastScansDir = Path.GetDirectoryName(dlg.FileName);
            AppConfig.SaveSettings(_settings);
            LoadScanAsync(dlg.FileName);
        }
    }

    private void BrowseOutputRcs()
    {
        string initDir = !string.IsNullOrWhiteSpace(_txtOutput.Text)
            ? (Path.GetDirectoryName(_txtOutput.Text) ?? "")
            : (_settings.LastOutputDir ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        if (!Directory.Exists(initDir))
            initDir = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        string baseName = string.IsNullOrWhiteSpace(_txtOutput.Text)
            ? "scan"
            : Path.GetFileNameWithoutExtension(_txtOutput.Text);

        using var dlg = new SaveFileDialog
        {
            Title = "Save Aligned Point Cloud As",
            Filter = OpenCloudWriters.SaveDialogFilter,
            FilterIndex = OpenCloudWriters.GetFilterIndexForPath(_txtOutput.Text),
            AddExtension = true,
            DefaultExt = "rcs",
            InitialDirectory = initDir,
            FileName = baseName
        };
        if (dlg.ShowDialog(this) == DialogResult.OK)
        {
            _txtOutput.Text = dlg.FileName;
            _settings.LastOutputDir = Path.GetDirectoryName(dlg.FileName);
            AppConfig.SaveSettings(_settings);
        }
    }

    public async void LoadScanAsync(string inputPath, bool preserveTransformSettings = false)
    {
        try
        {
            _txtInput.Text = inputPath;
            _lblStatus.Text = "Analyzing scan floor plane, wall orientation, and loading 3D preview...";
            _progress.Style = ProgressBarStyle.Marquee;
            UseWaitCursor = true;

            bool preferNormals = _chkNormals.Checked;
            ScanAnalysis ar = await Task.Run(() => ScanMath.Analyze(inputPath, preferNormals, 260000));
            _analysis = ar;

            if (!preserveTransformSettings || string.IsNullOrWhiteSpace(_txtOutput.Text))
            {
                string prevExt = Path.GetExtension(_txtOutput.Text ?? "");
                string suggested = AppConfig.SuggestOutputRcsPath(ar.Discovery, _settings);
                if (!string.IsNullOrWhiteSpace(prevExt) && OpenCloudWriters.ResolveFormat(prevExt) != ExportFormat.Rcs)
                    suggested = Path.ChangeExtension(suggested, prevExt);
                _txtOutput.Text = suggested;
            }

            if (!preserveTransformSettings)
            {
                _suppressEvents = true;
                _numExtraRot.Value = 0m;
                _suppressEvents = false;
            }

            string fileName = Path.GetFileName(ar.Discovery.ChosenFile);
            bool hasSibRgb = !ar.HasRgb && (!string.IsNullOrEmpty(ar.Discovery.PcdColorFile) || !string.IsNullOrEmpty(ar.Discovery.PlyNormalsFile));
            string rgbDesc = ar.HasRgb ? "RGB" : (hasSibRgb ? "RGB merged from folder" : "Gray");
            string normDesc = ar.HasNormals
                ? " + Surface Normals"
                : (_chkNormals.Checked ? " + Normals merged/computed on export" : " (normals disabled)");
            string floorDesc = ar.FloorFound ? $"Floor Tilt: {ar.FloorTiltDeg:F2} deg" : "No clear floor: not leveled";
            _lblScanBadge.Text =
                $"Source: {fileName}  |  {ar.PointCount:N0} pts ({rgbDesc}{normDesc})  |  {floorDesc}  |  Auto Wall Angle: {ar.AutoWallDeg:F2} deg";

            RecomputeBoundsAndRedraw(resetCrop: !preserveTransformSettings);
            _lblStatus.Text = ar.FloorFound
                ? $"Loaded {ar.PointCount:N0} points in {ar.ElapsedSec:F2} s. Ready to crop or convert."
                : $"No clear floor ({ar.FloorNote}). The cloud keeps its own tilt and height.";
        }
        catch (Exception ex)
        {
            _lblStatus.Text = "Failed to analyze scan.";
            MessageBox.Show(this, ex.Message, "Ray2RCS - Load Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _progress.Style = ProgressBarStyle.Continuous;
            _progress.Value = 0;
            UseWaitCursor = false;
        }
    }

    private double CurrentTotalZRotDeg()
    {
        if (_analysis == null) return 0.0;
        double wall = _chkSquare.Checked ? _analysis.AutoWallDeg : 0.0;
        return -wall + (double)_numExtraRot.Value;
    }

    private void RecomputeBoundsAndRedraw(bool resetCrop)
    {
        if (_analysis == null || _analysis.PreviewPoints.Length == 0) return;

        double rotDeg = CurrentTotalZRotDeg();
        double rad = rotDeg * Math.PI / 180.0;
        double c = Math.Cos(rad), s = Math.Sin(rad);
        bool useLevel = _chkLevel.Checked;
        float rawFloorZ = (float)_analysis.RawFloorZ0M;

        double minX = 1e30, maxX = -1e30, minY = 1e30, maxY = -1e30, minZ = 1e30, maxZ = -1e30;
        foreach (ref readonly PreviewPoint p in _analysis.PreviewPoints.AsSpan())
        {
            double sx = useLevel ? p.LeveledX : p.RawX;
            double sy = useLevel ? p.LeveledY : p.RawY;
            double sz = useLevel ? p.LeveledZ : (p.RawZ - rawFloorZ);

            double rx = c * sx - s * sy;
            double ry = s * sx + c * sy;
            if (rx < minX) minX = rx;
            if (rx > maxX) maxX = rx;
            if (ry < minY) minY = ry;
            if (ry > maxY) maxY = ry;
            if (sz < minZ) minZ = sz;
            if (sz > maxZ) maxZ = sz;
        }

        _fullMinX = minX; _fullMaxX = maxX;
        _fullMinY = minY; _fullMaxY = maxY;
        _fullMinZ = minZ; _fullMaxZ = maxZ;

        if (resetCrop || !_isCropped)
        {
            _cropMinX = _fullMinX; _cropMaxX = _fullMaxX;
            _cropMinY = _fullMinY; _cropMaxY = _fullMaxY;
            _cropMinZ = _fullMinZ; _cropMaxZ = _fullMaxZ;
            _isCropped = false;
        }

        RebuildPreviews();
        UpdateReadouts();
    }

    private void ResetCropToFull()
    {
        if (_analysis == null) return;
        _cropMinX = _fullMinX; _cropMaxX = _fullMaxX;
        _cropMinY = _fullMinY; _cropMaxY = _fullMaxY;
        _cropMinZ = _fullMinZ; _cropMaxZ = _fullMaxZ;
        _isCropped = false;
        RebuildPreviews();
        UpdateReadouts();
    }

    private (double scale, string suffix) GetSelectedUnitScale()
    {
        return _cmbUnits.SelectedIndex switch
        {
            1 => (ScanMath.FeetPerMeter, "ft"),
            2 => (1.0, "m"),
            _ => (ScanMath.InchesPerMeter, "in")
        };
    }

    private void UpdateReadouts()
    {
        if (_analysis == null) return;
        double wall = _chkSquare.Checked ? _analysis.AutoWallDeg : 0.0;
        double extra = (double)_numExtraRot.Value;
        double total = -wall + extra;
        _lblRotSummary.Text = $"Applied Z-Rot: {total:F2}°  (Wall: {-wall:F2}°, Extra: {extra:+0.00;-0.00;0.00}°)";

        var (uScale, uSuf) = GetSelectedUnitScale();
        double dxM = Math.Max(0, _cropMaxX - _cropMinX);
        double dyM = Math.Max(0, _cropMaxY - _cropMinY);
        double dzM = Math.Max(0, _cropMaxZ - _cropMinZ);

        double z0Out = _cropMinZ * uScale;
        double z1Out = _cropMaxZ * uScale;

        int keptSample = 0;
        double rad = total * Math.PI / 180.0;
        double c = Math.Cos(rad), s = Math.Sin(rad);
        bool useLevel = _chkLevel.Checked;
        float rawFloorZ = (float)_analysis.RawFloorZ0M;
        foreach (ref readonly PreviewPoint p in _analysis.PreviewPoints.AsSpan())
        {
            double sx = useLevel ? p.LeveledX : p.RawX;
            double sy = useLevel ? p.LeveledY : p.RawY;
            double sz = useLevel ? p.LeveledZ : (p.RawZ - rawFloorZ);
            double rx = c * sx - s * sy;
            double ry = s * sx + c * sy;
            if (!_isCropped || (rx >= _cropMinX && rx <= _cropMaxX && ry >= _cropMinY && ry <= _cropMaxY && sz >= _cropMinZ && sz <= _cropMaxZ))
                keptSample++;
        }
        double pctKept = _analysis.PreviewPoints.Length > 0 ? 100.0 * keptSample / _analysis.PreviewPoints.Length : 100.0;
        long estPts = (long)Math.Round(_analysis.PointCount * (pctKept / 100.0));

        _lblCropSummary.Text =
            $"Mode:   {(_isCropped ? "CROPPED" : "FULL EXTENTS")} (~{estPts:N0} pts, {pctKept:F1}%)\n" +
            $"Span X: {dxM * uScale,9:F1} {uSuf}  ({dxM * ScanMath.FeetPerMeter:F1} ft)\n" +
            $"Span Y: {dyM * uScale,9:F1} {uSuf}  ({dyM * ScanMath.FeetPerMeter:F1} ft)\n" +
            $"Span Z: {dzM * uScale,9:F1} {uSuf}  ({dzM * ScanMath.FeetPerMeter:F1} ft)\n" +
            $"Z Band: {z0Out:F1} .. {z1Out:F1} {uSuf}{(_analysis.FloorFound ? " (Floor = 0)" : "")}";
    }

    private uint ShadePointColor(byte pr, byte pg, byte pb, bool inside)
    {
        if (_theme.IsLight)
        {
            // Darken overly bright points slightly so walls contrast clearly against white drafting paper
            int r = Math.Clamp((int)(pr * 0.82f), 0, 220);
            int g = Math.Clamp((int)(pg * 0.82f), 0, 220);
            int b = Math.Clamp((int)(pb * 0.82f), 0, 220);
            if (!inside)
            {
                // Blend 78% toward light canvas #F8FAFC (248, 250, 252)
                r = (r * 22 + 248 * 78) / 100;
                g = (g * 22 + 250 * 78) / 100;
                b = (b * 22 + 252 * 78) / 100;
            }
            return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }
        else
        {
            int r = Math.Min(255, (int)(pr * 1.18f + 10));
            int g = Math.Min(255, (int)(pg * 1.18f + 10));
            int b = Math.Min(255, (int)(pb * 1.18f + 10));
            if (!inside) { r >>= 2; g >>= 2; b >>= 2; }
            return 0xFF000000u | ((uint)r << 16) | ((uint)g << 8) | (uint)b;
        }
    }

    private unsafe void RebuildPreviews()
    {
        if (_analysis == null || _analysis.PreviewPoints.Length == 0)
        {
            _planCanvas.Invalidate();
            _elevCanvas.Invalidate();
            return;
        }

        double rotDeg = CurrentTotalZRotDeg();
        double rad = rotDeg * Math.PI / 180.0;
        float cf = (float)Math.Cos(rad), sf = (float)Math.Sin(rad);
        bool useLevel = _chkLevel.Checked;
        float rawFloorZ = (float)_analysis.RawFloorZ0M;

        double roofFrac = _trkRoofCut.Value / 100.0;
        double planRoofZ = _trkRoofCut.Value >= 100
            ? _fullMaxZ + 10.0
            : (_fullMinZ + (_fullMaxZ - _fullMinZ) * roofFrac);

        uint bgArgb = _theme.CanvasBgArgb;

        // 1. Render Plan Bitmap
        int pw = Math.Max(64, _planCanvas.ClientSize.Width);
        int ph = Math.Max(64, _planCanvas.ClientSize.Height);
        _planBmp?.Dispose();
        _planBmp = new Bitmap(pw, ph, PixelFormat.Format32bppRgb);

        const int pad = 26;
        double spanX = Math.Max(0.5, _fullMaxX - _fullMinX);
        double spanY = Math.Max(0.5, _fullMaxY - _fullMinY);
        _planScale = Math.Min((pw - 2 * pad) / spanX, (ph - 2 * pad) / spanY);
        float drawW = (float)(spanX * _planScale);
        float drawH = (float)(spanY * _planScale);
        float ox = (pw - drawW) * 0.5f;
        float oy = (ph - drawH) * 0.5f;
        _planPlotRect = new RectangleF(ox, oy, drawW, drawH);
        _planWorldX0 = _fullMinX;
        _planWorldY1 = _fullMaxY;

        BitmapData pbd = _planBmp.LockBits(new Rectangle(0, 0, pw, ph), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            uint* pixels = (uint*)pbd.Scan0;
            int strideUint = pbd.Stride / 4;
            for (int i = 0; i < strideUint * ph; i++) pixels[i] = bgArgb;

            float[] zBuf = new float[pw * ph];
            Array.Fill(zBuf, -1e20f);

            float invScale = (float)_planScale;
            float wx0 = (float)_planWorldX0;
            float wy1 = (float)_planWorldY1;

            foreach (ref readonly PreviewPoint p in _analysis.PreviewPoints.AsSpan())
            {
                float sx = useLevel ? p.LeveledX : p.RawX;
                float sy = useLevel ? p.LeveledY : p.RawY;
                float sz = useLevel ? p.LeveledZ : (p.RawZ - rawFloorZ);
                if (sz > planRoofZ) continue;

                float rx = cf * sx - sf * sy;
                float ry = sf * sx + cf * sy;

                int px = (int)(ox + (rx - wx0) * invScale);
                int py = (int)(oy + (wy1 - ry) * invScale);
                if ((uint)px >= (uint)pw || (uint)py >= (uint)ph) continue;

                int idx = py * pw + px;
                if (sz < zBuf[idx]) continue;
                zBuf[idx] = sz;

                bool inside = !_isCropped ||
                              (rx >= _cropMinX && rx <= _cropMaxX &&
                               ry >= _cropMinY && ry <= _cropMaxY &&
                               sz >= _cropMinZ && sz <= _cropMaxZ);

                uint col = ShadePointColor(p.R, p.G, p.B, inside);
                pixels[py * strideUint + px] = col;
                if (px + 1 < pw && sz >= zBuf[idx + 1])
                {
                    zBuf[idx + 1] = sz;
                    pixels[py * strideUint + px + 1] = col;
                }
                if (py + 1 < ph && sz >= zBuf[idx + pw])
                {
                    zBuf[idx + pw] = sz;
                    pixels[(py + 1) * strideUint + px] = col;
                }
            }
        }
        finally
        {
            _planBmp.UnlockBits(pbd);
        }

        // 2. Render Elevation Bitmap
        int ew = Math.Max(64, _elevCanvas.ClientSize.Width);
        int eh = Math.Max(64, _elevCanvas.ClientSize.Height);
        _elevBmp?.Dispose();
        _elevBmp = new Bitmap(ew, eh, PixelFormat.Format32bppRgb);

        double hMin = _elevShowYZ ? _fullMinY : _fullMinX;
        double hMax = _elevShowYZ ? _fullMaxY : _fullMaxX;
        double spanH = Math.Max(0.5, hMax - hMin);
        double spanZ = Math.Max(0.5, _fullMaxZ - _fullMinZ);
        _elevScale = Math.Min((ew - 2 * pad) / spanH, (eh - 2 * pad) / spanZ);
        float edrawW = (float)(spanH * _elevScale);
        float edrawH = (float)(spanZ * _elevScale);
        float eox = (ew - edrawW) * 0.5f;
        float eoy = (eh - edrawH) * 0.5f;
        _elevPlotRect = new RectangleF(eox, eoy, edrawW, edrawH);
        _elevWorldH0 = hMin;
        _elevWorldZ1 = _fullMaxZ;

        BitmapData ebd = _elevBmp.LockBits(new Rectangle(0, 0, ew, eh), ImageLockMode.WriteOnly, PixelFormat.Format32bppRgb);
        try
        {
            uint* pixels = (uint*)ebd.Scan0;
            int strideUint = ebd.Stride / 4;
            for (int i = 0; i < strideUint * eh; i++) pixels[i] = bgArgb;

            float eInv = (float)_elevScale;
            float eh0 = (float)_elevWorldH0;
            float ez1 = (float)_elevWorldZ1;

            foreach (ref readonly PreviewPoint p in _analysis.PreviewPoints.AsSpan())
            {
                float sx = useLevel ? p.LeveledX : p.RawX;
                float sy = useLevel ? p.LeveledY : p.RawY;
                float sz = useLevel ? p.LeveledZ : (p.RawZ - rawFloorZ);

                float rx = cf * sx - sf * sy;
                float ry = sf * sx + cf * sy;
                float horiz = _elevShowYZ ? ry : rx;

                int px = (int)(eox + (horiz - eh0) * eInv);
                int py = (int)(eoy + (ez1 - sz) * eInv);
                if ((uint)px >= (uint)ew || (uint)py >= (uint)eh) continue;

                bool inside = !_isCropped ||
                              (rx >= _cropMinX && rx <= _cropMaxX &&
                               ry >= _cropMinY && ry <= _cropMaxY &&
                               sz >= _cropMinZ && sz <= _cropMaxZ);

                pixels[py * strideUint + px] = ShadePointColor(p.R, p.G, p.B, inside);
            }
        }
        finally
        {
            _elevBmp.UnlockBits(ebd);
        }

        _planCanvas.Invalidate();
        _elevCanvas.Invalidate();
    }

    private PointF PlanWorldToScreen(double wx, double wy) => new(
        (float)(_planPlotRect.Left + (wx - _planWorldX0) * _planScale),
        (float)(_planPlotRect.Top + (_planWorldY1 - wy) * _planScale));

    private (double wx, double wy) PlanScreenToWorld(Point pt) => (
        _planWorldX0 + (pt.X - _planPlotRect.Left) / Math.Max(1e-6, _planScale),
        _planWorldY1 - (pt.Y - _planPlotRect.Top) / Math.Max(1e-6, _planScale));

    private float ElevZToScreen(double wz) =>
        (float)(_elevPlotRect.Top + (_elevWorldZ1 - wz) * _elevScale);

    private double ElevScreenToZ(int sy) =>
        _elevWorldZ1 - (sy - _elevPlotRect.Top) / Math.Max(1e-6, _elevScale);

    private void OnPlanPaint(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_planBmp != null) g.DrawImageUnscaled(_planBmp, 0, 0);

        if (_analysis == null)
        {
            DrawEmptyPrompt(g, _planCanvas.ClientRectangle, "Drop a Ray Studio scan folder or click 'Browse Folder...'");
            return;
        }

        using var gridPen = new Pen(_theme.GridLine, 1f) { DashStyle = DashStyle.Dot };
        double gridStepM = 9.144; // 30'-0" structural grid
        if ((_fullMaxX - _fullMinX) < 25.0) gridStepM = 3.048; // 10'-0"
        for (double gx = Math.Ceiling(_fullMinX / gridStepM) * gridStepM; gx <= _fullMaxX; gx += gridStepM)
        {
            float sx = PlanWorldToScreen(gx, 0).X;
            g.DrawLine(gridPen, sx, _planPlotRect.Top, sx, _planPlotRect.Bottom);
        }
        for (double gy = Math.Ceiling(_fullMinY / gridStepM) * gridStepM; gy <= _fullMaxY; gy += gridStepM)
        {
            float sy = PlanWorldToScreen(0, gy).Y;
            g.DrawLine(gridPen, _planPlotRect.Left, sy, _planPlotRect.Right, sy);
        }

        PointF tl = PlanWorldToScreen(_cropMinX, _cropMaxY);
        PointF br = PlanWorldToScreen(_cropMaxX, _cropMinY);
        RectangleF cropRect = new(tl.X, tl.Y, Math.Max(2, br.X - tl.X), Math.Max(2, br.Y - tl.Y));

        using var cropPen = new Pen(_theme.AccentBlue, 1.8f);
        g.DrawRectangle(cropPen, cropRect.X, cropRect.Y, cropRect.Width, cropRect.Height);

        PointF originScreen;
        if (_cmbOrigin.SelectedIndex == 0)
            originScreen = new PointF(cropRect.Left, cropRect.Bottom);
        else if (_cmbOrigin.SelectedIndex == 1 && _analysis.Discovery.HasWalkStart)
        {
            var ws = _analysis.Discovery.WalkStartRawM;
            Vec3d lws = _chkLevel.Checked ? Mat3.Apply(_analysis.LevelMatrix, ws.X, ws.Y, ws.Z) : ws;
            Vec3d rws = Mat3.Apply(Mat3.RotZ(CurrentTotalZRotDeg()), lws.X, lws.Y, lws.Z);
            originScreen = PlanWorldToScreen(rws.X, rws.Y);
        }
        else
        {
            originScreen = PlanWorldToScreen(0, 0);
        }
        using var axX = new Pen(Color.FromArgb(220, 38, 38), 2.2f);
        using var axY = new Pen(_theme.AccentGreen, 2.2f);
        g.DrawLine(axX, originScreen.X, originScreen.Y, originScreen.X + 26, originScreen.Y);
        g.DrawLine(axY, originScreen.X, originScreen.Y, originScreen.X, originScreen.Y - 26);
        using var origFont = new Font("Segoe UI Semibold", 8f);
        using var origBrush = new SolidBrush(_theme.OriginLabel);
        g.DrawString("(0,0)", origFont, origBrush, originScreen.X + 4, originScreen.Y - 16);

        using var handleBrush = new SolidBrush(_theme.AccentBlue);
        foreach (PointF hp in GetPlanHandles(cropRect))
            g.FillRectangle(handleBrush, hp.X - 4, hp.Y - 4, 8, 8);

        var (uScale, uSuf) = GetSelectedUnitScale();
        string dimTxt = $"{(_cropMaxX - _cropMinX) * uScale:F1} x {(_cropMaxY - _cropMinY) * uScale:F1} {uSuf}";
        using var badgeBg = new SolidBrush(_theme.BadgeBg);
        SizeF tsz = g.MeasureString(dimTxt, origFont);
        g.FillRectangle(badgeBg, cropRect.Left + 6, cropRect.Top + 6, tsz.Width + 8, tsz.Height + 4);
        g.DrawString(dimTxt, origFont, handleBrush, cropRect.Left + 10, cropRect.Top + 8);
    }

    private static PointF[] GetPlanHandles(RectangleF r) =>
    [
        new(r.Left, r.Top), new(r.Right, r.Top), new(r.Left, r.Bottom), new(r.Right, r.Bottom),
        new(r.Left + r.Width * 0.5f, r.Top), new(r.Left + r.Width * 0.5f, r.Bottom),
        new(r.Left, r.Top + r.Height * 0.5f), new(r.Right, r.Top + r.Height * 0.5f)
    ];

    private void OnElevPaint(object? sender, PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (_elevBmp != null) g.DrawImageUnscaled(_elevBmp, 0, 0);
        if (_analysis == null) return;

        float yFloor = ElevZToScreen(0.0);
        if (yFloor >= _elevPlotRect.Top - 10 && yFloor <= _elevPlotRect.Bottom + 10)
        {
            using var floorPen = new Pen(_theme.AccentGreen, 1.5f) { DashStyle = DashStyle.Dash };
            g.DrawLine(floorPen, _elevPlotRect.Left, yFloor, _elevPlotRect.Right, yFloor);
            using var fnt = new Font("Segoe UI Semibold", 8f);
            using var grBrush = new SolidBrush(_theme.AccentGreen);
            g.DrawString(_analysis.FloorFound ? "FLOOR Z = 0" : "Z = 0", fnt, grBrush, _elevPlotRect.Left + 6, yFloor - 15);
        }

        float yTop = ElevZToScreen(_cropMaxZ);
        float yBot = ElevZToScreen(_cropMinZ);
        using var zPen = new Pen(_theme.AccentAmber, 1.8f);
        using var zBrush = new SolidBrush(_theme.AccentAmber);
        g.DrawLine(zPen, _elevPlotRect.Left, yTop, _elevPlotRect.Right, yTop);
        g.DrawLine(zPen, _elevPlotRect.Left, yBot, _elevPlotRect.Right, yBot);
        g.FillRectangle(zBrush, _elevPlotRect.Right - 44, yTop - 4, 40, 8);
        g.FillRectangle(zBrush, _elevPlotRect.Right - 44, yBot - 4, 40, 8);

        var (uScale, uSuf) = GetSelectedUnitScale();
        using var lblFont = new Font("Segoe UI Semibold", 8f);
        g.DrawString($"Z Max: {_cropMaxZ * uScale:F1} {uSuf}", lblFont, zBrush, _elevPlotRect.Right - 155, yTop + 4);
        g.DrawString($"Z Min: {_cropMinZ * uScale:F1} {uSuf}", lblFont, zBrush, _elevPlotRect.Right - 155, yBot - 16);
    }

    private void DrawEmptyPrompt(Graphics g, Rectangle rect, string msg)
    {
        using var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        using var br = new SolidBrush(_theme.TextMuted);
        using var fnt = new Font("Segoe UI", 11f);
        g.DrawString(msg, fnt, br, rect, sf);
    }

    private void OnPlanMouseDown(object? sender, MouseEventArgs e)
    {
        if (_analysis == null || e.Button != MouseButtons.Left) return;
        PointF tl = PlanWorldToScreen(_cropMinX, _cropMaxY);
        PointF br = PlanWorldToScreen(_cropMaxX, _cropMinY);
        const float tol = 10f;

        bool nearL = Math.Abs(e.X - tl.X) <= tol;
        bool nearR = Math.Abs(e.X - br.X) <= tol;
        bool nearT = Math.Abs(e.Y - tl.Y) <= tol;
        bool nearB = Math.Abs(e.Y - br.Y) <= tol;

        if (nearL && nearT) _activeDrag = DragHandle.PlanMinXMaxY;
        else if (nearR && nearT) _activeDrag = DragHandle.PlanMaxXMaxY;
        else if (nearL && nearB) _activeDrag = DragHandle.PlanMinXMinY;
        else if (nearR && nearB) _activeDrag = DragHandle.PlanMaxXMinY;
        else if (nearL && e.Y >= tl.Y - tol && e.Y <= br.Y + tol) _activeDrag = DragHandle.PlanMinX;
        else if (nearR && e.Y >= tl.Y - tol && e.Y <= br.Y + tol) _activeDrag = DragHandle.PlanMaxX;
        else if (nearT && e.X >= tl.X - tol && e.X <= br.X + tol) _activeDrag = DragHandle.PlanMaxY;
        else if (nearB && e.X >= tl.X - tol && e.X <= br.X + tol) _activeDrag = DragHandle.PlanMinY;
        else if (e.X > tl.X && e.X < br.X && e.Y > tl.Y && e.Y < br.Y && _isCropped)
        {
            _activeDrag = DragHandle.PlanMoveInside;
            _dragStartPt = e.Location;
            _dragOrigMinX = _cropMinX; _dragOrigMaxX = _cropMaxX;
            _dragOrigMinY = _cropMinY; _dragOrigMaxY = _cropMaxY;
        }
    }

    private void OnPlanMouseMove(object? sender, MouseEventArgs e)
    {
        if (_analysis == null) return;
        if (_activeDrag == DragHandle.None)
        {
            PointF tl = PlanWorldToScreen(_cropMinX, _cropMaxY);
            PointF br = PlanWorldToScreen(_cropMaxX, _cropMinY);
            const float tol = 10f;
            bool nearL = Math.Abs(e.X - tl.X) <= tol, nearR = Math.Abs(e.X - br.X) <= tol;
            bool nearT = Math.Abs(e.Y - tl.Y) <= tol, nearB = Math.Abs(e.Y - br.Y) <= tol;
            if ((nearL && nearT) || (nearR && nearB)) _planCanvas.Cursor = Cursors.SizeNWSE;
            else if ((nearR && nearT) || (nearL && nearB)) _planCanvas.Cursor = Cursors.SizeNESW;
            else if (nearL || nearR) _planCanvas.Cursor = Cursors.SizeWE;
            else if (nearT || nearB) _planCanvas.Cursor = Cursors.SizeNS;
            else _planCanvas.Cursor = Cursors.Default;
            return;
        }

        var (wx, wy) = PlanScreenToWorld(e.Location);
        wx = Math.Clamp(wx, _fullMinX, _fullMaxX);
        wy = Math.Clamp(wy, _fullMinY, _fullMaxY);
        const double minSpan = 0.25;

        switch (_activeDrag)
        {
            case DragHandle.PlanMinX: _cropMinX = Math.Min(wx, _cropMaxX - minSpan); break;
            case DragHandle.PlanMaxX: _cropMaxX = Math.Max(wx, _cropMinX + minSpan); break;
            case DragHandle.PlanMinY: _cropMinY = Math.Min(wy, _cropMaxY - minSpan); break;
            case DragHandle.PlanMaxY: _cropMaxY = Math.Max(wy, _cropMinY + minSpan); break;
            case DragHandle.PlanMinXMaxY:
                _cropMinX = Math.Min(wx, _cropMaxX - minSpan);
                _cropMaxY = Math.Max(wy, _cropMinY + minSpan);
                break;
            case DragHandle.PlanMaxXMaxY:
                _cropMaxX = Math.Max(wx, _cropMinX + minSpan);
                _cropMaxY = Math.Max(wy, _cropMinY + minSpan);
                break;
            case DragHandle.PlanMinXMinY:
                _cropMinX = Math.Min(wx, _cropMaxX - minSpan);
                _cropMinY = Math.Min(wy, _cropMaxY - minSpan);
                break;
            case DragHandle.PlanMaxXMinY:
                _cropMaxX = Math.Max(wx, _cropMinX + minSpan);
                _cropMinY = Math.Min(wy, _cropMaxY - minSpan);
                break;
            case DragHandle.PlanMoveInside:
                double dx = (e.X - _dragStartPt.X) / Math.Max(1e-6, _planScale);
                double dy = -(e.Y - _dragStartPt.Y) / Math.Max(1e-6, _planScale);
                double w = _dragOrigMaxX - _dragOrigMinX;
                double h = _dragOrigMaxY - _dragOrigMinY;
                _cropMinX = Math.Clamp(_dragOrigMinX + dx, _fullMinX, _fullMaxX - w);
                _cropMaxX = _cropMinX + w;
                _cropMinY = Math.Clamp(_dragOrigMinY + dy, _fullMinY, _fullMaxY - h);
                _cropMaxY = _cropMinY + h;
                break;
        }
        _isCropped = true;
        RebuildPreviews();
        UpdateReadouts();
    }

    private void OnElevMouseDown(object? sender, MouseEventArgs e)
    {
        if (_analysis == null || e.Button != MouseButtons.Left) return;
        float yTop = ElevZToScreen(_cropMaxZ);
        float yBot = ElevZToScreen(_cropMinZ);
        if (Math.Abs(e.Y - yTop) <= 10f) _activeDrag = DragHandle.ElevMaxZ;
        else if (Math.Abs(e.Y - yBot) <= 10f) _activeDrag = DragHandle.ElevMinZ;
    }

    private void OnElevMouseMove(object? sender, MouseEventArgs e)
    {
        if (_analysis == null) return;
        if (_activeDrag == DragHandle.None)
        {
            float yTop = ElevZToScreen(_cropMaxZ);
            float yBot = ElevZToScreen(_cropMinZ);
            _elevCanvas.Cursor = (Math.Abs(e.Y - yTop) <= 10f || Math.Abs(e.Y - yBot) <= 10f)
                ? Cursors.SizeNS
                : Cursors.Default;
            return;
        }

        double wz = Math.Clamp(ElevScreenToZ(e.Y), _fullMinZ, _fullMaxZ);
        if (_activeDrag == DragHandle.ElevMaxZ) _cropMaxZ = Math.Max(wz, _cropMinZ + 0.2);
        else if (_activeDrag == DragHandle.ElevMinZ) _cropMinZ = Math.Min(wz, _cropMaxZ - 0.2);

        _isCropped = true;
        RebuildPreviews();
        UpdateReadouts();
    }

    private ConvertOptions GatherOptions()
    {
        string unitName = _cmbUnits.SelectedIndex switch { 1 => "feet", 2 => "meters", _ => "inches" };
        string originMode = _cmbOrigin.SelectedIndex switch { 1 => "walk-start", 2 => "raw", _ => "lower-left" };
        string engineMode = _cmbEngine.SelectedIndex switch { 1 => "builtin", 2 => "adsk", _ => "auto" };

        return new ConvertOptions
        {
            InputPath = _txtInput.Text.Trim(),
            OutputRcsPath = _txtOutput.Text.Trim(),
            Units = unitName,
            AutoLevelFloor = _chkLevel.Checked,
            AutoSquareWalls = _chkSquare.Checked,
            ExplicitWallAngleDeg = _analysis != null ? (_chkSquare.Checked ? _analysis.AutoWallDeg : 0.0) : null,
            ExtraRotationDeg = (double)_numExtraRot.Value,
            IncludeNormals = _chkNormals.Checked,
            OriginMode = originMode,
            RcsEngine = engineMode,
            HasCrop = _isCropped,
            CropInOutputUnits = false,
            CropMinX = _cropMinX, CropMaxX = _cropMaxX,
            CropMinY = _cropMinY, CropMaxY = _cropMaxY,
            CropMinZ = _cropMinZ, CropMaxZ = _cropMaxZ
        };
    }

    private void CopyCliToClipboard()
    {
        ConvertOptions o = GatherOptions();
        if (string.IsNullOrWhiteSpace(o.InputPath))
        {
            MessageBox.Show(this, "Select a scan folder or file first.", AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string launcher = AppConfig.CliLauncherPath;
        string prefix = launcher.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            ? $"dotnet \"{launcher}\""
            : $"\"{launcher}\"";

        var parts = new List<string>
        {
            prefix,
            $"\"{o.InputPath}\"",
            $"--out \"{o.OutputRcsPath}\"",
            $"--units {o.Units}",
            $"--origin {o.OriginMode}",
            $"--level {(o.AutoLevelFloor ? 1 : 0)}",
            $"--square {(o.AutoSquareWalls ? 1 : 0)}",
            $"--normals {(o.IncludeNormals ? 1 : 0)}"
        };
        if (!string.Equals(o.RcsEngine, "auto", StringComparison.OrdinalIgnoreCase))
            parts.Add($"--engine {o.RcsEngine}");
        if (Math.Abs(o.ExtraRotationDeg) > 1e-4)
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"--extra-rot {o.ExtraRotationDeg:F2}"));
        if (o.HasCrop)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture,
                $"--crop-m {o.CropMinX:F4},{o.CropMaxX:F4},{o.CropMinY:F4},{o.CropMaxY:F4},{o.CropMinZ:F4},{o.CropMaxZ:F4}"));
        }
        string cmd = string.Join(" ", parts);
        Clipboard.SetText(cmd);
        _lblStatus.Text = "Copied repeatable CLI command to clipboard.";
    }

    private void OpenOutputFolder()
    {
        string outPath = _txtOutput.Text.Trim();
        if (string.IsNullOrWhiteSpace(outPath)) return;
        string dir = Path.GetDirectoryName(outPath) ?? outPath;
        if (File.Exists(outPath))
            Process.Start("explorer.exe", $"/select,\"{outPath}\"");
        else if (Directory.Exists(dir))
            Process.Start("explorer.exe", $"\"{dir}\"");
    }

    private async void StartOrCancelConversion()
    {
        if (_cts != null)
        {
            _cts.Cancel();
            return;
        }

        ConvertOptions opt = GatherOptions();
        if (string.IsNullOrWhiteSpace(opt.InputPath) || string.IsNullOrWhiteSpace(opt.OutputRcsPath))
        {
            MessageBox.Show(this, "Please specify both an input scan folder/file and an output .rcs path.", AppInfo.AppName, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        _cts = new CancellationTokenSource();
        CancellationToken ct = _cts.Token;
        _btnConvert.Text = "Cancel Conversion";
        _btnConvert.BackColor = Color.FromArgb(185, 28, 28);
        _btnConvert.ForeColor = Color.White;
        _progress.Value = 0;

        try
        {
            ScanAnalysis? pre = _analysis;
            ConvertResult res = await Task.Run(() =>
                ScanMath.ConvertToRcs(opt, pre, (stage, pct) =>
                {
                    if (IsDisposed) return;
                    BeginInvoke(() =>
                    {
                        _progress.Value = Math.Clamp(pct, 0, 100);
                        _lblStatus.Text = $"{stage}... {pct}%";
                    });
                }, ct), ct);

            _progress.Value = 100;
            double mb = res.OutputBytes / (1024.0 * 1024.0);
            _lblStatus.Text =
                $"Done in {res.ElapsedSec:F1} s: {res.ExportedPoints:N0} pts -> {Path.GetFileName(res.OutputRcs)} ({mb:F1} MB, Verified={res.VerifiedByRcScan})";

            string fmtLabel = OpenCloudWriters.GetShortFormatLabel(OpenCloudWriters.ResolveFormat(res.OutputRcs));
            MessageBox.Show(this,
                $"{fmtLabel} export succeeded.\n\n" +
                $"Output: {res.OutputRcs}\n" +
                $"Engine: {res.SdkDllDir}\n" +
                $"Size: {mb:F1} MB\n" +
                $"Points Exported: {res.ExportedPoints:N0} (Verified: {res.VerifiedPoints:N0})\n" +
                $"Units Recorded: {res.FileUnits}{(res.FileUnits != res.RequestedUnits ? $" (standard .rcs meters; AutoCAD auto-scales into {res.RequestedUnits} drawings)" : "")} ({(res.FloorLeveled ? "Floor Z = 0" : "not leveled")}, Origin: {res.OriginMode})\n" +
                $"Attributes: RGB={(res.VerifiedHasRgb ? "Yes" : "No")}, Surface Normals={(res.VerifiedHasNormals ? $"Yes ({res.NormalsSource})" : "No")}\n" +
                $"Elapsed: {res.ElapsedSec:F1} s",
                "Ray2RCS - Export Complete",
                MessageBoxButtons.OK,
                MessageBoxIcon.Information);
        }
        catch (OperationCanceledException)
        {
            _lblStatus.Text = "Conversion cancelled.";
            _progress.Value = 0;
        }
        catch (Exception ex)
        {
            _lblStatus.Text = "Conversion failed.";
            MessageBox.Show(this, ex.Message, "Ray2RCS - Export Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            _cts.Dispose();
            _cts = null;
            _btnConvert.Text = OpenCloudWriters.GetConvertButtonText(_txtOutput.Text);
            _btnConvert.BackColor = _theme.PrimaryBtnBg;
            _btnConvert.ForeColor = _theme.PrimaryBtnText;
        }
    }

    // UI Factory Helpers
    private Panel WrapCanvasCard(string title, Control canvas, Button? rightHeaderButton)
    {
        var card = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(8),
            Margin = new Padding(0, 0, 0, 6)
        };
        card.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        card.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var hdr = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1 };
        hdr.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        hdr.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));

        var lbl = new Label
        {
            Text = title,
            UseMnemonic = false,
            AutoSize = true,
            Font = new Font("Segoe UI Semibold", 8.5f),
            Margin = new Padding(2, 2, 2, 6)
        };
        _mutedLabels.Add(lbl);
        hdr.Controls.Add(lbl, 0, 0);
        if (rightHeaderButton != null) hdr.Controls.Add(rightHeaderButton, 1, 0);

        canvas.Dock = DockStyle.Fill;

        card.Controls.Add(hdr, 0, 0);
        card.Controls.Add(canvas, 0, 1);
        _canvasCards.Add(card);
        return card;
    }

    private Label MakeLabel(string text, bool bold = false)
    {
        var lbl = new Label
        {
            Text = text,
            UseMnemonic = false,
            AutoSize = true,
            Font = new Font("Segoe UI", 9.2f, bold ? FontStyle.Bold : FontStyle.Regular),
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 4, 8, 4)
        };
        _primaryLabels.Add(lbl);
        return lbl;
    }

    private Label MakeMutedCaption(string text)
    {
        var lbl = new Label
        {
            Text = text,
            UseMnemonic = false,
            AutoSize = true,
            Font = new Font("Segoe UI", 8.8f),
            Margin = new Padding(0, 2, 0, 2)
        };
        _mutedLabels.Add(lbl);
        return lbl;
    }

    private Label MakeSectionHeader(string text, int width)
    {
        var lbl = new Label
        {
            Text = text,
            UseMnemonic = false,
            Width = width,
            Height = 24,
            Font = new Font("Segoe UI Semibold", 8.8f),
            Margin = new Padding(0, 4, 0, 4)
        };
        _accentHeaders.Add(lbl);
        return lbl;
    }

    private static void StyleTextBox(TextBox tb, string placeholder)
    {
        tb.Dock = DockStyle.Fill;
        tb.BorderStyle = BorderStyle.FixedSingle;
        tb.PlaceholderText = placeholder;
        tb.Margin = new Padding(0, 3, 6, 3);
    }

    private static void StyleCheck(CheckBox chk, string text, bool isChecked, int width)
    {
        chk.Text = text;
        chk.UseMnemonic = false;
        chk.Checked = isChecked;
        chk.Width = width;
        chk.AutoSize = true;
        chk.Margin = new Padding(0, 3, 0, 5);
    }

    private Button MakeSecondaryButton(string text)
    {
        var b = new Button { Text = text };
        StyleButton(b);
        _secondaryButtons.Add(b);
        return b;
    }

    private Button MakeSmallBtn(string text)
    {
        var b = new Button
        {
            Text = text,
            Width = 54,
            Height = 28,
            FlatStyle = FlatStyle.Flat,
            Margin = new Padding(0, 0, 4, 0),
            Cursor = Cursors.Hand
        };
        _secondaryButtons.Add(b);
        return b;
    }

    private static void StyleButton(Button b)
    {
        b.AutoSize = true;
        b.FlatStyle = FlatStyle.Flat;
        b.Padding = new Padding(10, 3, 10, 3);
        b.Margin = new Padding(3, 2, 3, 2);
        b.Cursor = Cursors.Hand;
    }
}

internal sealed class ThemedMenuRenderer : ToolStripProfessionalRenderer
{
    public ThemedMenuRenderer(ThemePalette t) : base(new ThemedColorTable(t)) { }
}

internal sealed class ThemedColorTable : ProfessionalColorTable
{
    private readonly ThemePalette _t;
    public ThemedColorTable(ThemePalette t) { _t = t; UseSystemColors = false; }
    public override Color MenuBorder => _t.Border;
    public override Color MenuItemBorder => _t.AccentBlue;
    public override Color MenuItemSelected => _t.CardBg;
    public override Color MenuItemSelectedGradientBegin => _t.CardBg;
    public override Color MenuItemSelectedGradientEnd => _t.CardBg;
    public override Color MenuItemPressedGradientBegin => _t.CardBg;
    public override Color MenuItemPressedGradientEnd => _t.CardBg;
    public override Color MenuStripGradientBegin => _t.PanelBg;
    public override Color MenuStripGradientEnd => _t.PanelBg;
    public override Color ToolStripDropDownBackground => _t.PanelBg;
    public override Color ImageMarginGradientBegin => _t.PanelBg;
    public override Color ImageMarginGradientMiddle => _t.PanelBg;
    public override Color ImageMarginGradientEnd => _t.PanelBg;
    public override Color SeparatorDark => _t.Border;
    public override Color SeparatorLight => _t.Border;
}

internal sealed class DoubleBufferedPanel : Panel
{
    public DoubleBufferedPanel()
    {
        DoubleBuffered = true;
        ResizeRedraw = true;
    }
}
