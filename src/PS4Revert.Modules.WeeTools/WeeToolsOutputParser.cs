using System.Text.RegularExpressions;

namespace PS4Revert.Modules.WeeTools;

/// <summary>
/// Stateless, multilingual parser for ps4-wee-tools-pro-1.0.5.exe console screens, progress lines, and errors.
/// </summary>
public static partial class WeeToolsOutputParser
{
    private static readonly string[] ChoicePrompts =
    [
        "Make choice:",
        "Escolha uma opção:",
        "Hacer elección:",
        "Ваш выбор:"
    ];

    private static readonly string[] BackPrompts =
    [
        "Press [ENTER] to go back",
        "Pressione [ENTER] para voltar",
        "Presione [ENTER] para regresar",
        "Нажмите [ENTER] чтобы вернуться"
    ];

    private static readonly string[] PortListHeaders =
    [
        "Serial ports",
        "Portas seriais",
        "Puertos serie",
        "Список портов"
    ];

    private static readonly string[] NoPortsMessages =
    [
        "No one serial port was found",
        "Nenhuma porta serial foi encontrada",
        "No se encontró ningún puerto serie",
        "Не найден ни один последовательный порт"
    ];

    private static readonly string[] DoneMarkers =
    [
        "All done",
        "Tudo pronto",
        "Todo hecho",
        "Готово"
    ];

    private static readonly string[] EraseStageHeaders =
    [
        "Erasing",
        "Apagando",
        "Borrar",
        "Стирание"
    ];

    private static readonly string[] WriteStageHeaders =
    [
        "Writing",
        "Escrevendo",
        "Escribiendo",
        "Запсиь",
        "Запись"
    ];

    private static readonly string[] WriteConfirmationMarkers =
    [
        "before writing?",
        "[y - yes",
        "[y - sim",
        "[y - sí",
        "[y - да"
    ];

    private static readonly string[] BenignWarnings =
    [
        "are experimental! Be careful",
        "são experimentais! Tenha cuidado",
        "son experimentales! Ten cuidado",
        "являются экспериментальными!"
    ];

    private static readonly string[] FatalErrorMarkers =
    [
        "Unsupported chip",
        "Unsupported version",
        "Error while writing",
        "Error erasing",
        "Error writing block",
        "Error erasing block",
        "Error reading block",
        "Error during chip erasing",
        "Error during initialization",
        "Teensy receive buffer timeout",
        "Device is write-protected",
        "Verification error",
        "Block verification failed",
        "Incorrect data size",
        "Incorrect length",
        "Incorrect command length",
        "Writing outside the chip",
        "Received unknown error",
        "Unknown status code",
        "Selected port is unavailable",
        "A porta selecionada não está disponível",
        "El puerto seleccionado no está disponible",
        "Выбранный порт недоступен",
        "No one serial port was found",
        "Nenhuma porta serial foi encontrada",
        "No se encontró ningún puerto serie",
        "Не найден ни один последовательный порт",
        "Port is closed",
        "A porta está fechada",
        "doesn't exist",
        "não existe",
        "Traceback (most recent call last)",
        "Read error",
        "Erase error",
        "Write error",
        "Error while executing command",
        "Action was aborted",
        "Ação abortada",
        "La acción fue cancelada",
        "Действие отменено",
        "No port was chosen",
        "Nenhuma porta foi escolhida"
    ];

