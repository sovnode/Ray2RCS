using System.Diagnostics;
using System.Runtime.InteropServices;

namespace Ray2RCS;

public enum HelpTopic
{
    OverviewAndWorkflow = 0,
    RayStudioBeginnerGuide = 1,
    AutoCadPointCloudGuide = 2,
    CliAndAutomation = 3
}

public sealed class HelpDialog : Form
{
    private readonly ThemePalette _theme;
    private readonly ListBox _navList = new();
    private readonly WebBrowser _browser = new();
    private HelpTopic _currentTopic;

    private static readonly (HelpTopic Topic, string Title)[] Chapters =
    [
        (HelpTopic.OverviewAndWorkflow, "1. Ray2RCS Complete User Guide"),
        (HelpTopic.RayStudioBeginnerGuide, "2. Using 3DMakerPro Eagle & Ray Studio"),
        (HelpTopic.AutoCadPointCloudGuide, "3. Opening & Using Point Clouds in AutoCAD"),
        (HelpTopic.CliAndAutomation, "4. Command-Line (CLI) & Batch Reference")
    ];

    public HelpDialog(ThemePalette theme, HelpTopic initialTopic)
    {
        _theme = theme;
        _currentTopic = initialTopic;

        Text = "Ray2RCS User Guide & Point Cloud Documentation";
        Size = new Size(1060, 760);
        MinimumSize = new Size(860, 580);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = theme.WindowBg;
        ForeColor = theme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            Padding = new Padding(10),
            BackColor = theme.WindowBg
        };
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 275f));
        root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // Left chapter sidebar
        var leftCard = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            BackColor = theme.PanelBg,
            Padding = new Padding(8),
            Margin = new Padding(0, 0, 8, 8)
        };
        leftCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        leftCard.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));

        var lblHdr = new Label
        {
            Text = "HELP TOPICS",
            UseMnemonic = false,
            AutoSize = true,
            ForeColor = theme.AccentBlue,
            Font = new Font("Segoe UI Semibold", 9f),
            Margin = new Padding(2, 2, 2, 8)
        };
        leftCard.Controls.Add(lblHdr, 0, 0);

        _navList.Dock = DockStyle.Fill;
        _navList.BackColor = theme.CardBg;
        _navList.ForeColor = theme.TextPrimary;
        _navList.BorderStyle = BorderStyle.FixedSingle;
        _navList.Font = new Font("Segoe UI", 9.5f);
        _navList.IntegralHeight = false;
        foreach (var ch in Chapters)
            _navList.Items.Add(ch.Title);
        _navList.SelectedIndex = (int)initialTopic;
        _navList.SelectedIndexChanged += (_, _) =>
        {
            if (_navList.SelectedIndex >= 0 && _navList.SelectedIndex < Chapters.Length)
            {
                _currentTopic = Chapters[_navList.SelectedIndex].Topic;
                RenderCurrentTopic();
            }
        };
        leftCard.Controls.Add(_navList, 0, 1);
        root.Controls.Add(leftCard, 0, 0);

        // Right HTML reader
        var rightCard = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = theme.PanelBg,
            Padding = new Padding(2),
            Margin = new Padding(0, 0, 0, 8)
        };
        _browser.Dock = DockStyle.Fill;
        _browser.IsWebBrowserContextMenuEnabled = true;
        _browser.AllowWebBrowserDrop = false;
        _browser.ScriptErrorsSuppressed = true;
        rightCard.Controls.Add(_browser);
        root.Controls.Add(rightCard, 1, 0);

        // Bottom buttons
        var bottomBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            BackColor = theme.WindowBg,
            Margin = new Padding(0)
        };

        var btnClose = MakeBtn("Close");
        btnClose.Click += (_, _) => Close();
        bottomBar.Controls.Add(btnClose);

        var btnOpenBrowser = MakeBtn("Open Full Guide in Web Browser / Print...");
        btnOpenBrowser.Click += (_, _) => OpenFullGuideInBrowser();
        bottomBar.Controls.Add(btnOpenBrowser);

        root.Controls.Add(bottomBar, 0, 1);
        root.SetColumnSpan(bottomBar, 2);

        Controls.Add(root);
        Shown += (_, _) => RenderCurrentTopic();
    }

    private Button MakeBtn(string text)
    {
        var b = new Button
        {
            Text = text,
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = _theme.CardBg,
            ForeColor = _theme.TextPrimary,
            Padding = new Padding(12, 4, 12, 4),
            Margin = new Padding(6, 2, 0, 2),
            Cursor = Cursors.Hand
        };
        b.FlatAppearance.BorderColor = _theme.Border;
        return b;
    }

    private void RenderCurrentTopic()
    {
        string body = _currentTopic switch
        {
            HelpTopic.RayStudioBeginnerGuide => GetRayStudioTopicHtml(),
            HelpTopic.AutoCadPointCloudGuide => GetAutoCadTopicHtml(),
            HelpTopic.CliAndAutomation => GetCliTopicHtml(),
            _ => GetOverviewTopicHtml()
        };
        _browser.DocumentText = WrapHtml(body, _theme.IsLight);
    }

    private void OpenFullGuideInBrowser()
    {
        try
        {
            string combined =
                GetOverviewTopicHtml() + "<hr/>" +
                GetRayStudioTopicHtml() + "<hr/>" +
                GetAutoCadTopicHtml() + "<hr/>" +
                GetCliTopicHtml();
            string html = WrapHtml(combined, isLight: true);
            Directory.CreateDirectory(AppConfig.DataDir);
            string outHtml = Path.Combine(AppConfig.DataDir, "Ray2RCS-User-Guide.html");
            File.WriteAllText(outHtml, html);
            Process.Start(new ProcessStartInfo(outHtml) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Ray2RCS Help", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static string WrapHtml(string bodyContent, bool isLight)
    {
        string bg = isLight ? "#FFFFFF" : "#181C23";
        string fg = isLight ? "#0F172A" : "#E2E8F0";
        string muted = isLight ? "#475569" : "#94A3B8";
        string card = isLight ? "#F8FAFC" : "#222731";
        string border = isLight ? "#CBD5E1" : "#3A4250";
        string accent = isLight ? "#0284C7" : "#38BDF8";
        string codeBg = isLight ? "#EFF6FF" : "#11141A";
        string tipBg = isLight ? "#F0FDF4" : "#13261C";
        string tipBorder = isLight ? "#16A34A" : "#22C55E";

        return $$"""
        <!DOCTYPE html>
        <html>
        <head>
        <meta charset="utf-8" />
        <meta http-equiv="X-UA-Compatible" content="IE=edge" />
        <style>
          body {
            font-family: 'Segoe UI', Tahoma, sans-serif;
            font-size: 14px;
            line-height: 1.6;
            background: {{bg}};
            color: {{fg}};
            margin: 0;
            padding: 22px 28px 36px 28px;
          }
          h1 { font-size: 22px; color: {{accent}}; margin-top: 0; margin-bottom: 10px; border-bottom: 1px solid {{border}}; padding-bottom: 8px; }
          h2 { font-size: 17px; color: {{fg}}; margin-top: 22px; margin-bottom: 8px; }
          h3 { font-size: 14.5px; color: {{accent}}; margin-top: 16px; margin-bottom: 4px; }
          p, li { color: {{fg}}; margin-top: 4px; margin-bottom: 8px; }
          ul, ol { padding-left: 22px; }
          code {
            font-family: Consolas, 'Courier New', monospace;
            font-size: 13px;
            background: {{codeBg}};
            padding: 2px 6px;
            border-radius: 4px;
            border: 1px solid {{border}};
          }
          pre {
            font-family: Consolas, 'Courier New', monospace;
            font-size: 12.5px;
            background: {{codeBg}};
            border: 1px solid {{border}};
            border-radius: 6px;
            padding: 12px 14px;
            overflow-x: auto;
            white-space: pre-wrap;
          }
          table {
            border-collapse: collapse;
            width: 100%;
            margin: 12px 0 16px 0;
            background: {{card}};
          }
          th, td {
            border: 1px solid {{border}};
            padding: 8px 11px;
            text-align: left;
            vertical-align: top;
            font-size: 13.5px;
          }
          th { background: {{codeBg}}; font-weight: 600; color: {{accent}}; }
          .callout {
            background: {{tipBg}};
            border-left: 4px solid {{tipBorder}};
            padding: 10px 14px;
            margin: 14px 0;
            border-radius: 4px;
          }
          .card {
            background: {{card}};
            border: 1px solid {{border}};
            border-radius: 6px;
            padding: 12px 16px;
            margin: 12px 0;
          }
          .muted { color: {{muted}}; font-size: 13px; }
          hr { border: none; border-top: 1px solid {{border}}; margin: 28px 0; }
        </style>
        </head>
        <body>
        {{bodyContent}}
        </body>
        </html>
        """;
    }

    private static string GetOverviewTopicHtml() => """
        <h1>1. Ray2RCS Complete User Guide</h1>
        <p>
          <strong>Ray2RCS</strong> converts 3D LiDAR point clouds created by <strong>3DMakerPro Eagle / Ray Studio</strong>
          (as well as standard binary <code>.ply</code>, <code>.pcd</code>, and uncompressed <code>.las</code> point clouds)
          directly into native <strong>Autodesk ReCap Scan (<code>.rcs</code>)</strong> files ready to attach in AutoCAD.
        </p>

        <div class="callout">
          <strong>Why Ray2RCS Exists:</strong> Previously, bringing a Ray Studio scan into AutoCAD required a multi-program relay:
          processing in Ray Studio, manually leveling/rotating/cropping and exporting an intermediate <code>.e57</code> file in CloudCompare,
          and indexing <code>.e57</code> to <code>.rcs</code> in Autodesk ReCap. Ray2RCS replaces the middle programs completely—performing
          automatic floor leveling, wall squaring, interactive cropping, surface-normal rotation, unit scaling, and standalone pure-C# <code>.rcs</code> indexing in one step.
        </div>

        <h2>Quick Start (Desktop Window)</h2>
        <ol>
          <li>
            <strong>Select Your Scan:</strong> Drag and drop a processed Ray Studio scan folder onto the Ray2RCS window,
            or click <strong>Browse Folder...</strong> (you can also pick an individual <code>.ply</code>, <code>.pcd</code>, or <code>.las</code> file via <strong>Browse File...</strong>).
          </li>
          <li>
            <strong>Review Auto-Alignment:</strong> Within a second or two, Ray2RCS loads a 3D preview, measures and removes floor tilt so
            <strong>Floor Z = 0</strong>, and finds the building wall angle so walls line up parallel to the horizontal <strong>X</strong> and vertical <strong>Y</strong> axes.
          </li>
          <li>
            <strong>Optional Rotate &amp; Crop:</strong>
            <ul>
              <li>Use <strong>-90&deg;</strong>, <strong>+90&deg;</strong>, <strong>180&deg;</strong>, or the <strong>Fine Angle Offset</strong> box if you want a different building wall facing up (+Y) or right (+X).</li>
              <li>Drag the <strong>cyan handles</strong> on the Top-Down Plan View to crop horizontal X/Y extents.</li>
              <li>Drag the <strong>amber bars</strong> on the Side Elevation View to trim stray points below the floor (Z Min) or above the roof (Z Max).</li>
              <li>Move the <strong>Plan Preview Ceiling Cut</strong> slider to temporarily slice off the roof deck <em>in the preview only</em> so you can clearly see interior rooms and machinery while positioning your crop box.</li>
            </ul>
          </li>
          <li>
            <strong>Choose Output Format (<code>.rcs</code> or Open Standards) &amp; Export:</strong> Confirm the output path (defaulting to
            AutoCAD <code>.rcs</code>, powered by the built-in standalone pure-C# engine or an optional local Autodesk SDK) or click <strong>Save As...</strong> to pick an open-standard point cloud format
            (<code>.e57</code>, <code>.ply</code>, <code>.pcd</code>, <code>.las</code>, <code>.pts</code>, or <code>.xyz</code>).
            Click the green export button to write and verify the output file.
          </li>
        </ol>

        <h2>Understanding Each Setting</h2>
        <table>
          <tr><th>Setting</th><th>Default</th><th>What It Does</th></tr>
          <tr>
            <td><strong>Output Coordinate Units</strong></td>
            <td>Inches (display / open formats)</td>
            <td>Controls preview readouts and direct coordinate scaling for open-standard exports (<code>.e57</code>, <code>.ply</code>, <code>.pcd</code>, <code>.las</code>, <code>.pts</code>, <code>.xyz</code>). Standalone <strong><code>.rcs</code></strong> files always store <strong>meters</strong> per Autodesk's ADOCT v3.2 specification so AutoCAD automatically scales them to match your drawing's <code>INSUNITS</code> (Inches, Feet, Millimeters, or Meters) at Scale <code>1.0</code>.</td>
          </tr>
          <tr>
            <td><strong>Horizontal (X, Y) Origin</strong></td>
            <td>Lower-Left Corner</td>
            <td><strong>Lower-Left Corner</strong> shifts X and Y so the kept cloud starts cleanly at <code>(0, 0)</code> with all positive X/Y coordinates while keeping <code>Z = 0</code> locked to the floor. <strong>Walk Start</strong> places <code>(0, 0)</code> where the operator started walking (from <code>trj.txt</code>). <strong>Raw Unshifted XY</strong> preserves raw horizontal coordinates.</td>
          </tr>
          <tr>
            <td><strong>Auto Floor-Level</strong></td>
            <td>Enabled</td>
            <td>Works out which way is up from walls, ceilings, and other flat surfaces, then takes the height with the most flat area lying on it and little beneath it as the floor (so a ceiling or table top is not mistaken for it), aligns the floor normal to <code>+Z</code>, and sets finished floor height to <code>Z = 0</code>. In a Ray Studio scan folder, the floor under the walked path (<code>trj.txt</code>) is used. Ramps do not tilt the cloud. If no floor is clear, Ray2RCS says so and leaves the cloud as scanned.</td>
          </tr>
          <tr>
            <td><strong>Auto Wall-Square</strong></td>
            <td>Enabled</td>
            <td>Projects structural wall and column points onto candidate angles (0.02&deg; resolution) to maximize X/Y histogram sharpness so walls sit orthogonal to AutoCAD's X and Y axes.</td>
          </tr>
          <tr>
            <td><strong>Include Surface Normals</strong></td>
            <td>Enabled</td>
            <td>Selects Ray Studio's <code>color_normals_result.ply</code> when available, or automatically merges sibling normals / estimates local 3D surface normals via 4 cm voxel plane fitting when loading RGB-only clouds (such as <code>all_color.pcd</code> or <code>.las</code>), rotating every normal vector into the aligned frame.</td>
          </tr>
          <tr>
            <td><strong>Save As Open Formats</strong></td>
            <td><code>.rcs</code> (default)</td>
            <td>Via <strong>Save As...</strong> (or CLI <code>--out</code> extension), exports to <strong>AutoCAD ReCap (<code>.rcs</code>)</strong> or zero-dependency open standards: <strong>ASTM E57 (<code>.e57</code>)</strong>, <strong>Binary PLY (<code>.ply</code>)</strong>, <strong>PCL Binary (<code>.pcd</code>)</strong>, <strong>ASPRS LAS 1.2 (<code>.las</code>)</strong>, <strong>PTS (<code>.pts</code>)</strong>, and <strong>XYZ (<code>.xyz</code>)</strong>.</td>
          </tr>
        </table>

        <h2>Transformation Sidecar File (<code>.rcs.transform.json</code>)</h2>
        <p>
          Every conversion saves a small JSON record beside your output file (for example, <code>my_scan.rcs.transform.json</code>).
          It records the exact <code>3x3</code> orthogonal rotation matrix, translation vector, floor tilt removed, wall rotation angle,
          scale factor, and verified point count so companion CAD or registration tools can map coordinates back and forth cleanly.
        </p>
        """;

    private static string GetRayStudioTopicHtml() => """
        <h1>2. Beginner's Guide: 3DMakerPro Eagle &amp; Ray Studio</h1>
        <p>
          If you are new to the <strong>3DMakerPro Eagle</strong> handheld LiDAR scanner and its desktop processing application
          (<strong>Ray Studio</strong>), follow this guide to go from a raw walk-through recording to a colored point cloud ready for Ray2RCS.
        </p>

        <h2>Step 1: What Comes Off the Scanner</h2>
        <p>
          Each walk recorded on the Eagle scanner creates one timestamped scan folder (for example, <code>20260409165510\</code>) containing:
        </p>
        <ul>
          <li><code>LIDAR_*.bag</code> and <code>IMAGE_*.bag</code>: Raw laser range frames, IMU motion data, and synchronized camera data.</li>
          <li><code>image\camera_front</code>, <code>camera_back</code>, <code>camera_left</code>, <code>camera_right</code>: Fisheye photographs used to colorize the 3D points.</li>
          <li><code>calibration\calib.json</code>: Factory lens and sensor-to-camera mounting calibration for that unit.</li>
        </ul>
        <p class="muted">
          Note: Raw <code>.bag</code> recordings are not yet 3D point clouds. You must run Ray Studio's processing step once on each raw scan folder first.
        </p>

        <h2>Step 2: Processing &amp; Coloring a Scan in Ray Studio</h2>
        <ol>
          <li>Open <strong>Ray Studio</strong> on your Windows workstation.</li>
          <li>Click <strong>Import / Open Project</strong> and navigate to the timestamped raw scan folder copied from the Eagle scanner. Click <strong>Select Folder</strong>.</li>
          <li>
            Open <strong>Data Processing</strong> and verify your settings:
            <ul>
              <li><strong>Scene Type:</strong> Choose <strong>Indoor</strong> for building interiors/rooms or <strong>Outdoor</strong> for open yards and facades. <em>Watch out:</em> Ray Studio resets Scene Type back to Indoor every time you open the dialog, so always double-check it.</li>
              <li><strong>Coloring / Shading:</strong> Enable point cloud coloring so Ray Studio projects the four fisheye cameras onto the LiDAR geometry.</li>
              <li><strong>Normals / Smoothing:</strong> Leave normal calculation and smoothing enabled for crisp AutoCAD shading.</li>
            </ul>
          </li>
          <li>Start processing and wait for Ray Studio to finish all stages (SLAM odometry, loop closure, smoothing, normal estimation, and photo coloring).</li>
        </ol>

        <div class="callout">
          <strong>You Do NOT Need to Export from Ray Studio:</strong> Once Ray Studio finishes coloring a scan, it automatically writes
          its processed clouds into the scan folder's <code>shading\</code> subfolder:
          <ul>
            <li><code>shading\color_normals_result.ply</code> &mdash; Full RGB color <em>plus</em> 3D surface normals (automatically preferred by Ray2RCS).</li>
            <li><code>shading\all_color.pcd</code> &mdash; Full RGB color point cloud without surface normals.</li>
            <li><code>shading\smooth.las</code> &mdash; Smoothed geometry cloud.</li>
            <li><code>shading\trj.txt</code> &mdash; High-rate 3D scanner trajectory along your walked path.</li>
          </ul>
          Simply close Ray Studio, open <strong>Ray2RCS</strong>, and point it directly at that scan folder.
        </div>

        <h2>Field Scanning Tips for Better AutoCAD Drawings</h2>
        <ul>
          <li><strong>Hold steady for 2&ndash;3 seconds at start:</strong> Holding the scanner level and stationary when pressing Record gives the IMU a clean initial gravity reference (Ray2RCS also removes residual floor tilt automatically).</li>
          <li><strong>Walk smoothly and close loops:</strong> Walk at an even pace and return past corridors or bays you already scanned so Ray Studio's loop-closure solver can tighten long-distance drift.</li>
          <li><strong>Pause briefly in doorways:</strong> Walk slowly through narrow doorways so the scanner sees both rooms simultaneously and stitches the transition cleanly.</li>
        </ul>
        """;

    private static string GetAutoCadTopicHtml() => """
        <h1>3. Beginner's Guide: Opening &amp; Using Point Clouds in AutoCAD</h1>
        <p>
          Once Ray2RCS generates your <code>.rcs</code> file, AutoCAD (2025, 2026, 2027, and verticals such as Architecture, MEP, Plant 3D, and Civil 3D)
          can attach and display tens of millions of points smoothly with zero extra plugins.
        </p>

        <h2>Step 1: Attaching Your <code>.rcs</code> File in AutoCAD</h2>
        <ol>
          <li>Open your target drawing (or a fresh drawing) in AutoCAD.</li>
          <li>Type <code>POINTCLOUDATTACH</code> and press <strong>Enter</strong> (or go to the <strong>Insert</strong> ribbon tab &rarr; <strong>Point Cloud</strong> panel &rarr; <strong>Attach</strong>).</li>
          <li>
            <strong>Important file-filter tip:</strong> In the file dialog, look at the <strong>Files of type</strong> dropdown near the bottom right.
            AutoCAD often defaults to <em>ReCap Project (<code>*.rcp</code>)</em>. Switch that dropdown to <strong>ReCap Scan (<code>*.rcs</code>)</strong>,
            select your converted <code>.rcs</code> file, and click <strong>Open</strong>.
          </li>
          <li>
            In the <strong>Attach Point Cloud</strong> dialog, use these settings when your scan was converted with Ray2RCS defaults (Inches + Lower-Left Origin):
            <ul>
              <li><strong>Insertion Point:</strong> Uncheck <em>Specify on-screen</em> and enter <code>0, 0, 0</code> (places the leveled floor at <code>Z = 0</code> and the building's lower-left corner at <code>X = 0, Y = 0</code>).</li>
              <li><strong>Scale:</strong> Uncheck <em>Specify on-screen</em> and enter <code>1.0</code> (see the Drawing Units note below).</li>
              <li><strong>Rotation:</strong> Uncheck <em>Specify on-screen</em> and enter <code>0</code> (walls are already squared to AutoCAD's X and Y axes).</li>
            </ul>
          </li>
          <li>Click <strong>OK</strong>, then type <code>ZOOM</code> &rarr; <code>Extents</code> (or double-click the middle mouse wheel) to frame the scan.</li>
        </ol>

        <div class="card">
          <h3>AutoCAD Drawing Units (<code>INSUNITS</code>) and True 1:1 Scaling</h3>
          <p>
            Autodesk's standalone <code>.rcs</code> format (ADOCT v3.2) has no linear-unit header field: AutoCAD always reads standalone <code>.rcs</code> coordinates as <strong>meters</strong> and applies your drawing's <code>INSUNITS</code> conversion automatically on attach. Ray2RCS therefore writes standard metric coordinates into every <code>.rcs</code> file (matching Autodesk ReCap's own <code>.rcs</code> output):
          </p>
          <ul>
            <li><strong>Inches Drawings (<code>INSUNITS = 1</code>):</strong> Attach at <code>0,0,0</code>, <strong>Scale = 1.0</strong>, Rotation = <code>0</code>. AutoCAD applies unit factor <code>39.37008</code> automatically so every dimension lands at exact 1:1 inches (e.g., <code>1.0 m</code> measures <code>39.3701"</code>).</li>
            <li><strong>Feet / Millimeters / Meters Drawings (<code>INSUNITS = 2 / 4 / 6</code>):</strong> Attach at <strong>Scale = 1.0</strong>. AutoCAD converts automatically from meters to your drawing units.</li>
            <li><strong>Unitless Drawings (<code>INSUNITS = 0</code>):</strong> AutoCAD applies unit factor <code>1.0</code> (no conversion), so the cloud attaches in meters. Either set <code>INSUNITS</code> to <code>1</code> (Inches) before attaching, attach at Scale <code>39.37007874</code>, or pass an explicit <code>--scale</code> factor in CLI mode.</li>
          </ul>
        </div>

        <h2>Step 2: Selecting, Coloring, and Lighting the Point Cloud</h2>
        <p>
          Click the thin outer bounding box of the cloud to select it. AutoCAD automatically opens the <strong>Point Cloud</strong> contextual ribbon tab:
        </p>
        <ul>
          <li><strong>Color Stylization:</strong> Switch between <strong>Scan Colors</strong> (true camera RGB), <strong>Normal</strong> (colors walls by X/Y/Z facing direction), and <strong>Elevation</strong> (colors height bands from floor to roof).</li>
          <li><strong>Lighting &amp; Shading:</strong> Because Ray2RCS preserves and rotates 3D surface normals, turning on <strong>Shading / Diffuse + Specular Lighting</strong> on the Point Cloud ribbon makes pipes, beams, columns, and floor curbs stand out in crisp 3D relief even in dimly photographed areas.</li>
          <li><strong>Level of Detail (LOD) &amp; Point Size:</strong> Drag the <strong>Level of Detail</strong> slider to <code>100%</code> and adjust <strong>Point Size</strong> (typically <code>2</code> to <code>4</code>) for dense, solid-looking walls while drafting.</li>
        </ul>

        <h2>Step 3: Cropping &amp; Cutting Plan / Elevation Sections</h2>
        <ul>
          <li>
            <strong>Quick Cropping (<code>POINTCLOUDCROP</code>):</strong> Select the point cloud and choose <strong>Rectangular</strong> or <strong>Polygonal</strong> crop on the ribbon.
            In Top view (<code>-VIEW _Top</code>), draw a rectangle around one room or machine bay to isolate it; switch to Front view (<code>-VIEW _Front</code>) and crop out the roof trusses above <code>12'-0"</code> so you can look straight down into the room. Use <strong>Uncrop All</strong> anytime to restore hidden points.
          </li>
          <li>
            <strong>Live Section Planes (<code>SECTIONPLANE</code>):</strong> Create a horizontal section slice at chest height (for example, <code>Z = 48"</code> with a <code>12"</code> slice thickness) to trace crisp 2D floor-plan walls and columns without floor clutter or ceiling steel getting in the way.
          </li>
        </ul>

        <h2>Step 4: Snapping Lines &amp; Measurements to the Point Cloud (<code>3DOSNAP</code>)</h2>
        <p>
          Regular 2D Object Snap (<code>F3</code> / <code>OSNAP</code>) only snaps to CAD vectors. To snap <code>LINE</code>, <code>PLINE</code>, and <code>DIST</code> directly to LiDAR points:
        </p>
        <ol>
          <li>Press <strong>F4</strong> (or type <code>3DOSNAP</code>) to turn on 3D Object Snap.</li>
          <li>Right-click the 3D Object Snap status-bar icon &rarr; <strong>Settings</strong>, and enable <strong>Point Cloud Node</strong>, <strong>Nearest to Plane</strong>, and <strong>Perpendicular to Plane</strong>.</li>
          <li>When drafting 2D floor plans in Top view, type <code>OSNAPZ</code> and set it to <code>1</code> so every line and polyline you trace onto the point cloud lands flat at <code>Z = 0</code> instead of jumping between different wall heights.</li>
        </ol>
        """;

    private static string GetCliTopicHtml() => """
        <h1>4. Command-Line (CLI) &amp; Batch Automation Reference</h1>
        <p>
          Ray2RCS uses the exact same engine in both its interactive desktop window and its headless command-line mode,
          making it easy to automate batch conversions from PowerShell, Command Prompt, batch files, or AI coding assistants.
        </p>

        <h2>Basic Commands</h2>
        <pre>
        REM Launch the interactive desktop window:
        Ray2RCS.cmd
        Ray2RCS.cmd --gui "C:\Scans\20260409165510"

        REM One-step headless conversion (Inches, Floor Z=0, Walls squared to X/Y, Surface Normals on, Lower-Left 0,0 origin):
        Ray2RCS.cmd "C:\Scans\20260409165510" --out "C:\Output\building_scan.rcs"

        REM Inspect floor tilt, auto-detected wall angle, point count, and extents without converting:
        Ray2RCS.cmd analyze "C:\Scans\20260409165510"

        REM Verify any existing .rcs file's ADOCT v3.2 header, point count, RGB/Normals flags, and WCS bounds:
        Ray2RCS.cmd verify "C:\Output\building_scan.rcs"</pre>

        <h2>All CLI Flags</h2>
        <table>
          <tr><th>Flag</th><th>Default</th><th>Description</th></tr>
          <tr><td><code>--out &lt;path.rcs&gt;</code></td><td>Auto beside scan</td><td>Destination AutoCAD <code>.rcs</code> file path.</td></tr>
          <tr><td><code>--units &lt;inches|feet|meters&gt;</code></td><td><code>inches</code></td><td>Output coordinate units (<code>39.37007874</code>, <code>3.2808399</code>, or <code>1.0</code> scale from raw meters).</td></tr>
          <tr><td><code>--origin &lt;lower-left|walk-start|raw&gt;</code></td><td><code>lower-left</code></td><td>Horizontal (X, Y) origin placement. Floor elevation remains at <code>Z = 0</code> when leveled.</td></tr>
          <tr><td><code>--engine &lt;auto|builtin|adsk&gt;</code></td><td><code>auto</code></td><td>Select <code>.rcs</code> writer engine: <code>auto</code> (uses local Autodesk SDK if installed, else built-in C#), <code>builtin</code> (standalone pure-C#), or <code>adsk</code> (Autodesk SDK).</td></tr>
          <tr><td><code>--level &lt;1|0&gt;</code> / <code>--no-level</code></td><td><code>1</code></td><td>Enable or disable automatic floor-plane tilt removal and <code>Z = 0</code> floor zeroing.</td></tr>
          <tr><td><code>--square &lt;1|0&gt;</code> / <code>--no-square</code></td><td><code>1</code></td><td>Enable or disable automatic histogram-peakiness wall squaring to X and Y axes.</td></tr>
          <tr><td><code>--normals &lt;1|0&gt;</code> / <code>--no-normals</code></td><td><code>1</code></td><td>Include and rotate 3D surface normals (prefers <code>color_normals_result.ply</code> when given a folder).</td></tr>
          <tr><td><code>--wall-angle &lt;deg&gt;</code></td><td>Auto</td><td>Override the auto-detected wall angle with a specific angle in degrees.</td></tr>
          <tr><td><code>--extra-rot &lt;deg&gt;</code></td><td><code>0</code></td><td>Additional Z-axis rotation offset in degrees (e.g., <code>90</code>, <code>-90</code>, <code>180</code>, <code>1.25</code>).</td></tr>
          <tr><td><code>--crop &lt;xmin,xmax,ymin,ymax,zmin,zmax&gt;</code></td><td>Full cloud</td><td>Axis-aligned crop box specified in the selected output units (e.g. inches).</td></tr>
          <tr><td><code>--crop-m &lt;xmin,xmax,ymin,ymax,zmin,zmax&gt;</code></td><td>Full cloud</td><td>Axis-aligned crop box specified in aligned meters (generated by <strong>Copy CLI Command</strong>).</td></tr>
          <tr><td><code>--json</code></td><td>Off</td><td>Suppress progress lines on stdout and emit only the final JSON result object.</td></tr>
        </table>

        <h2>Tip: Visual Crop &rarr; Copy CLI Command</h2>
        <p>
          You never have to guess crop coordinates by hand. Open a scan in the desktop window, drag the cyan Plan handles and amber Elevation bars
          around the exact area you want, and choose <strong>File &rarr; Copy CLI Command to Clipboard</strong>. Paste that command into any
          batch script or terminal session to reproduce those exact bounds automatically.
        </p>
        """;
}

public sealed class AboutDialog : Form
{
    public AboutDialog(ThemePalette theme)
    {
        Text = $"About {AppInfo.AppName}";
        Size = new Size(700, 620);
        MinimumSize = new Size(620, 520);
        StartPosition = FormStartPosition.CenterParent;
        BackColor = theme.WindowBg;
        ForeColor = theme.TextPrimary;
        Font = new Font("Segoe UI", 9.5f);

        var root = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(14),
            BackColor = theme.WindowBg
        };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        var hdrPanel = new Panel
        {
            Dock = DockStyle.Top,
            Height = 64,
            BackColor = theme.PanelBg,
            Padding = new Padding(14, 10, 14, 10),
            Margin = new Padding(0, 0, 0, 10)
        };
        var lblTitle = new Label
        {
            Text = $"{AppInfo.AppName}  v{AppInfo.Version}",
            UseMnemonic = false,
            AutoSize = true,
            ForeColor = theme.AccentBlue,
            Font = new Font("Segoe UI Semibold", 15f),
            Location = new Point(14, 8)
        };
        var lblSub = new Label
        {
            Text = $"Direct 3DMakerPro Eagle / Ray Studio Point Cloud to AutoCAD .RCS Converter  |  Released {AppInfo.ReleaseDate}",
            UseMnemonic = false,
            AutoSize = true,
            ForeColor = theme.TextMuted,
            Font = new Font("Segoe UI", 9f),
            Location = new Point(16, 37)
        };
        hdrPanel.Controls.Add(lblTitle);
        hdrPanel.Controls.Add(lblSub);
        root.Controls.Add(hdrPanel, 0, 0);

        // Live dependency probe
        string sdkStatus;
        if (AdskRcBridge.TryEnsureLoaded())
        {
            sdkStatus = $"Detected & Loaded ({AdskRcBridge.LoadedDllDir})";
        }
        else
        {
            sdkStatus = "Not Installed (Optional - Built-in pure-C# .rcs engine active)";
        }
        bool vcPresent = File.Exists(Path.Combine(Environment.SystemDirectory, "msvcp140.dll"));

        var txtDetails = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            BackColor = theme.CardBg,
            ForeColor = theme.TextPrimary,
            BorderStyle = BorderStyle.FixedSingle,
            Font = new Font("Consolas", 9.2f),
            Text = string.Join("\r\n",
            [
                "=== VERSION & REVISION INFORMATION ===",
                $"Application:      {AppInfo.AppName}",
                $"Version:          {AppInfo.Version} ({AppInfo.ReleaseDate})",
                $"Architecture:     {RuntimeInformation.OSArchitecture} / {RuntimeInformation.ProcessArchitecture}",
                $"Settings Folder:  {AppConfig.DataDir}",
                "",
                "Revision History:",
                "  v1.2.2 (2026-12-31) - Fixed floor leveling on leaning scans, where a table top or a piece of",
                "                        ceiling could be taken for the floor. When no floor is clear, the cloud",
                "                        keeps its own tilt and height, and Ray2RCS says so.",
                "  v1.2.1 (2026-12-13) - Fixed AutoCAD INSUNITS double-scaling on .rcs exports: both built-in",
                "                        and Autodesk SDK engines now always store standard metric .rcs",
                "                        coordinates (matching Autodesk ReCap) so INSUNITS=1/2/4/6 drawings",
                "                        attach at exact 1:1 scale, and sidecar JSON reports both file_units",
                "                        and requested_units.",
                "  v1.2.0 (2026-12-13) - Added built-in standalone pure-C# ADOCT v3.2 spatial octree .rcs",
                "                        conversion engine (out-of-core streaming, parallel leaf indexing,",
                "                        RGB + surface normals, default light voxel thinning) so .rcs",
                "                        conversion works without AutoCAD or ReCap. Kept optional dynamic",
                "                        Autodesk SDK loader and removed legacy fallback binaries.",
                "  v1.1.0 (2026-12-12) - Added Light and Dark display modes, open-standard Save As formats",
                "                        (.e57, .ply, .pcd, .las, .pts, .xyz) with automatic RGB + surface",
                "                        normal merging, Help menu with Ray Studio and AutoCAD beginner",
                "                        guides, About/dependency diagnostics, and portable installer.",
                "  v1.0.0 (2026-12-12) - Initial standalone CLI and interactive dual-canvas Plan/Elevation",
                "                        crop & rotation GUI with direct ADOCT v3.2 .rcs indexing, floor",
                "                        plane leveling, wall squaring, surface-normal rotation, and",
                "                        header verification.",
                "",
                "=== LOCAL RUNTIME DEPENDENCIES ===",
                $"1. .NET Desktop Runtime:  {RuntimeInformation.FrameworkDescription} (Active)",
                "2. Built-in .RCS Engine:  Pure-C# ADOCT v3.2 Octree Writer (Active, Standalone - no Autodesk install needed)",
                $"3. Autodesk RCS Engine:   {sdkStatus}",
                "   Optional Compatible Native Hosts (v25-v27 SDK; verified on AutoCAD 2027):",
                "     - Autodesk AutoCAD 2027 / 2026 / 2025 (and AutoCAD vertical toolsets)",
                "     - Autodesk ReCap / ReCap Pro (or compatible folder via RAY2RCS_ADSK_DIR)",
                $"4. Microsoft VC++ x64:    {(vcPresent ? "Detected (msvcp140.dll)" : "Not Found (optional, only needed for Autodesk SDK)")}",
                "",
                "=== LICENSING & THIRD-PARTY NOTICES ===",
                $"{AppInfo.AppName} is open-source software released under the {AppInfo.LicenseName}.",
                AppInfo.CopyrightNotice,
                "",
                "Permission is hereby granted, free of charge, to any person obtaining a copy of this",
                "software and associated documentation files to deal in the Software without restriction,",
                "including without limitation the rights to use, copy, modify, merge, publish, distribute,",
                "sublicense, and/or sell copies of the Software, subject to the MIT License conditions.",
                "THE SOFTWARE IS PROVIDED \"AS IS\", WITHOUT WARRANTY OF ANY KIND.",
                "",
                "Third-Party & Engine Attribution Notice:",
                "Ray2RCS ships only pure managed .NET 10 assemblies compiled from source under the MIT License.",
                "Optional Autodesk AutoCAD / ReCap engine files (v25-v27) are never bundled or redistributed;",
                "when present on this PC they are loaded dynamically from your own Autodesk installation.",
                "Ray2RCS is an independent utility and is not affiliated with or endorsed by",
                "Autodesk, Inc. or 3DMakerPro."
            ])
        };
        txtDetails.SelectionStart = 0;
        txtDetails.SelectionLength = 0;
        root.Controls.Add(txtDetails, 0, 1);

        var bottomBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Margin = new Padding(0, 10, 0, 0)
        };
        var btnOk = new Button
        {
            Text = "Close",
            AutoSize = true,
            FlatStyle = FlatStyle.Flat,
            BackColor = theme.CardBg,
            ForeColor = theme.TextPrimary,
            Padding = new Padding(16, 4, 16, 4),
            Cursor = Cursors.Hand
        };
        btnOk.FlatAppearance.BorderColor = theme.Border;
        btnOk.Click += (_, _) => Close();
        bottomBar.Controls.Add(btnOk);
        root.Controls.Add(bottomBar, 0, 2);

        Controls.Add(root);
    }
}
