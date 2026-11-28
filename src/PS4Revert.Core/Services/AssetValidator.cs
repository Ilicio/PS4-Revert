using PS4Revert.Core.Models;

namespace PS4Revert.Core.Services;

/// <summary>
/// Validates executables, Intel HEX firmwares, and exact-size NOR/Syscon binary dumps.
/// </summary>
public sealed class AssetValidator
{
    public const long ExpectedNorBinSize = 33_554_432L;      // 32 MiB
    public const long ExpectedSysconBinSize = 524_288L;      // 512 KiB

    /// <summary>
    /// Evaluates all six configured files and returns a consolidated validation report.
    /// </summary>
    public AssetValidationReport Validate(AppSettings settings)
    {
        var items = new List<FileValidationItem>
        {
            ValidateExecutable("teensyExe", "Executável Teensy (ps4-teensy-1.58.exe)", settings.TeensyExePath),
            ValidateIntelHex("teensyNorHex", "Firmware Teensy NOR (.hex)", settings.TeensyNorHexPath),
            ValidateIntelHex("teensySysconHex", "Firmware Teensy Syscon (.hex)", settings.TeensySysconHexPath),
            ValidateExecutable("weeToolsExe", "Executável WeeTools (ps4-wee-tools-pro-1.0.5.exe)", settings.WeeToolsExePath),
            ValidateBinaryDump("weeToolsNorBin", "Dump NOR (.bin)", settings.WeeToolsNorBinPath, ExpectedNorBinSize, "32 MB"),
            ValidateBinaryDump("weeToolsSysconBin", "Dump Syscon (.bin)", settings.WeeToolsSysconBinPath, ExpectedSysconBinSize, "512 KB")
        };

        var validCount = items.Count(i => i.Exists && i.SizeValid);
        var allTeensyValid = items.Take(3).All(i => i.Exists && i.SizeValid);
        var allWeeToolsValid = items.Skip(3).Take(3).All(i => i.Exists && i.SizeValid);

        return new AssetValidationReport(items, validCount, items.Count, allTeensyValid, allWeeToolsValid);
    }

    private static FileValidationItem ValidateExecutable(string key, string label, string path)
    {
        if (!TryOpenExistingFile(path, out var fullPath, out var size, out var missingItem))
            return missingItem with { Key = key, Label = label };

        var isPe = false;
        try
        {
            Span<byte> magic = stackalloc byte[2];
            using var fs = File.OpenRead(fullPath);
            if (fs.Read(magic) == 2)
                isPe = magic[0] == (byte)'M' && magic[1] == (byte)'Z';
        }
        catch
        {
            isPe = false;
        }

        var note = isPe
            ? $"OK · {FormatSize(size)}"
            : "Arquivo encontrado, mas não parece um executável Windows válido (MZ).";

        return new FileValidationItem(key, label, fullPath, true, size, isPe, note);
    }

    private static FileValidationItem ValidateIntelHex(string key, string label, string path)
    {
        if (!TryOpenExistingFile(path, out var fullPath, out var size, out var missingItem))
            return missingItem with { Key = key, Label = label };

        var validHex = false;
        try
        {
            using var reader = new StreamReader(fullPath);
            int ch;
            while ((ch = reader.Read()) != -1)
            {
                if (char.IsWhiteSpace((char)ch) || ch == '\uFEFF')
                    continue;
                validHex = ch == ':';
                break;
            }
        }
        catch
        {
            validHex = false;
        }

        var note = validHex
            ? $"Intel HEX válido · {FormatSize(size)}"
            : "Arquivo encontrado, mas o cabeçalho não está em formato Intel HEX (':').";

        return new FileValidationItem(key, label, fullPath, true, size, validHex, note);
    }

    private static FileValidationItem ValidateBinaryDump(
        string key,
        string label,
        string path,
        long expectedBytes,
        string friendlyExpected)
    {
        if (!TryOpenExistingFile(path, out var fullPath, out var size, out var missingItem))
            return missingItem with { Key = key, Label = label };

        var sizeValid = size == expectedBytes;
        var note = sizeValid
            ? $"Tamanho exato ({friendlyExpected} · {size:N0} bytes)"
            : $"Tamanho inesperado: {FormatSize(size)} (esperado exato: {friendlyExpected} / {expectedBytes:N0} bytes).";

        return new FileValidationItem(key, label, fullPath, true, size, sizeValid, note);
    }

    private static bool TryOpenExistingFile(
        string path,
        out string fullPath,
        out long sizeBytes,
        out FileValidationItem errorResult)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            fullPath = string.Empty;
            sizeBytes = 0;
            errorResult = new FileValidationItem(string.Empty, string.Empty, string.Empty, false, 0, false, "Caminho não configurado.");
            return false;
        }

        try
        {
            fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
            {
                sizeBytes = 0;
                errorResult = new FileValidationItem(string.Empty, string.Empty, fullPath, false, 0, false, "Arquivo não encontrado.");
                return false;
            }

            sizeBytes = new FileInfo(fullPath).Length;
            if (sizeBytes <= 0)
            {
                errorResult = new FileValidationItem(string.Empty, string.Empty, fullPath, true, 0, false, "Arquivo está vazio (0 bytes).");
                return false;
            }

            errorResult = default!;
            return true;
        }
        catch (Exception ex)
        {
            fullPath = path;
            sizeBytes = 0;
            errorResult = new FileValidationItem(string.Empty, string.Empty, path, false, 0, false, $"Caminho inválido: {ex.Message}");
            return false;
        }
    }

    public static string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024)
            return $"{bytes / (1024.0 * 1024.0):0.##} MB";
        if (bytes >= 1024)
            return $"{bytes / 1024.0:0.#} KB";
        return $"{bytes} B";
    }
}
