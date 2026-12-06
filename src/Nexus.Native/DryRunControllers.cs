using Nexus.Core;

namespace Nexus.Native;

/// <summary>
/// Reads the real display topology but only logs the changes it would make. Used until the Milestone 1.2
/// engine lands, and afterwards whenever the DryRun setting is on.
/// </summary>
public sealed class DryRunDisplayController(ILog log) : IDisplayController
{
    public Task<TopologySnapshot> CaptureAsync(CancellationToken cancel = default) => Task.FromResult(TopologyReader.Capture());

    public Task IsolateAsync(CancellationToken cancel)
    {
        log.Info("dry run: would make the virtual display primary and turn physical displays off");
        return Task.CompletedTask;
    }

    public Task<bool> IsIsolatedAsync(CancellationToken cancel = default)
    {
        var displays = TopologyReader.Capture().Displays;
        return Task.FromResult(displays.Count > 0 && displays.All(d => d.IsVirtual));
    }

    public Task<bool> IsVirtualDisplayActiveAsync(CancellationToken cancel = default) =>
        Task.FromResult(TopologyReader.Capture().Displays.Any(d => d.IsVirtual));

    public Task RestoreAsync(TopologySnapshot target, CancellationToken cancel = default)
    {
        log.Info("dry run: would restore displays", new { displays = target.Displays.Select(d => new { d.Key, d.FriendlyName, d.Primary }) });
        return Task.CompletedTask;
    }

    public Task ApplySafetyNetAsync(CancellationToken cancel = default)
    {
        log.Info("dry run: would apply the physical display safety net");
        return Task.CompletedTask;
    }
}

public sealed class DryRunAudioController(ILog log) : IAudioController
{
    public Task<AudioSnapshot> CaptureAsync(CancellationToken cancel = default) => Task.FromResult(AudioReader.Capture());

    public Task SetStreamingDefaultsAsync(string deviceName, CancellationToken cancel = default)
    {
        log.Info("dry run: would set all render roles to the streaming device", new { deviceName });
        return Task.CompletedTask;
    }

    public Task RestoreAsync(AudioSnapshot target, CancellationToken cancel = default)
    {
        log.Info("dry run: would restore audio defaults", new { endpoints = target.Endpoints.Select(e => new { e.Flow, e.Role, e.FriendlyName }) });
        return Task.CompletedTask;
    }
}

public sealed class DryRunPowerController(ILog log) : IPowerController
{
    public Task SetHighPerformanceAsync(CancellationToken cancel = default)
    {
        log.Info("dry run: would switch to the High Performance power plan");
        return Task.CompletedTask;
    }

    public Task SetActiveAsync(string? schemeGuid, CancellationToken cancel = default)
    {
        log.Info("dry run: would restore the power plan", new { schemeGuid });
        return Task.CompletedTask;
    }
}
