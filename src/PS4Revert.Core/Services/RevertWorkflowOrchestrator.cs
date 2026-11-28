using PS4Revert.Core.Abstractions;
using PS4Revert.Core.Models;

namespace PS4Revert.Core.Services;

/// <summary>
/// Coordinates the 4-stage PS4 firmware revert workflow, checklists, exclusive module dispatch, and logging.
/// </summary>
public sealed class RevertWorkflowOrchestrator : IDisposable
{
    private const int MaxLogsInMemory = 400;

    private readonly SettingsService _settingsService;
    private readonly AssetValidator _validator;
    private readonly IDeviceMonitor _deviceMonitor;
    private readonly ITeensyModule _teensyModule;
    private readonly IWeeToolsModule _weeToolsModule;
    private readonly SemaphoreSlim _executionLock = new(1, 1);
    private readonly object _stateLock = new();
    private readonly TimeSpan _standbyPollInterval;

    private readonly List<LogEntry> _logs = new();
    private readonly Dictionary<string, bool> _checklistChecks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<SubStepId, SubStepStateInfo> _subSteps = new();

    private AppSettings _settings;
    private AssetValidationReport _validation;
    private UsbHardwareStatus _hardware;
    private TeensyStandbyState _teensyStandby = new(false, false, false, "Aguardando ativação da etapa Teensy.");
    private RevertStage _currentStage = RevertStage.PrepareHardware;
    private bool _activeJobRunning;
    private string? _activeJobTitle;
    private int _activeJobPercent;
    private bool _activeJobWaitingUserAction;
    private string? _activeJobMessage;
    private int _activeJobPhaseIndex;
    private int _activeJobPhaseCount;
    private string? _activeJobPhaseLabel;
    private int _activeJobPhasePercent;
    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _standbyCts;
    private Task? _standbyTask;

    public event Action<WorkflowSnapshot>? SnapshotChanged;

    public RevertWorkflowOrchestrator(
        SettingsService settingsService,
        AssetValidator validator,
        IDeviceMonitor deviceMonitor,
        ITeensyModule teensyModule,
        IWeeToolsModule weeToolsModule,
        string? searchRoot = null,
        TimeSpan? standbyPollInterval = null)
    {
        _settingsService = settingsService;
        _validator = validator;
        _deviceMonitor = deviceMonitor;
        _teensyModule = teensyModule;
        _weeToolsModule = weeToolsModule;
        _standbyPollInterval = standbyPollInterval ?? TimeSpan.FromMilliseconds(400);

        _settings = _settingsService.LoadOrDetect(searchRoot);
        _validation = _validator.Validate(_settings);
        _hardware = _deviceMonitor.Scan();

        InitializeChecklistAndSubSteps();
        AppendLog("Core", LogLevel.Info, $"Sessão iniciada. Validação inicial: {_validation.ValidCount}/{_validation.TotalCount} arquivos prontos.");
    }

    public WorkflowSnapshot GetSnapshot()
    {
        lock (_stateLock)
        {
            return BuildSnapshotLocked();
        }
    }