    [GeneratedRegex(@"\x1B\[[0-9;?]*[A-Za-z]")]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"\x1B\[31m(?<msg>[^\x1B]+)(?:\x1B\[0m)?")]
    private static partial Regex RedAnsiSegmentRegex();

    [GeneratedRegex(@"^\s*(?<idx>\d+)\s*:\s*(?<port>COM\d+)\s*-\s*(?<desc>.+?)\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex PortOptionRegex();

    [GeneratedRegex(@"^\s*(?<idx>\d+)\s*:\s*(?<name>.+?)\s*$", RegexOptions.Multiline)]
    private static partial Regex FileEntryRegex();

    [GeneratedRegex(@"(?:Block|Bloco|Bloquear|Блок)\s+(?<blk>\d+)\s*\[\s*(?<cur>\d+)\s*KB\s*/\s*(?<tot>\d+)\s*KB\s*\]\s*(?<pct>\d+)\s*%(?:\s*(?<elapsed>[^\r\n]*))?", RegexOptions.IgnoreCase)]
    private static partial Regex BlockProgressRegex();

    /// <summary>
    /// Removes ANSI escape sequences from console text.
    /// </summary>
    public static string StripAnsi(string? text) =>
        string.IsNullOrEmpty(text) ? string.Empty : AnsiEscapeRegex().Replace(text, string.Empty);

    /// <summary>
    /// Extracts the latest cleared screen (after the final form-feed character) and strips ANSI codes.
    /// </summary>
    public static string GetLatestScreen(string? rawTranscript)
    {
        if (string.IsNullOrEmpty(rawTranscript))
            return string.Empty;

        var lastFormFeed = rawTranscript.LastIndexOf('\f');
        var tail = lastFormFeed >= 0 ? rawTranscript[(lastFormFeed + 1)..] : rawTranscript;
        return StripAnsi(tail);
    }

    public static bool IsChoicePrompt(string screenText)
    {
        var clean = StripAnsi(screenText).TrimEnd();
        return ChoicePrompts.Any(p => clean.EndsWith(p.TrimEnd(), StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsBackPrompt(string screenText)
    {
        var clean = StripAnsi(screenText);
        return ContainsAny(clean, BackPrompts);
    }

    public static bool IsMainMenuScreen(string screenText)
    {
        var clean = StripAnsi(screenText);
        return IsChoicePrompt(clean)
            && clean.Contains("1:", StringComparison.Ordinal)
            && clean.Contains("3:", StringComparison.Ordinal)
            && clean.Contains("4:", StringComparison.Ordinal)
            && clean.Contains("8:", StringComparison.Ordinal)
            && !clean.Contains("10:", StringComparison.Ordinal);
    }

    public static bool IsPortListScreen(string screenText)
    {
        var clean = StripAnsi(screenText);
        if (!IsChoicePrompt(clean) && !IsBackPrompt(clean))
            return false;

        return ContainsAny(clean, PortListHeaders)
            || ContainsAny(clean, NoPortsMessages)
            || PortOptionRegex().IsMatch(clean);
    }

    public static IReadOnlyList<WeeToolsPortOption> ParsePortOptions(string screenText)
    {
        var clean = StripAnsi(screenText);
        var ports = new List<WeeToolsPortOption>();

        foreach (Match match in PortOptionRegex().Matches(clean))
        {
            if (int.TryParse(match.Groups["idx"].Value, out var index))
            {
                ports.Add(new WeeToolsPortOption(
                    index,
                    match.Groups["port"].Value.Trim().ToUpperInvariant(),
                    match.Groups["desc"].Value.Trim()));
            }
        }

        return ports;
    }

    /// <summary>
    /// Selects the target Teensy serial port from WeeTools' list safely without guessing among unrelated COM devices.
    /// </summary>
    public static WeeToolsPortOption? SelectPortOption(
        IReadOnlyList<WeeToolsPortOption> ports,
        string? preferredComPort,
        out string? errorReason)
    {
        if (ports.Count == 0)
        {
            errorReason = "Nenhuma porta COM foi encontrada pelo WeeTools. Verifique o cabo USB e se a gravação anterior no Teensy foi concluída.";
            return null;
        }

        if (ports.Count == 1)
        {
            errorReason = null;
            return ports[0];
        }

        if (!string.IsNullOrWhiteSpace(preferredComPort))
        {
            var exact = ports.FirstOrDefault(p => string.Equals(p.PortName, preferredComPort.Trim(), StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
            {
                errorReason = null;
                return exact;
            }
        }

        var serialMatches = ports
            .Where(p =>
                p.Description.Contains("Teensy", StringComparison.OrdinalIgnoreCase)
                || p.Description.Contains("USB Serial", StringComparison.OrdinalIgnoreCase)
                || p.Description.Contains("Dispositivo Serial USB", StringComparison.OrdinalIgnoreCase)
                || p.Description.Contains("CDC", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (serialMatches.Count == 1)
        {
            errorReason = null;
            return serialMatches[0];
        }

        var listed = string.Join(", ", ports.Select(p => $"{p.Index}: {p.PortName} ({p.Description})"));
        errorReason = $"Múltiplas portas COM detectadas sem identificação inequívoca da placa Teensy ({listed}).";
        return null;
    }

    public static bool IsFlasherActionsScreen(string screenText)
    {
        var clean = StripAnsi(screenText);
        return IsChoicePrompt(clean)
            && clean.Contains("4:", StringComparison.Ordinal)
            && clean.Contains("s:", StringComparison.OrdinalIgnoreCase)
            && clean.Contains("q:", StringComparison.OrdinalIgnoreCase);
    }

    public static bool HasSelectedFile(string actionsScreenText, string expectedFileName)
    {
        var clean = StripAnsi(actionsScreenText);
        return !string.IsNullOrWhiteSpace(expectedFileName)
            && clean.Contains(expectedFileName, StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsFileListScreen(string screenText)
    {
        var clean = StripAnsi(screenText);
        return IsChoicePrompt(clean)
            && Regex.IsMatch(clean, @"^\s*0:\s*[\\/]\.\.", RegexOptions.Multiline)
            && !clean.Contains("s:", StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<WeeToolsFileEntry> ParseFileEntries(string screenText)
    {
        var clean = StripAnsi(screenText);
        var entries = new List<WeeToolsFileEntry>();

        foreach (Match match in FileEntryRegex().Matches(clean))
        {
            if (!int.TryParse(match.Groups["idx"].Value, out var index))
                continue;

            var name = match.Groups["name"].Value.Trim();
            if (name.Length == 0)
                continue;

            var isDir = index == 0
                || name.StartsWith('\\')
                || name.StartsWith('/')
                || name.EndsWith('\\')
                || name.EndsWith('/')
                || name.Contains("..", StringComparison.Ordinal);

            entries.Add(new WeeToolsFileEntry(index, name, isDir));
        }

        return entries;
    }

    public static bool IsEraseBeforeWritePrompt(string text)
    {
        var clean = StripAnsi(text);
        return ContainsAny(clean, WriteConfirmationMarkers);
    }

    public static bool TryParseBlockProgress(string segment, out WeeToolsBlockProgress progress)
    {
        var clean = StripAnsi(segment);
        var match = BlockProgressRegex().Match(clean);
        if (!match.Success)
        {
            progress = default!;
            return false;
        }

        var blk = int.Parse(match.Groups["blk"].Value);
        var cur = int.Parse(match.Groups["cur"].Value);
        var tot = int.Parse(match.Groups["tot"].Value);
        var pct = Math.Clamp(int.Parse(match.Groups["pct"].Value), 0, 100);
        var elapsed = match.Groups["elapsed"].Value.Trim();

        progress = new WeeToolsBlockProgress(blk, cur, tot, pct, elapsed);
        return true;
    }

    public static bool IsSysconEraseHeader(string segment) =>
        MatchesExactAny(StripAnsi(segment).Trim(), EraseStageHeaders);

    public static bool IsSysconWriteHeader(string segment) =>
        MatchesExactAny(StripAnsi(segment).Trim(), WriteStageHeaders);

    public static bool ContainsDoneMarker(string text) =>
        ContainsAny(StripAnsi(text), DoneMarkers);

    /// <summary>
    /// Detects red ANSI error output or known WeeTools/SPIway/SCTool error messages while ignoring benign notices.
    /// </summary>
    public static bool TryExtractFatalError(string rawText, out string errorMessage)
    {
        if (!string.IsNullOrEmpty(rawText))
        {
            foreach (Match red in RedAnsiSegmentRegex().Matches(rawText))
            {
                var candidate = StripAnsi(red.Groups["msg"].Value).Trim();
                if (candidate.Length > 0 && !ContainsAny(candidate, BenignWarnings))
                {
                    errorMessage = candidate;
                    return true;
                }
            }

            var clean = StripAnsi(rawText);
            foreach (var rawLine in clean.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || ContainsAny(line, BenignWarnings))
                    continue;

                if (ContainsAny(line, FatalErrorMarkers))
                {
                    errorMessage = line;
                    return true;
                }
            }
        }

        errorMessage = string.Empty;
        return false;
    }

    /// <summary>
    /// Extracts contextual diagnostics when WeeTools stops at a handshake "Press [ENTER] to go back" screen.
    /// </summary>
    public static string ExtractBackScreenContext(string rawScreen)
    {
        if (TryExtractFatalError(rawScreen, out var explicitError))
            return explicitError;

        var clean = StripAnsi(rawScreen);
        if (clean.Contains("Debug Mode", StringComparison.OrdinalIgnoreCase)
            && (clean.Contains("Off", StringComparison.OrdinalIgnoreCase)
                || clean.Contains("Desligado", StringComparison.OrdinalIgnoreCase)))
        {
            return "O chip Syscon não respondeu em modo Debug (verifique os fios/pinos ou se o firmware Syscon correto foi gravado no Teensy).";
        }

        if (clean.Contains("Device ID", StringComparison.OrdinalIgnoreCase)
            && clean.Contains("Vendor ID", StringComparison.OrdinalIgnoreCase))
        {
            return "Chip de memória NOR não reconhecido (verifique os pinos laterais abaixados e as conexões do console).";
        }

        var meaningful = clean
            .Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0
                && !l.StartsWith('=')
                && !l.StartsWith('_')
                && !l.Contains("PS4 WeeTools PRO", StringComparison.OrdinalIgnoreCase)
                && !ContainsAny(l, BackPrompts)
                && !ContainsAny(l, BenignWarnings))
            .TakeLast(3)
            .ToArray();

        return meaningful.Length > 0
            ? string.Join(" | ", meaningful)
            : "O programa retornou para a tela anterior antes de concluir a etapa.";
    }

    public static string FormatFriendlyError(WeeToolsFlashTarget target, string rawError)
    {
        var label = target == WeeToolsFlashTarget.Nor ? "NOR" : "Syscon";

        if (rawError.Contains("No one serial port", StringComparison.OrdinalIgnoreCase)
            || rawError.Contains("Nenhuma porta serial", StringComparison.OrdinalIgnoreCase)
            || rawError.Contains("porta COM", StringComparison.OrdinalIgnoreCase))
        {
            return "Nenhuma porta COM da placa Teensy foi encontrada para iniciar a gravação.";
        }

        if (rawError.Contains("unavailable", StringComparison.OrdinalIgnoreCase)
            || rawError.Contains("não está disponível", StringComparison.OrdinalIgnoreCase)
            || rawError.Contains("Port is closed", StringComparison.OrdinalIgnoreCase))
        {
            return "A porta COM selecionada está indisponível ou ocupada por outro programa.";
        }

        if (rawError.Contains("Unsupported version", StringComparison.OrdinalIgnoreCase)
            || rawError.Contains("Syscon não respondeu em modo Debug", StringComparison.OrdinalIgnoreCase))
        {
            return $"A placa Teensy não está preparada para a memória {label}. Grave primeiro o firmware correspondente no módulo Teensy.";
        }

        if (rawError.Contains("Unsupported chip", StringComparison.OrdinalIgnoreCase)
            || rawError.Contains("Chip de memória NOR não reconhecido", StringComparison.OrdinalIgnoreCase))
        {
            return $"Não foi possível identificar o chip da memória {label}. Verifique os pinos laterais abaixados e o cabo USB.";
        }

        if (rawError.Contains("timeout", StringComparison.OrdinalIgnoreCase))
        {
            return "A comunicação USB com a placa Teensy expirou durante a gravação. Reconecte o cabo e tente novamente.";
        }

        if (rawError.Contains("write-protected", StringComparison.OrdinalIgnoreCase))
        {
            return $"A memória {label} está protegida contra gravação.";
        }

        return $"Falha durante a gravação da memória {label}.";
    }

    private static bool ContainsAny(string text, IEnumerable<string> needles)
    {
        foreach (var needle in needles)
        {
            if (text.Contains(needle, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private static bool MatchesExactAny(string trimmed, IEnumerable<string> candidates)
    {
        if (string.IsNullOrEmpty(trimmed))
            return false;

        foreach (var candidate in candidates)
        {
            if (string.Equals(trimmed, candidate, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
