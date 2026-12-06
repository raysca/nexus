using System.Buffers.Binary;
using System.Text.Json;

namespace Nexus.Core;

/// <summary>A request to the User Agent over its named pipe.</summary>
/// <param name="Type">status, restore, signal, hook, set-console-mode.</param>
public sealed record PipeRequest(
    string Type,
    string? Signal = null,
    string? ClientName = null,
    string? Verb = null,
    Dictionary<string, string?>? Env = null,
    bool? Enabled = null);

public sealed record AgentStatus(
    string State,
    long? SessionId,
    string? ClientName,
    DateTimeOffset? SessionStartedAt,
    string? LastRestoreResult,
    bool ConsoleModeEnabled,
    bool DryRun);

public sealed record PipeResponse(bool Ok, string? Error = null, AgentStatus? Status = null);

/// <summary>Length-prefixed JSON messages: a 4-byte little-endian length, then UTF-8 JSON.</summary>
public static class PipeProtocol
{
    public const int MaxMessageBytes = 1024 * 1024;

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    /// <summary>Pipe name for one user, so each signed-in user has their own agent.</summary>
    public static string PipeName(string userSid) => $"nexus-agent-{userSid}";

    public static async Task WriteAsync<T>(Stream stream, T message, CancellationToken cancel = default)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(message, Json);
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, cancel).ConfigureAwait(false);
        await stream.WriteAsync(body, cancel).ConfigureAwait(false);
        await stream.FlushAsync(cancel).ConfigureAwait(false);
    }

    public static async Task<T?> ReadAsync<T>(Stream stream, CancellationToken cancel = default)
    {
        var header = new byte[4];
        if (!await ReadExactlyOrEndAsync(stream, header, cancel).ConfigureAwait(false))
        {
            return default;
        }

        int length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > MaxMessageBytes)
        {
            throw new InvalidDataException($"Bad message length {length}.");
        }

        var body = new byte[length];
        if (!await ReadExactlyOrEndAsync(stream, body, cancel).ConfigureAwait(false))
        {
            throw new EndOfStreamException("Pipe closed in the middle of a message.");
        }

        return JsonSerializer.Deserialize<T>(body, Json);
    }

    private static async Task<bool> ReadExactlyOrEndAsync(Stream stream, byte[] buffer, CancellationToken cancel)
    {
        int read = 0;
        while (read < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(read), cancel).ConfigureAwait(false);
            if (n == 0)
            {
                return false;
            }

            read += n;
        }

        return true;
    }
}
