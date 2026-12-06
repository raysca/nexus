using System.Diagnostics;
using Nexus.Core;

namespace Nexus.Agent;

/// <summary>Tray icon and menu: status, Console Mode, Restore Desktop Now, logs, exit.</summary>
internal sealed class TrayContext : ApplicationContext
{
    private readonly AgentHost _host;
    private readonly AgentPaths _paths;
    private readonly ILog _log;
    private readonly NotifyIcon _icon;
    private readonly ToolStripMenuItem _status;
    private readonly ToolStripMenuItem _consoleMode;
    private readonly WindowsFormsSynchronizationContext _ui;

    public TrayContext(AgentHost host, AgentPaths paths, ILog log)
    {
        _host = host;
        _paths = paths;
        _log = log;
        _ui = new WindowsFormsSynchronizationContext();

        _status = new ToolStripMenuItem("Nexus: starting") { Enabled = false };
        _consoleMode = new ToolStripMenuItem("Console Mode") { CheckOnClick = true, Checked = host.Settings.ConsoleModeEnabled };
        _consoleMode.CheckedChanged += (_, _) => _host.SetConsoleMode(_consoleMode.Checked);

        var menu = new ContextMenuStrip();
        menu.Items.Add(_status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_consoleMode);
        menu.Items.Add(new ToolStripMenuItem("Restore Desktop Now", null, (_, _) => RestoreNow()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripMenuItem("Open logs folder", null, (_, _) => OpenFolder(_paths.LogDirectory)));
        menu.Items.Add(new ToolStripMenuItem("Exit", null, (_, _) => ExitThread()));

        _icon = new NotifyIcon
        {
            Icon = SystemIcons.Application,
            Text = "Nexus",
            ContextMenuStrip = menu,
            Visible = true,
        };

        _host.Orchestrator.StateChanged += OnStateChanged;
        UpdateStatus();
    }

    private void OnStateChanged(SessionState state) => _ui.Post(_ => UpdateStatus(), null);

    private void UpdateStatus()
    {
        var status = _host.Status();
        var text = $"Nexus: {status.State}" + (status.DryRun ? " (dry run)" : "");
        _status.Text = text;
        _icon.Text = text.Length > 63 ? text[..63] : text;

        if (status.State == nameof(SessionState.Failed))
        {
            _icon.ShowBalloonTip(10000, "Nexus could not restore your desktop", status.LastRestoreResult ?? "See the logs.", ToolTipIcon.Error);
        }
    }

    private void RestoreNow()
    {
        _log.Info("restore requested from the tray");
        _ = Task.Run(() => _host.Orchestrator.RestoreNowAsync("tray"));
    }

    private void OpenFolder(string folder)
    {
        try
        {
            Directory.CreateDirectory(folder);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true })?.Dispose();
        }
        catch (Exception ex)
        {
            _log.Warn("could not open folder", new { folder, error = ex.Message });
        }
    }

    protected override void ExitThreadCore()
    {
        _host.Orchestrator.StateChanged -= OnStateChanged;
        _icon.Visible = false;
        _icon.Dispose();
        base.ExitThreadCore();
    }
}
