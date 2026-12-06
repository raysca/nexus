using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Nexus.Hook;

// nexus-hook.exe is registered as Apollo's global prep command (DO and UNDO).
// A failing prep command aborts the stream, so this program must never fail:
// every path returns exit code 0, and it must finish within 200 ms.
//
//   nexus-hook probe do     Task 0: log the call and its environment, then exit.
//   nexus-hook probe undo
//
// do / undo forwarding to the User Agent arrives in Milestone 1.3.
//
//   nexus-hook agent ...    Manual testing: send status, restore or signal requests to the User Agent.

var started = Stopwatch.GetTimestamp();

// Manual testing against the User Agent; never registered in Apollo.
if (args.Length > 0 && args[0].Equals("agent", StringComparison.OrdinalIgnoreCase))
{
    try
    {
        return await AgentClient.RunAsync(args);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine($"Could not reach the Nexus agent: {ex.Message}");
        return 1;
    }
}

try
{
    var mode = args.Length > 0 ? args[0].ToLowerInvariant() : "";
    var verb = args.Length > 1 ? args[1].ToLowerInvariant() : (mode is "do" or "undo" ? mode : "unknown");
    ProbeLog.Append(verb, args, started);
}
catch (Exception ex)
{
    ProbeLog.TryWriteError(ex);
}

return 0;

namespace Nexus.Hook
{
    internal static class ProbeLog
    {
        /// <summary>
        /// ProgramData, not LocalAppData: if Apollo runs prep commands as SYSTEM rather than as the
        /// signed-in user, LocalAppData would point into the system profile and the log would be lost.
        /// </summary>
        public static string Directory =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Nexus", "probe");

        public static void Append(string verb, string[] args, long startedTimestamp)
        {
            var buffer = new MemoryStream();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteString("type", "hook");
                json.WriteString("at", DateTimeOffset.UtcNow.ToString("O"));
                json.WriteString("verb", verb);
                json.WriteStartArray("args");
                foreach (var arg in args)
                {
                    json.WriteStringValue(arg);
                }

                json.WriteEndArray();

                json.WriteNumber("pid", Environment.ProcessId);
                WriteSafe(json, "sessionId", () => Process.GetCurrentProcess().SessionId.ToString());
                WriteSafe(json, "user", ProcessInfo.UserName);
                WriteSafe(json, "integrity", ProcessInfo.IntegrityLevel);
                WriteSafe(json, "parent", ProcessInfo.ParentDescription);
                json.WriteString("workingDirectory", Environment.CurrentDirectory);

                json.WriteStartObject("env");
                var variables = Environment.GetEnvironmentVariables();
                var names = variables.Keys.Cast<object>().Select(k => k.ToString() ?? "").OrderBy(k => k, StringComparer.OrdinalIgnoreCase);
                foreach (var name in names)
                {
                    if (name.StartsWith("APOLLO_", StringComparison.OrdinalIgnoreCase)
                        || name.StartsWith("SUNSHINE_", StringComparison.OrdinalIgnoreCase))
                    {
                        json.WriteString(name, variables[name]?.ToString());
                    }
                }

                json.WriteEndObject();

                json.WriteNumber("elapsedMs", Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds);
                json.WriteEndObject();
            }

            buffer.WriteByte((byte)'\n');
            AppendLine("hooks.jsonl", buffer.ToArray());
        }

        public static void TryWriteError(Exception ex)
        {
            try
            {
                var line = Encoding.UTF8.GetBytes(
                    JsonSerializer.Serialize(new { type = "hook-error", at = DateTimeOffset.UtcNow.ToString("O"), error = ex.ToString() }) + "\n");
                AppendLine("hooks.jsonl", line);
            }
            catch (Exception)
            {
                // Nothing left to do; the exit code must stay 0.
            }
        }

        private static void WriteSafe(Utf8JsonWriter json, string name, Func<string?> read)
        {
            try
            {
                json.WriteString(name, read());
            }
            catch (Exception ex)
            {
                json.WriteString(name, "error: " + ex.Message);
            }
        }

        private static void AppendLine(string fileName, byte[] line)
        {
            System.IO.Directory.CreateDirectory(Directory);
            var path = Path.Combine(Directory, fileName);

            // DO and UNDO can overlap; retry briefly if another instance holds the file.
            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
                    stream.Write(line);
                    return;
                }
                catch (IOException) when (attempt < 9)
                {
                    Thread.Sleep(10);
                }
            }
        }
    }
}
