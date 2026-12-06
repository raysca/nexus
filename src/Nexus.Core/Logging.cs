using System.Text.Json;

namespace Nexus.Core;

public interface ILog
{
    void Write(string level, string message, object? data = null, long? sessionId = null);
}

public static class LogExtensions
{
    public static void Info(this ILog log, string message, object? data = null, long? sessionId = null) =>
        log.Write("info", message, data, sessionId);

    public static void Warn(this ILog log, string message, object? data = null, long? sessionId = null) =>
        log.Write("warn", message, data, sessionId);

    public static void Error(this ILog log, string message, object? data = null, long? sessionId = null) =>
        log.Write("error", message, data, sessionId);
}

/// <summary>JSON-lines log, one file per day, keeps 14 days.</summary>
public sealed class JsonLineFileLog : ILog
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly string _directory;
    private readonly string _component;
    private readonly object _gate = new();

    public JsonLineFileLog(string directory, string component)
    {
        _directory = directory;
        _component = component;
        Directory.CreateDirectory(directory);
        Prune();
    }

    public void Write(string level, string message, object? data = null, long? sessionId = null)
    {
        var entry = new { at = DateTimeOffset.UtcNow, level, component = _component, sessionId, message, data };
        string line;
        try
        {
            line = JsonSerializer.Serialize(entry, Json);
        }
        catch (Exception ex)
        {
            line = JsonSerializer.Serialize(new { at = DateTimeOffset.UtcNow, level, component = _component, sessionId, message, data = "unserialisable: " + ex.Message }, Json);
        }

        var path = Path.Combine(_directory, $"nexus-{DateTime.UtcNow:yyyyMMdd}.jsonl");
        lock (_gate)
        {
            try
            {
                File.AppendAllText(path, line + Environment.NewLine);
            }
            catch (IOException)
            {
                // Logging must never take the agent down.
            }
        }
    }

    private void Prune()
    {
        try
        {
            foreach (var file in Directory.GetFiles(_directory, "nexus-*.jsonl"))
            {
                if (File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddDays(-14))
                {
                    File.Delete(file);
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
