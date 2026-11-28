using System.Globalization;
using System.Net.Sockets;
using System.Text;

namespace PS4Revert.Modules.Teensy;

/// <summary>
/// Communicates with Teensy Loader 1.58 over its local TCP remote-control interface (127.0.0.1:3149).
/// </summary>
public sealed class TeensyRemoteClient : ITeensyRemoteClient
{
    public const int DefaultPort = 3149;
    private readonly string _host;
    private readonly int _port;

    public TeensyRemoteClient(string host = "127.0.0.1", int port = DefaultPort)
    {
        _host = host;
        _port = port;
    }

    public async Task<TeensyStatus> GetStatusAsync(CancellationToken ct = default)
    {
        var lines = await ExecuteSessionAsync(async (writer, reader, token) =>
        {
            await writer.WriteAsync("status\n".AsMemory(), token).ConfigureAwait(false);
            var collected = new List<string>();
            while (true)
            {
                var line = await ReadLineWithTimeoutAsync(reader, token).ConfigureAwait(false);
                if (line is null || string.Equals(line, "EOT", StringComparison.Ordinal))
                    break;
                collected.Add(line);
            }
            return collected;
        }, ct).ConfigureAwait(false);

        return ParseStatus(lines);
    }

    public async Task SetAutoModeAsync(bool enabled, CancellationToken ct = default)
    {
        var cmd = enabled ? "auto:on" : "auto:off";
        await SendExpectOkAsync(cmd, ct).ConfigureAwait(false);
    }

    public async Task LoadHexFileAsync(string hexPath, CancellationToken ct = default)
    {
        var fullPath = Path.GetFullPath(hexPath);
        var dir = Path.GetDirectoryName(fullPath)
            ?? throw new ArgumentException("Caminho de diretório inválido para o arquivo .hex.", nameof(hexPath));

        if (!dir.EndsWith(Path.DirectorySeparatorChar))
            dir += Path.DirectorySeparatorChar;

        var fileName = Path.GetFileName(fullPath);

        await ExecuteSessionAsync(async (writer, reader, token) =>
        {
            await SendSingleCommandExpectOkAsync(writer, reader, $"dir:{dir}", token).ConfigureAwait(false);
            await SendSingleCommandExpectOkAsync(writer, reader, $"file:{fileName}", token).ConfigureAwait(false);
            return true;
        }, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Parses the key:value lines emitted by Teensy Loader's `status` command.
    /// </summary>
    public static TeensyStatus ParseStatus(IEnumerable<string> lines)
    {
        var dir = string.Empty;
        var file = string.Empty;
        var readable = false;
        var autoMode = false;
        var online = false;
        var onlineCount = 0;
        var offlineCount = 0;
        var state = 0;
        var codeSize = 0;

        foreach (var raw in lines)
        {
            if (string.IsNullOrWhiteSpace(raw))
                continue;

            var colon = raw.IndexOf(':');
            if (colon <= 0)
                continue;

            var key = raw[..colon].Trim();
            var value = raw[(colon + 1)..].Trim();

            switch (key)
            {
                case "dir":
                    dir = value;
                    break;
                case "file":
                    file = value;
                    break;
                case "readable":
                    readable = value == "1";
                    break;
                case "auto":
                    autoMode = value == "1";
                    break;
                case "online":
                    online = value == "1";
                    break;
                case "online_count":
                    int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out onlineCount);
                    break;
                case "offline_count":
                    int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out offlineCount);
                    break;
                case "state":
                    int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out state);
                    break;
                case "code_size":
                    int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out codeSize);
                    break;
            }
        }

        return new TeensyStatus(dir, file, readable, autoMode, online, onlineCount, offlineCount, state, codeSize);
    }

    private Task SendExpectOkAsync(string command, CancellationToken ct) =>
        ExecuteSessionAsync(async (writer, reader, token) =>
        {
            await SendSingleCommandExpectOkAsync(writer, reader, command, token).ConfigureAwait(false);
            return true;
        }, ct);

    private static async Task SendSingleCommandExpectOkAsync(
        StreamWriter writer,
        StreamReader reader,
        string command,
        CancellationToken ct)
    {
        await writer.WriteAsync($"{command}\n".AsMemory(), ct).ConfigureAwait(false);
        var reply = await ReadLineWithTimeoutAsync(reader, ct).ConfigureAwait(false);
        if (reply is null || !reply.StartsWith("Ok", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Teensy Loader recusou o comando '{command}': '{reply ?? "sem resposta"}'.");
        }
    }

    private async Task<T> ExecuteSessionAsync<T>(
        Func<StreamWriter, StreamReader, CancellationToken, Task<T>> action,
        CancellationToken ct)
    {
        using var client = new TcpClient();
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(2));

        await client.ConnectAsync(_host, _port, timeoutCts.Token).ConfigureAwait(false);

        using var stream = client.GetStream();
        using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

        // Teensy Loader emits its banner line immediately upon accepting a TCP connection.
        _ = await ReadLineWithTimeoutAsync(reader, timeoutCts.Token).ConfigureAwait(false);

        return await action(writer, reader, timeoutCts.Token).ConfigureAwait(false);
    }

    private static async Task<string?> ReadLineWithTimeoutAsync(StreamReader reader, CancellationToken ct)
    {
        return await reader.ReadLineAsync(ct).ConfigureAwait(false);
    }
}