    public StageTransitionResult SetStage(RevertStage targetStage, bool enforceChecklists = true)
    {
        WorkflowSnapshot snapshot;
        lock (_stateLock)
        {
            if (_activeJobRunning)
            {
                return new StageTransitionResult(false, _currentStage, "Aguarde ou cancele a operação em andamento antes de trocar de etapa.");
            }

            if (enforceChecklists)
            {
                if (targetStage > RevertStage.PrepareHardware && !AreAllCheckedLocked(Stage1Definitions))
                {
                    return new StageTransitionResult(false, _currentStage, "Confirme todos os 3 passos físicos da Etapa 1 antes de avançar.");
                }

                if (targetStage == RevertStage.ReadyForDowngrade && !AreAllCheckedLocked(Stage3Definitions))
                {
                    return new StageTransitionResult(false, _currentStage, "Confirme todos os 3 passos de restauração da Etapa 3 antes de concluir.");
                }
            }

            _currentStage = targetStage;
            AppendLogLocked("Core", LogLevel.Info, $"Navegado para Etapa {(int)targetStage}: {GetStageLabel(targetStage)}.");
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
        if (targetStage != RevertStage.ProgramConsole)
            _ = StopTeensyStandbyAsync(pausedAfterFlash: false);

        return new StageTransitionResult(true, targetStage);
    }

    public void ToggleChecklist(string itemId, bool isChecked)
    {
        WorkflowSnapshot? snapshot = null;
        lock (_stateLock)
        {
            if (!_checklistChecks.ContainsKey(itemId))
                return;

            _checklistChecks[itemId] = isChecked;
            AppendLogLocked("Core", LogLevel.Debug, $"Checklist '{itemId}' marcado como {(isChecked ? "concluído" : "pendente")}.");
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    public UsbHardwareStatus RefreshHardware(bool notifyAlways = true)
    {
        var scanned = _deviceMonitor.Scan();
        WorkflowSnapshot? snapshot = null;
        var changed = false;

        lock (_stateLock)
        {
            changed = _hardware.TeensyDetected != scanned.TeensyDetected
                || !string.Equals(_hardware.Mode, scanned.Mode, StringComparison.Ordinal)
                || !string.Equals(_hardware.ComPort, scanned.ComPort, StringComparison.OrdinalIgnoreCase)
                || !_hardware.DetectedPorts.SequenceEqual(scanned.DetectedPorts, StringComparer.OrdinalIgnoreCase);

            _hardware = scanned;
            if (changed)
            {
                AppendLogLocked("USB", scanned.TeensyDetected ? LogLevel.Success : LogLevel.Info,
                    scanned.TeensyDetected ? $"Dispositivo detectado: {scanned.Mode}" : "Nenhum Teensy detectado no momento.");
            }

            if (changed || notifyAlways)
                snapshot = BuildSnapshotLocked();
        }

        if (snapshot is not null)
            SnapshotChanged?.Invoke(snapshot);

        return scanned;
    }

    public void UpdateSettings(AppSettings updatedSettings)
    {
        var cloned = updatedSettings.Clone();
        _settingsService.Save(cloned);
        var validation = _validator.Validate(cloned);

        WorkflowSnapshot snapshot;
        lock (_stateLock)
        {
            _settings = cloned;
            _validation = validation;
            RefreshSubStepTargetsLocked();
            AppendLogLocked("Core", LogLevel.Success, $"Configurações salvas. Arquivos válidos: {validation.ValidCount}/{validation.TotalCount}.");
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    public void AutoDetectSettings(string? searchRoot = null)
    {
        var detected = _settingsService.AutoDetectDefaults(searchRoot);
        WorkflowSnapshot snapshot;

        lock (_stateLock)
        {
            detected.ShowHiddenToolsForDebug = _settings.ShowHiddenToolsForDebug;

            _settings = detected;
            _settingsService.Save(detected);
            _validation = _validator.Validate(detected);
            RefreshSubStepTargetsLocked();

            AppendLogLocked("Core", LogLevel.Info, $"Autodetecção concluída: {_validation.ValidCount}/{_validation.TotalCount} arquivos localizados.");
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    public void ClearLogs()
    {
        WorkflowSnapshot snapshot;
        lock (_stateLock)
        {
            _logs.Clear();
            AppendLogLocked("Core", LogLevel.Info, "Histórico em tela limpo.");
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    public void ResetWorkflow()
    {
        CancelActiveOperation();
        _ = StopTeensyStandbyAsync(pausedAfterFlash: false);

        WorkflowSnapshot snapshot;
        lock (_stateLock)
        {
            _currentStage = RevertStage.PrepareHardware;
            _teensyStandby = new TeensyStandbyState(false, false, false, "Aguardando ativação da etapa Teensy.");
            InitializeChecklistAndSubSteps();
            AppendLogLocked("Core", LogLevel.Info, "Fluxo reiniciado para a Etapa 1.");
            snapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    /// <summary>
    /// Starts hidden background standby monitoring on ps4-teensy-1.58.exe to detect the physical button press.
    /// </summary>
    public void StartTeensyStandby()
    {
        CancellationTokenSource cts;
        WorkflowSnapshot snapshot;

        lock (_stateLock)
        {
            if (_activeJobRunning)
                return;

            _standbyCts?.Cancel();
            _standbyCts?.Dispose();
            cts = new CancellationTokenSource();
            _standbyCts = cts;

            _teensyStandby = new TeensyStandbyState(
                IsMonitoring: true,
                ButtonPressed: false,
                PausedAfterFlash: false,
                StatusText: "Aguardando você apertar o botão físico na placa Teensy acoplada ao PS4.");
            snapshot = BuildSnapshotLocked();
            _standbyTask = Task.Run(() => RunStandbyLoopAsync(cts.Token));
        }

        SnapshotChanged?.Invoke(snapshot);
    }

    /// <summary>
    /// Stops standby monitoring and closes the hidden Teensy Loader process safely.
    /// </summary>
    public async Task StopTeensyStandbyAsync(bool pausedAfterFlash = false)
    {
        await CancelStandbyLoopOnlyAsync().ConfigureAwait(false);

        var acquired = false;
        try
        {
            acquired = await _executionLock.WaitAsync(0).ConfigureAwait(false);
            if (acquired)
                await _teensyModule.CloseToolAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch
        {
            // Ignore shutdown errors when stopping standby.
        }
        finally
        {
            if (acquired)
                _executionLock.Release();
        }

        WorkflowSnapshot? snapshot = null;
        lock (_stateLock)
        {
            if (!_activeJobRunning)
            {
                _teensyStandby = new TeensyStandbyState(
                    IsMonitoring: false,
                    ButtonPressed: false,
                    PausedAfterFlash: pausedAfterFlash,
                    StatusText: pausedAfterFlash
                        ? "Gravação concluída. Quando for gravar a próxima memória, ative o Teensy e aperte o botão físico novamente."
                        : "Aguardando ativação da etapa Teensy.");
                snapshot = BuildSnapshotLocked();
            }
        }

        if (snapshot is not null)
            SnapshotChanged?.Invoke(snapshot);
    }

    private async Task CancelStandbyLoopOnlyAsync()
    {
        CancellationTokenSource? cts;
        Task? task;
        lock (_stateLock)
        {
            cts = _standbyCts;
            task = _standbyTask;
            _standbyCts = null;
            _standbyTask = null;
        }

        if (cts is null)
            return;

        try
        {
            cts.Cancel();
            if (task is not null)
                await task.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected on cancel.
        }
        finally
        {
            cts.Dispose();
        }
    }

    private async Task RunStandbyLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var acquired = false;
            try
            {
                acquired = await _executionLock.WaitAsync(0, ct).ConfigureAwait(false);
                if (acquired)
                {
                    AppSettings settingsCopy;
                    lock (_stateLock)
                    {
                        if (_activeJobRunning || ct.IsCancellationRequested)
                            break;
                        settingsCopy = _settings.Clone();
                    }

                    var probed = await _teensyModule.ProbeStandbyAsync(
                        settingsCopy.TeensyExePath,
                        settingsCopy.ShowHiddenToolsForDebug,
                        ct).ConfigureAwait(false);

                    WorkflowSnapshot? changedSnap = null;
                    lock (_stateLock)
                    {
                        if (!ct.IsCancellationRequested && _teensyStandby != probed)
                        {
                            var wasPressed = _teensyStandby.ButtonPressed;
                            _teensyStandby = probed;
                            if (!wasPressed && probed.ButtonPressed)
                                AppendLogLocked("Teensy", LogLevel.Success, "Botão físico da placa Teensy acionado; gravação liberada.");
                            else if (probed.Error is not null)
                                AppendLogLocked("Teensy", LogLevel.Warning, $"{probed.StatusText} {probed.Error}");
                            changedSnap = BuildSnapshotLocked();
                        }
                    }

                    if (changedSnap is not null)
                        SnapshotChanged?.Invoke(changedSnap);

                    if (!probed.IsMonitoring)
                        break;
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                WorkflowSnapshot? errSnap = null;
                lock (_stateLock)
                {
                    if (!ct.IsCancellationRequested)
                    {
                        _teensyStandby = new TeensyStandbyState(false, false, false, "Falha ao monitorar a placa Teensy.", ex.Message);
                        AppendLogLocked("Teensy", LogLevel.Error, $"Falha no standby do Teensy: {ex.Message}");
                        errSnap = BuildSnapshotLocked();
                    }
                }
                if (errSnap is not null)
                    SnapshotChanged?.Invoke(errSnap);
                break;
            }
            finally
            {
                if (acquired)
                    _executionLock.Release();
            }

            try
            {
                await Task.Delay(_standbyPollInterval, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    public void CancelActiveOperation()
    {
        CancellationTokenSource? cts;
        lock (_stateLock)
        {
            cts = _activeCts;
        }

        if (cts is not null && !cts.IsCancellationRequested)
        {
            cts.Cancel();
            AppendLog("Core", LogLevel.Warning, "Solicitação de cancelamento enviada à operação ativa.");
        }
    }

    /// <summary>
    /// Executes one Stage 2 sub-step exclusively through its isolated module (ITeensyModule or IWeeToolsModule).
    /// </summary>
    public async Task<ModuleExecutionResult> RunSubStepAsync(SubStepId stepId, CancellationToken externalCt = default)
    {
        lock (_stateLock)
        {
            if (_activeJobRunning)
                return new ModuleExecutionResult(false, "Já existe uma operação em andamento.", "Aguarde a conclusão ou aborte a tarefa atual.");
        }

        if (stepId is SubStepId.TeensyNor or SubStepId.TeensySyscon)
            await CancelStandbyLoopOnlyAsync().ConfigureAwait(false);
        else
            await StopTeensyStandbyAsync(pausedAfterFlash: false).ConfigureAwait(false);

        if (!await _executionLock.WaitAsync(0, externalCt))
        {
            return new ModuleExecutionResult(false, "Já existe uma operação em andamento.", "Aguarde a conclusão ou aborte a tarefa atual.");
        }

        CancellationTokenSource linkedCts;
        AppSettings settingsSnapshot;
        SubStepStateInfo currentSubStep;

        lock (_stateLock)
        {
            settingsSnapshot = _settings.Clone();
            currentSubStep = _subSteps[stepId];
            _activeCts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
            linkedCts = _activeCts;
            _activeJobRunning = true;
            _activeJobTitle = currentSubStep.Title;
            _activeJobPercent = 5;
            _activeJobWaitingUserAction = false;
            _activeJobMessage = "Iniciando módulo isolado...";
            _activeJobPhaseIndex = 0;
            _activeJobPhaseCount = stepId == SubStepId.WeeToolsSyscon ? 2 : 0;
            _activeJobPhaseLabel = null;
            _activeJobPhasePercent = 0;
            _subSteps[stepId] = currentSubStep with
            {
                Status = SubStepStatus.Running,
                StatusMessage = "Iniciando módulo isolado...",
                ProgressPercent = 5,
                PhaseIndex = _activeJobPhaseIndex,
                PhaseCount = _activeJobPhaseCount,
                PhaseLabel = null,
                PhasePercent = 0
            };
            AppendLogLocked(GetModuleSource(stepId), LogLevel.Info, $"Executando subetapa: {currentSubStep.Title}");
        }

        SnapshotChanged?.Invoke(GetSnapshot());

        var progress = new SynchronousProgress(report =>
        {
            WorkflowSnapshot? snap = null;
            lock (_stateLock)
            {
                if (!_activeJobRunning)
                    return;

                if (report.Percent >= 0)
                {
                    _activeJobPercent = Math.Clamp(report.Percent, 0, 100);
                    _activeJobWaitingUserAction = report.WaitingUserAction;
                    _activeJobMessage = report.Message;
                    _activeJobPhaseIndex = report.PhaseIndex;
                    _activeJobPhaseCount = report.PhaseCount;
                    _activeJobPhaseLabel = report.PhaseLabel;
                    _activeJobPhasePercent = Math.Clamp(report.PhasePercent, 0, 100);

                    var existing = _subSteps[report.Step];
                    _subSteps[report.Step] = existing with
                    {
                        Status = report.WaitingUserAction ? SubStepStatus.WaitingUserAction : SubStepStatus.Running,
                        StatusMessage = report.Message,
                        ProgressPercent = _activeJobPercent,
                        PhaseIndex = _activeJobPhaseIndex,
                        PhaseCount = _activeJobPhaseCount,
                        PhaseLabel = _activeJobPhaseLabel,
                        PhasePercent = _activeJobPhasePercent
                    };
                }

                if (report.RecordLog)
                    AppendLogLocked(GetModuleSource(report.Step), report.Level, report.Message);

                snap = BuildSnapshotLocked();
            }

            if (snap is not null)
                SnapshotChanged?.Invoke(snap);
        });

        ModuleExecutionResult result;
        try
        {
            result = stepId switch
            {
                SubStepId.TeensyNor => await _teensyModule.FlashNorHexAsync(
                    settingsSnapshot.TeensyExePath,
                    settingsSnapshot.TeensyNorHexPath,
                    settingsSnapshot.ShowHiddenToolsForDebug,
                    progress,
                    linkedCts.Token),

                SubStepId.TeensySyscon => await _teensyModule.FlashSysconHexAsync(
                    settingsSnapshot.TeensyExePath,
                    settingsSnapshot.TeensySysconHexPath,
                    settingsSnapshot.ShowHiddenToolsForDebug,
                    progress,
                    linkedCts.Token),

                SubStepId.WeeToolsNor => await _weeToolsModule.FlashNorBinAsync(
                    settingsSnapshot.WeeToolsExePath,
                    settingsSnapshot.WeeToolsNorBinPath,
                    settingsSnapshot.ShowHiddenToolsForDebug,
                    progress,
                    linkedCts.Token),

                SubStepId.WeeToolsSyscon => await _weeToolsModule.FlashSysconBinAsync(
                    settingsSnapshot.WeeToolsExePath,
                    settingsSnapshot.WeeToolsSysconBinPath,
                    settingsSnapshot.ShowHiddenToolsForDebug,
                    progress,
                    linkedCts.Token),

                _ => new ModuleExecutionResult(false, "Subetapa desconhecida.", $"ID inválido: {stepId}")
            };
        }
        catch (OperationCanceledException)
        {
            result = new ModuleExecutionResult(false, "Operação cancelada pelo usuário.");
        }
        catch (Exception ex)
        {
            result = new ModuleExecutionResult(false, "Falha inesperada ao executar módulo.", ex.Message);
        }
        finally
        {
            linkedCts.Dispose();
            _executionLock.Release();
        }

        WorkflowSnapshot finalSnapshot;
        lock (_stateLock)
        {
            _activeCts = null;
            _activeJobRunning = false;
            _activeJobTitle = null;
            _activeJobPercent = 0;
            _activeJobWaitingUserAction = false;
            _activeJobMessage = null;
            _activeJobPhaseIndex = 0;
            _activeJobPhaseCount = 0;
            _activeJobPhaseLabel = null;
            _activeJobPhasePercent = 0;

            var finalStatus = result.Success
                ? SubStepStatus.Completed
                : result.RequiresSpecification
                    ? SubStepStatus.AwaitingSpec
                    : SubStepStatus.Error;

            var existing = _subSteps[stepId];
            var (phaseIndex, phaseCount, phaseLabel, phasePercent) = result.Success
                ? stepId switch
                {
                    SubStepId.WeeToolsSyscon => (2, 2, (string?)"Concluído", 100),
                    SubStepId.WeeToolsNor => (1, 1, (string?)"Concluído", 100),
                    _ => (0, 0, (string?)null, 0)
                }
                : (existing.PhaseIndex, existing.PhaseCount, existing.PhaseLabel, existing.PhasePercent);

            _subSteps[stepId] = existing with
            {
                Status = finalStatus,
                StatusMessage = string.IsNullOrWhiteSpace(result.ErrorDetail)
                    ? result.Summary
                    : $"{result.Summary} {result.ErrorDetail}",
                ProgressPercent = result.Success ? 100 : 0,
                PhaseIndex = phaseIndex,
                PhaseCount = phaseCount,
                PhaseLabel = phaseLabel,
                PhasePercent = phasePercent
            };

            var logLevel = result.Success
                ? LogLevel.Success
                : result.RequiresSpecification
                    ? LogLevel.Warning
                    : LogLevel.Error;

            AppendLogLocked(GetModuleSource(stepId), logLevel, $"{result.Summary}{(result.ErrorDetail is not null ? " — " + result.ErrorDetail : string.Empty)}");

            if (stepId is SubStepId.TeensyNor or SubStepId.TeensySyscon)
            {
                _teensyStandby = new TeensyStandbyState(
                    IsMonitoring: false,
                    ButtonPressed: false,
                    PausedAfterFlash: result.Success,
                    StatusText: result.Success
                        ? "Gravação concluída. Quando for gravar a próxima memória, ative o Teensy e aperte o botão físico novamente."
                        : "Pronto para aguardar o botão físico novamente.");
            }
            else if (result.Success && stepId == SubStepId.WeeToolsNor && _subSteps[SubStepId.WeeToolsSyscon].Status != SubStepStatus.Completed)
            {
                _teensyStandby = new TeensyStandbyState(
                    IsMonitoring: false,
                    ButtonPressed: false,
                    PausedAfterFlash: true,
                    StatusText: "Memória NOR gravada! Volte ao módulo Teensy, clique em 'Preparar nova gravação' e aperte novamente o botão físico para a etapa Syscon.");
            }
            else if (result.Success && stepId == SubStepId.WeeToolsSyscon && _subSteps[SubStepId.WeeToolsNor].Status != SubStepStatus.Completed)
            {
                _teensyStandby = new TeensyStandbyState(
                    IsMonitoring: false,
                    ButtonPressed: false,
                    PausedAfterFlash: true,
                    StatusText: "Memória Syscon gravada! Volte ao módulo Teensy, clique em 'Preparar nova gravação' e aperte novamente o botão físico para a etapa NOR.");
            }

            finalSnapshot = BuildSnapshotLocked();
        }

        SnapshotChanged?.Invoke(finalSnapshot);
        if (result.Success)
            RefreshHardware(notifyAlways: false);

        return result;
    }

    public async Task ShutdownModulesAsync()
    {
        CancelActiveOperation();
        await CancelStandbyLoopOnlyAsync().ConfigureAwait(false);
        await _teensyModule.CloseToolAsync();
        await _weeToolsModule.CloseToolAsync();
    }

    public void Dispose()
    {
        _standbyCts?.Cancel();
        _standbyCts?.Dispose();
        _activeCts?.Dispose();
        _executionLock.Dispose();
    }

    private void InitializeChecklistAndSubSteps()
    {
        _checklistChecks.Clear();
        foreach (var item in Stage1Definitions.Concat(Stage3Definitions))
            _checklistChecks[item.Id] = false;

        _subSteps.Clear();
        _subSteps[SubStepId.TeensyNor] = new SubStepStateInfo(
            SubStepId.TeensyNor,
            "teensy",
            "Memória NOR",
            "Prepara a placa Teensy para a gravação da memória NOR",
            _settings.TeensyNorHexPath,
            _teensyModule.IsAutomationImplemented ? SubStepStatus.Pending : SubStepStatus.AwaitingSpec,
            _teensyModule.IsAutomationImplemented
                ? "Aperte o botão físico na placa Teensy para liberar esta etapa."
                : "Aguardando especificação dos cliques/passos no Teensy.",
            0);

        _subSteps[SubStepId.TeensySyscon] = new SubStepStateInfo(
            SubStepId.TeensySyscon,
            "teensy",
            "Memória Syscon",
            "Prepara a placa Teensy para a gravação da memória Syscon",
            _settings.TeensySysconHexPath,
            _teensyModule.IsAutomationImplemented ? SubStepStatus.Pending : SubStepStatus.AwaitingSpec,
            _teensyModule.IsAutomationImplemented
                ? "Após finalizar a etapa NOR no WeeTools, aperte novamente o botão físico na placa Teensy."
                : "Aguardando especificação dos cliques/passos no Teensy.",
            0);

        _subSteps[SubStepId.WeeToolsNor] = new SubStepStateInfo(
            SubStepId.WeeToolsNor,
            "weetools",
            "Memória NOR",
            "Grava o backup da memória NOR no console",
            _settings.WeeToolsNorBinPath,
            _weeToolsModule.IsAutomationImplemented ? SubStepStatus.Pending : SubStepStatus.AwaitingSpec,
            _weeToolsModule.IsAutomationImplemented ? "Pronto para gravar a memória NOR." : "Aguardando especificação do menu/opções no WeeTools.",
            0);

        _subSteps[SubStepId.WeeToolsSyscon] = new SubStepStateInfo(
            SubStepId.WeeToolsSyscon,
            "weetools",
            "Memória Syscon",
            "Grava o backup da memória Syscon no console",
            _settings.WeeToolsSysconBinPath,
            _weeToolsModule.IsAutomationImplemented ? SubStepStatus.Pending : SubStepStatus.AwaitingSpec,
            _weeToolsModule.IsAutomationImplemented ? "Pronto para gravar a memória Syscon." : "Aguardando especificação do menu/opções no WeeTools.",
            0);
    }

    private void RefreshSubStepTargetsLocked()
    {
        _subSteps[SubStepId.TeensyNor] = _subSteps[SubStepId.TeensyNor] with { TargetFile = _settings.TeensyNorHexPath };
        _subSteps[SubStepId.TeensySyscon] = _subSteps[SubStepId.TeensySyscon] with { TargetFile = _settings.TeensySysconHexPath };
        _subSteps[SubStepId.WeeToolsNor] = _subSteps[SubStepId.WeeToolsNor] with { TargetFile = _settings.WeeToolsNorBinPath };
        _subSteps[SubStepId.WeeToolsSyscon] = _subSteps[SubStepId.WeeToolsSyscon] with { TargetFile = _settings.WeeToolsSysconBinPath };
    }

    private bool AreAllCheckedLocked(IEnumerable<ChecklistDefinition> defs) =>
        defs.All(d => _checklistChecks.TryGetValue(d.Id, out var isChecked) && isChecked);

    private WorkflowSnapshot BuildSnapshotLocked()
    {
        var stage1 = Stage1Definitions
            .Select(d => new ChecklistItemState(
                d.Id, d.Stage, d.Code, d.Title, d.Description,
                _checklistChecks.TryGetValue(d.Id, out var c) && c,
                d.IllustrationKey))
            .ToList();

        var stage3 = Stage3Definitions
            .Select(d => new ChecklistItemState(
                d.Id, d.Stage, d.Code, d.Title, d.Description,
                _checklistChecks.TryGetValue(d.Id, out var c) && c,
                d.IllustrationKey))
            .ToList();

        var orderedSubSteps = new[]
        {
            _subSteps[SubStepId.TeensyNor],
            _subSteps[SubStepId.TeensySyscon],
            _subSteps[SubStepId.WeeToolsNor],
            _subSteps[SubStepId.WeeToolsSyscon]
        };

        return new WorkflowSnapshot(
            CurrentStage: (int)_currentStage,
            ActiveJobRunning: _activeJobRunning,
            ActiveJobTitle: _activeJobTitle,
            ActiveJobPercent: _activeJobPercent,
            ActiveJobWaitingUserAction: _activeJobWaitingUserAction,
            ActiveJobMessage: _activeJobMessage,
            Settings: _settings.Clone(),
            Validation: _validation,
            Hardware: _hardware,
            TeensyStandby: _teensyStandby,
            Stage1Checklist: stage1,
            Stage3Checklist: stage3,
            SubSteps: orderedSubSteps,
            Logs: _logs.ToList(),
            TeensyModuleReady: _validation.AllTeensyValid,
            WeeToolsModuleReady: _validation.AllWeeToolsValid,
            TeensyModuleImplemented: _teensyModule.IsAutomationImplemented,
            WeeToolsModuleImplemented: _weeToolsModule.IsAutomationImplemented,
            ActiveJobPhaseIndex: _activeJobPhaseIndex,
            ActiveJobPhaseCount: _activeJobPhaseCount,
            ActiveJobPhaseLabel: _activeJobPhaseLabel,
            ActiveJobPhasePercent: _activeJobPhasePercent);
    }

    private void AppendLog(string source, LogLevel level, string message)
    {
        lock (_stateLock)
        {
            AppendLogLocked(source, level, message);
        }
    }

    private void AppendLogLocked(string source, LogLevel level, string message)
    {
        var entry = new LogEntry(DateTimeOffset.Now, source, level, message);
        _logs.Add(entry);
        if (_logs.Count > MaxLogsInMemory)
            _logs.RemoveAt(0);

        try
        {
            var logFile = Path.Combine(_settingsService.GetLogsDirectory(), $"session-{DateTime.Now:yyyyMMdd}.log");
            var line = $"[{entry.Timestamp:HH:mm:ss}] [{entry.Level}] [{entry.Source}] {entry.Message}{Environment.NewLine}";
            File.AppendAllText(logFile, line);
        }
        catch
        {
            // Keep UI flow uninterrupted if log disk write fails.
        }
    }

    private static string GetModuleSource(SubStepId id) => id switch
    {
        SubStepId.TeensyNor or SubStepId.TeensySyscon => "Teensy",
        SubStepId.WeeToolsNor or SubStepId.WeeToolsSyscon => "WeeTools",
        _ => "Core"
    };

    private static string GetStageLabel(RevertStage stage) => stage switch
    {
        RevertStage.PrepareHardware => "Conexões no PS4",
        RevertStage.ProgramConsole => "Programas no Computador",
        RevertStage.RestoreHardware => "Restaurar Conexões",
        RevertStage.ReadyForDowngrade => "Pronto para Downgrade",
        _ => stage.ToString()
    };

    private sealed class SynchronousProgress(Action<ModuleProgress> handler) : IProgress<ModuleProgress>
    {
        public void Report(ModuleProgress value) => handler(value);
    }

    private sealed record ChecklistDefinition(
        string Id,
        RevertStage Stage,
        string Code,
        string Title,
        string Description,
        string IllustrationKey);

    private static readonly ChecklistDefinition[] Stage1Definitions =
    [
        new("s1_power", RevertStage.PrepareHardware, "1a",
            "Retirar o console da tomada",
            "Desligue o PS4 completamente (não deixe em modo repouso) e desconecte o cabo de energia da tomada.",
            "etapa1-energia"),
        new("s1_usb", RevertStage.PrepareHardware, "1b",
            "Ligar cabo de comunicação Teensy ↔ PC",
            "Conecte o cabo USB na placa Teensy soldada ao console e a outra ponta em uma porta USB do computador.",
            "etapa1-usb-teensy"),
        new("s1_pins_down", RevertStage.PrepareHardware, "1c",
            "Abaixar os pinos laterais de reversão",
            "Abaixe os pinos conectados na lateral do PS4 para abrir a conexão física com as memórias NOR e Syscon.",
            "etapa1-pinos-baixo")
    ];

    private static readonly ChecklistDefinition[] Stage3Definitions =
    [
        new("s3_usb_remove", RevertStage.RestoreHardware, "3a",
            "Retirar o cabo de comunicação do PC",
            "Após encerrar os dois programas, desconecte o cabo USB entre o computador e a placa Teensy.",
            "etapa3-remover-usb"),
        new("s3_pins_up", RevertStage.RestoreHardware, "3b",
            "Levantar os pinos laterais do console",
            "Retorne os pinos do sistema de reversão na lateral do PS4 para a posição levantada (operação normal).",
            "etapa3-pinos-cima"),
        new("s3_power_back", RevertStage.RestoreHardware, "3c",
            "Reconectar o cabo de energia do PS4",
            "Conecte novamente o cabo de alimentação do console na tomada antes de ligar o PS4.",
            "etapa3-reconectar-energia")
    ];
}
