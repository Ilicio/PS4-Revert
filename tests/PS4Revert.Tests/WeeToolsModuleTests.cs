using System.Text;
using PS4Revert.Core.Abstractions;
using PS4Revert.Core.Models;
using PS4Revert.Core.Services;
using PS4Revert.Modules.WeeTools;

namespace PS4Revert.Tests;

public sealed class WeeToolsModuleTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _exePath;
    private readonly string _norBinPath;
    private readonly string _sysconBinPath;

    public WeeToolsModuleTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ps4revert-wee-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);

        _exePath = Path.Combine(_tempDir, "ps4-wee-tools-pro-1.0.5.exe");
        _norBinPath = Path.Combine(_tempDir, "nor_001_legit_patch.bin");
        _sysconBinPath = Path.Combine(_tempDir, "syscon_001_patch_B.bin");

        File.WriteAllBytes(_exePath, [(byte)'M', (byte)'Z', 0x90, 0x00]);
        using (var fs = File.Create(_norBinPath)) fs.SetLength(AssetValidator.ExpectedNorBinSize);
        using (var fs = File.Create(_sysconBinPath)) fs.SetLength(AssetValidator.ExpectedSysconBinSize);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    [Fact]
    public void ParsePortOptions_And_SelectPortOption_ResolvesSingleAndPreferredPortsSafely()
    {
        const string screen = """
            ======================================================================
             PS4 WeeTools PRO v1.0.5(fix)                             by Andy_maN
            ======================================================================
              1: COM3   - Dispositivo Serial USB (COM3)
              2: COM9   - Standard Serial over Bluetooth link (COM9)
             Make choice: 
            """;

        Assert.True(WeeToolsOutputParser.IsPortListScreen(screen));
        var ports = WeeToolsOutputParser.ParsePortOptions(screen);
        Assert.Equal(2, ports.Count);
        Assert.Equal("COM3", ports[0].PortName);
        Assert.Equal("COM9", ports[1].PortName);

        var preferred = WeeToolsOutputParser.SelectPortOption(ports, "COM3", out var err1);
        Assert.NotNull(preferred);
        Assert.Null(err1);
        Assert.Equal(1, preferred!.Index);

        // Falls back to unambiguous USB Serial description if preferredPort wasn't provided.
        var byDesc = WeeToolsOutputParser.SelectPortOption(ports, null, out var err2);
        Assert.NotNull(byDesc);
        Assert.Null(err2);
        Assert.Equal("COM3", byDesc!.PortName);

        // Single port always resolves directly.
        var single = WeeToolsOutputParser.SelectPortOption([ports[1]], null, out var err3);
        Assert.NotNull(single);
        Assert.Null(err3);

        // Zero ports always returns descriptive error.
        var none = WeeToolsOutputParser.SelectPortOption([], null, out var err4);
        Assert.Null(none);
        Assert.False(string.IsNullOrWhiteSpace(err4));
    }

    [Fact]
    public void TryParseBlockProgress_ParsesAllLanguagesAndStripsAnsi()
    {
        Assert.True(WeeToolsOutputParser.TryParseBlockProgress(
            "\r Block 042 [2688 KB / 32768 KB] 8% \x1b[36m12 seconds\x1b[0m ", out var en));
        Assert.Equal(42, en.Block);
        Assert.Equal(2688, en.CurrentKb);
        Assert.Equal(32768, en.TotalKb);
        Assert.Equal(8, en.Percent);

        Assert.True(WeeToolsOutputParser.TryParseBlockProgress(
            "\r Bloco 511 [512 KB / 512 KB] 100% \x1b[36m58 segundos\x1b[0m ", out var pt));
        Assert.Equal(511, pt.Block);
        Assert.Equal(100, pt.Percent);

        Assert.True(WeeToolsOutputParser.TryParseBlockProgress(
            "\r Bloquear 100 [101 KB / 512 KB] 19% 9 seconds ", out var es));
        Assert.Equal(100, es.Block);
        Assert.Equal(19, es.Percent);

        Assert.True(WeeToolsOutputParser.TryParseBlockProgress(
            "\r Блок 255 [256 KB / 512 KB] 50% 25 секунд ", out var ru));
        Assert.Equal(255, ru.Block);
        Assert.Equal(50, ru.Percent);
    }

    [Fact]
    public void TryExtractFatalError_IgnoresBenignWarning_DetectsRedAnsiAndWriteErrors()
    {
        const string benign = "\x1b[33m Flash tools (spiway & syscon flasher) are experimental! Be careful.\x1b[0m\r\n";
        Assert.False(WeeToolsOutputParser.TryExtractFatalError(benign, out _));

        const string redErr = "\x1b[31m Error while writing!\x1b[0m\r\n All done\r\n";
        Assert.True(WeeToolsOutputParser.TryExtractFatalError(redErr, out var msg));
        Assert.Contains("Error while writing", msg);
    }

    [Fact]
    public async Task FlashNorBinAsync_FullWorkflow_NavigatesSelectsWritesAndExitsCleanly()
    {
        var session = new ScriptedWeeToolsSession(ScriptedMode.NorSuccess);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(
            factory,
            new FakeComDeviceMonitor("COM3"),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));

        var reports = new List<ModuleProgress>();
        var progress = new SynchronousProgress(reports);

        var result = await module.FlashNorBinAsync(_exePath, _norBinPath, showWindow: false, progress);

        Assert.True(result.Success, result.ErrorDetail);
        Assert.Equal(["3", "1", "s", "2", "4", "q", "8"], session.SentLines);
        Assert.True(session.CloseCalled);
        Assert.Contains(reports, r => r.PhaseCount == 1 && r.PhaseIndex == 1 && r.PhasePercent == 10 && !r.RecordLog);
        Assert.Contains(reports, r => r.PhaseCount == 1 && r.PhaseIndex == 1 && r.PhasePercent == 50 && r.RecordLog);
        Assert.Equal(100, reports.Last().Percent);
    }

    [Fact]
    public async Task FlashSysconBinAsync_FullWorkflow_ConfirmsAndTracksBothEraseAndWritePhases()
    {
        var session = new ScriptedWeeToolsSession(ScriptedMode.SysconSuccess);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(
            factory,
            new FakeComDeviceMonitor("COM3"),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));

        var reports = new List<ModuleProgress>();
        var progress = new SynchronousProgress(reports);

        var result = await module.FlashSysconBinAsync(_exePath, _sysconBinPath, showWindow: false, progress);

        Assert.True(result.Success, result.ErrorDetail);
        Assert.Equal(["4", "1", "s", "3", "4", "y", "q", "8"], session.SentLines);
        Assert.True(session.CloseCalled);

        // Verify both Syscon stages (1 = Erase, 2 = Write) reported progress cleanly.
        Assert.Contains(reports, r => r.PhaseCount == 2 && r.PhaseIndex == 1 && r.PhasePercent == 100);
        Assert.Contains(reports, r => r.PhaseCount == 2 && r.PhaseIndex == 2 && r.PhasePercent == 50);
        Assert.Contains(reports, r => r.PhaseCount == 2 && r.PhaseIndex == 2 && r.PhasePercent == 100);
        Assert.Equal(100, reports.Last().Percent);
    }

    [Fact]
    public async Task FlashNorBinAsync_WhenErrorFollowedByUnconditionalAllDone_ReturnsFailure()
    {
        var session = new ScriptedWeeToolsSession(ScriptedMode.NorWriteErrorThenDone);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(
            factory,
            new FakeComDeviceMonitor("COM3"),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));

        var result = await module.FlashNorBinAsync(
            _exePath, _norBinPath, showWindow: false, new SynchronousProgress([]));

        Assert.False(result.Success);
        Assert.True(session.CloseCalled);
    }

    [Fact]
    public async Task FlashSysconBinAsync_WhenStage1FailsMidway_ReturnsFailureEvenIfDonePrinted()
    {
        var session = new ScriptedWeeToolsSession(ScriptedMode.SysconStage1ErrorThenDone);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(
            factory,
            new FakeComDeviceMonitor("COM3"),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));

        var result = await module.FlashSysconBinAsync(
            _exePath, _sysconBinPath, showWindow: false, new SynchronousProgress([]));

        Assert.False(result.Success);
        Assert.True(session.CloseCalled);
    }

    [Fact]
    public async Task FlashNorBinAsync_WhenHandshakeFailsAtBackPrompt_ReturnsFriendlyError()
    {
        var session = new ScriptedWeeToolsSession(ScriptedMode.NorHandshakeUnsupportedChip);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(
            factory,
            new FakeComDeviceMonitor("COM3"),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));

        var result = await module.FlashNorBinAsync(
            _exePath, _norBinPath, showWindow: false, new SynchronousProgress([]));

        Assert.False(result.Success);
        Assert.Contains("NOR", result.Summary);
        Assert.True(session.CloseCalled);
    }

    [Fact]
    public async Task FlashSysconBinAsync_WhenNoPortsFound_ReturnsFriendlyError()
    {
        var session = new ScriptedWeeToolsSession(ScriptedMode.NoPorts);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(
            factory,
            new FakeComDeviceMonitor(null),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));

        var result = await module.FlashSysconBinAsync(
            _exePath, _sysconBinPath, showWindow: false, new SynchronousProgress([]));

        Assert.False(result.Success);
        Assert.Contains("porta COM", result.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.True(session.CloseCalled);
    }

    [Fact]
    public async Task FlashNorBinAsync_InvalidFileSize_FailsBeforeStartingSession()
    {
        var badNor = Path.Combine(_tempDir, "invalid.bin");
        File.WriteAllBytes(badNor, [1, 2, 3, 4]);

        var session = new ScriptedWeeToolsSession(ScriptedMode.NorSuccess);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(factory, new FakeComDeviceMonitor("COM3"));

        var result = await module.FlashNorBinAsync(
            _exePath, badNor, showWindow: false, new SynchronousProgress([]));

        Assert.False(result.Success);
        Assert.False(factory.StartedAny);
    }

    [Fact]
    public async Task FlashSysconBinAsync_Cancellation_ThrowsAndClosesSessionSafely()
    {
        var session = new ScriptedWeeToolsSession(ScriptedMode.SysconHangAtProgress);
        var factory = new FakeSessionFactory(session);
        using var module = new WeeToolsModule(
            factory,
            new FakeComDeviceMonitor("COM3"),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(5),
            TimeSpan.FromSeconds(10));

        using var cts = new CancellationTokenSource();
        var progress = new CallbackProgress(p =>
        {
            if (p.PhaseIndex == 1 && p.PhasePercent >= 10)
                cts.Cancel();
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => module.FlashSysconBinAsync(_exePath, _sysconBinPath, showWindow: false, progress, cts.Token));

        Assert.True(session.CloseCalled);
    }

    private enum ScriptedMode
    {
        NorSuccess,
        SysconSuccess,
        NorWriteErrorThenDone,
        SysconStage1ErrorThenDone,
        SysconHangAtProgress,
        NorHandshakeUnsupportedChip,
        NoPorts
    }

    private sealed class FakeComDeviceMonitor(string? comPort) : IDeviceMonitor
    {
        public UsbHardwareStatus Scan() =>
            new(comPort is not null, comPort is not null ? $"Teensy USB Serial ({comPort})" : "Desconectado", comPort, comPort is not null ? [comPort] : [], DateTimeOffset.Now);
    }

    private sealed class FakeSessionFactory(IWeeToolsSession session) : IWeeToolsSessionFactory
    {
        public bool StartedAny { get; private set; }
        public IWeeToolsSession Start(string exePath, string workingDirectory, bool showWindow)
        {
            StartedAny = true;
            return session;
        }
    }

    private sealed class SynchronousProgress(List<ModuleProgress> target) : IProgress<ModuleProgress>
    {
        public void Report(ModuleProgress value) => target.Add(value);
    }

    private sealed class CallbackProgress(Action<ModuleProgress> handler) : IProgress<ModuleProgress>
    {
        public void Report(ModuleProgress value) => handler(value);
    }

    private sealed class ScriptedWeeToolsSession : IWeeToolsSession
    {
        private readonly ScriptedMode _mode;
        private readonly object _lock = new();
        private readonly StringBuilder _transcript = new();
        private readonly SemaphoreSlim _signal = new(0, int.MaxValue);
        private int _stage;
        private string _selectedFile = string.Empty;

        public ScriptedWeeToolsSession(ScriptedMode mode)
        {
            _mode = mode;
            AppendMainMenu();
        }

        public bool HasExited { get; private set; }
        public int? ExitCode { get; private set; }
        public bool CloseCalled { get; private set; }
        public List<string> SentLines { get; } = [];

        public event Action<string>? OutputReceived;

        public string GetTranscriptSnapshot()
        {
            lock (_lock) return _transcript.ToString();
        }

        public string GetCurrentScreenSnapshot()
        {
            lock (_lock) return WeeToolsOutputParser.GetLatestScreen(_transcript.ToString());
        }

        public Task SendLineAsync(string line, CancellationToken ct = default)
        {
            SentLines.Add(line);
            _stage++;

            if (_stage == 1)
            {
                if (_mode == ScriptedMode.NoPorts)
                {
                    Append("\f_/ Serial ports \\___\r\n\x1b[33m No one serial port was found\x1b[0m\r\n Press [ENTER] to go back");
                }
                else
                {
                    Append("\f_/ Serial ports \\___\r\n  1: COM3   - Dispositivo Serial USB (COM3)\r\n Make choice: ");
                }
            }
            else if (_stage == 2)
            {
                if (_mode == ScriptedMode.NorHandshakeUnsupportedChip)
                {
                    Append("\f\x1b[31mUnsupported chip!\x1b[0m\r\n Press [ENTER] to go back");
                }
                else
                {
                    AppendActionsScreen();
                }
            }
            else if (_stage == 3 && line == "s")
            {
                Append("\f_/ Files list [bin, pup] \\___\r\n C:\\dumps\r\n  0: \\..\r\n  1: another.bin\r\n  2: nor_001_legit_patch.bin\r\n  3: syscon_001_patch_B.bin\r\n Make choice: ");
            }
            else if (_stage == 4)
            {
                _selectedFile = line == "2" ? "nor_001_legit_patch.bin" : "syscon_001_patch_B.bin";
                AppendActionsScreen();
            }
            else if (_stage == 5 && line == "4")
            {
                if (_mode is ScriptedMode.NorSuccess)
                {
                    Append("\f\r\n Writing\r\n");
                    Append("\r Block 000 [64 KB / 32768 KB] 0% \x1b[36m0 seconds\x1b[0m ");
                    Append("\r Block 051 [3264 KB / 32768 KB] 10% \x1b[36m9 seconds\x1b[0m ");
                    Append("\r Block 255 [16384 KB / 32768 KB] 50% \x1b[36m45 seconds\x1b[0m ");
                    Append("\r Block 511 [32768 KB / 32768 KB] 100% \x1b[36m90 seconds\x1b[0m ");
                    Append("\r\n All done\r\n");
                    AppendActionsMenuBody();
                }
                else if (_mode is ScriptedMode.NorWriteErrorThenDone)
                {
                    Append("\f\r\n Writing\r\n");
                    Append("\r Block 010 [704 KB / 32768 KB] 2% \x1b[36m3 seconds\x1b[0m ");
                    Append("\x1b[31mError while writing!\x1b[0m\r\n All done\r\n");
                    AppendActionsMenuBody();
                }
                else
                {
                    Append("\f Erase blocks 0-0 before writing? [y - yes, * - cancel] ");
                }
            }
            else if (_stage == 6 && line == "y")
            {
                if (_mode == ScriptedMode.SysconSuccess)
                {
                    Append(" \x1b[93mErasing\x1b[0m\r\n");
                    Append("\r Block 000 [1 KB / 512 KB] 0% \x1b[36m0 seconds\x1b[0m ");
                    Append("\r Block 255 [256 KB / 512 KB] 50% \x1b[36m25 seconds\x1b[0m ");
                    Append("\r Block 511 [512 KB / 512 KB] 100% \x1b[36m50 seconds\x1b[0m ");
                    Append("\r\n \x1b[93mWriting\x1b[0m\r\n");
                    Append("\r Block 000 [1 KB / 512 KB] 0% \x1b[36m0 seconds\x1b[0m ");
                    Append("\r Block 255 [256 KB / 512 KB] 50% \x1b[36m30 seconds\x1b[0m ");
                    Append("\r Block 511 [512 KB / 512 KB] 100% \x1b[36m60 seconds\x1b[0m ");
                    Append("\r\n All done\r\n");
                    AppendActionsMenuBody();
                }
                else if (_mode == ScriptedMode.SysconHangAtProgress)
                {
                    Append(" \x1b[93mErasing\x1b[0m\r\n");
                    Append("\r Block 050 [51 KB / 512 KB] 10% \x1b[36m5 seconds\x1b[0m ");
                }
                else if (_mode == ScriptedMode.SysconStage1ErrorThenDone)
                {
                    Append(" \x1b[93mErasing\x1b[0m\r\n");
                    Append("\r Block 010 [11 KB / 512 KB] 2% \x1b[36m2 seconds\x1b[0m ");
                    Append("\x1b[31mError erasing block 10\x1b[0m\r\n All done\r\n");
                    AppendActionsMenuBody();
                }
            }
            else if (line == "q")
            {
                AppendMainMenu();
            }
            else if (line == "8")
            {
                HasExited = true;
                ExitCode = 0;
                Pulse();
            }

            return Task.CompletedTask;
        }

        public async Task<bool> WaitForOutputAsync(Func<string, bool> predicate, TimeSpan timeout, CancellationToken ct = default)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (predicate(GetTranscriptSnapshot()))
                    return true;
                if (HasExited || DateTime.UtcNow >= deadline)
                    return false;
                await _signal.WaitAsync(TimeSpan.FromMilliseconds(20), ct);
            }
        }

        public Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken ct = default) =>
            Task.FromResult(HasExited);

        public Task CloseAsync(CancellationToken ct = default)
        {
            CloseCalled = true;
            HasExited = true;
            ExitCode ??= 0;
            Pulse();
            return Task.CompletedTask;
        }

        public ValueTask DisposeAsync()
        {
            _signal.Dispose();
            return ValueTask.CompletedTask;
        }

        private void AppendMainMenu() =>
            Append("\f_/ Main menu \\___\r\n 1: File browser\r\n 2: Terminal (UART)\r\n 3: sFlash r/w\r\n 4: Syscon r/w\r\n 8: Exit\r\n Make choice: ");

        private void AppendActionsScreen()
        {
            var fileSection = string.IsNullOrEmpty(_selectedFile)
                ? string.Empty
                : $" File info:\r\n File             : {_selectedFile}\r\n";
            Append($"\f_/ Chip config \\___\r\n{fileSection}");
            AppendActionsMenuBody();
        }

        private void AppendActionsMenuBody() =>
            Append(" 1: Read all   4: Write all   7: Verify all   10: Erase all\r\n s: Select file\r\n q: Quit / Go back\r\n Make choice: ");

        private void Append(string chunk)
        {
            lock (_lock)
                _transcript.Append(chunk);
            OutputReceived?.Invoke(chunk);
            Pulse();
        }

        private void Pulse()
        {
            try
            {
                if (_signal.CurrentCount == 0)
                    _signal.Release();
            }
            catch
            {
            }
        }
    }
}
