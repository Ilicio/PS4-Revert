using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using PS4Revert.Core.Models;
using PS4Revert.Core.Services;

namespace PS4Revert.App;

/// <summary>
/// Handles bidirectional JSON RPC messages between the WebView2 UI and the C# orchestrator.
/// </summary>
public sealed class WebBridge
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly Form _ownerForm;
    private readonly RevertWorkflowOrchestrator _orchestrator;
    private readonly SettingsService _settingsService;

    public WebBridge(Form ownerForm, RevertWorkflowOrchestrator orchestrator, SettingsService settingsService)
    {
        _ownerForm = ownerForm;
        _orchestrator = orchestrator;
        _settingsService = settingsService;
    }

    public async Task<string> HandleMessageAsync(string rawJson)
    {
        string? requestId = null;
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            var root = doc.RootElement;
            requestId = root.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
            var action = root.TryGetProperty("action", out var actEl) ? actEl.GetString() ?? string.Empty : string.Empty;
            var hasPayload = root.TryGetProperty("payload", out var payload);

            object? result = action switch
            {
                "init" or "getState" => _orchestrator.GetSnapshot(),
                "setStage" => HandleSetStage(hasPayload ? payload : default),
                "toggleChecklist" => HandleToggleChecklist(hasPayload ? payload : default),
                "runSubStep" => await HandleRunSubStepAsync(hasPayload ? payload : default),
                "setTeensyStandby" => await HandleSetTeensyStandbyAsync(hasPayload ? payload : default),
                "cancelJob" => HandleSimple(() => _orchestrator.CancelActiveOperation()),
                "resetWorkflow" => HandleSimple(() => _orchestrator.ResetWorkflow()),
                "refreshHardware" => _orchestrator.RefreshHardware(notifyAlways: true),
                "saveSettings" => HandleSaveSettings(hasPayload ? payload : default),
                "autoDetectSettings" => HandleSimple(() => _orchestrator.AutoDetectSettings()),
                "pickFile" => HandlePickFile(hasPayload ? payload : default),
                "openUrl" => HandleOpenUrl(hasPayload ? payload : default),
                "openLogsFolder" => OpenDirectory(_settingsService.GetLogsDirectory()),
                "clearLogs" => HandleSimple(() => _orchestrator.ClearLogs()),
                _ => throw new InvalidOperationException($"Ação desconhecida: {action}")
            };

            return JsonSerializer.Serialize(new { id = requestId, ok = true, data = result }, JsonOptions);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { id = requestId, ok = false, error = ex.Message }, JsonOptions);
        }
    }

    private StageTransitionResult HandleSetStage(JsonElement payload)
    {
        var stageNum = payload.ValueKind == JsonValueKind.Object && payload.TryGetProperty("stage", out var s)
            ? s.GetInt32()
            : 1;
        var enforce = payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty("enforceChecklists", out var e)
            || e.GetBoolean();

        if (!Enum.IsDefined(typeof(RevertStage), stageNum))
            throw new ArgumentOutOfRangeException(nameof(payload), $"Etapa inválida: {stageNum}");

        return _orchestrator.SetStage((RevertStage)stageNum, enforce);
    }

    private WorkflowSnapshot HandleToggleChecklist(JsonElement payload)
    {
        var itemId = payload.GetProperty("itemId").GetString() ?? string.Empty;
        var isChecked = payload.GetProperty("checked").GetBoolean();
        _orchestrator.ToggleChecklist(itemId, isChecked);
        return _orchestrator.GetSnapshot();
    }

    private async Task<ModuleExecutionResult> HandleRunSubStepAsync(JsonElement payload)
    {
        var stepStr = payload.GetProperty("stepId").GetString() ?? string.Empty;
        if (!Enum.TryParse<SubStepId>(stepStr, ignoreCase: true, out var stepId))
            throw new ArgumentException($"Subetapa inválida: {stepStr}");

        return await _orchestrator.RunSubStepAsync(stepId);
    }

    private async Task<WorkflowSnapshot> HandleSetTeensyStandbyAsync(JsonElement payload)
    {
        var active = payload.ValueKind == JsonValueKind.Object
            && payload.TryGetProperty("active", out var a)
            && a.GetBoolean();

        if (active)
            _orchestrator.StartTeensyStandby();
        else
            await _orchestrator.StopTeensyStandbyAsync(pausedAfterFlash: false);

        return _orchestrator.GetSnapshot();
    }

    private WorkflowSnapshot HandleSaveSettings(JsonElement payload)
    {
        var updated = JsonSerializer.Deserialize<AppSettings>(payload.GetRawText(), JsonOptions)
            ?? throw new InvalidOperationException("Configurações inválidas.");
        _orchestrator.UpdateSettings(updated);
        return _orchestrator.GetSnapshot();
    }

    private object HandlePickFile(JsonElement payload)
    {
        var key = payload.TryGetProperty("key", out var k) ? k.GetString() ?? string.Empty : string.Empty;
        var currentPath = payload.TryGetProperty("currentPath", out var p) ? p.GetString() : null;

        var (title, filter) = key switch
        {
            "teensyExe" => ("Selecionar executável ps4-teensy-1.58.exe", "Executáveis (*.exe)|*.exe|Todos os arquivos (*.*)|*.*"),
            "weeToolsExe" => ("Selecionar executável ps4-wee-tools-pro-1.0.5.exe", "Executáveis (*.exe)|*.exe|Todos os arquivos (*.*)|*.*"),
            "teensyNorHex" or "teensySysconHex" => ("Selecionar arquivo firmware Intel HEX (.hex)", "Arquivos HEX (*.hex)|*.hex|Todos os arquivos (*.*)|*.*"),
            "weeToolsNorBin" or "weeToolsSysconBin" => ("Selecionar arquivo dump binário (.bin)", "Arquivos BIN (*.bin)|*.bin|Todos os arquivos (*.*)|*.*"),
            _ => ("Selecionar arquivo", "Todos os arquivos (*.*)|*.*")
        };

        using var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = filter,
            CheckFileExists = true,
            RestoreDirectory = true
        };

        if (!string.IsNullOrWhiteSpace(currentPath))
        {
            var dir = Path.GetDirectoryName(currentPath);
            if (!string.IsNullOrWhiteSpace(dir) && Directory.Exists(dir))
                dialog.InitialDirectory = dir;
        }

        var result = dialog.ShowDialog(_ownerForm);
        return result == DialogResult.OK
            ? new { cancelled = false, path = (string?)dialog.FileName }
            : new { cancelled = true, path = (string?)null };
    }

    private static object HandleOpenUrl(JsonElement payload)
    {
        var rawUrl = payload.TryGetProperty("url", out var u) ? u.GetString() ?? string.Empty : string.Empty;
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps)
            throw new ArgumentException("Apenas URLs HTTPS válidas podem ser abertas.");

        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        return new { opened = uri.AbsoluteUri };
    }

    private WorkflowSnapshot HandleSimple(Action action)
    {
        action();
        return _orchestrator.GetSnapshot();
    }

    private static object OpenDirectory(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo
        {
            FileName = "explorer.exe",
            Arguments = $"\"{path}\"",
            UseShellExecute = true
        });
        return new { opened = path };
    }
}
