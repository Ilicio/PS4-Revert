using System.Text;
using PS4Revert.Core.Abstractions;
using PS4Revert.Core.Models;
using PS4Revert.Core.Services;

namespace PS4Revert.Modules.WeeTools;

/// <summary>
/// Isolated automation module for ps4-wee-tools-pro-1.0.5.exe (.bin flashing for NOR and Syscon).
/// </summary>
public sealed class WeeToolsModule : IWeeToolsModule, IDisposable
{
    private static readonly TimeSpan DefaultPromptTimeout = TimeSpan.FromSeconds(25);
    private static readonly TimeSpan DefaultFlashStallTimeout = TimeSpan.FromSeconds(90);
    private static readonly TimeSpan DefaultOverallFlashTimeout = TimeSpan.FromMinutes(25);

    private readonly IWeeToolsSessionFactory _sessionFactory;
    private readonly IDeviceMonitor? _deviceMonitor;
    private readonly TimeSpan _promptTimeout;
    private readonly TimeSpan _flashStallTimeout;
    private readonly TimeSpan _overallFlashTimeout;
    private readonly object _activeSync = new();
    private IWeeToolsSession? _activeSession;

    public WeeToolsModule(IDeviceMonitor? deviceMonitor = null)
        : this(
            new WeeToolsConsoleHost(),
            deviceMonitor,
            DefaultPromptTimeout,
            DefaultFlashStallTimeout,
            DefaultOverallFlashTimeout)
    {
    }

    public WeeToolsModule(
        IWeeToolsSessionFactory sessionFactory,
        IDeviceMonitor? deviceMonitor = null,
        TimeSpan? promptTimeout = null,
        TimeSpan? flashStallTimeout = null,
        TimeSpan? overallFlashTimeout = null)
    {
        _sessionFactory = sessionFactory;
        _deviceMonitor = deviceMonitor;
        _promptTimeout = promptTimeout ?? DefaultPromptTimeout;
        _flashStallTimeout = flashStallTimeout ?? DefaultFlashStallTimeout;
        _overallFlashTimeout = overallFlashTimeout ?? DefaultOverallFlashTimeout;
    }

    public string ModuleId => "weetools";
    public string DisplayName => "PS4 Wee Tools Pro (ps4-wee-tools-pro-1.0.5.exe)";
    public string ProgramFileName => "ps4-wee-tools-pro-1.0.5.exe";
    public bool IsAutomationImplemented => true;

    public Task<ModuleExecutionResult> FlashNorBinAsync(
        string exePath,
        string binPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default) =>
        ExecuteFlashAsync(
            WeeToolsFlashTarget.Nor,
            SubStepId.WeeToolsNor,
            exePath,
            binPath,
            showWindow,
            progress,
            ct);

    public Task<ModuleExecutionResult> FlashSysconBinAsync(
        string exePath,
        string binPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct = default) =>
        ExecuteFlashAsync(
            WeeToolsFlashTarget.Syscon,
            SubStepId.WeeToolsSyscon,
            exePath,
            binPath,
            showWindow,
            progress,
            ct);

    public async Task<ModuleExecutionResult> CloseToolAsync(CancellationToken ct = default)
    {
        IWeeToolsSession? session;
        lock (_activeSync)
        {
            session = _activeSession;
            _activeSession = null;
        }

        if (session is not null)
        {
            try
            {
                await session.CloseAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                await session.DisposeAsync().ConfigureAwait(false);
            }
        }

        if (_sessionFactory is WeeToolsConsoleHost host)
            await host.CloseAsync(ct).ConfigureAwait(false);

        return new ModuleExecutionResult(true, "Processo do módulo WeeTools encerrado com segurança.");
    }

