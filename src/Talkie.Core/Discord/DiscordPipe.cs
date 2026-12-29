using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Talkie.Discord;

/// <summary>Discord refused a request.</summary>
public sealed class DiscordException(int code, string message) : Exception(message) { public int Code => code; }

/// <summary>
/// Discord's documented local connection for other programs (RPC over a named pipe): frames of a type, a length and JSON.
/// https://docs.discord.com/developers/topics/rpc
/// </summary>
sealed partial class DiscordPipe : IDisposable
{
    const int Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4, Pipes = 10;

    [LibraryImport("kernel32")] private static partial int GetNamedPipeServerProcessId(SafeHandle pipe, out uint pid);

    readonly NamedPipeClientStream _pipe;
    readonly SemaphoreSlim _writing = new(1);
    readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement>> _open = new();
    readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    int _nonce;

    /// <summary>Name and content of everything Discord reports by itself. Raised on a background thread, in order.</summary>
    public event Action<string, JsonElement>? Event;
    public Task Closed => _closed.Task;
    public int ProcessId { get; }

    DiscordPipe(NamedPipeClientStream pipe)
    {
        _pipe = pipe;
        ProcessId = GetNamedPipeServerProcessId(pipe.SafePipeHandle, out var pid) != 0 ? (int)pid : 0;
    }

    /// <summary>Finds a running Discord that accepts the application. Null when none is running.</summary>
    /// <param name="only">Restricts the search to one pipe, for tests.</param>
    public static async Task<DiscordPipe?> Connect(string clientId, int? only, CancellationToken cancel)
    {
        DiscordException? refused = null;
        // Listed, not probed: asking for a pipe by name would already open a connection to it.
        var present = Directory.EnumerateFiles(@"\\.\pipe\").Select(Path.GetFileName).ToHashSet();
        for (var i = only ?? 0; i <= (only ?? Pipes - 1); i++)
        {
            var name = "discord-ipc-" + i;
            if (!present.Contains(name)) continue;
            var stream = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
            DiscordPipe? pipe = null;
            try
            {
                await stream.ConnectAsync(2000, cancel);
                pipe = new DiscordPipe(stream);
                await pipe.Write(Handshake, new JsonObject { ["v"] = 1, ["client_id"] = clientId }, cancel);
                var (kind, body) = await pipe.Read(cancel).WaitAsync(TimeSpan.FromSeconds(10), cancel);
                if (kind == Close) { refused = new(Number(body, "code"), Text(body, "message") ?? "?"); pipe.Dispose(); continue; }
                _ = Task.Run(pipe.Loop, CancellationToken.None);
                return pipe;
            }
            catch (Exception e) when (e is IOException or TimeoutException or UnauthorizedAccessException or EndOfStreamException) { pipe?.Dispose(); stream.Dispose(); }
        }
        return refused == null ? null : throw refused;
    }

    public async Task<JsonElement> Call(string command, JsonObject? args, CancellationToken cancel, string? name = null, int seconds = 10)
    {
        var nonce = Interlocked.Increment(ref _nonce).ToString();
        var answer = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _open[nonce] = answer;
        try
        {
            var message = new JsonObject { ["cmd"] = command, ["args"] = args ?? [], ["nonce"] = nonce };
            if (name != null) message["evt"] = name;
            await Write(Frame, message, cancel);
            return await answer.Task.WaitAsync(TimeSpan.FromSeconds(seconds), cancel);
        }
        finally { _open.TryRemove(nonce, out _); }
    }

    async Task Loop()
    {
        try
        {
            while (true)
            {
                var (kind, body) = await Read(CancellationToken.None);
                if (kind == Close) break;
                if (kind == Ping) { await Write(Pong, JsonNode.Parse(body.GetRawText())!, CancellationToken.None); continue; }
                if (kind != Frame) continue;
                var data = body.TryGetProperty("data", out var d) ? d : default;
                if (Text(body, "nonce") is { } nonce)
                {
                    if (!_open.TryRemove(nonce, out var answer)) continue;
                    if (Text(body, "evt") == "ERROR") answer.TrySetException(new DiscordException(Number(data, "code"), Text(data, "message") ?? "?"));
                    else answer.TrySetResult(data);
                }
                else if (Text(body, "evt") is { } evt) Event?.Invoke(evt, data);
            }
        }
        catch (Exception e) when (e is IOException or EndOfStreamException or ObjectDisposedException or JsonException or InvalidOperationException or OperationCanceledException) { }
        finally
        {
            foreach (var o in _open.Values) o.TrySetException(new IOException("Discord closed the connection."));
            _closed.TrySetResult();
        }
    }

    async Task Write(int kind, JsonNode body, CancellationToken cancel)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(body);
        var frame = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, kind);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), json.Length);
        json.CopyTo(frame, 8);
        await _writing.WaitAsync(cancel);
        // One frame, one write: Discord does not reassemble a header sent on its own.
        try { await _pipe.WriteAsync(frame, cancel); }
        finally { _writing.Release(); }
    }

    async Task<(int Kind, JsonElement Body)> Read(CancellationToken cancel)
    {
        var head = new byte[8];
        await _pipe.ReadExactlyAsync(head, cancel);
        var length = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(4));
        if (length is < 0 or > 16 << 20) throw new IOException("Discord sent something unexpected.");
        var body = new byte[length];
        await _pipe.ReadExactlyAsync(body, cancel);
        using var doc = JsonDocument.Parse(length == 0 ? "{}"u8.ToArray() : body);
        return (BinaryPrimitives.ReadInt32LittleEndian(head), doc.RootElement.Clone());
    }

    public static string? Text(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.String => v.GetString(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;
    public static int Number(JsonElement e, string name) => int.TryParse(Text(e, name), out var n) ? n : 0;

    public void Dispose()
    {
        _pipe.Dispose();
        _closed.TrySetResult();
    }
}
