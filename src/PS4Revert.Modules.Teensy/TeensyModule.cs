using PS4Revert.Core.Abstractions;
using PS4Revert.Core.Models;

namespace PS4Revert.Modules.Teensy;

/// <summary>
/// Isolated automation module for ps4-teensy-1.58.exe (.hex flashing for NOR and Syscon).
/// </summary>
public sealed class TeensyModule : ITeensyModule, IDisposable
{
    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan PhysicalButtonTimeout = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan ProgramTimeout = TimeSpan.FromSeconds(45);
    private static readonly TimeSpan RebootTimeout = TimeSpan.FromSeconds(20);

    private readonly ITeensyWindowController _host;
    private readonly ITeensyRemoteClient _remote;
    private readonly TimeSpan _pollInterval;

    public TeensyModule()
        : this(new TeensyProcessHost(), new TeensyRemoteClient(), DefaultPollInterval)
    {
    }

    public TeensyModule(
        ITeensyWindowController host,
        ITeensyRemoteClient remoteClient,
        TimeSpan? pollInterval = null)
    {
        _host = host;
        _remote = remoteClient;
        _pollInterval = pollInterval ?? DefaultPollInterval;
    }

    public string ModuleId => "teensy";
    public string DisplayName => "Teensy Loader (ps4-teensy-1.58.exe)";
    public string ProgramFileName => "ps4-teensy-1.58.exe";
    public bool IsAutomationImplemented => true;

    public async Task<TeensyStandbyState> ProbeStandbyAsync(
        string exePath,
        bool showWindow,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return new TeensyStandbyState(
                IsMonitoring: false,
                ButtonPressed: false,
                PausedAfterFlash: false,
                StatusText: "Executável do Teensy não encontrado.",
                Error: "Verifique o caminho de ps4-teensy-1.58.exe nas Configurações.");
        }

        var wasRunning = _host.IsRunning;
        await _host.EnsureStartedAsync(exePath, showWindow, ct).ConfigureAwait(false);
        var status = await WaitForRemoteServerAsync(ct).ConfigureAwait(false);

        if (!wasRunning || status.AutoMode)
        {
            await _remote.SetAutoModeAsync(false, ct).ConfigureAwait(false);
            status = await _remote.GetStatusAsync(ct).ConfigureAwait(false);
        }

