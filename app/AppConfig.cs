using System.Text.Json;

namespace Ray2RCS;

public sealed class UserSettings
{
    public string Theme { get; set; } = "dark"; // "dark" | "light"
    public string? LastScansDir { get; set; }
    public string? LastOutputDir { get; set; }
    public string DefaultUnits { get; set; } = "inches";
    public string DefaultOrigin { get; set; } = "lower-left";
}

internal sealed class LocalInstallOverride
{
    public string? DataDir { get; set; }
    public string? ScansDir { get; set; }
    public string? OutputDir { get; set; }
}

public static class AppInfo
{
    public const string AppName = "Ray2RCS";
    public const string Version = "1.1.0";
    public const string ReleaseDate = "2026-12-12";
    public const string LicenseName = "MIT License";
    public const string CopyrightNotice = "Copyright (c) 2026 Ray2RCS Contributors";
}

internal static class AppConfig
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true
    };

    private static LocalInstallOverride? _install;
    private static bool _installProbed;

    public static string AppRootDir
    {
        get
        {
            string baseDir = AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (Path.GetFileName(baseDir).Equals("bin", StringComparison.OrdinalIgnoreCase))
                return Path.GetDirectoryName(baseDir) ?? baseDir;
            return baseDir;
        }
    }

    public static string CliLauncherPath
    {
        get
        {
            string cmd1 = Path.Combine(AppRootDir, "Ray2RCS.cmd");
            if (File.Exists(cmd1)) return cmd1;
            string cmd2 = Path.Combine(AppRootDir, "ray2rcs.cmd");
            if (File.Exists(cmd2)) return cmd2;
            return Path.Combine(AppContext.BaseDirectory, "Ray2RCS.dll");
        }
    }

    private static LocalInstallOverride? GetInstallOverride()
    {
        if (_installProbed) return _install;
        _installProbed = true;

        string[] candidates =
        [
            Path.Combine(AppRootDir, "install.json"),
            Path.Combine(AppContext.BaseDirectory, "install.json")
        ];
        foreach (string p in candidates)
        {
            if (!File.Exists(p)) continue;
            try
            {
                _install = JsonSerializer.Deserialize<LocalInstallOverride>(File.ReadAllText(p), JsonOpts);
                break;
            }
            catch
            {
                // Ignore malformed local override
            }
        }
        return _install;
    }

    public static string DataDir
    {
        get
        {
            string? env = Environment.GetEnvironmentVariable("RAY2RCS_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            var ov = GetInstallOverride();
            if (!string.IsNullOrWhiteSpace(ov?.DataDir)) return ov.DataDir!;
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(localApp, AppInfo.AppName);
        }
    }

    public static string SettingsPath => Path.Combine(DataDir, "settings.json");

    public static UserSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<UserSettings>(File.ReadAllText(SettingsPath), JsonOpts);
                if (s != null) return s;
            }
        }
        catch { }
        return new UserSettings();
    }

    public static void SaveSettings(UserSettings settings)
    {
        try
        {
            Directory.CreateDirectory(DataDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(settings, JsonOpts));
        }
        catch { }
    }

    public static string GetInitialScansDir(UserSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.LastScansDir) && Directory.Exists(settings.LastScansDir))
            return settings.LastScansDir!;
        var ov = GetInstallOverride();
        if (!string.IsNullOrWhiteSpace(ov?.ScansDir) && Directory.Exists(ov.ScansDir))
            return ov.ScansDir!;
        return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }

    public static string SuggestOutputRcsPath(DiscoveredScan disc, UserSettings? settings = null)
    {
        string targetDir = !string.IsNullOrWhiteSpace(disc.ScanRoot) && Directory.Exists(disc.ScanRoot)
            ? disc.ScanRoot.TrimEnd('\\', '/')
            : (Path.GetDirectoryName(disc.ChosenFile) ?? Directory.GetCurrentDirectory());

        var ov = GetInstallOverride();
        if (!string.IsNullOrWhiteSpace(ov?.OutputDir) && Directory.Exists(ov.OutputDir))
            targetDir = ov.OutputDir!;

        string chosenName = Path.GetFileNameWithoutExtension(disc.ChosenFile);
        bool isStandardRayFile = chosenName.Equals("color_normals_result", StringComparison.OrdinalIgnoreCase) ||
                                 chosenName.Equals("all_color", StringComparison.OrdinalIgnoreCase) ||
                                 chosenName.Equals("recalculate_result", StringComparison.OrdinalIgnoreCase) ||
                                 chosenName.Equals("process_result", StringComparison.OrdinalIgnoreCase) ||
                                 chosenName.Equals("smooth", StringComparison.OrdinalIgnoreCase);

        string baseName;
        if (!isStandardRayFile && !string.IsNullOrWhiteSpace(chosenName))
        {
            baseName = SanitizeFileName(chosenName);
        }
        else
        {
            string scanId = Path.GetFileName(disc.ScanRoot.TrimEnd('\\', '/'));
            if (string.IsNullOrWhiteSpace(scanId)) scanId = "scan";

            string? parentDir = Path.GetDirectoryName(disc.ScanRoot.TrimEnd('\\', '/'));
            string groupName = string.IsNullOrWhiteSpace(parentDir) ? "" : Path.GetFileName(parentDir);
            bool isTimestampId = scanId.Length >= 8 && scanId.All(c => char.IsDigit(c) || c is '_' or '-');

            if (isTimestampId && !string.IsNullOrWhiteSpace(groupName))
            {
                string cleanGroup = groupName.Split('(')[0].Trim();
                baseName = string.IsNullOrWhiteSpace(cleanGroup)
                    ? SanitizeFileName(scanId)
                    : $"{SanitizeFileName(cleanGroup)}_{SanitizeFileName(scanId)}";
            }
            else
            {
                baseName = SanitizeFileName(scanId);
            }
        }

        return Path.Combine(targetDir, $"{baseName}.rcs");
    }

    public static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) || c is ':' or '*' or '?' or '"' or '<' or '>' or '|' ? '_' : c).ToArray();
        return new string(chars).Trim().TrimEnd('.');
    }
}
