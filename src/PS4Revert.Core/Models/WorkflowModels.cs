using System.Text.Json.Serialization;

namespace PS4Revert.Core.Models;

/// <summary>
/// High-level sequential stages of the PS4 firmware revert workflow.
/// </summary>
public enum RevertStage
{
    PrepareHardware = 1,
    ProgramConsole = 2,
    RestoreHardware = 3,
    ReadyForDowngrade = 4
}

/// <summary>
/// Isolated flashing operations executed during Stage 2.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SubStepId
{
    TeensyNor,
    TeensySyscon,
    WeeToolsNor,
    WeeToolsSyscon
}

/// <summary>
/// Execution state of an individual flashing sub-step.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum SubStepStatus
{
    Pending,
    Running,
    WaitingUserAction,
    Completed,
    Error,
    AwaitingSpec
}

/// <summary>
/// Severity level for diagnostic and operational log entries.
/// </summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum LogLevel
{
    Info,
    Success,
    Warning,
    Error,
    Debug
}

/// <summary>
/// Represents a structured log entry recorded by the orchestrator or a module.
/// </summary>
public sealed record LogEntry(
    DateTimeOffset Timestamp,
    string Source,
    LogLevel Level,
    string Message);

/// <summary>
/// Progress report emitted by an isolated flashing module during execution.
/// </summary>
public sealed record ModuleProgress(
    SubStepId Step,
    int Percent,
    string Message,
    LogLevel Level = LogLevel.Info,
    bool WaitingUserAction = false,
    int PhaseIndex = 0,
    int PhaseCount = 0,
    string? PhaseLabel = null,
    int PhasePercent = 0,
    bool RecordLog = true);

/// <summary>
/// Final result returned by a module operation.
/// </summary>
public sealed record ModuleExecutionResult(
    bool Success,
    string Summary,
    string? ErrorDetail = null,
    bool RequiresSpecification = false);

/// <summary>
/// Interactive safety checklist item for physical preparation and restoration stages.
/// </summary>
public sealed record ChecklistItemState(
    string Id,
    RevertStage Stage,
    string Code,
    string Title,
    string Description,
    bool IsChecked,
    string IllustrationKey);

/// <summary>
/// Runtime status of a Stage 2 flashing sub-step.
/// </summary>
public sealed record SubStepStateInfo(
    SubStepId Id,
    string ModuleId,
    string Title,
    string Subtitle,
    string TargetFile,
    SubStepStatus Status,
    string StatusMessage,
    int ProgressPercent,
    int PhaseIndex = 0,
    int PhaseCount = 0,
    string? PhaseLabel = null,
    int PhasePercent = 0);

/// <summary>
/// Live USB and COM port detection state for the Teensy programmer board.
/// </summary>
public sealed record UsbHardwareStatus(
    bool TeensyDetected,
    string Mode,
    string? ComPort,
    IReadOnlyList<string> DetectedPorts,
    DateTimeOffset CheckedAt);

/// <summary>
/// Result of attempting to advance or change the active workflow stage.
/// </summary>
public sealed record StageTransitionResult(
    bool Allowed,
    RevertStage CurrentStage,
    string? Message = null);

/// <summary>
/// Live standby status indicating whether ps4-teensy-1.58.exe detected the physical button press.
/// </summary>
public sealed record TeensyStandbyState(
    bool IsMonitoring,
    bool ButtonPressed,
    bool PausedAfterFlash,
    string StatusText,
    string? Error = null);

/// <summary>
/// Complete immutable UI state snapshot pushed from Core to the desktop frontend.
/// </summary>
public sealed record WorkflowSnapshot(
    int CurrentStage,
    bool ActiveJobRunning,
    string? ActiveJobTitle,
    int ActiveJobPercent,
    bool ActiveJobWaitingUserAction,
    string? ActiveJobMessage,
    AppSettings Settings,
    AssetValidationReport Validation,
    UsbHardwareStatus Hardware,
    TeensyStandbyState TeensyStandby,
    IReadOnlyList<ChecklistItemState> Stage1Checklist,
    IReadOnlyList<ChecklistItemState> Stage3Checklist,
    IReadOnlyList<SubStepStateInfo> SubSteps,
    IReadOnlyList<LogEntry> Logs,
    bool TeensyModuleReady,
    bool WeeToolsModuleReady,
    bool TeensyModuleImplemented,
    bool WeeToolsModuleImplemented,
    int ActiveJobPhaseIndex = 0,
    int ActiveJobPhaseCount = 0,
    string? ActiveJobPhaseLabel = null,
    int ActiveJobPhasePercent = 0);
