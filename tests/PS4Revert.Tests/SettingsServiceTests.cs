using PS4Revert.Core.Models;
using PS4Revert.Core.Services;

namespace PS4Revert.Tests;

public sealed class SettingsServiceTests : IDisposable
{
    private readonly string _tempDir;

    public SettingsServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ps4revert-settings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void SaveAndLoad_PreservesCustomSettingsAndPaths()
    {
        var service = new SettingsService(_tempDir);
        var original = new AppSettings
        {
            TeensyExePath = @"C:\Tools\ps4-teensy-1.58.exe",
            TeensyNorHexPath = @"C:\Tools\spiway.hex",
            TeensySysconHexPath = @"C:\Tools\syscon.hex",
            WeeToolsExePath = @"C:\Tools\ps4-wee-tools-pro-1.0.5.exe",
            WeeToolsNorBinPath = @"C:\Dumps\nor.bin",
            WeeToolsSysconBinPath = @"C:\Dumps\syscon.bin",
            ShowHiddenToolsForDebug = true
        };

        service.Save(original);
        var loaded = service.LoadOrDetect(_tempDir);

        Assert.Equal(original.TeensyExePath, loaded.TeensyExePath);
        Assert.Equal(original.WeeToolsNorBinPath, loaded.WeeToolsNorBinPath);
        Assert.True(loaded.ShowHiddenToolsForDebug);
    }

    [Fact]
    public void AutoDetectDefaults_FindsFilesInWorkspaceHierarchy()
    {
        var fakeRoot = Path.Combine(_tempDir, "ws");
        Directory.CreateDirectory(Path.Combine(fakeRoot, "teensy"));
        Directory.CreateDirectory(Path.Combine(fakeRoot, "dumps"));
        var nestedStart = Path.Combine(fakeRoot, "src", "App", "bin", "Debug");
        Directory.CreateDirectory(nestedStart);

        File.WriteAllText(Path.Combine(fakeRoot, "teensy", "ps4-teensy-1.58.exe"), "MZ");
        File.WriteAllText(Path.Combine(fakeRoot, "teensy", "spiway_v0.60_teensy2.0.hex"), ":00");
        File.WriteAllText(Path.Combine(fakeRoot, "teensy", "PS4SysconFlasher_Teensy++_2.0_v2.02.hex"), ":00");
        File.WriteAllText(Path.Combine(fakeRoot, "ps4-wee-tools-pro-1.0.5.exe"), "MZ");
        File.WriteAllText(Path.Combine(fakeRoot, "dumps", "nor_001_legit_patch.bin"), "bin");
        File.WriteAllText(Path.Combine(fakeRoot, "dumps", "syscon_001_patch_B.bin"), "bin");

        var service = new SettingsService(Path.Combine(_tempDir, "appdata"));
        var detected = service.AutoDetectDefaults(nestedStart);

        Assert.EndsWith("ps4-teensy-1.58.exe", detected.TeensyExePath);
        Assert.EndsWith("spiway_v0.60_teensy2.0.hex", detected.TeensyNorHexPath);
        Assert.EndsWith("PS4SysconFlasher_Teensy++_2.0_v2.02.hex", detected.TeensySysconHexPath);
        Assert.EndsWith("ps4-wee-tools-pro-1.0.5.exe", detected.WeeToolsExePath);
        Assert.EndsWith("nor_001_legit_patch.bin", detected.WeeToolsNorBinPath);
        Assert.EndsWith("syscon_001_patch_B.bin", detected.WeeToolsSysconBinPath);
    }
}
