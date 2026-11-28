using PS4Revert.Core.Abstractions;
using PS4Revert.Core.Models;
using PS4Revert.Core.Services;
using PS4Revert.Modules.Teensy;
using PS4Revert.Modules.WeeTools;

namespace PS4Revert.Tests;

public sealed class WorkflowOrchestratorTests : IDisposable
{
    private readonly string _tempDir;

    public WorkflowOrchestratorTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"ps4revert-orch-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }

    private RevertWorkflowOrchestrator CreateOrchestrator(
        ITeensyModule? teensy = null,
        IWeeToolsModule? weeTools = null)
    {
        var settingsService = new SettingsService(_tempDir);
        return new RevertWorkflowOrchestrator(
            settingsService,
            new AssetValidator(),
            new FakeDeviceMonitor(),
            teensy ?? new TeensyModule(),
            weeTools ?? new WeeToolsModule(),
            searchRoot: _tempDir,
            standbyPollInterval: TimeSpan.FromMilliseconds(15));
    }

    [Fact]
    public void StageTransition_RequiresChecklistsBeforeAdvancing()
    {
        using var orch = CreateOrchestrator();

        var blocked = orch.SetStage(RevertStage.ProgramConsole, enforceChecklists: true);
        Assert.False(blocked.Allowed);
        Assert.Equal(RevertStage.PrepareHardware, blocked.CurrentStage);

        orch.ToggleChecklist("s1_power", true);
        orch.ToggleChecklist("s1_usb", true);
        orch.ToggleChecklist("s1_pins_down", true);

        var toStage2 = orch.SetStage(RevertStage.ProgramConsole, enforceChecklists: true);
        Assert.True(toStage2.Allowed);
        Assert.Equal(RevertStage.ProgramConsole, toStage2.CurrentStage);

        var toStage3 = orch.SetStage(RevertStage.RestoreHardware, enforceChecklists: true);
        Assert.True(toStage3.Allowed);

        var blockedStage4 = orch.SetStage(RevertStage.ReadyForDowngrade, enforceChecklists: true);
        Assert.False(blockedStage4.Allowed);

        orch.ToggleChecklist("s3_usb_remove", true);
        orch.ToggleChecklist("s3_pins_up", true);
        orch.ToggleChecklist("s3_power_back", true);

        var toStage4 = orch.SetStage(RevertStage.ReadyForDowngrade, enforceChecklists: true);
        Assert.True(toStage4.Allowed);
        Assert.Equal(RevertStage.ReadyForDowngrade, toStage4.CurrentStage);
    }

    [Fact]
    public async Task RunSubStep_ImplementedModules_StartPending_AndRejectInvalidBinWithError()
    {
        var exePath = Path.Combine(_tempDir, "dummy.exe");
        var hexPath = Path.Combine(_tempDir, "fw.hex");
        var badNorPath = Path.Combine(_tempDir, "bad_nor.bin");
        var sysconPath = Path.Combine(_tempDir, "syscon.bin");
        File.WriteAllBytes(exePath, [(byte)'M', (byte)'Z']);
        File.WriteAllText(hexPath, ":1000000000FF\r\n");
        File.WriteAllBytes(badNorPath, new byte[128]);
        using (var fs = File.Create(sysconPath)) fs.SetLength(AssetValidator.ExpectedSysconBinSize);

        using var orch = CreateOrchestrator();
        orch.UpdateSettings(new AppSettings
        {
            TeensyExePath = exePath,
            TeensyNorHexPath = hexPath,
            TeensySysconHexPath = hexPath,
            WeeToolsExePath = exePath,
            WeeToolsNorBinPath = badNorPath,
            WeeToolsSysconBinPath = sysconPath
        });

        var initialSnap = orch.GetSnapshot();
        Assert.True(initialSnap.TeensyModuleImplemented);
        Assert.True(initialSnap.WeeToolsModuleImplemented);
        Assert.Contains(initialSnap.SubSteps, s => s.Id == SubStepId.WeeToolsNor && s.Status == SubStepStatus.Pending);
        Assert.Contains(initialSnap.SubSteps, s => s.Id == SubStepId.WeeToolsSyscon && s.Status == SubStepStatus.Pending);

        var resWee = await orch.RunSubStepAsync(SubStepId.WeeToolsNor);

        Assert.False(resWee.Success);
        Assert.False(resWee.RequiresSpecification);

        var snap = orch.GetSnapshot();
        Assert.Contains(snap.SubSteps, s => s.Id == SubStepId.WeeToolsNor && s.Status == SubStepStatus.Error);
    }