        var ready = IsBoardReadyForProgramming(status);
        return ready
            ? new TeensyStandbyState(
                IsMonitoring: true,
                ButtonPressed: true,
                PausedAfterFlash: false,
                StatusText: "Botão físico acionado! A placa Teensy está pronta para gravação.")
            : new TeensyStandbyState(
                IsMonitoring: true,
                ButtonPressed: false,
                PausedAfterFlash: false,
                StatusText: "Aguardando você apertar o botão físico na placa Teensy acoplada ao PS4.");
    }

    public Task<ModuleExecutionResult> FlashNorHexAsync(
        string exePath,
        string hexPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default) =>
        ExecuteFlashAsync(
            SubStepId.TeensyNor,
            "NOR",
            "Agora prossiga para a gravação no módulo WeeTools.",
            exePath,
            hexPath,
            showWindow,
            progress,
            ct);

    public Task<ModuleExecutionResult> FlashSysconHexAsync(
        string exePath,
        string hexPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default) =>
        ExecuteFlashAsync(
            SubStepId.TeensySyscon,
            "Syscon",
            "Agora prossiga para a gravação no módulo WeeTools.",
            exePath,
            hexPath,
            showWindow,
            progress,
            ct);

    public async Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default)
    {
        await _host.CloseAsync(ct).ConfigureAwait(false);
        return new ModuleExecutionResult(true, "Processo do módulo Teensy encerrado com segurança.");
    }

    public void Dispose() => _host.Dispose();

    private async Task<ModuleExecutionResult> ExecuteFlashAsync(
        SubStepId step,
        string memoryLabel,
        string nextStepHint,
        string exePath,
        string hexPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct)
    {
        var validationError = ValidateFiles(step, memoryLabel, exePath, hexPath, progress, ct);
        if (validationError is not null)
            return validationError;

        var hexFileName = Path.GetFileName(hexPath);
        var verboseOffset = 0;

        try
        {
            progress.Report(new ModuleProgress(step, 15, "Preparando comunicação com a placa Teensy..."));
            await _host.EnsureStartedAsync(exePath, showWindow, ct).ConfigureAwait(false);

            var status = await WaitForRemoteServerAsync(ct).ConfigureAwait(false);

            await _remote.SetAutoModeAsync(false, ct).ConfigureAwait(false);
            await _remote.LoadHexFileAsync(hexPath, ct).ConfigureAwait(false);

            status = await _remote.GetStatusAsync(ct).ConfigureAwait(false);
            if (!status.Readable || !string.Equals(status.File, hexFileName, StringComparison.OrdinalIgnoreCase))
            {
                return new ModuleExecutionResult(
                    Success: false,
                    Summary: $"Não foi possível carregar o arquivo da memória {memoryLabel}.",
                    ErrorDetail: $"Arquivo reportado: '{status.File}', readable={status.Readable}.");
            }

            verboseOffset = ForwardVerboseLines(step, verboseOffset, progress);

            status = await WaitForPhysicalButtonAsync(
                step,
                status,
                progress,
                o => verboseOffset = o,
                verboseOffset,
                ct).ConfigureAwait(false);

            progress.Report(new ModuleProgress(
                step,
                40,
                "Botão físico acionado! Placa Teensy pronta.",
                LogLevel.Success,
                WaitingUserAction: false));

            await _remote.SetAutoModeAsync(false, ct).ConfigureAwait(false);
            await _remote.LoadHexFileAsync(hexPath, ct).ConfigureAwait(false);

            status = await _remote.GetStatusAsync(ct).ConfigureAwait(false);
            if (!status.Readable || !IsBoardReadyForProgramming(status))
            {
                return new ModuleExecutionResult(
                    Success: false,
                    Summary: "A placa Teensy não permaneceu em modo de programação.",
                    ErrorDetail: $"online={status.Online}, readable={status.Readable}, file='{status.File}'.");
            }

            var verboseStartProgram = _host.ReadVerboseLog().Length;
            verboseOffset = verboseStartProgram;

            progress.Report(new ModuleProgress(step, 55, $"Gravando memória {memoryLabel} na placa Teensy..."));
            if (!_host.TriggerProgram())
            {
                return new ModuleExecutionResult(
                    Success: false,
                    Summary: "Falha ao iniciar a gravação na placa Teensy.",
                    ErrorDetail: "A janela oculta do Teensy não aceitou o comando Program.");
            }

            var programResult = await WaitForProgramCompletionAsync(
                step,
                verboseStartProgram,
                progress,
                o => verboseOffset = o,
                verboseOffset,
                ct).ConfigureAwait(false);

            if (programResult is not null)
                return programResult;

            progress.Report(new ModuleProgress(step, 75, "Gravação concluída. Reiniciando a placa Teensy...", LogLevel.Success));

            status = await _remote.GetStatusAsync(ct).ConfigureAwait(false);
            var offlineBefore = status.OfflineCount;
            var verboseStartReboot = _host.ReadVerboseLog().Length;
            verboseOffset = verboseStartReboot;

            progress.Report(new ModuleProgress(step, 85, "Aguardando reinicialização da placa Teensy..."));
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(150, (int)_pollInterval.TotalMilliseconds)), ct).ConfigureAwait(false);

            if (!_host.TriggerReboot())
            {
                return new ModuleExecutionResult(
                    Success: false,
                    Summary: "Falha ao reiniciar a placa Teensy.",
                    ErrorDetail: "A janela oculta do Teensy não aceitou o comando Reboot.");
            }

            await WaitForRebootCompletionAsync(
                step,
                offlineBefore,
                verboseStartReboot,
                progress,
                o => verboseOffset = o,
                verboseOffset,
                ct).ConfigureAwait(false);

            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(500, Math.Max(50, (int)_pollInterval.TotalMilliseconds * 2))), ct).ConfigureAwait(false);

            var doneSummary = $"Memória {memoryLabel} preparada com sucesso! {nextStepHint}";
            progress.Report(new ModuleProgress(step, 100, doneSummary, LogLevel.Success));

            return new ModuleExecutionResult(true, doneSummary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ModuleExecutionResult(
                Success: false,
                Summary: $"Erro ao executar etapa Teensy ({memoryLabel}).",
                ErrorDetail: ex.Message);
        }
        finally
        {
            await _host.CloseAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    private bool IsBoardReadyForProgramming(TeensyStatus status) =>
        status.Online
        && _host.IsCommandEnabled(TeensyProcessHost.CmdProgram)
        && _host.IsCommandEnabled(TeensyProcessHost.CmdReboot);

    private static ModuleExecutionResult? ValidateFiles(
        SubStepId step,
        string memoryLabel,
        string exePath,
        string hexPath,
        IProgress<ModuleProgress> progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress.Report(new ModuleProgress(step, 5, $"Validando arquivos da memória {memoryLabel}..."));

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return new ModuleExecutionResult(
                Success: false,
                Summary: "Executável do Teensy não encontrado.",
                ErrorDetail: $"Verifique o caminho de ps4-teensy-1.58.exe nas configurações ({exePath}).");
        }

        if (string.IsNullOrWhiteSpace(hexPath) || !File.Exists(hexPath))
        {
            return new ModuleExecutionResult(
                Success: false,
                Summary: $"Arquivo da memória {memoryLabel} não encontrado.",
                ErrorDetail: $"Verifique o caminho configurado ({hexPath}).");
        }

        if (ReadFirstNonWhitespaceChar(hexPath) != ':')
        {
            return new ModuleExecutionResult(
                Success: false,
                Summary: $"Arquivo da memória {memoryLabel} inválido.",
                ErrorDetail: $"O arquivo {Path.GetFileName(hexPath)} não inicia com cabeçalho Intel HEX (':').");
        }

        return null;
    }

    private async Task<TeensyStatus> WaitForRemoteServerAsync(CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(6);
        Exception? lastEx = null;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return await _remote.GetStatusAsync(ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastEx = ex;
                await Task.Delay(150, ct).ConfigureAwait(false);
            }
        }

        throw new TimeoutException($"Comunicação local com o Teensy não respondeu: {lastEx?.Message}");
    }

    private async Task<TeensyStatus> WaitForPhysicalButtonAsync(
        SubStepId step,
        TeensyStatus initialStatus,
        IProgress<ModuleProgress> progress,
        Action<int> setVerboseOffset,
        int verboseOffset,
        CancellationToken ct)
    {
        var status = initialStatus;
        if (IsBoardReadyForProgramming(status))
            return status;

        progress.Report(new ModuleProgress(
            step,
            25,
            "Aperte o botão físico na placa Teensy acoplada ao PS4 para liberar a gravação.",
            LogLevel.Warning,
            WaitingUserAction: true));

        var deadline = DateTime.UtcNow + PhysicalButtonTimeout;
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(_pollInterval, ct).ConfigureAwait(false);

            verboseOffset = ForwardVerboseLines(step, verboseOffset, progress);
            setVerboseOffset(verboseOffset);

            status = await _remote.GetStatusAsync(ct).ConfigureAwait(false);
            if (IsBoardReadyForProgramming(status))
                return status;
        }

        throw new TimeoutException("Tempo esgotado aguardando o aperto do botão físico na placa Teensy.");
    }

    private async Task<ModuleExecutionResult?> WaitForProgramCompletionAsync(
        SubStepId step,
        int verboseStartOffset,
        IProgress<ModuleProgress> progress,
        Action<int> setVerboseOffset,
        int verboseOffset,
        CancellationToken ct)
    {
        var startedAt = DateTime.UtcNow;
        var deadline = startedAt + ProgramTimeout;
        var sawDialog = false;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(_pollInterval, ct).ConfigureAwait(false);

            verboseOffset = ForwardVerboseLines(step, verboseOffset, progress);
            setVerboseOffset(verboseOffset);

            var fullVerbose = _host.ReadVerboseLog();
            var slice = fullVerbose.Length >= verboseStartOffset
                ? fullVerbose[verboseStartOffset..]
                : fullVerbose;

            if (ContainsFatalError(slice, out var errorLine))
            {
                return new ModuleExecutionResult(
                    Success: false,
                    Summary: "Erro durante a gravação na placa Teensy.",
                    ErrorDetail: errorLine);
            }

            var dialogVisible = _host.IsProgrammingDialogVisible();
            if (dialogVisible)
                sawDialog = true;

            if ((slice.Contains("end operation", StringComparison.OrdinalIgnoreCase)
                    || slice.Contains("IMG_DOWNLOAD_OK", StringComparison.OrdinalIgnoreCase))
                && !dialogVisible)
                return null;

            if (string.IsNullOrWhiteSpace(fullVerbose))
            {
                var status = await _remote.GetStatusAsync(ct).ConfigureAwait(false);
                var elapsedEnough = DateTime.UtcNow - startedAt >= TimeSpan.FromMilliseconds(Math.Max(300, _pollInterval.TotalMilliseconds * 4));
                if ((sawDialog && !dialogVisible) || elapsedEnough)
                {
                    if (status.Online && _host.IsCommandEnabled(TeensyProcessHost.CmdReboot))
                        return null;
                }
            }
        }

        return new ModuleExecutionResult(
            Success: false,
            Summary: "Tempo esgotado aguardando a gravação na placa Teensy.",
            ErrorDetail: "O processo não finalizou dentro do limite de 45 segundos.");
    }

    private async Task WaitForRebootCompletionAsync(
        SubStepId step,
        int offlineBefore,
        int verboseStartOffset,
        IProgress<ModuleProgress> progress,
        Action<int> setVerboseOffset,
        int verboseOffset,
        CancellationToken ct)
    {
        var startedAt = DateTime.UtcNow;
        var deadline = startedAt + RebootTimeout;
        var retried = false;

        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(_pollInterval, ct).ConfigureAwait(false);

            verboseOffset = ForwardVerboseLines(step, verboseOffset, progress);
            setVerboseOffset(verboseOffset);

            var status = await _remote.GetStatusAsync(ct).ConfigureAwait(false);
            var fullVerbose = _host.ReadVerboseLog();
            var slice = fullVerbose.Length >= verboseStartOffset
                ? fullVerbose[verboseStartOffset..]
                : fullVerbose;

            if (!status.Online || status.OfflineCount > offlineBefore)
                return;

            if (slice.Contains("Booting", StringComparison.OrdinalIgnoreCase) && !status.Online)
                return;

            if (!retried
                && DateTime.UtcNow - startedAt >= TimeSpan.FromSeconds(2)
                && status.Online
                && _host.IsCommandEnabled(TeensyProcessHost.CmdReboot))
            {
                retried = true;
                _ = _host.TriggerReboot();
            }
        }

        throw new TimeoutException("Tempo esgotado aguardando o reinício da placa Teensy.");
    }

    private int ForwardVerboseLines(SubStepId step, int previousOffset, IProgress<ModuleProgress> progress)
    {
        var full = _host.ReadVerboseLog();
        if (string.IsNullOrEmpty(full) || full.Length <= previousOffset)
            return Math.Max(previousOffset, full.Length);

        var delta = full[previousOffset..];
        foreach (var rawLine in delta.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0
                || trimmed.Contains("HID/win32:", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("remote connection ", StringComparison.OrdinalIgnoreCase)
                || trimmed.Contains("remote cmd from ", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            progress.Report(new ModuleProgress(step, -1, $"[Teensy Loader] {trimmed}", LogLevel.Debug));
        }

        return full.Length;
    }

    private static bool ContainsFatalError(string verboseSlice, out string matchedLine)
    {
        foreach (var rawLine in verboseSlice.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            // Teensy Loader always probes for an optional companion .elf file before flashing .hex.
            if (rawLine.Contains(".elf", StringComparison.OrdinalIgnoreCase))
                continue;

            if (rawLine.Contains("error", StringComparison.OrdinalIgnoreCase)
                || rawLine.Contains("too large", StringComparison.OrdinalIgnoreCase)
                || rawLine.Contains("unable to", StringComparison.OrdinalIgnoreCase)
                || rawLine.Contains("IMG_DOWNLOAD_ERROR", StringComparison.OrdinalIgnoreCase))
            {
                matchedLine = rawLine.Trim();
                return true;
            }
        }

        matchedLine = string.Empty;
        return false;
    }

    private static char ReadFirstNonWhitespaceChar(string filePath)
    {
        using var reader = new StreamReader(filePath);
        int ch;
        while ((ch = reader.Read()) != -1)
        {
            var c = (char)ch;
            if (!char.IsWhiteSpace(c) && c != '\uFEFF')
                return c;
        }
        return '\0';
    }
}
