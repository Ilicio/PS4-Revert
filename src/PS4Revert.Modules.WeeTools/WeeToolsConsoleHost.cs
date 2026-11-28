using System.Diagnostics;
using System.Text;

namespace PS4Revert.Modules.WeeTools;

/// <summary>
/// Manages hidden console execution and asynchronous UTF-8 I/O streaming for ps4-wee-tools-pro-1.0.5.exe.
/// </summary>
public sealed class WeeToolsConsoleHost : IWeeToolsSessionFactory, IDisposable
{
    private readonly object _sync = new();
    private IWeeToolsSession? _activeSession;

    /// <summary>
    /// Gets whether a tracked WeeTools console session is currently alive.
    /// </summary>
    public bool IsRunning
    {
        get
        {
            lock (_sync)
            {
                return _activeSession is { HasExited: false };
            }
        }
    }

    /// <summary>
    /// Starts an isolated ps4-wee-tools-pro-1.0.5.exe session configured for unbuffered UTF-8 streaming.
    /// </summary>
    public IWeeToolsSession Start(string exePath, string workingDirectory, bool showWindow)
    {
        IWeeToolsSession? previous;
        WeeToolsConsoleSession next;

        lock (_sync)
        {
            previous = _activeSession;
            next = new WeeToolsConsoleSession(exePath, workingDirectory, showWindow);
            next.Disposed += OnSessionDisposed;
            _activeSession = next;
        }

        if (previous is not null)
        {
            try
            {
                previous.CloseAsync(CancellationToken.None).GetAwaiter().GetResult();
                previous.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
                // Ignore cleanup error on superseded session.
            }
        }

        return next;
    }

    /// <summary>
    /// Terminates any active WeeTools process tree safely.
    /// </summary>
    public async Task CloseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        IWeeToolsSession? session;
        lock (_sync)
        {
            session = _activeSession;
            _activeSession = null;
        }

        if (session is null)
            return;

        try
        {
            await session.CloseAsync(ct).ConfigureAwait(false);
        }
        finally
        {
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnSessionDisposed(IWeeToolsSession session)
    {
        lock (_sync)
        {
            if (ReferenceEquals(_activeSession, session))
                _activeSession = null;
        }
    }

    public void Dispose()
    {
        IWeeToolsSession? session;
        lock (_sync)
        {
            session = _activeSession;
            _activeSession = null;
        }

        if (session is null)
            return;

        try
        {
            session.CloseAsync(CancellationToken.None).GetAwaiter().GetResult();
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        catch
        {
            // Ignore errors during shutdown disposal.
        }
    }
}

/// <summary>
/// Live Process-backed implementation of <see cref="IWeeToolsSession"/> reading unbuffered char chunks
/// so prompts and carriage-return progress lines arrive immediately without waiting for newlines.
/// </summary>
internal sealed class WeeToolsConsoleSession : IWeeToolsSession
{
    private readonly Process _process;
    private readonly object _bufferLock = new();
    private readonly StringBuilder _transcript = new();
    private readonly SemaphoreSlim _outputSignal = new(0, int.MaxValue);
    private readonly CancellationTokenSource _readerCts = new();
    private readonly Task _stdoutPump;
    private readonly Task _stderrPump;
    private readonly TaskCompletionSource _exitTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    public event Action<IWeeToolsSession>? Disposed;

    public WeeToolsConsoleSession(string exePath, string workingDirectory, bool showWindow)
    {

        var startInfo = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
                ? (Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory)
                : workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = !showWindow,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        startInfo.Environment["PYTHONUNBUFFERED"] = "1";
        startInfo.Environment["PYTHONIOENCODING"] = "utf-8";

        _process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        _process.Exited += (_, _) =>
        {
            _exitTcs.TrySetResult();
            PulseWaiters();
        };

        if (!_process.Start())
            throw new InvalidOperationException("Não foi possível iniciar ps4-wee-tools-pro-1.0.5.exe.");

        if (_process.HasExited)
            _exitTcs.TrySetResult();

        _stdoutPump = Task.Run(() => PumpReaderAsync(_process.StandardOutput, _readerCts.Token));
        _stderrPump = Task.Run(() => PumpReaderAsync(_process.StandardError, _readerCts.Token));
    }

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch
            {
                return true;
            }
        }
    }