    [Fact]
    public async Task RunSubStep_MultiPhaseProgress_TracksPhaseFieldsAndRespectsRecordLogFalse()
    {
        var midPhase = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var spyWee = new MultiPhaseSpyWeeToolsModule(midPhase, release.Task);
        using var orch = CreateOrchestrator(new SpyTeensyModule(Task.CompletedTask), spyWee);

        var runTask = orch.RunSubStepAsync(SubStepId.WeeToolsSyscon);
        await midPhase.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(30);

        var snapMid = orch.GetSnapshot();
        Assert.True(snapMid.ActiveJobRunning);
        Assert.Equal(2, snapMid.ActiveJobPhaseCount);
        Assert.Equal(1, snapMid.ActiveJobPhaseIndex);
        Assert.Equal(45, snapMid.ActiveJobPhasePercent);
        Assert.Equal("Etapa 1/2 · Apagando blocos", snapMid.ActiveJobPhaseLabel);
        Assert.DoesNotContain(snapMid.Logs, l => l.Message.Contains("Tick silencioso"));

        release.SetResult();
        var res = await runTask;
        Assert.True(res.Success);

        var snapAfter = orch.GetSnapshot();
        Assert.False(snapAfter.ActiveJobRunning);
        var sysconStep = Assert.Single(snapAfter.SubSteps, s => s.Id == SubStepId.WeeToolsSyscon);
        Assert.Equal(SubStepStatus.Completed, sysconStep.Status);
        Assert.Equal(2, sysconStep.PhaseIndex);
        Assert.Equal(2, sysconStep.PhaseCount);
        Assert.Equal(100, sysconStep.PhasePercent);
    }

    [Fact]
    public async Task RunSubStep_WeeToolsNorSuccess_PromptsPhysicalButtonForSyscon()
    {
        using var orch = CreateOrchestrator(new SpyTeensyModule(Task.CompletedTask), new SpyWeeToolsModule());

        var res = await orch.RunSubStepAsync(SubStepId.WeeToolsNor);
        Assert.True(res.Success);

        var snap = orch.GetSnapshot();
        Assert.False(snap.TeensyStandby.IsMonitoring);
        Assert.False(snap.TeensyStandby.ButtonPressed);
        Assert.True(snap.TeensyStandby.PausedAfterFlash);
        Assert.Contains("Syscon", snap.TeensyStandby.StatusText);
    }

    [Fact]
    public async Task RunSubStep_WeeToolsSysconFirst_PromptsPhysicalButtonForNor_AndClearsWhenBothComplete()
    {
        using var orch = CreateOrchestrator(new SpyTeensyModule(Task.CompletedTask), new SpyWeeToolsModule());

        var resSyscon = await orch.RunSubStepAsync(SubStepId.WeeToolsSyscon);
        Assert.True(resSyscon.Success);

        var snapAfterSyscon = orch.GetSnapshot();
        Assert.False(snapAfterSyscon.TeensyStandby.IsMonitoring);
        Assert.False(snapAfterSyscon.TeensyStandby.ButtonPressed);
        Assert.True(snapAfterSyscon.TeensyStandby.PausedAfterFlash);
        Assert.Contains("NOR", snapAfterSyscon.TeensyStandby.StatusText);

        var resNor = await orch.RunSubStepAsync(SubStepId.WeeToolsNor);
        Assert.True(resNor.Success);

        var snapAfterBoth = orch.GetSnapshot();
        Assert.False(snapAfterBoth.TeensyStandby.PausedAfterFlash);
    }

