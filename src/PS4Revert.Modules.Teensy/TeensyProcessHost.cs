using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace PS4Revert.Modules.Teensy;

/// <summary>
/// Manages ps4-teensy-1.58.exe process lifetime and Win32 menu/window commands on its hidden UI.
/// </summary>
public sealed class TeensyProcessHost : ITeensyWindowController
{
    public const uint CmdOpenHex = 10003;
    public const uint CmdProgram = 10004;
    public const uint CmdReboot = 10005;
    public const uint CmdAutoMode = 10007;

    private const uint WmCommand = 0x0111;
    private const uint WmClose = 0x0010;
    private const uint WmGetText = 0x000D;
    private const uint WmGetTextLength = 0x000E;
    private const uint MfByCommand = 0x0000;
    private const uint MfGrayed = 0x0001;
    private const uint MfDisabled = 0x0002;
    private const int SwHide = 0;
    private const int SwShowNormal = 1;

    private readonly object _sync = new();
    private Process? _process;
    private IntPtr _teensyHwnd;
    private IntPtr _verboseHwnd;
    private IntPtr _verboseEditHwnd;
    private IntPtr _programmingDialogHwnd;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetMenu(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetMenuState(IntPtr hMenu, uint uIdItem, uint uFlags);

    [DllImport("user32.dll")]
    private static extern bool IsWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, StringBuilder lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _process is { HasExited: false };
            }
        }
    }

    public async Task EnsureStartedAsync(string exePath, bool showWindow, CancellationToken ct = default)
    {
        if (IsRunning && _teensyHwnd != IntPtr.Zero && IsWindow(_teensyHwnd))
        {
            ShowWindow(_teensyHwnd, showWindow ? SwShowNormal : SwHide);
            return;
        }

        await CloseStrayInstancesAsync(Path.GetFileNameWithoutExtension(exePath), ct).ConfigureAwait(false);

        Process proc;
        lock (_sync)
        {
            _teensyHwnd = IntPtr.Zero;
            _verboseHwnd = IntPtr.Zero;
            _verboseEditHwnd = IntPtr.Zero;
            _programmingDialogHwnd = IntPtr.Zero;

            var startInfo = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory,
                UseShellExecute = false,
                WindowStyle = showWindow ? ProcessWindowStyle.Normal : ProcessWindowStyle.Minimized
            };

            proc = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Não foi possível iniciar o processo ps4-teensy-1.58.exe.");
            _process = proc;
        }

        try
        {
            proc.WaitForInputIdle(5000);
        }
        catch
        {
            // Continue polling windows if WaitForInputIdle is unavailable.
        }

        for (var i = 0; i < 60; i++)
        {
            ct.ThrowIfCancellationRequested();
            DiscoverWindows((uint)proc.Id);
            if (_teensyHwnd != IntPtr.Zero && IsWindow(_teensyHwnd))
            {
                ShowWindow(_teensyHwnd, showWindow ? SwShowNormal : SwHide);
                if (_verboseHwnd != IntPtr.Zero && IsWindowVisible(_verboseHwnd))
                    ShowWindow(_verboseHwnd, SwHide);
                return;
            }

            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        throw new TimeoutException("A janela do ps4-teensy-1.58.exe não respondeu após a inicialização.");
    }

    public bool IsCommandEnabled(uint commandId)
    {
        if (_teensyHwnd == IntPtr.Zero || !IsWindow(_teensyHwnd))
            return false;

        var menu = GetMenu(_teensyHwnd);
        if (menu == IntPtr.Zero)
            return false;

        var state = GetMenuState(menu, commandId, MfByCommand);
        return state != uint.MaxValue && (state & (MfGrayed | MfDisabled)) == 0;
    }

    public bool IsProgrammingDialogVisible()
    {
        if (_programmingDialogHwnd == IntPtr.Zero || !IsWindow(_programmingDialogHwnd))
        {
            if (_process is { HasExited: false })
                DiscoverWindows((uint)_process.Id);
        }

        return _programmingDialogHwnd != IntPtr.Zero
            && IsWindow(_programmingDialogHwnd)
            && IsWindowVisible(_programmingDialogHwnd);
    }

    public string ReadVerboseLog()
    {
        if (_verboseEditHwnd == IntPtr.Zero || !IsWindow(_verboseEditHwnd))
        {
            if (_process is { HasExited: false })
                DiscoverWindows((uint)_process.Id);
        }

        if (_verboseEditHwnd == IntPtr.Zero || !IsWindow(_verboseEditHwnd))
            return string.Empty;

        var len = SendMessage(_verboseEditHwnd, WmGetTextLength, IntPtr.Zero, IntPtr.Zero).ToInt32();
        if (len <= 0)
            return string.Empty;

        var clamped = Math.Min(len, 131072);
        var sb = new StringBuilder(clamped + 2);
        _ = SendMessage(_verboseEditHwnd, WmGetText, new IntPtr(clamped + 1), sb);
        return sb.ToString();
    }

    public bool TriggerProgram() =>
        _teensyHwnd != IntPtr.Zero
        && IsWindow(_teensyHwnd)
        && PostMessage(_teensyHwnd, WmCommand, new IntPtr(CmdProgram), IntPtr.Zero);

    public bool TriggerReboot() =>
        _teensyHwnd != IntPtr.Zero
        && IsWindow(_teensyHwnd)
        && PostMessage(_teensyHwnd, WmCommand, new IntPtr(CmdReboot), IntPtr.Zero);

    public async Task CloseAsync(CancellationToken ct = default)
    {
        Process? proc;
        IntPtr hwnd;
        lock (_sync)
        {
            proc = _process;
            hwnd = _teensyHwnd;
            _process = null;
            _teensyHwnd = IntPtr.Zero;
            _verboseHwnd = IntPtr.Zero;
            _verboseEditHwnd = IntPtr.Zero;
            _programmingDialogHwnd = IntPtr.Zero;
        }

        if (proc is null)
            return;

        try
        {
            if (!proc.HasExited)
            {
                if (hwnd != IntPtr.Zero && IsWindow(hwnd))
                    _ = PostMessage(hwnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                else
                    _ = proc.CloseMainWindow();

                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
                try
                {
                    await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    if (!proc.HasExited)
                        proc.Kill(entireProcessTree: true);
                }
            }
        }
        catch
        {
            // Ignore if process exited concurrently.
        }
        finally
        {
            proc.Dispose();
        }
    }

    public void Dispose()
    {
        lock (_sync)
        {
            if (_process is { HasExited: false })
            {
                try { _process.Kill(entireProcessTree: true); } catch { }
            }
            _process?.Dispose();
            _process = null;
            _teensyHwnd = IntPtr.Zero;
            _verboseHwnd = IntPtr.Zero;
            _verboseEditHwnd = IntPtr.Zero;
            _programmingDialogHwnd = IntPtr.Zero;
        }
    }

    private void DiscoverWindows(uint processId)
    {
        EnumWindows((hWnd, lParam) =>
        {
            _ = GetWindowThreadProcessId(hWnd, out var pid);
            if (pid != processId)
                return true;

            var title = ReadTitle(hWnd);
            var cls = ReadClassName(hWnd);

            if (string.Equals(title, "Teensy", StringComparison.Ordinal) && GetMenu(hWnd) != IntPtr.Zero)
            {
                _teensyHwnd = hWnd;
            }
            else if (string.Equals(title, "Verbose Information", StringComparison.Ordinal))
            {
                _verboseHwnd = hWnd;
                EnumChildWindows(hWnd, (child, childParam) =>
                {
                    if (string.Equals(ReadClassName(child), "Edit", StringComparison.OrdinalIgnoreCase))
                    {
                        _verboseEditHwnd = child;
                        return false;
                    }
                    return true;
                }, IntPtr.Zero);
            }
            else if (string.Equals(title, "Programming", StringComparison.Ordinal)
                && string.Equals(cls, "#32770", StringComparison.Ordinal))
            {
                _programmingDialogHwnd = hWnd;
            }

            return true;
        }, IntPtr.Zero);
    }

    private static async Task CloseStrayInstancesAsync(string processName, CancellationToken ct)
    {
        var existing = Process.GetProcessesByName(processName);
        foreach (var proc in existing)
        {
            using (proc)
            {
                try
                {
                    if (proc.HasExited)
                        continue;

                    EnumWindows((hWnd, lParam) =>
                    {
                        _ = GetWindowThreadProcessId(hWnd, out var pid);
                        if (pid == (uint)proc.Id && string.Equals(ReadTitle(hWnd), "Teensy", StringComparison.Ordinal))
                            _ = PostMessage(hWnd, WmClose, IntPtr.Zero, IntPtr.Zero);
                        return true;
                    }, IntPtr.Zero);

                    using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    waitCts.CancelAfter(TimeSpan.FromSeconds(2));
                    try
                    {
                        await proc.WaitForExitAsync(waitCts.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                    {
                        if (!proc.HasExited)
                            proc.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                    // Ignore access issues for stray processes.
                }
            }
        }
    }

    private static string ReadTitle(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        _ = GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string ReadClassName(IntPtr hWnd)
    {
        var sb = new StringBuilder(128);
        _ = GetClassName(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }
}
