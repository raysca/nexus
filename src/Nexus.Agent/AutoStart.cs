using Microsoft.Win32;
using Nexus.Core;

namespace Nexus.Agent;

/// <summary>Starts the agent at user logon through HKCU\Software\Microsoft\Windows\CurrentVersion\Run.</summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NexusAgent";

    public static void EnsureRegistered(ILog log)
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe))
            {
                return;
            }

            var command = $"\"{exe}\"";
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, writable: true);
            if (!string.Equals(key.GetValue(ValueName) as string, command, StringComparison.OrdinalIgnoreCase))
            {
                key.SetValue(ValueName, command);
                log.Info("registered to start at logon", new { command });
            }
        }
        catch (Exception ex)
        {
            log.Warn("could not register start at logon", new { error = ex.Message });
        }
    }

    public static void Unregister(ILog log)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
            key?.DeleteValue(ValueName, throwOnMissingValue: false);
        }
        catch (Exception ex)
        {
            log.Warn("could not remove start at logon", new { error = ex.Message });
        }
    }
}