    [Fact]
    public async Task RunSubStep_WaitingUserActionProgress_UpdatesSnapshotWaitingFlag()
    {
        var waitingEntered = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var spyTeensy = new WaitingSpyTeensyModule(waitingEntered, release.Task);
        using var orch = CreateOrchestrator(spyTeensy, new SpyWeeToolsModule());

        var runTask = orch.RunSubStepAsync(SubStepId.TeensyNor);
        await waitingEntered.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(30);

        var snap = orch.GetSnapshot();
        Assert.True(snap.ActiveJobRunning);
        Assert.True(snap.ActiveJobWaitingUserAction);
        Assert.Contains(snap.SubSteps, s => s.Id == SubStepId.TeensyNor && s.Status == SubStepStatus.WaitingUserAction);

        release.SetResult();
        var res = await runTask;
        Assert.True(res.Success);
        Assert.False(orch.GetSnapshot().ActiveJobWaitingUserAction);
    }

    [Fact]
    public async Task RunSubStep_DispatchesStrictlyToMatchingIsolatedModuleAndBlocksConcurrentRuns()
    {
        var gate = new TaskCompletionSource();
        var fakeTeensy = new SpyTeensyModule(gate.Task);
        var fakeWee = new SpyWeeToolsModule();

        using var orch = CreateOrchestrator(fakeTeensy, fakeWee);

        var firstTask = orch.RunSubStepAsync(SubStepId.TeensyNor);
        await Task.Delay(40);
        var concurrentRejection = await orch.RunSubStepAsync(SubStepId.WeeToolsNor);

        Assert.False(concurrentRejection.Success);
        Assert.Equal(0, fakeWee.Calls);

        gate.SetResult();
        var firstResult = await firstTask;

        Assert.True(firstResult.Success);
        Assert.Equal(1, fakeTeensy.NorCalls);
        Assert.Equal(0, fakeTeensy.SysconCalls);
        Assert.Equal(0, fakeWee.Calls);

        var weeResult = await orch.RunSubStepAsync(SubStepId.WeeToolsNor);
        Assert.True(weeResult.Success);
        Assert.Equal(1, fakeWee.Calls);
    }

    [Fact]
    public async Task StartTeensyStandby_DetectsButtonPress_AndStopStandbyClosesTool()
    {
        var spyTeensy = new StandbySpyTeensyModule();
        using var orch = CreateOrchestrator(spyTeensy, new SpyWeeToolsModule());

        orch.StartTeensyStandby();
        await spyTeensy.ReachedButtonPressed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(40);

        var snap = orch.GetSnapshot();
        Assert.True(snap.TeensyStandby.IsMonitoring);
        Assert.True(snap.TeensyStandby.ButtonPressed);

        await orch.StopTeensyStandbyAsync();
        var stoppedSnap = orch.GetSnapshot();
        Assert.False(stoppedSnap.TeensyStandby.IsMonitoring);
        Assert.False(stoppedSnap.TeensyStandby.ButtonPressed);
        Assert.True(spyTeensy.Closed);
    }

    private sealed class FakeDeviceMonitor : IDeviceMonitor
    {
        public UsbHardwareStatus Scan() => new(true, "Teensy USB Serial (COM5)", "COM5", ["COM5"], DateTimeOffset.Now);
    }

    private sealed class StandbySpyTeensyModule : ITeensyModule
    {
        private int _probeCount;
        public TaskCompletionSource ReachedButtonPressed { get; } = new();
        public bool Closed { get; private set; }
        public string ModuleId => "teensy";
        public string DisplayName => "Standby Spy Teensy";
        public string ProgramFileName => "ps4-teensy-1.58.exe";
        public bool IsAutomationImplemented => true;

        public Task<TeensyStandbyState> ProbeStandbyAsync(string exePath, bool showWindow, CancellationToken ct = default)
        {
            _probeCount++;
            var pressed = _probeCount >= 2;
            if (pressed)
                ReachedButtonPressed.TrySetResult();

            return Task.FromResult(new TeensyStandbyState(true, pressed, false, pressed ? "Pronto!" : "Aguardando..."));
        }

        public Task<ModuleExecutionResult> FlashNorHexAsync(string exePath, string hexPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "NOR OK"));

