using System.Security.Principal;
using Nexus.Core;
using Nexus.Native;
using Nexus.Persistence;

namespace Nexus.Agent;

/// <summary>Wires the orchestrator to the store, the controllers, the pipe server and the baseline monitor.</summary>
internal sealed class AgentHost : IDisposable
{
    private readonly ILog _log;
    private readonly SqliteStateStore _store;
    private readonly PipeServer _pipe;
    private readonly BaselineMonitor _baseline;
    private NexusSettings _settings;

    public AgentHost(AgentPaths paths, ILog log)
    {
        _log = log;
        _store = new SqliteStateStore(paths.DatabasePath);
        _settings = _store.LoadSettings();

        // Milestone 1.1: the native engine is not written yet, so the agent always runs in dry-run mode:
        // it reads the real desktop but only logs the changes it would make.
        if (!_settings.DryRun)
        {
            _log.Warn("DryRun is off in settings, but the real engine arrives in Milestone 1.2; staying in dry-run mode");
        }

        Orchestrator = new SessionOrchestrator(
            new DryRunDisplayController(log),
            new DryRunAudioController(log),
            new DryRunPowerController(log),
            _store,
            new SystemDelay(),
            log,
            () => _settings);

        var userSid = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("No user SID.");
        _pipe = new PipeServer(PipeProtocol.PipeName(userSid), userSid, HandleRequestAsync, log);
        _baseline = new BaselineMonitor(new BaselineTracker(_store, () => Orchestrator.State, log), log);
    }

    public SessionOrchestrator Orchestrator { get; }

    public NexusSettings Settings => _settings;

    public void Start()
    {
        // No Apollo session detection until Milestone 1.3, so assume none is live.
        Orchestrator.RecoverAsync(apolloSessionActive: false).GetAwaiter().GetResult();
        _pipe.Start();
        _baseline.Start();
    }

    public void SetConsoleMode(bool enabled)
    {
        _settings = _settings with { ConsoleModeEnabled = enabled };
        _store.SaveSettings(_settings);
        _log.Info("console mode changed", new { enabled });
    }

    public AgentStatus Status()
    {
        var current = Orchestrator.Current;
        return new AgentStatus(
            Orchestrator.State.ToString(),
            current?.Id,
            current?.ClientName,
            current?.StartedAt,
            Orchestrator.LastRestoreResult,
            _settings.ConsoleModeEnabled,
            DryRun: true);
    }

    private async Task<PipeResponse> HandleRequestAsync(PipeRequest request)
    {
        switch (request.Type.ToLowerInvariant())
        {
            case "status":
                return new PipeResponse(true, Status: Status());

            case "restore":
                await Orchestrator.RestoreNowAsync("requested over the pipe").ConfigureAwait(false);
                return new PipeResponse(true, Status: Status());

            case "set-console-mode" when request.Enabled is { } enabled:
                SetConsoleMode(enabled);
                return new PipeResponse(true, Status: Status());

            case "signal":
                SessionSignal? signal = request.Signal?.ToLowerInvariant() switch
                {
                    "started" => new SessionStarted(DateTimeOffset.UtcNow, request.ClientName),
                    "disconnected" => new ClientDisconnected(DateTimeOffset.UtcNow),
                    "reconnected" => new ClientReconnected(DateTimeOffset.UtcNow),
                    "ended" => new SessionEnded(DateTimeOffset.UtcNow),
                    _ => null,
                };

                if (signal is null)
                {
                    return new PipeResponse(false, "signal must be started, disconnected, reconnected or ended");
                }

                await Orchestrator.HandleAsync(signal).ConfigureAwait(false);
                return new PipeResponse(true, Status: Status());

            default:
                return new PipeResponse(false, $"unknown request type '{request.Type}'");
        }
    }

    public void Dispose()
    {
        _baseline.Dispose();
        _pipe.Dispose();
        _store.Dispose();
    }
}
