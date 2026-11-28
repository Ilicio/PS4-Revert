namespace PS4Revert.Modules.Teensy;

/// <summary>
/// Parsed status snapshot returned by Teensy Loader's local command server on port 3149.
/// </summary>
public sealed record TeensyStatus(
    string Dir,
    string File,
    bool Readable,
    bool AutoMode,
    bool Online,
    int OnlineCount,
    int OfflineCount,
    int State,
    int CodeSize);

/// <summary>
/// Client abstraction for Teensy Loader's local TCP command protocol (127.0.0.1:3149).
/// </summary>
public interface ITeensyRemoteClient
{
    Task<TeensyStatus> GetStatusAsync(CancellationToken ct = default);
    Task SetAutoModeAsync(bool enabled, CancellationToken ct = default);
    Task LoadHexFileAsync(string hexPath, CancellationToken ct = default);
}

/// <summary>
/// Win32 window/menu host abstraction for controlling ps4-teensy-1.58.exe cleanly in the background.
/// </summary>
public interface ITeensyWindowController : IDisposable
{
    bool IsRunning { get; }
    Task EnsureStartedAsync(string exePath, bool showWindow, CancellationToken ct = default);
    bool IsCommandEnabled(uint commandId);
    bool IsProgrammingDialogVisible();
    string ReadVerboseLog();
    bool TriggerProgram();
    bool TriggerReboot();
    Task CloseAsync(CancellationToken ct = default);
}
