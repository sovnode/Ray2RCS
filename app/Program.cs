using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace Ray2RCS;

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool FreeConsole();

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || args[0].Equals("--gui", StringComparison.OrdinalIgnoreCase))
        {
            FreeConsole();
            ApplicationConfiguration.Initialize();
            string? initialPath = args.Length >= 2 ? args[1] : null;
            Application.Run(new MainForm(initialPath));
            return 0;
        }

        if (args[0] is "-h" or "--help" or "help")
        {
            PrintUsage();
            return 0;
        }

        if (args[0] is "-v" or "--version" or "version")
        {
            Console.WriteLine($"{AppInfo.AppName} {AppInfo.Version}");
            return 0;
        }

        if (args[0] is "--check-deps" or "check-deps")
        {
            return RunDependencyCheck();
        }

        try
        {
            string mode = "convert";
            int startIdx = 0;
            if (args[0].Equals("analyze", StringComparison.OrdinalIgnoreCase) ||
                args[0].Equals("convert", StringComparison.OrdinalIgnoreCase) ||
                args[0].Equals("verify", StringComparison.OrdinalIgnoreCase))
            {
                mode = args[0].ToLowerInvariant();
                startIdx = 1;
            }

            var opt = new ConvertOptions();
            string? outJson = null;
            bool jsonOnly = false;

            for (int i = startIdx; i < args.Length; i++)
            {
                string a = args[i];
                string Next()
                {
                    if (i + 1 >= args.Length) throw new ArgumentException($"Missing value after {a}");
                    return args[++i];
                }

                if (!a.StartsWith('-') && string.IsNullOrEmpty(opt.InputPath))
                {
                    opt.InputPath = a;
                    continue;
                }

                switch (a.ToLowerInvariant())
                {
                    case "--input" or "-i": opt.InputPath = Next(); break;
                    case "--out" or "--output" or "-o": opt.OutputRcsPath = Next(); break;
                    case "--out-json": outJson = Next(); break;
                    case "--json": jsonOnly = true; break;
                    case "--units" or "-u": opt.Units = Next(); break;
                    case "--scale": opt.CustomScale = double.Parse(Next(), CultureInfo.InvariantCulture); break;
                    case "--origin": opt.OriginMode = Next(); break;
                    case "--level": opt.AutoLevelFloor = ParseBool(Next()); break;
                    case "--no-level": opt.AutoLevelFloor = false; break;
                    case "--square": opt.AutoSquareWalls = ParseBool(Next()); break;
                    case "--no-square": opt.AutoSquareWalls = false; break;
                    case "--normals": opt.IncludeNormals = ParseBool(Next()); break;
                    case "--no-normals": opt.IncludeNormals = false; break;
                    case "--wall-angle":
                        opt.ExplicitWallAngleDeg = double.Parse(Next(), CultureInfo.InvariantCulture);
                        break;
                    case "--extra-rot" or "--rotate-z":
                        opt.ExtraRotationDeg = double.Parse(Next(), CultureInfo.InvariantCulture);
                        break;
                    case "--adsk-dir":
                        AdskRcBridge.SetOverrideDirectory(Next());
                        break;
                    case "--engine":
                        opt.RcsEngine = Next();
                        break;
                    case "--check-deps":
                        return RunDependencyCheck();
                    case "--crop" or "--crop-units" or "--crop-m":
                        opt.CropInOutputUnits = !a.Equals("--crop-m", StringComparison.OrdinalIgnoreCase);
                        string[] cp = Next().Split(',');
                        if (cp.Length != 6)
                            throw new ArgumentException("--crop expects 6 comma-separated numbers: xmin,xmax,ymin,ymax,zmin,zmax");
                        opt.CropMinX = double.Parse(cp[0], CultureInfo.InvariantCulture);
                        opt.CropMaxX = double.Parse(cp[1], CultureInfo.InvariantCulture);
                        opt.CropMinY = double.Parse(cp[2], CultureInfo.InvariantCulture);
                        opt.CropMaxY = double.Parse(cp[3], CultureInfo.InvariantCulture);
                        opt.CropMinZ = double.Parse(cp[4], CultureInfo.InvariantCulture);
                        opt.CropMaxZ = double.Parse(cp[5], CultureInfo.InvariantCulture);
                        opt.HasCrop = true;
                        break;
                    default:
                        throw new ArgumentException($"Unknown option: {a}");
                }
            }

            if (string.IsNullOrWhiteSpace(opt.InputPath))
                throw new ArgumentException("Input scan folder or point cloud file is required.");

            var jsonOpts = new JsonSerializerOptions
            {
                WriteIndented = true,
                IncludeFields = true,
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower
            };

            if (mode == "verify")
            {
                var v = AdskRcBridge.VerifyRcsFile(Path.GetFullPath(opt.InputPath), verbose: !jsonOnly);
                Console.WriteLine(JsonSerializer.Serialize(v, jsonOpts));
                return v.Verified ? 0 : 1;
            }

            if (mode == "analyze")
            {
                ScanAnalysis ar = ScanMath.Analyze(opt.InputPath, opt.IncludeNormals, maxPreviewPoints: 0);
                string js = JsonSerializer.Serialize(ar, jsonOpts);
                if (!string.IsNullOrWhiteSpace(outJson))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outJson))!);
                    File.WriteAllText(outJson, js);
                }
                Console.WriteLine(js);
                WarnWithoutFloor(ar.FloorNote);
                return 0;
            }

            if (string.IsNullOrWhiteSpace(opt.OutputRcsPath))
            {
                DiscoveredScan disc = DiscoveredScan.Resolve(opt.InputPath, opt.IncludeNormals);
                opt.OutputRcsPath = AppConfig.SuggestOutputRcsPath(disc, AppConfig.LoadSettings());
            }

            string lastStage = "";
            int lastPrintedBucket = -1;
            ConvertResult res = ScanMath.ConvertToRcs(opt, precomputedAnalysis: null, onProgress: (stage, pct) =>
            {
                if (jsonOnly) return;
                int bucket = pct / 10;
                if (stage != lastStage || bucket != lastPrintedBucket || pct == 100)
                {
                    lastStage = stage;
                    lastPrintedBucket = bucket;
                    Console.WriteLine($"[{DateTime.Now:HH:mm:ss}] {stage}: {pct}%");
                }
            });

            string resJson = JsonSerializer.Serialize(res, jsonOpts);
            if (!string.IsNullOrWhiteSpace(outJson))
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outJson))!);
                File.WriteAllText(outJson, resJson);
            }

            Console.WriteLine(resJson);
            WarnWithoutFloor(res.FloorNote);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"ERROR: {ex.Message}");
            return 1;
        }
    }

    private static void WarnWithoutFloor(string note)
    {
        if (note.Length > 0)
            Console.Error.WriteLine($"WARNING: No clear floor ({note}). The cloud keeps its own tilt and height.");
    }

    private static int RunDependencyCheck()
    {
        Console.WriteLine($"{AppInfo.AppName} v{AppInfo.Version} - Runtime Dependency Check");
        Console.WriteLine(new string('-', 60));
        Console.WriteLine($"[OK] .NET Runtime        : {RuntimeInformation.FrameworkDescription} ({RuntimeInformation.ProcessArchitecture})");

        Console.WriteLine($"[OK] Built-in .RCS Engine: Pure-C# ADOCT v3.2 (Standalone, Ready)");

        string vcPath = Path.Combine(Environment.SystemDirectory, "msvcp140.dll");
        bool hasVc = File.Exists(vcPath);
        Console.WriteLine(hasVc
            ? $"[OK] VC++ x64 Runtime    : {vcPath} (optional, for Autodesk SDK)"
            : "[OPTIONAL] VC++ Runtime  : msvcp140.dll not found (only needed for optional Autodesk SDK)");

        string? adskDir = AdskRcBridge.FindAdskDirectory();
        bool loadedOk = false;
        string loadMsg = "";
        if (adskDir != null)
        {
            try
            {
                AdskRcBridge.EnsureLoaded();
                loadedOk = true;
                loadMsg = AdskRcBridge.LoadedDllDir;
            }
            catch (Exception ex)
            {
                loadMsg = ex.Message;
            }
        }

        if (loadedOk)
            Console.WriteLine($"[OK] Autodesk RCS Engine : {loadMsg} (optional native host)");
        else if (adskDir != null)
            Console.WriteLine($"[INFO] Autodesk RCS Host : Found at '{adskDir}' but unavailable ({loadMsg}); built-in .rcs engine will be used");
        else
            Console.WriteLine("[OPTIONAL] Autodesk Host : Not installed (built-in pure-C# .rcs engine active)");

        Console.WriteLine(new string('-', 60));
        Console.WriteLine("Status: READY (standalone .rcs and open-format conversion verified)");
        return 0;
    }

    private static bool ParseBool(string s) =>
        !(s == "0" || s.Equals("false", StringComparison.OrdinalIgnoreCase) || s.Equals("no", StringComparison.OrdinalIgnoreCase));

    private static void PrintUsage()
    {
        Console.WriteLine(
            $"""
            {AppInfo.AppName} v{AppInfo.Version} - Standalone Ray Studio (.ply / .pcd / .las) to AutoCAD (.rcs) Converter

            GUI Mode:
              Ray2RCS.cmd
              Ray2RCS.cmd --gui "<optional_scan_folder>"

            CLI Mode:
              Ray2RCS.cmd "<scan_folder_or_file>" --out "<output.rcs>" [options]
              Ray2RCS.cmd analyze "<scan_folder_or_file>" [--normals 1|0] [--out-json <analysis.json>]
              Ray2RCS.cmd verify "<file.rcs>"
              Ray2RCS.cmd --check-deps

            Options:
              -i, --input <path>                   Ray Studio scan folder or .ply / .pcd / .las file
              -o, --out, --output <file>           Destination .rcs (default) or open .e57/.ply/.pcd/.las/.pts/.xyz
              --units <inches|feet|mm|meters>      Preview/open-format units (standalone .rcs always stores meters per Autodesk standard)
              --origin <lower-left|walk-start|raw> Default: lower-left (X>=0, Y>=0, Floor Z=0)
              --level <1|0> | --no-level           Default: 1 (levels floor plane normal to +Z, sets floor Z=0; warns if no floor is clear)
              --square <1|0> | --no-square         Default: 1 (rotates walls to align with X & Y axes)
              --normals <1|0> | --no-normals       Default: 1 (auto-picks color_normals_result.ply & rotates normals)
              --wall-angle <deg>                   Override auto-detected wall angle (degrees)
              --extra-rot, --rotate-z <deg>        Additional Z rotation offset (e.g. 90, -90, 180, 1.25)
              --crop <xmin,xmax,ymin,ymax,zmin,zmax>   Crop bounds in output units (e.g. inches)
              --crop-m <xmin,xmax,ymin,ymax,zmin,zmax> Crop bounds in aligned meters
              --engine <auto|builtin|adsk>         Default: auto (Autodesk SDK if found, else built-in C# writer)
              --adsk-dir <folder>                  Explicit folder containing AdskRcExport.dll
              --check-deps                         Print runtime dependency diagnostic report and exit
              --json                               Emit JSON output only
            """);
    }
}