        public Task<ModuleExecutionResult> FlashSysconHexAsync(string exePath, string hexPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "Syscon OK"));

        public Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default)
        {
            Closed = true;
            return Task.FromResult(new ModuleExecutionResult(true, "Closed"));
        }
    }

    private sealed class WaitingSpyTeensyModule(TaskCompletionSource enteredWaiting, Task releaseTask) : ITeensyModule
    {
        public string ModuleId => "teensy";
        public string DisplayName => "Waiting Spy Teensy";
        public string ProgramFileName => "ps4-teensy-1.58.exe";
        public bool IsAutomationImplemented => true;

        public Task<TeensyStandbyState> ProbeStandbyAsync(string exePath, bool showWindow, CancellationToken ct = default) =>
            Task.FromResult(new TeensyStandbyState(true, false, false, "Aguardando..."));

        public async Task<ModuleExecutionResult> FlashNorHexAsync(string exePath, string hexPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default)
        {
            progress.Report(new ModuleProgress(SubStepId.TeensyNor, 25, "Aperte o botão físico", LogLevel.Warning, WaitingUserAction: true));
            enteredWaiting.TrySetResult();
            await releaseTask.WaitAsync(ct);
            return new ModuleExecutionResult(true, "NOR OK");
        }

        public Task<ModuleExecutionResult> FlashSysconHexAsync(string exePath, string hexPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "Syscon OK"));

        public Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "Closed"));
    }

    private sealed class SpyTeensyModule(Task waitTask) : ITeensyModule
    {
        public int NorCalls { get; private set; }
        public int SysconCalls { get; private set; }
        public string ModuleId => "teensy";
        public string DisplayName => "Spy Teensy";
        public string ProgramFileName => "ps4-teensy-1.58.exe";
        public bool IsAutomationImplemented => true;

        public Task<TeensyStandbyState> ProbeStandbyAsync(string exePath, bool showWindow, CancellationToken ct = default) =>
            Task.FromResult(new TeensyStandbyState(true, true, false, "Pronto"));

        public async Task<ModuleExecutionResult> FlashNorHexAsync(string exePath, string hexPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default)
        {
            NorCalls++;
            await waitTask.WaitAsync(ct);
            return new ModuleExecutionResult(true, "NOR OK");
        }

        public Task<ModuleExecutionResult> FlashSysconHexAsync(string exePath, string hexPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default)
        {
            SysconCalls++;
            return Task.FromResult(new ModuleExecutionResult(true, "Syscon OK"));
        }

        public Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "Closed"));
    }

    private sealed class MultiPhaseSpyWeeToolsModule(TaskCompletionSource midPhase, Task release) : IWeeToolsModule
    {
        public string ModuleId => "weetools";
        public string DisplayName => "MultiPhase Spy WeeTools";
        public string ProgramFileName => "ps4-wee-tools-pro-1.0.5.exe";
        public bool IsAutomationImplemented => true;

        public Task<ModuleExecutionResult> FlashNorBinAsync(string exePath, string binPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "Wee NOR OK"));

        public async Task<ModuleExecutionResult> FlashSysconBinAsync(string exePath, string binPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default)
        {
            progress.Report(new ModuleProgress(
                SubStepId.WeeToolsSyscon,
                37,
                "Tick silencioso etapa 1",
                LogLevel.Info,
                WaitingUserAction: false,
                PhaseIndex: 1,
                PhaseCount: 2,
                PhaseLabel: "Etapa 1/2 · Apagando blocos",
                PhasePercent: 45,
                RecordLog: false));
            midPhase.TrySetResult();
            await release.WaitAsync(ct);
            return new ModuleExecutionResult(true, "Syscon 2 etapas OK");
        }

        public Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "Closed"));
    }

    private sealed class SpyWeeToolsModule : IWeeToolsModule
    {
        public int Calls { get; private set; }
        public string ModuleId => "weetools";
        public string DisplayName => "Spy WeeTools";
        public string ProgramFileName => "ps4-wee-tools-pro-1.0.5.exe";
        public bool IsAutomationImplemented => true;

        public Task<ModuleExecutionResult> FlashNorBinAsync(string exePath, string binPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ModuleExecutionResult(true, "Wee NOR OK"));
        }

        public Task<ModuleExecutionResult> FlashSysconBinAsync(string exePath, string binPath, bool showWindow, IProgress<ModuleProgress> progress, CancellationToken ct = default)
        {
            Calls++;
            return Task.FromResult(new ModuleExecutionResult(true, "Wee Syscon OK"));
        }

        public Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default) =>
            Task.FromResult(new ModuleExecutionResult(true, "Closed"));
    }
}