    public void Dispose()
    {
        IWeeToolsSession? session;
        lock (_activeSync)
        {
            session = _activeSession;
            _activeSession = null;
        }

        if (session is not null)
        {
            try
            {
                session.CloseAsync(CancellationToken.None).GetAwaiter().GetResult();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
            catch
            {
                // Ignore shutdown cleanup exceptions.
            }
        }

        if (_sessionFactory is IDisposable disposable)
            disposable.Dispose();
    }

    private async Task<ModuleExecutionResult> ExecuteFlashAsync(
        WeeToolsFlashTarget target,
        SubStepId step,
        string exePath,
        string binPath,
        bool showWindow,
        IProgress<ModuleProgress> progress,
        CancellationToken ct)
    {
        var memoryLabel = target == WeeToolsFlashTarget.Nor ? "NOR" : "Syscon";
        var expectedBytes = target == WeeToolsFlashTarget.Nor
            ? AssetValidator.ExpectedNorBinSize
            : AssetValidator.ExpectedSysconBinSize;

        var validationFailure = ValidateInputs(step, memoryLabel, expectedBytes, exePath, binPath, progress, ct);
        if (validationFailure is not null)
            return validationFailure;

        var binFileName = Path.GetFileName(binPath);
        var binDirectory = Path.GetDirectoryName(Path.GetFullPath(binPath)) ?? AppContext.BaseDirectory;

        IWeeToolsSession? session = null;
        try
        {
            progress.Report(CreateProgress(step, target, 5, $"Iniciando WeeTools para memória {memoryLabel}...", phaseIndex: 0, phasePercent: 0));
            session = _sessionFactory.Start(exePath, binDirectory, showWindow);
            lock (_activeSync)
                _activeSession = session;

            // Step 1: Wait for Main Menu and select option 3 (SPIway/NOR) or 4 (SCTool/Syscon).
            var mainMenuOk = await WaitForScreenAsync(
                session,
                t => WeeToolsOutputParser.IsMainMenuScreen(WeeToolsOutputParser.GetLatestScreen(t)),
                _promptTimeout,
                ct).ConfigureAwait(false);

            if (!mainMenuOk)
            {
                return BuildScreenTimeoutFailure(target, "Tela inicial do WeeTools não respondeu dentro do tempo limite.", session);
            }

            var menuOption = target == WeeToolsFlashTarget.Nor ? "3" : "4";
            progress.Report(CreateProgress(step, target, 8, $"Abrindo ferramenta da memória {memoryLabel}...", phaseIndex: 0, phasePercent: 0));
            await session.SendLineAsync(menuOption, ct).ConfigureAwait(false);

            // Step 2: Wait for COM port selection screen and pick the Teensy port.
            var portScreenOk = await WaitForScreenAsync(
                session,
                t => WeeToolsOutputParser.IsPortListScreen(WeeToolsOutputParser.GetLatestScreen(t))
                    || WeeToolsOutputParser.IsBackPrompt(WeeToolsOutputParser.GetLatestScreen(t)),
                _promptTimeout,
                ct).ConfigureAwait(false);

            if (!portScreenOk)
                return BuildScreenTimeoutFailure(target, "Lista de portas COM do WeeTools não apareceu.", session);

            var portScreen = session.GetCurrentScreenSnapshot();
            var ports = WeeToolsOutputParser.ParsePortOptions(portScreen);
            if (ports.Count == 0 && WeeToolsOutputParser.IsBackPrompt(portScreen))
            {
                var rawErr = WeeToolsOutputParser.ExtractBackScreenContext(portScreen);
                return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, rawErr), rawErr);
            }

            var preferredPort = _deviceMonitor?.Scan().ComPort;
            var chosenPort = WeeToolsOutputParser.SelectPortOption(ports, preferredPort, out var portSelectError);
            if (chosenPort is null)
            {
                var detail = portSelectError ?? "Nenhuma porta serial compatível disponível.";
                return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, detail), detail);
            }

            progress.Report(CreateProgress(
                step,
                target,
                11,
                $"Conectando na porta {chosenPort.PortName} ({chosenPort.Description})...",
                phaseIndex: 0,
                phasePercent: 0));

            await session.SendLineAsync(chosenPort.Index.ToString(), ct).ConfigureAwait(false);

            // Step 3: Wait for Flasher Actions menu OR handshake BackPrompt error.
            var actionsOrErrOk = await WaitForScreenAsync(
                session,
                t =>
                {
                    var scr = WeeToolsOutputParser.GetLatestScreen(t);
                    return WeeToolsOutputParser.IsFlasherActionsScreen(scr) || WeeToolsOutputParser.IsBackPrompt(scr);
                },
                _promptTimeout,
                ct).ConfigureAwait(false);

            if (!actionsOrErrOk)
                return BuildScreenTimeoutFailure(target, $"Tempo esgotado conectando à memória {memoryLabel} na porta {chosenPort.PortName}.", session);

            var postConnectScreen = session.GetCurrentScreenSnapshot();
            if (!WeeToolsOutputParser.IsFlasherActionsScreen(postConnectScreen))
            {
                var rawErr = WeeToolsOutputParser.ExtractBackScreenContext(postConnectScreen);
                return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, rawErr), rawErr);
            }

            // Step 4: Send 's' (Select file) and locate the configured .bin dump in screenFileSelect.
            progress.Report(CreateProgress(step, target, 14, $"Selecionando arquivo da memória {memoryLabel}...", phaseIndex: 0, phasePercent: 0));
            var beforeFileSelectLen = session.GetTranscriptSnapshot().Length;
            await session.SendLineAsync("s", ct).ConfigureAwait(false);

            var fileScreenOk = await WaitForScreenAsync(
                session,
                t => t.Length > beforeFileSelectLen
                    && WeeToolsOutputParser.IsFileListScreen(WeeToolsOutputParser.GetLatestScreen(t)),
                _promptTimeout,
                ct).ConfigureAwait(false);

            if (!fileScreenOk)
                return BuildScreenTimeoutFailure(target, "Lista de arquivos do WeeTools não abriu após escolher 'Select file'.", session);

            var fileEntry = await FindFileEntryAsync(session, binFileName, ct).ConfigureAwait(false);
            if (fileEntry is null)
            {
                return new ModuleExecutionResult(
                    false,
                    $"Arquivo de {memoryLabel} não localizado no navegador do WeeTools.",
                    $"Arquivo '{binFileName}' não foi listado na pasta '{binDirectory}'.");
            }

            var afterFilePickLen = session.GetTranscriptSnapshot().Length;
            await session.SendLineAsync(fileEntry.Index.ToString(), ct).ConfigureAwait(false);

            var backToActionsOk = await WaitForScreenAsync(
                session,
                t => t.Length > afterFilePickLen
                    && WeeToolsOutputParser.IsFlasherActionsScreen(WeeToolsOutputParser.GetLatestScreen(t)),
                _promptTimeout,
                ct).ConfigureAwait(false);

            if (!backToActionsOk)
                return BuildScreenTimeoutFailure(target, "WeeTools não retornou ao menu de ações após selecionar o arquivo .bin.", session);

            var readyActionsScreen = session.GetCurrentScreenSnapshot();
            if (!WeeToolsOutputParser.HasSelectedFile(readyActionsScreen, binFileName))
            {
                return new ModuleExecutionResult(
                    false,
                    $"Não foi possível confirmar o arquivo {binFileName} no WeeTools.",
                    "A tela de ações não exibiu o dump esperado antes da gravação.");
            }

            // Step 5: Trigger option 4 (Write all) and monitor single-stage NOR or two-stage Syscon progress.
            var flashResult = await ExecuteWriteAllAndMonitorAsync(session, target, step, progress, ct).ConfigureAwait(false);
            if (!flashResult.Success)
                return flashResult;

            // Step 6: Graceful shutdown: send 'q' -> Main Menu -> '8' Exit.
            await ExitGracefullyAsync(session, step, target, progress).ConfigureAwait(false);

            var summary = target == WeeToolsFlashTarget.Nor
                ? "Memória NOR gravada com sucesso!"
                : "Memória Syscon gravada com sucesso nas duas etapas!";

            progress.Report(CreateProgress(
                step,
                target,
                100,
                summary,
                LogLevel.Success,
                phaseIndex: target == WeeToolsFlashTarget.Syscon ? 2 : 1,
                phasePercent: 100));

            return new ModuleExecutionResult(true, summary);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new ModuleExecutionResult(
                false,
                $"Erro inesperado ao gravar memória {memoryLabel} no WeeTools.",
                ex.Message);
        }
        finally
        {
            lock (_activeSync)
            {
                if (ReferenceEquals(_activeSession, session))
                    _activeSession = null;
            }

            if (session is not null)
            {
                try
                {
                    await session.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                    await session.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Guarantee clean teardown without masking prior errors.
                }
            }
        }
    }

    private static ModuleExecutionResult? ValidateInputs(
        SubStepId step,
        string memoryLabel,
        long expectedBytes,
        string exePath,
        string binPath,
        IProgress<ModuleProgress> progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        progress.Report(new ModuleProgress(
            step,
            3,
            $"Validando executável e arquivo da memória {memoryLabel}...",
            PhaseIndex: 0,
            PhaseCount: step == SubStepId.WeeToolsSyscon ? 2 : 1,
            PhasePercent: 0));

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return new ModuleExecutionResult(
                false,
                "Executável do WeeTools não encontrado.",
                $"Verifique o caminho de ps4-wee-tools-pro-1.0.5.exe nas configurações ({exePath}).");
        }

        if (string.IsNullOrWhiteSpace(binPath) || !File.Exists(binPath))
        {
            return new ModuleExecutionResult(
                false,
                $"Arquivo .bin de {memoryLabel} não encontrado.",
                $"Verifique o caminho configurado ({binPath}).");
        }

        var actualSize = new FileInfo(binPath).Length;
        if (actualSize != expectedBytes)
        {
            return new ModuleExecutionResult(
                false,
                $"Tamanho inválido para arquivo de {memoryLabel}.",
                $"Esperado exato {expectedBytes:N0} bytes ({AssetValidator.FormatSize(expectedBytes)}), encontrado {actualSize:N0} bytes.");
        }

        return null;
    }

    private async Task<WeeToolsFileEntry?> FindFileEntryAsync(
        IWeeToolsSession session,
        string expectedFileName,
        CancellationToken ct)
    {
        var entries = WeeToolsOutputParser.ParseFileEntries(session.GetCurrentScreenSnapshot());
        var match = entries.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Name, expectedFileName, StringComparison.OrdinalIgnoreCase));
        if (match is not null)
            return match;

        // If default [bin, pup] filter hid the target extension, toggle filter [all] once with 'a'.
        var current = session.GetCurrentScreenSnapshot();
        if (!current.Contains("[all]", StringComparison.OrdinalIgnoreCase))
        {
            var beforeLen = session.GetTranscriptSnapshot().Length;
            await session.SendLineAsync("a", ct).ConfigureAwait(false);
            var refreshed = await WaitForScreenAsync(
                session,
                t => t.Length > beforeLen
                    && WeeToolsOutputParser.IsFileListScreen(WeeToolsOutputParser.GetLatestScreen(t)),
                _promptTimeout,
                ct).ConfigureAwait(false);

            if (refreshed)
            {
                entries = WeeToolsOutputParser.ParseFileEntries(session.GetCurrentScreenSnapshot());
                match = entries.FirstOrDefault(e => !e.IsDirectory && string.Equals(e.Name, expectedFileName, StringComparison.OrdinalIgnoreCase));
            }
        }

        return match;
    }

    private async Task<ModuleExecutionResult> ExecuteWriteAllAndMonitorAsync(
        IWeeToolsSession session,
        WeeToolsFlashTarget target,
        SubStepId step,
        IProgress<ModuleProgress> progress,
        CancellationToken ct)
    {
        var memoryLabel = target == WeeToolsFlashTarget.Nor ? "NOR" : "Syscon";
        var flashStartOffset = session.GetTranscriptSnapshot().Length;

        progress.Report(CreateProgress(
            step,
            target,
            18,
            target == WeeToolsFlashTarget.Syscon
                ? "Preparando apagamento e gravação da memória Syscon..."
                : "Iniciando gravação dos blocos da memória NOR...",
            phaseIndex: 1,
            phaseLabel: target == WeeToolsFlashTarget.Syscon ? "Etapa 1/2 · Apagando blocos" : "Gravando memória NOR",
            phasePercent: 0));

        await session.SendLineAsync("4", ct).ConfigureAwait(false);

        if (target == WeeToolsFlashTarget.Syscon)
        {
            var confirmPromptOk = await WaitForScreenAsync(
                session,
                t =>
                {
                    var slice = t.Length > flashStartOffset ? t[flashStartOffset..] : t;
                    return WeeToolsOutputParser.IsEraseBeforeWritePrompt(slice)
                        || WeeToolsOutputParser.TryExtractFatalError(slice, out _)
                        || WeeToolsOutputParser.IsBackPrompt(WeeToolsOutputParser.GetLatestScreen(t));
                },
                _promptTimeout,
                ct).ConfigureAwait(false);

            if (!confirmPromptOk)
                return BuildScreenTimeoutFailure(target, "O WeeTools não exibiu a confirmação de gravação da Syscon.", session);

            var confirmSlice = GetSlice(session.GetTranscriptSnapshot(), flashStartOffset);
            if (WeeToolsOutputParser.TryExtractFatalError(confirmSlice, out var preErr))
                return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, preErr), preErr);

            if (!WeeToolsOutputParser.IsEraseBeforeWritePrompt(confirmSlice))
            {
                var ctx = WeeToolsOutputParser.ExtractBackScreenContext(session.GetCurrentScreenSnapshot());
                return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, ctx), ctx);
            }

            flashStartOffset = session.GetTranscriptSnapshot().Length;
            progress.Report(CreateProgress(
                step,
                target,
                20,
                "Etapa 1/2 · Apagando blocos da memória Syscon...",
                phaseIndex: 1,
                phaseLabel: "Etapa 1/2 · Apagando blocos",
                phasePercent: 0));

            await session.SendLineAsync("y", ct).ConfigureAwait(false);
        }

        // Stream and track real-time block progress safely.
        var tracker = new FlashProgressTracker(target, step, progress);
        var stateLock = new object();
        var wakeSignal = new SemaphoreSlim(0, int.MaxValue);
        var lastOutputUtc = DateTime.UtcNow;
        var parsedLength = flashStartOffset;

        void ProcessTranscript()
        {
            var full = session.GetTranscriptSnapshot();
            lock (stateLock)
            {
                lastOutputUtc = DateTime.UtcNow;
                if (full.Length > parsedLength)
                {
                    tracker.FeedDelta(full[parsedLength..]);
                    parsedLength = full.Length;
                }
                else
                {
                    tracker.InspectCurrentRawSlice(GetSlice(full, flashStartOffset));
                }
            }

            if (wakeSignal.CurrentCount == 0)
            {
                try { wakeSignal.Release(); } catch { }
            }
        }

        void OnChunk(string _) => ProcessTranscript();
        session.OutputReceived += OnChunk;

        try
        {
            // Catch any output that arrived between SendLineAsync and handler subscription.
            ProcessTranscript();

            var startedUtc = DateTime.UtcNow;
            var overallDeadline = startedUtc + _overallFlashTimeout;

            while (true)
            {
                ct.ThrowIfCancellationRequested();

                var snapshot = session.GetTranscriptSnapshot();
                var rawFlashSlice = GetSlice(snapshot, flashStartOffset);
                var currentScreen = WeeToolsOutputParser.GetLatestScreen(snapshot);

                lock (stateLock)
                {
                    if (snapshot.Length > parsedLength)
                    {
                        tracker.FeedDelta(snapshot[parsedLength..]);
                        parsedLength = snapshot.Length;
                    }
                    tracker.InspectCurrentRawSlice(rawFlashSlice);
                }

                // 1. Always reject immediately on fatal error strings / red ANSI errors.
                if (WeeToolsOutputParser.TryExtractFatalError(rawFlashSlice, out var fatalErr))
                {
                    return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, fatalErr), fatalErr);
                }

                if (WeeToolsOutputParser.IsBackPrompt(currentScreen))
                {
                    var backContext = WeeToolsOutputParser.ExtractBackScreenContext(currentScreen);
                    return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, backContext), backContext);
                }

                // 2. Success ONLY when 'All done' appeared AND menu returned AND all expected phases reached 100%.
                if (WeeToolsOutputParser.ContainsDoneMarker(rawFlashSlice)
                    && WeeToolsOutputParser.IsFlasherActionsScreen(currentScreen))
                {
                    if (!tracker.AllPhasesReachedCompletion)
                    {
                        return new ModuleExecutionResult(
                            false,
                            $"A gravação da memória {memoryLabel} encerrou antes de concluir todos os blocos.",
                            tracker.DescribeIncompleteState());
                    }

                    return new ModuleExecutionResult(true, $"Gravação da memória {memoryLabel} concluída.");
                }

                if (session.HasExited)
                {
                    // Final flush check in case All done wasn't emitted vs crash.
                    return new ModuleExecutionResult(
                        false,
                        $"O processo WeeTools encerrou inesperadamente durante a gravação da memória {memoryLabel}.",
                        $"Código de saída: {session.ExitCode?.ToString() ?? "desconhecido"}.");
                }

                var now = DateTime.UtcNow;
                if (now >= overallDeadline)
                {
                    return new ModuleExecutionResult(
                        false,
                        $"Tempo máximo excedido aguardando a gravação da memória {memoryLabel}.",
                        "A operação ultrapassou o limite total configurado.");
                }

                DateTime lastActivity;
                lock (stateLock)
                    lastActivity = lastOutputUtc;

                if (now - lastActivity >= _flashStallTimeout)
                {
                    return new ModuleExecutionResult(
                        false,
                        $"O WeeTools parou de responder durante a gravação da memória {memoryLabel}.",
                        $"Nenhuma nova atualização de bloco foi recebida nos últimos {(int)_flashStallTimeout.TotalSeconds} segundos.");
                }

                await wakeSignal.WaitAsync(TimeSpan.FromMilliseconds(250), ct).ConfigureAwait(false);
            }
        }
        finally
        {
            session.OutputReceived -= OnChunk;
            wakeSignal.Dispose();
        }
    }

    private async Task ExitGracefullyAsync(
        IWeeToolsSession session,
        SubStepId step,
        WeeToolsFlashTarget target,
        IProgress<ModuleProgress> progress)
    {
        if (session.HasExited)
            return;

        progress.Report(CreateProgress(
            step,
            target,
            99,
            "Encerrando processo do WeeTools com segurança...",
            phaseIndex: target == WeeToolsFlashTarget.Syscon ? 2 : 1,
            phaseLabel: "Finalizando",
            phasePercent: 100));

        try
        {
            using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var beforeQuitLen = session.GetTranscriptSnapshot().Length;
            await session.SendLineAsync("q", exitCts.Token).ConfigureAwait(false);

            var reachedMain = await session.WaitForOutputAsync(
                t => t.Length > beforeQuitLen && WeeToolsOutputParser.IsMainMenuScreen(WeeToolsOutputParser.GetLatestScreen(t)),
                TimeSpan.FromSeconds(2),
                exitCts.Token).ConfigureAwait(false);

            if (reachedMain && !session.HasExited)
            {
                await session.SendLineAsync("8", exitCts.Token).ConfigureAwait(false);
                await session.WaitForExitAsync(TimeSpan.FromSeconds(2), exitCts.Token).ConfigureAwait(false);
            }
        }
        catch
        {
            // CloseAsync in finally always guarantees process termination if clean exit times out.
        }
    }

    private static Task<bool> WaitForScreenAsync(
        IWeeToolsSession session,
        Func<string, bool> predicate,
        TimeSpan timeout,
        CancellationToken ct) =>
        session.WaitForOutputAsync(predicate, timeout, ct);

    private static ModuleExecutionResult BuildScreenTimeoutFailure(
        WeeToolsFlashTarget target,
        string summary,
        IWeeToolsSession session)
    {
        var current = session.GetCurrentScreenSnapshot();
        if (WeeToolsOutputParser.TryExtractFatalError(current, out var err))
            return new ModuleExecutionResult(false, WeeToolsOutputParser.FormatFriendlyError(target, err), err);

        return new ModuleExecutionResult(
            false,
            summary,
            $"Último status exibido: {WeeToolsOutputParser.ExtractBackScreenContext(current)}");
    }

    private static string GetSlice(string text, int startOffset) =>
        startOffset <= 0 ? text : (startOffset < text.Length ? text[startOffset..] : string.Empty);

    private static ModuleProgress CreateProgress(
        SubStepId step,
        WeeToolsFlashTarget target,
        int overallPercent,
        string message,
        LogLevel level = LogLevel.Info,
        int phaseIndex = 0,
        string? phaseLabel = null,
        int phasePercent = 0,
        bool recordLog = true)
    {
        return new ModuleProgress(
            Step: step,
            Percent: overallPercent,
            Message: message,
            Level: level,
            WaitingUserAction: false,
            PhaseIndex: phaseIndex,
            PhaseCount: target == WeeToolsFlashTarget.Syscon ? 2 : 1,
            PhaseLabel: phaseLabel,
            PhasePercent: phasePercent,
            RecordLog: recordLog);
    }

    /// <summary>
    /// Stateful incremental parser tracking NOR single-stage and Syscon two-stage (Erase -> Write) progress.
    /// </summary>
    private sealed class FlashProgressTracker(WeeToolsFlashTarget target, SubStepId step, IProgress<ModuleProgress> progress)
    {
        private readonly StringBuilder _lineBuffer = new();
        private readonly HashSet<int> _loggedMilestonesStage1 = [];
        private readonly HashSet<int> _loggedMilestonesStage2 = [];

        private int _currentPhase = 1;
        private bool _stage1ProgressSeen;
        private bool _stage1Complete;
        private bool _stage2Complete;
        private int _lastStage1Percent = -1;
        private int _lastStage2Percent = -1;

        public bool AllPhasesReachedCompletion =>
            target == WeeToolsFlashTarget.Nor
                ? _stage1Complete
                : _stage1Complete && _stage2Complete;

        public string DescribeIncompleteState()
        {
            if (target == WeeToolsFlashTarget.Nor)
                return $"Progresso NOR interrompido em {Math.Max(0, _lastStage1Percent)}%.";

            return $"Progresso Syscon incompleto (Etapa 1/2 Apagar: {Math.Max(0, _lastStage1Percent)}%, Etapa 2/2 Gravar: {Math.Max(0, _lastStage2Percent)}%).";
        }

        public void FeedDelta(string delta)
        {
            foreach (var ch in delta)
            {
                if (ch is '\r' or '\n')
                {
                    FlushBufferedSegment();
                }
                else
                {
                    _lineBuffer.Append(ch);
                }
            }

            if (_lineBuffer.Length > 0)
                InspectSegment(_lineBuffer.ToString(), isFinalized: false);
        }

        public void InspectCurrentRawSlice(string rawSlice)
        {
            if (target == WeeToolsFlashTarget.Syscon && _currentPhase == 1 && _stage1Complete)
            {
                // Detect transition header even if stdout is buffered right after Erase stage completes.
                if (WeeToolsOutputParser.IsSysconWriteHeader(rawSlice))
                    PromoteToStage2();
            }
        }

        private void FlushBufferedSegment()
        {
            if (_lineBuffer.Length == 0)
                return;

            var segment = _lineBuffer.ToString();
            _lineBuffer.Clear();
            InspectSegment(segment, isFinalized: true);
        }

        private void InspectSegment(string segment, bool isFinalized)
        {
            if (target == WeeToolsFlashTarget.Syscon && _currentPhase == 1 && _stage1ProgressSeen)
            {
                if (isFinalized && WeeToolsOutputParser.IsSysconWriteHeader(segment))
                {
                    PromoteToStage2();
                    return;
                }
            }

            if (!WeeToolsOutputParser.TryParseBlockProgress(segment, out var bp))
                return;

            if (target == WeeToolsFlashTarget.Nor)
            {
                _stage1ProgressSeen = true;
                if (bp.Percent >= 100 || (bp.TotalKb > 0 && bp.CurrentKb >= bp.TotalKb))
                    _stage1Complete = true;

                var clamped = Math.Clamp(bp.Percent, 0, 100);
                if (clamped > _lastStage1Percent)
                {
                    _lastStage1Percent = clamped;
                    var overall = Math.Clamp(20 + (int)Math.Round(clamped * 0.78), 20, 98);
                    var shouldLog = ShouldLogMilestone(clamped, _loggedMilestonesStage1);
                    progress.Report(CreateProgress(
                        step,
                        target,
                        overall,
                        $"Gravando NOR: {clamped}% ({bp.CurrentKb:N0} KB / {bp.TotalKb:N0} KB · bloco {bp.Block})",
                        LogLevel.Info,
                        phaseIndex: 1,
                        phaseLabel: "Gravando memória NOR",
                        phasePercent: clamped,
                        recordLog: shouldLog));
                }

                return;
            }

            // Syscon two-stage progress tracking: Stage 1 = Erase, Stage 2 = Write.
            if (_currentPhase == 1)
            {
                if (_stage1ProgressSeen && _lastStage1Percent >= 90 && bp.Block <= 5 && bp.Percent < _lastStage1Percent)
                {
                    // Fallback headerless detection when block numbering wraps back to Block 000 for Writing.
                    PromoteToStage2();
                }
                else
                {
                    _stage1ProgressSeen = true;
                    var clamped = Math.Clamp(bp.Percent, 0, 100);
                    if (clamped >= 100 || (bp.TotalKb > 0 && bp.CurrentKb >= bp.TotalKb))
                        _stage1Complete = true;

                    if (clamped > _lastStage1Percent)
                    {
                        _lastStage1Percent = clamped;
                        var overall = Math.Clamp(20 + (int)Math.Round(clamped * 0.38), 20, 58);
                        var shouldLog = ShouldLogMilestone(clamped, _loggedMilestonesStage1);
                        progress.Report(CreateProgress(
                            step,
                            target,
                            overall,
                            $"Etapa 1/2 · Apagando Syscon: {clamped}% ({bp.CurrentKb} KB / {bp.TotalKb} KB)",
                            LogLevel.Info,
                            phaseIndex: 1,
                            phaseLabel: "Etapa 1/2 · Apagando blocos",
                            phasePercent: clamped,
                            recordLog: shouldLog));
                    }

                    return;
                }
            }

            // Syscon Stage 2: Write.
            var writePct = Math.Clamp(bp.Percent, 0, 100);
            if (writePct >= 100 || (bp.TotalKb > 0 && bp.CurrentKb >= bp.TotalKb))
                _stage2Complete = true;

            if (writePct > _lastStage2Percent)
            {
                _lastStage2Percent = writePct;
                var overall = Math.Clamp(58 + (int)Math.Round(writePct * 0.40), 58, 98);
                var shouldLog = ShouldLogMilestone(writePct, _loggedMilestonesStage2);
                progress.Report(CreateProgress(
                    step,
                    target,
                    overall,
                    $"Etapa 2/2 · Gravando Syscon: {writePct}% ({bp.CurrentKb} KB / {bp.TotalKb} KB)",
                    LogLevel.Info,
                    phaseIndex: 2,
                    phaseLabel: "Etapa 2/2 · Gravando blocos",
                    phasePercent: writePct,
                    recordLog: shouldLog));
            }
        }

        private void PromoteToStage2()
        {
            if (_currentPhase == 2)
                return;

            // Ensure Stage 1 bar settles at 100% if Erase finished just before transition header.
            if (!_stage1Complete && _lastStage1Percent >= 95)
                _stage1Complete = true;

            _currentPhase = 2;
            progress.Report(CreateProgress(
                step,
                target,
                58,
                "Etapa 1/2 concluída. Iniciando Etapa 2/2 · Gravando blocos da Syscon...",
                LogLevel.Info,
                phaseIndex: 2,
                phaseLabel: "Etapa 2/2 · Gravando blocos",
                phasePercent: 0,
                recordLog: true));
        }

        private static bool ShouldLogMilestone(int percent, HashSet<int> logged)
        {
            var bucket = percent == 100 ? 100 : (percent / 25) * 25;
            return logged.Add(bucket);
        }
    }
}
