using System.Text.Json;
using PS4Revert.Core.Models;

namespace PS4Revert.Core.Services;

/// <summary>
/// Manages persistent application configuration in %LocalAppData%\PS4Revert and auto-detection of local assets.
/// </summary>
public sealed class SettingsService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true
    };

    public string BaseDirectory { get; }

    public SettingsService(string? baseDirectory = null)
    {
        BaseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PS4Revert")
            : Path.GetFullPath(baseDirectory);
    }

    public string GetSettingsFilePath() => Path.Combine(BaseDirectory, "settings.json");

    public string GetLogsDirectory() => Path.Combine(BaseDirectory, "logs");

    public string GetWebView2Directory() => Path.Combine(BaseDirectory, "WebView2");

    public string GetUserDumpsDirectory() => Path.Combine(BaseDirectory, "dumps");

    /// <summary>
    /// Ensures user data directories exist without writing inside the application install folder.
    /// </summary>
    public void EnsureDirectories()
    {
        Directory.CreateDirectory(BaseDirectory);
        Directory.CreateDirectory(GetLogsDirectory());
    }

    /// <summary>
    /// Loads saved settings if present, or auto-detects defaults and fills any empty paths.
    /// </summary>
    public AppSettings LoadOrDetect(string? searchRoot = null)
    {
        EnsureDirectories();
        var detected = AutoDetectDefaults(searchRoot);
        var path = GetSettingsFilePath();

        if (!File.Exists(path))
            return detected;

        try
        {
            var json = File.ReadAllText(path);
            var loaded = JsonSerializer.Deserialize<AppSettings>(json, JsonOptions);
            if (loaded is null)
                return detected;

            if (string.IsNullOrWhiteSpace(loaded.TeensyExePath))
                loaded.TeensyExePath = detected.TeensyExePath;
            if (string.IsNullOrWhiteSpace(loaded.TeensyNorHexPath))
                loaded.TeensyNorHexPath = detected.TeensyNorHexPath;
            if (string.IsNullOrWhiteSpace(loaded.TeensySysconHexPath))
                loaded.TeensySysconHexPath = detected.TeensySysconHexPath;
            if (string.IsNullOrWhiteSpace(loaded.WeeToolsExePath))
                loaded.WeeToolsExePath = detected.WeeToolsExePath;
            if (string.IsNullOrWhiteSpace(loaded.WeeToolsNorBinPath))
                loaded.WeeToolsNorBinPath = detected.WeeToolsNorBinPath;
            if (string.IsNullOrWhiteSpace(loaded.WeeToolsSysconBinPath))
                loaded.WeeToolsSysconBinPath = detected.WeeToolsSysconBinPath;

            return loaded;
        }
        catch
        {
            return detected;
        }
    }

    /// <summary>
    /// Persists settings atomically to settings.json.
    /// </summary>
    public void Save(AppSettings settings)
    {
        EnsureDirectories();
        var path = GetSettingsFilePath();
        var tempPath = path + ".tmp";
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, path, overwrite: true);
    }

    /// <summary>
    /// Searches the install directory, local app data, and ancestor workspace directories for known tools and dumps.
    /// </summary>
    public AppSettings AutoDetectDefaults(string? searchRoot = null)
    {
        var roots = BuildCandidateRoots(searchRoot);

        return new AppSettings
        {
            TeensyExePath = FindFirstFile(roots,
                Path.Combine("teensy", "ps4-teensy-1.58.exe"),
                Path.Combine("tools", "teensy", "ps4-teensy-1.58.exe"),
                "ps4-teensy-1.58.exe"),

            TeensyNorHexPath = FindFirstFile(roots,
                Path.Combine("teensy", "spiway_v0.60_teensy2.0.hex"),
                Path.Combine("tools", "teensy", "spiway_v0.60_teensy2.0.hex"),
                "spiway_v0.60_teensy2.0.hex"),

            TeensySysconHexPath = FindFirstFile(roots,
                Path.Combine("teensy", "PS4SysconFlasher_Teensy++_2.0_v2.02.hex"),
                Path.Combine("tools", "teensy", "PS4SysconFlasher_Teensy++_2.0_v2.02.hex"),
                "PS4SysconFlasher_Teensy++_2.0_v2.02.hex"),

            WeeToolsExePath = FindFirstFile(roots,
                "ps4-wee-tools-pro-1.0.5.exe",
                Path.Combine("tools", "weetools", "ps4-wee-tools-pro-1.0.5.exe"),
                Path.Combine("weetools", "ps4-wee-tools-pro-1.0.5.exe")),

            WeeToolsNorBinPath = FindFirstFile(roots,
                Path.Combine("dumps", "nor_001_legit_patch.bin"),
                "nor_001_legit_patch.bin"),

            WeeToolsSysconBinPath = FindFirstFile(roots,
                Path.Combine("dumps", "syscon_001_patch_B.bin"),
                "syscon_001_patch_B.bin"),

            ShowHiddenToolsForDebug = false
        };
    }

    private List<string> BuildCandidateRoots(string? searchRoot)
    {
        var roots = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddWithAncestors(string? startDir, int maxUp)
        {
            if (string.IsNullOrWhiteSpace(startDir))
                return;

            try
            {
                var dir = new DirectoryInfo(Path.GetFullPath(startDir));
                for (var i = 0; i <= maxUp && dir is not null; i++)
                {
                    if (seen.Add(dir.FullName))
                        roots.Add(dir.FullName);
                    dir = dir.Parent;
                }
            }
            catch
            {
                // Ignore invalid path hints.
            }
        }

        AddWithAncestors(searchRoot, 6);
        AddWithAncestors(AppContext.BaseDirectory, 6);
        AddWithAncestors(Environment.CurrentDirectory, 6);

        if (seen.Add(BaseDirectory))
            roots.Add(BaseDirectory);

        return roots;
    }

    private static string FindFirstFile(IEnumerable<string> roots, params string[] relativeCandidates)
    {
        foreach (var root in roots)
        {
            foreach (var rel in relativeCandidates)
            {
                var full = Path.Combine(root, rel);
                if (File.Exists(full))
                    return Path.GetFullPath(full);
            }
        }

        return string.Empty;
    }
}
