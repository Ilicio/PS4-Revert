namespace PS4Revert.Modules.WeeTools;

/// <summary>
/// Target memory bank supported by the isolated WeeTools flashing module.
/// </summary>
public enum WeeToolsFlashTarget
{
    Nor,
    Syscon
}

/// <summary>
/// Represents a serial COM port option displayed by ps4-wee-tools-pro-1.0.5.exe.
/// </summary>
public sealed record WeeToolsPortOption(int Index, string PortName, string Description);

/// <summary>
/// Represents an entry inside WeeTools' interactive console file browser.
/// </summary>
public sealed record WeeToolsFileEntry(int Index, string Name, bool IsDirectory);

/// <summary>
/// Represents a single block progress update parsed from WeeTools stdout.
/// </summary>
public sealed record WeeToolsBlockProgress(int Block, int CurrentKb, int TotalKb, int Percent, string ElapsedText);

/// <summary>
/// Abstracts an interactive ps4-wee-tools-pro-1.0.5.exe console session for automation and testing.
/// </summary>
public interface IWeeToolsSession : IAsyncDisposable
{
    bool HasExited { get; }
    int? ExitCode { get; }
    event Action<string>? OutputReceived;
    string GetTranscriptSnapshot();
    string GetCurrentScreenSnapshot();
    Task SendLineAsync(string line, CancellationToken ct = default);
    Task<bool> WaitForOutputAsync(Func<string, bool> predicate, TimeSpan timeout, CancellationToken ct = default);
    Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken ct = default);
    Task CloseAsync(CancellationToken ct = default);
}

/// <summary>
/// Creates interactive console sessions for ps4-wee-tools-pro-1.0.5.exe.
/// </summary>
public interface IWeeToolsSessionFactory
{
    IWeeToolsSession Start(string exePath, string workingDirectory, bool showWindow);
}
