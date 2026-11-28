using PS4Revert.Core.Models;
using PS4Revert.Modules.Teensy;

namespace PS4Revert.Tests;

public sealed class TeensyModuleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _exePath;
    private readonly string _norHexPath;
    private readonly string _sysconHexPath;

    public TeensyModuleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ps4revert-teensy-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _exePath = Path.Combine(_tempDir, "ps4-teensy-1.58.exe");
        _norHexPath = Path.Combine(_tempDir, "spiway_v0.60_teensy2.0.hex");
        _sysconHexPath = Path.Combine(_tempDir, "PS4SysconFlasher_Teensy++_2.0_v2.02.hex");

        File.WriteAllBytes(_exePath, [(byte)'M', (byte)'Z', 0x90, 0x00]);
        File.WriteAllText(_norHexPath, ":1000000098C00000B3C00000B1C00000AFC0000045\r\n:00000001FF\r\n");
        File.WriteAllText(_sysconHexPath, ":10000000E2C000000AC1000008C1000006C10000F3\r\n:00000001FF\r\n");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void ParseStatus_ParsesRealTeensyLoaderOutputCorrectly()
    {
        var lines = new[]
        {
            @"dir:C:\Antigravity\Projetos\Games\PS4\PS4-WeeTool\teensy\",
            "file:spiway_v0.60_teensy2.0.hex",
            "readable:1",
            "auto:0",
            "online:1",
            "online_count:2",
            "offline_count:1",
            "state:3",
            "code_size:130048"
        };

        var status = TeensyRemoteClient.ParseStatus(lines);

        Assert.Equal(@"C:\Antigravity\Projetos\Games\PS4\PS4-WeeTool\teensy\", status.Dir);
        Assert.Equal("spiway_v0.60_teensy2.0.hex", status.File);
        Assert.True(status.Readable);
        Assert.False(status.AutoMode);
        Assert.True(status.Online);
        Assert.Equal(2, status.OnlineCount);
        Assert.Equal(1, status.OfflineCount);
        Assert.Equal(3, status.State);
        Assert.Equal(130048, status.CodeSize);
    }

    [Fact]
    public async Task ProbeStandbyAsync_WhenOnlineAndCommandsDisabled_ReturnsButtonNotPressed()
    {
        var host = new FakeTeensyHost { ProgramEnabledOverride = false, RebootEnabledOverride = false };
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: 1);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var standby = await module.ProbeStandbyAsync(_exePath, showWindow: false);

        Assert.True(standby.IsMonitoring);
        Assert.False(standby.ButtonPressed);
    }

    [Fact]
    public async Task ProbeStandbyAsync_WhenOnlineAndProgramAndRebootEnabled_ReturnsButtonPressed()
    {
        var host = new FakeTeensyHost();
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: 1);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var standby = await module.ProbeStandbyAsync(_exePath, showWindow: false);

        Assert.True(standby.IsMonitoring);
        Assert.True(standby.ButtonPressed);
        Assert.Null(standby.Error);
    }

    [Fact]
    public async Task ProbeStandbyAsync_WhenOffline_ReturnsButtonNotPressed()
    {
        var host = new FakeTeensyHost();
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: int.MaxValue);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var standby = await module.ProbeStandbyAsync(_exePath, showWindow: false);

        Assert.True(standby.IsMonitoring);
        Assert.False(standby.ButtonPressed);
    }

    [Fact]
    public async Task FlashNorHexAsync_WaitsForPhysicalButton_ThenProgramsAndRebootsAndCloses()
    {
        var host = new FakeTeensyHost();
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: 3);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var reports = new List<ModuleProgress>();
        var progress = new SynchronousProgress(reports);

        var result = await module.FlashNorHexAsync(_exePath, _norHexPath, showWindow: false, progress);

        Assert.True(result.Success);
        Assert.True(host.Started);
        Assert.True(host.Closed);
        Assert.Equal(1, host.ProgramCalls);
        Assert.Equal(1, host.RebootCalls);
        Assert.Contains(reports, r => r.WaitingUserAction && r.Level == LogLevel.Warning);
        Assert.Contains(reports, r => r.Percent == 100 && r.Level == LogLevel.Success);
        Assert.Contains("spiway_v0.60_teensy2.0.hex", remote.LoadedFiles);
        Assert.False(remote.AutoEnabled);
    }

    [Fact]
    public async Task FlashSysconHexAsync_UsesSysconHex_AndSucceedsThroughFullSequence()
    {
        var host = new FakeTeensyHost();
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: 2);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var reports = new List<ModuleProgress>();
        var progress = new SynchronousProgress(reports);

        var result = await module.FlashSysconHexAsync(_exePath, _sysconHexPath, showWindow: false, progress);

        Assert.True(result.Success);
        Assert.Equal("PS4SysconFlasher_Teensy++_2.0_v2.02.hex", remote.CurrentFile);
        Assert.Equal(1, host.ProgramCalls);
        Assert.Equal(1, host.RebootCalls);
        Assert.True(host.Closed);
    }

    [Fact]
    public async Task FlashNorHexAsync_WhenCanceledWhileWaitingForButton_ClosesToolCleanly()
    {
        var host = new FakeTeensyHost();
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: int.MaxValue);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(60));
        var progress = new SynchronousProgress(new List<ModuleProgress>());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => module.FlashNorHexAsync(_exePath, _norHexPath, showWindow: false, progress, cts.Token));

        Assert.True(host.Closed);
        Assert.Equal(0, host.ProgramCalls);
        Assert.Equal(0, host.RebootCalls);
    }

    [Fact]
    public async Task FlashNorHexAsync_WhenVerboseContainsOptionalMissingElfWarning_SucceedsAndReboots()
    {
        var host = new FakeTeensyHost { InjectOptionalMissingElfLog = true };
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: 1);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var reports = new List<ModuleProgress>();
        var progress = new SynchronousProgress(reports);

        var result = await module.FlashNorHexAsync(_exePath, _norHexPath, showWindow: false, progress);

        Assert.True(result.Success);
        Assert.Equal(1, host.ProgramCalls);
        Assert.Equal(1, host.RebootCalls);
        Assert.True(host.Closed);
        Assert.DoesNotContain(reports, r => r.Message.Contains("remote cmd from", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FlashNorHexAsync_WhenVerboseReportsError_FailsWithoutRebootingAndCloses()
    {
        var host = new FakeTeensyHost { InjectProgramError = true };
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: 1);
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var progress = new SynchronousProgress(new List<ModuleProgress>());

        var result = await module.FlashNorHexAsync(_exePath, _norHexPath, showWindow: false, progress);

        Assert.False(result.Success);
        Assert.Equal(1, host.ProgramCalls);
        Assert.Equal(0, host.RebootCalls);
        Assert.True(host.Closed);
    }

    [Fact]
    public async Task FlashNorHexAsync_WhenHexNotReadable_FailsBeforeProgramAndCloses()
    {
        var host = new FakeTeensyHost();
        var remote = new FakeTeensyRemote(onlineAfterStatusCalls: 1) { ForceReadable = false };
        host.AttachRemote(remote);

        using var module = new TeensyModule(host, remote, TimeSpan.FromMilliseconds(5));
        var progress = new SynchronousProgress(new List<ModuleProgress>());

        var result = await module.FlashNorHexAsync(_exePath, _norHexPath, showWindow: false, progress);

        Assert.False(result.Success);
        Assert.Equal(0, host.ProgramCalls);
        Assert.True(host.Closed);
    }

    private sealed class SynchronousProgress(List<ModuleProgress> target) : IProgress<ModuleProgress>
    {
        public void Report(ModuleProgress value) => target.Add(value);
    }

    private sealed class FakeTeensyRemote(int onlineAfterStatusCalls) : ITeensyRemoteClient
    {
        private int _statusCount;
        public bool AutoEnabled { get; private set; } = true;
        public bool ForceReadable { get; set; } = true;
        public bool Online { get; set; }
        public int OfflineCount { get; private set; }
        public string CurrentDir { get; private set; } = string.Empty;
        public string CurrentFile { get; private set; } = string.Empty;
        public List<string> LoadedFiles { get; } = new();

        public Task<TeensyStatus> GetStatusAsync(CancellationToken ct = default)
        {
            _statusCount++;
            if (!Rebooted && _statusCount >= onlineAfterStatusCalls)
                Online = true;

            return Task.FromResult(new TeensyStatus(
                CurrentDir,
                CurrentFile,
                ForceReadable && !string.IsNullOrEmpty(CurrentFile),
                AutoEnabled,
                Online,
                Online ? 1 : 0,
                OfflineCount,
                Online ? 1 : 0,
                130048));
        }

        public bool Rebooted { get; private set; }

        public Task SetAutoModeAsync(bool enabled, CancellationToken ct = default)
        {
            AutoEnabled = enabled;
            return Task.CompletedTask;
        }

        public Task LoadHexFileAsync(string hexPath, CancellationToken ct = default)
        {
            CurrentDir = (Path.GetDirectoryName(hexPath) ?? string.Empty) + Path.DirectorySeparatorChar;
            CurrentFile = Path.GetFileName(hexPath);
            LoadedFiles.Add(CurrentFile);
            return Task.CompletedTask;
        }

        public void SimulateReboot()
        {
            Rebooted = true;
            Online = false;
            OfflineCount++;
        }
    }

    private sealed class FakeTeensyHost : ITeensyWindowController
    {
        private FakeTeensyRemote? _remote;
        private readonly System.Text.StringBuilder _verbose = new("02:20:02.860 (loader): initialized\r\n");

        public bool Started { get; private set; }
        public bool Closed { get; private set; }
        public int ProgramCalls { get; private set; }
        public int RebootCalls { get; private set; }
        public bool InjectProgramError { get; set; }
        public bool InjectOptionalMissingElfLog { get; set; }
        public bool? ProgramEnabledOverride { get; set; }
        public bool? RebootEnabledOverride { get; set; }
        public bool IsRunning => Started && !Closed;

        public void AttachRemote(FakeTeensyRemote remote) => _remote = remote;

        public Task EnsureStartedAsync(string exePath, bool showWindow, CancellationToken ct = default)
        {
            Started = true;
            Closed = false;
            return Task.CompletedTask;
        }

        public bool IsCommandEnabled(uint commandId)
        {
            if (_remote is null)
                return false;

            if (commandId == TeensyProcessHost.CmdProgram)
                return ProgramEnabledOverride ?? _remote.Online;

            if (commandId == TeensyProcessHost.CmdReboot)
                return RebootEnabledOverride ?? _remote.Online;

            return true;
        }

        public bool IsProgrammingDialogVisible() => false;

        public string ReadVerboseLog() => _verbose.ToString();

        public bool TriggerProgram()
        {
            ProgramCalls++;
            if (InjectProgramError)
            {
                _verbose.AppendLine("02:20:05.100 (loader): error writing flash");
            }
            else if (InjectOptionalMissingElfLog)
            {
                _verbose.AppendLine("19:59:40.619 (loader): Program event");
                _verbose.AppendLine("19:59:40.623 (loader): remote cmd from 1292: \"status\"");
                _verbose.AppendLine("19:59:40.641 (loader): can't open file 'C:\\Antigravity\\Projetos\\Games\\PS4\\PS4-WeeTool\\teensy\\spiway_v0.60_teensy2.0.elf' (error 2: o sistema não pode encontrar o arquivo especificado.)");
                _verbose.AppendLine("19:59:40.641 (loader): elf file is for Unknown Board");
                _verbose.AppendLine("19:59:40.641 (loader): using hex file");
                _verbose.AppendLine("19:59:40.658 (loader): begin operation");
                _verbose.AppendLine("19:59:40.664 (loader): flash, block=0, bs=256, auto=0");
                _verbose.AppendLine("19:59:40.837 (loader): end operation, total time = 0.179 seconds");
                _verbose.AppendLine("19:59:40.837 (loader): set background IMG_DOWNLOAD_OK");
            }
            else
            {
                _verbose.AppendLine("02:20:05.100 (loader): begin operation\r\n02:20:05.450 (loader): end operation");
            }
            return true;
        }

        public bool TriggerReboot()
        {
            RebootCalls++;
            _verbose.AppendLine("02:20:06.100 (loader): Booting");
            _remote?.SimulateReboot();
            return true;
        }

        public Task CloseAsync(CancellationToken ct = default)
        {
            Closed = true;
            return Task.CompletedTask;
        }

        public void Dispose() => Closed = true;
    }
}
