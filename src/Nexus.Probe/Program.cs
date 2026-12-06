using System.Text.Json;
using Nexus.Core;
using Nexus.Native;

// nexus-probe.exe: Task 0 monitor. Records every change to the display topology and the
// default audio endpoints while you run the Apollo scenarios, so they can be lined up
// against the hook calls in hooks.jsonl.
//
//   nexus-probe [--dir <folder>] [--interval <ms>] [--fresh]
//
// While it runs, type a label (for example "2") and press Enter to write a scenario marker.
// Type q and Enter to stop.

var options = ProbeOptions.Parse(args);
Directory.CreateDirectory(options.Directory);
if (options.Fresh)
{
    ProbeFiles.Archive(options.Directory);
}

var json = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
var writer = new ProbeWriter(options.Directory, json);

Console.WriteLine($"nexus-probe writing to {options.Directory}");
Console.WriteLine($"Polling every {options.IntervalMs} ms. Type a scenario label and press Enter to mark it; q to quit.");

using var cancel = new CancellationTokenSource();
var monitor = Task.Run(() => RunMonitor(writer, options.IntervalMs, cancel.Token));

while (true)
{
    var line = Console.ReadLine();
    if (line is null || line.Trim().Equals("q", StringComparison.OrdinalIgnoreCase))
    {
        break;
    }

    if (line.Trim().Length > 0)
    {
        writer.Marker(line.Trim());
        Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] marker: {line.Trim()}");
    }
}

cancel.Cancel();
await monitor;
return 0;

static async Task RunMonitor(ProbeWriter writer, int intervalMs, CancellationToken cancel)
{
    string? lastTopology = null;
    string? lastAudio = null;

    while (!cancel.IsCancellationRequested)
    {
        try
        {
            var topology = TopologyReader.Capture();
            var topologyKey = writer.Fingerprint(topology with { CapturedAt = default });
            if (topologyKey != lastTopology)
            {
                writer.Topology(topology, lastTopology is null ? "start" : "change");
                Report.Topology(topology);
                lastTopology = topologyKey;
            }

            var audio = AudioReader.Capture();
            var audioKey = writer.Fingerprint(audio with { CapturedAt = default });
            if (audioKey != lastAudio)
            {
                writer.Audio(audio, lastAudio is null ? "start" : "change");
                Report.Audio(audio);
                lastAudio = audioKey;
            }
        }
        catch (Exception ex)
        {
            writer.Error(ex);
            Console.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] error: {ex.Message}");
        }

        try
        {
            await Task.Delay(intervalMs, cancel);
        }
        catch (TaskCanceledException)
        {
            break;
        }
    }
}

internal sealed record ProbeOptions(string Directory, int IntervalMs, bool Fresh)
{
    public static string DefaultDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Nexus", "probe");

    public static ProbeOptions Parse(string[] args)
    {
        string directory = DefaultDirectory;
        int interval = 250;
        bool fresh = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--dir" when i + 1 < args.Length:
                    directory = args[++i];
                    break;
                case "--interval" when i + 1 < args.Length && int.TryParse(args[i + 1], out var ms) && ms >= 50:
                    interval = ms;
                    i++;
                    break;
                case "--fresh":
                    fresh = true;
                    break;
            }
        }

        return new ProbeOptions(directory, interval, fresh);
    }
}

internal sealed class ProbeWriter(string directory, JsonSerializerOptions json)
{
    private readonly object _gate = new();

    public string Fingerprint<T>(T value) => JsonSerializer.Serialize(value, json);

    public void Topology(TopologySnapshot snapshot, string reason) =>
        Append("topology.jsonl", new { type = "topology", reason, at = snapshot.CapturedAt, snapshot });

    public void Audio(AudioSnapshot snapshot, string reason) =>
        Append("audio.jsonl", new { type = "audio", reason, at = snapshot.CapturedAt, snapshot });

    public void Marker(string label) =>
        Append("markers.jsonl", new { type = "marker", at = DateTimeOffset.UtcNow, label });

    public void Error(Exception ex) =>
        Append("markers.jsonl", new { type = "probe-error", at = DateTimeOffset.UtcNow, error = ex.ToString() });

    private void Append(string fileName, object entry)
    {
        var line = JsonSerializer.Serialize(entry, json) + Environment.NewLine;
        lock (_gate)
        {
            File.AppendAllText(Path.Combine(directory, fileName), line);
        }
    }
}

internal static class ProbeFiles
{
    /// <summary>Moves earlier logs into an archive folder so a new run starts clean.</summary>
    public static void Archive(string directory)
    {
        var files = Directory.GetFiles(directory, "*.jsonl");
        if (files.Length == 0)
        {
            return;
        }

        var archive = Path.Combine(directory, $"archive-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(archive);
        foreach (var file in files)
        {
            File.Move(file, Path.Combine(archive, Path.GetFileName(file)));
        }

        Console.WriteLine($"Moved {files.Length} earlier log file(s) to {archive}");
    }
}

internal static class Report
{
    public static void Topology(TopologySnapshot snapshot)
    {
        var stamp = snapshot.CapturedAt.ToLocalTime().ToString("HH:mm:ss.fff");
        if (snapshot.Error is not null)
        {
            Console.WriteLine($"[{stamp}] topology error: {snapshot.Error}");
            return;
        }

        var parts = snapshot.Displays.Select(d =>
            $"{(d.FriendlyName.Length > 0 ? d.FriendlyName : d.Key)} {d.Width}x{d.Height}"
            + (d.Primary ? " primary" : "")
            + (d.IsVirtual ? " virtual" : "")
            + (d.HdrEnabled ? " HDR" : ""));
        Console.WriteLine($"[{stamp}] displays: {string.Join(" | ", parts)}");
    }

    public static void Audio(AudioSnapshot snapshot)
    {
        var stamp = snapshot.CapturedAt.ToLocalTime().ToString("HH:mm:ss.fff");
        if (snapshot.Error is not null)
        {
            Console.WriteLine($"[{stamp}] audio error: {snapshot.Error}");
            return;
        }

        var render = snapshot.Endpoints.Where(e => e.Flow == "render")
            .Select(e => $"{e.Role}={e.FriendlyName ?? "none"}");
        Console.WriteLine($"[{stamp}] audio out: {string.Join(", ", render)}");
    }
}