    public int? ExitCode
    {
        get
        {
            try
            {
                return _process.HasExited ? _process.ExitCode : null;
            }
            catch
            {
                return null;
            }
        }
    }

    public event Action<string>? OutputReceived;

    public string GetTranscriptSnapshot()
    {
        lock (_bufferLock)
        {
            return _transcript.ToString();
        }
    }

    public string GetCurrentScreenSnapshot()
    {
        lock (_bufferLock)
        {
            return WeeToolsOutputParser.GetLatestScreen(_transcript.ToString());
        }
    }

    public async Task SendLineAsync(string line, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        if (HasExited)
            throw new InvalidOperationException("O processo do WeeTools foi encerrado inesperadamente antes de receber o comando.");

        await _process.StandardInput.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync(ct).ConfigureAwait(false);
    }

    public async Task<bool> WaitForOutputAsync(Func<string, bool> predicate, TimeSpan timeout, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            ct.ThrowIfCancellationRequested();

            var snapshot = GetTranscriptSnapshot();
            if (predicate(snapshot))
                return true;

            if (HasExited)
            {
                // Give stdout/stderr pumps a brief moment to flush remaining characters after process exit.
                await Task.WhenAny(Task.WhenAll(_stdoutPump, _stderrPump), Task.Delay(120, CancellationToken.None)).ConfigureAwait(false);
                snapshot = GetTranscriptSnapshot();
                return predicate(snapshot);
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
                return false;

            var waitSlice = remaining < TimeSpan.FromMilliseconds(250) ? remaining : TimeSpan.FromMilliseconds(250);
            try
            {
                await _outputSignal.WaitAsync(waitSlice, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
        }
    }

    public async Task<bool> WaitForExitAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        if (HasExited)
            return true;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(timeout);

        try
        {
            await _exitTcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return HasExited;
        }
    }

    public async Task CloseAsync(CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        try
        {
            if (!HasExited)
            {
                try
                {
                    _process.StandardInput.Close();
                }
                catch
                {
                    // Ignore closed stdin pipe.
                }

                await WaitForExitAsync(TimeSpan.FromMilliseconds(350), CancellationToken.None).ConfigureAwait(false);
            }

            if (!HasExited)
                _process.Kill(entireProcessTree: true);
        }
        catch
        {
            // Ignore race if process already exited.
        }
        finally
        {
            _readerCts.Cancel();
            PulseWaiters();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        await CloseAsync(CancellationToken.None).ConfigureAwait(false);

        try
        {
            await Task.WhenAny(Task.WhenAll(_stdoutPump, _stderrPump), Task.Delay(300)).ConfigureAwait(false);
        }
        catch
        {
            // Ignore reader pump cancellation on dispose.
        }

        _readerCts.Dispose();
        _outputSignal.Dispose();
        _process.Dispose();
        Disposed?.Invoke(this);
    }

    private async Task PumpReaderAsync(StreamReader reader, CancellationToken ct)
    {
        var buffer = new char[2048];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var read = await reader.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false);
                if (read <= 0)
                    break;

                var chunk = new string(buffer, 0, read);
                lock (_bufferLock)
                {
                    _transcript.Append(chunk);
                }

                try
                {
                    OutputReceived?.Invoke(chunk);
                }
                catch
                {
                    // Never allow observer exceptions to break stream pumping.
                }

                PulseWaiters();
            }
        }
        catch (OperationCanceledException)
        {
            // Expected during close/dispose.
        }
        catch
        {
            // Stream closed.
        }
        finally
        {
            PulseWaiters();
        }
    }

    private void PulseWaiters()
    {
        try
        {
            if (_outputSignal.CurrentCount == 0)
                _outputSignal.Release();
        }
        catch
        {
            // Ignore disposed semaphore during teardown.
        }
    }
}
