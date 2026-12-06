namespace Nexus.Core;

public enum SessionState
{
    Idle,
    Preparing,
    Streaming,
    GracePeriod,
    Restoring,
    Verifying,
    Dirty,
    Failed,
}

/// <summary>Display topology plus audio defaults: what Nexus saves and restores.</summary>
public sealed record DesktopSnapshot(TopologySnapshot Topology, AudioSnapshot Audio)
{
    public bool HasVirtualDisplay => Topology.Displays.Any(d => d.Active && d.IsVirtual);

    public bool HasPhysicalDisplay => Topology.Displays.Any(d => d.Active && !d.IsVirtual);

    public bool IsComplete => Topology.Error is null && Audio.Error is null;
}

/// <summary>One streaming session as persisted in the session table.</summary>
public sealed class SessionRecord
{
    public long Id { get; set; }

    public SessionState State { get; set; }

    public string Kind { get; set; } = "stream";

    public string? ClientName { get; set; }

    public string? ClientId { get; set; }

    public DateTimeOffset StartedAt { get; set; }

    public DateTimeOffset? EndedAt { get; set; }

    /// <summary>The desktop to return to. Frozen when the session starts.</summary>
    public DesktopSnapshot? PreSession { get; set; }

    public bool Dirty { get; set; }

    public string? FailureReason { get; set; }
}

public sealed record NexusSettings
{
    public int GraceSeconds { get; init; } = 20;

    public string StreamingAudioDevice { get; init; } = "Steam Streaming Speakers";

    public bool ConsoleModeEnabled { get; init; } = true;

    /// <summary>When true, display, audio and power changes are logged but not applied.</summary>
    public bool DryRun { get; init; } = true;

    public string EmergencyHotkey { get; init; } = "Ctrl+Alt+Shift+R";

    public TimeSpan GracePeriod => TimeSpan.FromSeconds(Math.Clamp(GraceSeconds, 0, 120));
}

public interface IDisplayController
{
    Task<TopologySnapshot> CaptureAsync(CancellationToken cancel = default);

    /// <summary>Virtual display primary, physical displays off.</summary>
    Task IsolateAsync(CancellationToken cancel);

    /// <summary>True when only virtual displays are active.</summary>
    Task<bool> IsIsolatedAsync(CancellationToken cancel = default);

    Task<bool> IsVirtualDisplayActiveAsync(CancellationToken cancel = default);

    Task RestoreAsync(TopologySnapshot target, CancellationToken cancel = default);

    /// <summary>Last resort: make sure at least one physical display is on.</summary>
    Task ApplySafetyNetAsync(CancellationToken cancel = default);
}

public interface IAudioController
{
    Task<AudioSnapshot> CaptureAsync(CancellationToken cancel = default);

    Task SetStreamingDefaultsAsync(string deviceName, CancellationToken cancel = default);

    Task RestoreAsync(AudioSnapshot target, CancellationToken cancel = default);
}

public interface IPowerController
{
    Task SetHighPerformanceAsync(CancellationToken cancel = default);

    Task SetActiveAsync(string? schemeGuid, CancellationToken cancel = default);
}

public interface IStateStore
{
    DesktopSnapshot? LoadBaseline();

    void SaveBaseline(DesktopSnapshot snapshot);

    long CreateSession(SessionRecord session);

    void UpdateSession(SessionRecord session);

    SessionRecord? LoadLatestDirtySession();

    SessionRecord? LoadLatestSession();

    void AppendEvent(long? sessionId, string kind, object? detail = null);

    NexusSettings LoadSettings();

    void SaveSettings(NexusSettings settings);
}

public enum DelayPurpose
{
    Grace,
    Poll,
    Verify,
}

/// <summary>Waits, so tests can control time per purpose.</summary>
public interface IDelay
{
    Task DelayAsync(TimeSpan duration, DelayPurpose purpose, CancellationToken cancel = default);
}

public sealed class SystemDelay : IDelay
{
    public Task DelayAsync(TimeSpan duration, DelayPurpose purpose, CancellationToken cancel = default) =>
        Task.Delay(duration, cancel);
}
