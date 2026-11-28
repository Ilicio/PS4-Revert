namespace PS4Revert.Core.Models;

/// <summary>
/// User-configurable paths, preferences, and custom guide image mappings.
/// </summary>
public sealed class AppSettings
{
    public string TeensyExePath { get; set; } = string.Empty;
    public string TeensyNorHexPath { get; set; } = string.Empty;
    public string TeensySysconHexPath { get; set; } = string.Empty;

    public string WeeToolsExePath { get; set; } = string.Empty;
    public string WeeToolsNorBinPath { get; set; } = string.Empty;
    public string WeeToolsSysconBinPath { get; set; } = string.Empty;

    public bool ShowHiddenToolsForDebug { get; set; }

    /// <summary>
    /// Creates a deep copy of the current settings instance.
    /// </summary>
    public AppSettings Clone() => new()
    {
        TeensyExePath = TeensyExePath,
        TeensyNorHexPath = TeensyNorHexPath,
        TeensySysconHexPath = TeensySysconHexPath,
        WeeToolsExePath = WeeToolsExePath,
        WeeToolsNorBinPath = WeeToolsNorBinPath,
        WeeToolsSysconBinPath = WeeToolsSysconBinPath,
        ShowHiddenToolsForDebug = ShowHiddenToolsForDebug
    };
}

/// <summary>
/// Validation outcome for a single required executable, firmware, or dump file.
/// </summary>
public sealed record FileValidationItem(
    string Key,
    string Label,
    string Path,
    bool Exists,
    long SizeBytes,
    bool SizeValid,
    string Note);

/// <summary>
/// Aggregated validation report covering all six required assets across both modules.
/// </summary>
public sealed record AssetValidationReport(
    IReadOnlyList<FileValidationItem> Items,
    int ValidCount,
    int TotalCount,
    bool AllTeensyValid,
    bool AllWeeToolsValid);
