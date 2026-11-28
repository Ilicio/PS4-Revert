using PS4Revert.Core.Models;
using PS4Revert.Core.Services;

namespace PS4Revert.Tests;

public sealed class AssetValidatorTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AssetValidator _validator = new();

    public AssetValidatorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ps4revert-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void Validate_WorkspaceRealAssets_WhenDetected_AreAllValid()
    {
        var settingsService = new SettingsService(_tempDir);
        var detected = settingsService.AutoDetectDefaults();
        var report = _validator.Validate(detected);

        Assert.Equal(6, report.TotalCount);
        if (report.ValidCount == 6)
        {
            Assert.True(report.AllTeensyValid);
            Assert.True(report.AllWeeToolsValid);
        }
    }

    [Fact]
    public void Validate_InvalidBinSizesAndInvalidHex_ReportsFailures()
    {
        var exePath = Path.Combine(_tempDir, "dummy.exe");
        var badHexPath = Path.Combine(_tempDir, "bad.hex");
        var badNorPath = Path.Combine(_tempDir, "bad_nor.bin");
        var badSysconPath = Path.Combine(_tempDir, "bad_syscon.bin");

        File.WriteAllBytes(exePath, [(byte)'M', (byte)'Z', 0x90, 0x00]);
        File.WriteAllText(badHexPath, "NOT_INTEL_HEX");
        File.WriteAllBytes(badNorPath, new byte[1024]);
        File.WriteAllBytes(badSysconPath, new byte[1024]);

        var settings = new AppSettings
        {
            TeensyExePath = exePath,
            TeensyNorHexPath = badHexPath,
            TeensySysconHexPath = Path.Combine(_tempDir, "missing.hex"),
            WeeToolsExePath = exePath,
            WeeToolsNorBinPath = badNorPath,
            WeeToolsSysconBinPath = badSysconPath
        };

        var report = _validator.Validate(settings);

        Assert.Equal(2, report.ValidCount);
        Assert.False(report.AllTeensyValid);
        Assert.False(report.AllWeeToolsValid);
        Assert.Contains(report.Items, i => i.Key == "weeToolsNorBin" && i.Exists && !i.SizeValid);
        Assert.Contains(report.Items, i => i.Key == "weeToolsSysconBin" && i.Exists && !i.SizeValid);
        Assert.Contains(report.Items, i => i.Key == "teensyNorHex" && i.Exists && !i.SizeValid);
        Assert.Contains(report.Items, i => i.Key == "teensySysconHex" && !i.Exists);
    }

    [Fact]
    public void Validate_ExactBinSizesAndValidHex_ReportsAllValid()
    {
        var exePath = Path.Combine(_tempDir, "tool.exe");
        var hexPath = Path.Combine(_tempDir, "fw.hex");
        var norPath = Path.Combine(_tempDir, "nor.bin");
        var sysconPath = Path.Combine(_tempDir, "syscon.bin");

        File.WriteAllBytes(exePath, [(byte)'M', (byte)'Z', 0x00, 0x00]);
        File.WriteAllText(hexPath, ":1000000000000000F0\r\n:00000001FF\r\n");

        using (var norStream = File.Create(norPath))
            norStream.SetLength(AssetValidator.ExpectedNorBinSize);

        using (var sysconStream = File.Create(sysconPath))
            sysconStream.SetLength(AssetValidator.ExpectedSysconBinSize);

        var settings = new AppSettings
        {
            TeensyExePath = exePath,
            TeensyNorHexPath = hexPath,
            TeensySysconHexPath = hexPath,
            WeeToolsExePath = exePath,
            WeeToolsNorBinPath = norPath,
            WeeToolsSysconBinPath = sysconPath
        };

        var report = _validator.Validate(settings);

        Assert.Equal(6, report.ValidCount);
        Assert.True(report.AllTeensyValid);
        Assert.True(report.AllWeeToolsValid);
    }
}
