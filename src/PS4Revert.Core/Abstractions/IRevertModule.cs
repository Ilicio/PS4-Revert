using PS4Revert.Core.Models;

namespace PS4Revert.Core.Abstractions;

/// <summary>
/// Base contract for an isolated external tool automation module.
/// </summary>
public interface IRevertModule
{
    string ModuleId { get; }
    string DisplayName { get; }
    string ProgramFileName { get; }
    bool IsAutomationImplemented { get; }

    /// <summary>
    /// Safely closes any background process managed by this module.
    /// </summary>
    Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default);
}

/// <summary>
/// Isolated module responsible for hidden automation of ps4-teensy-1.58.exe (.hex flashing).
/// </summary>
public interface ITeensyModule : IRevertModule
{
    Task<TeensyStandbyState> ProbeStandbyAsync(
        string exePath,
        bool showWindow,
        CancellationToken ct = default);

    Task<ModuleExecutionResult> FlashNorHexAsync(
        string exePath,
        string hexPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default);

    Task<ModuleExecutionResult> FlashSysconHexAsync(
        string exePath,
        string hexPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default);
}

/// <summary>
/// Isolated module responsible for hidden automation of ps4-wee-tools-pro-1.0.5.exe (.bin flashing).
/// </summary>
public interface IWeeToolsModule : IRevertModule
{
    Task<ModuleExecutionResult> FlashNorBinAsync(
        string exePath,
        string binPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default);

    Task<ModuleExecutionResult> FlashSysconBinAsync(
        string exePath,
        string binPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default);
}

/// <summary>
/// Probes Windows USB devices and serial ports to detect Teensy hardware state.
/// </summary>
public interface IDeviceMonitor
{
    UsbHardwareStatus Scan();
}
