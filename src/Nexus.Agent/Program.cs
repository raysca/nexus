using System.Diagnostics;
using Nexus.Core;

namespace Nexus.Agent;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        using var mutex = new Mutex(initiallyOwned: true, @"Local\Nexus.Agent", out bool firstInstance);
        if (!firstInstance)
        {
            // Another agent already runs in this user session.
            return 0;
        }

        var paths = AgentPaths.Default();
        var log = new JsonLineFileLog(paths.LogDirectory, "agent");
        log.Info("agent starting", new { version = typeof(Program).Assembly.GetName().Version?.ToString(), args, pid = Environment.ProcessId });

        try
        {
            if (!args.Contains("--no-autostart", StringComparer.OrdinalIgnoreCase))
            {
                AutoStart.EnsureRegistered(log);
            }

            ApplicationConfiguration.Initialize();
            using var host = new AgentHost(paths, log);
            host.Start();

            LogMemory(log, "after start");
            _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => LogMemory(log, "30 s after start"), TaskScheduler.Default);

            Application.Run(new TrayContext(host, paths, log));
            log.Info("agent exiting");
            return 0;
        }
        catch (Exception ex)
        {
            log.Error("agent crashed", new { error = ex.ToString() });
            return 1;
        }
    }

    private static void LogMemory(ILog log, string when)
    {
        using var process = Process.GetCurrentProcess();
        process.Refresh();
        var mb = process.WorkingSet64 / (1024.0 * 1024.0);
        log.Write(mb > 40 ? "warn" : "info", "agent working set", new { when, megabytes = Math.Round(mb, 1), targetMegabytes = 40 });
    }
}

internal sealed record AgentPaths(string DataDirectory, string LogDirectory, string DatabasePath)
{
    public static AgentPaths Default()
    {
        var data = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Nexus");
        return new AgentPaths(data, Path.Combine(data, "logs"), Path.Combine(data, "nexus.db"));
    }
}
