using System.Text.Json;

namespace Nexus.Core.Tests;

internal static class Desktops
{
    public static DisplayInfo Physical(string name, uint target, bool primary, int x = 0, bool hdr = false) => new(
        AdapterLuid: "00000000000ABCDE",
        TargetId: target,
        SourceId: target,
        MonitorDevicePath: $@"\\?\DISPLAY#{name}#{target}",
        FriendlyName: name,
        AdapterDevicePath: @"\\?\PCI#GPU",
        GdiDeviceName: $@"\\.\DISPLAY{target}",
        OutputTechnology: 10,
        IsVirtual: false,
        Active: true,
        Primary: primary,
        PositionX: x,
        PositionY: 0,
        Width: 3840,
        Height: 2160,
        RefreshNumerator: 120,
        RefreshDenominator: 1,
        Rotation: 1,
        Scaling: 1,
        HdrSupported: true,
        HdrEnabled: hdr);

    public static DisplayInfo Virtual() => new(
        AdapterLuid: "0000000000099999",
        TargetId: 7,
        SourceId: 7,
        MonitorDevicePath: @"\\?\DISPLAY#SMKD1CE#7",
        FriendlyName: "SudoVDA",
        AdapterDevicePath: @"\\?\ROOT#SudoMaker",
        GdiDeviceName: @"\\.\DISPLAY9",
        OutputTechnology: 16,
        IsVirtual: true,
        Active: true,
        Primary: true,
        PositionX: 0,
        PositionY: 0,
        Width: 1280,
        Height: 800,
        RefreshNumerator: 90,
        RefreshDenominator: 1,
        Rotation: 1,
        Scaling: 1,
        HdrSupported: false,
        HdrEnabled: false);

    public static TopologySnapshot Topology(params DisplayInfo[] displays) =>
        new(DateTimeOffset.UtcNow, "10.0.26100", displays, "381b4222-f694-41f0-9685-ff5bb260df2e", null);

    public static AudioSnapshot Audio(string renderId, string renderName) => new(DateTimeOffset.UtcNow,
    [
        new AudioEndpoint("render", "console", renderId, renderName),
        new AudioEndpoint("render", "multimedia", renderId, renderName),
        new AudioEndpoint("render", "communications", renderId, renderName),
        new AudioEndpoint("capture", "console", "mic", "Microphone"),
        new AudioEndpoint("capture", "multimedia", "mic", "Microphone"),
        new AudioEndpoint("capture", "communications", "mic", "Microphone"),
    ], null);

    /// <summary>Two physical monitors, the TV primary with HDR on, speakers as default output.</summary>
    public static DesktopSnapshot Home() => new(
        Topology(Physical("LG TV", 1, primary: true, hdr: true), Physical("Dell", 2, primary: false, x: 3840)),
        Audio("speakers", "Speakers"));

    public static DesktopSnapshot Streaming() => new(
        Topology(Virtual()) with { PowerPlan = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c" },
        Audio("steam", "Steam Streaming Speakers"));
}

internal sealed class FakeDisplay(FakeDesktop desktop) : IDisplayController
{
    public int IsolateCalls { get; private set; }

    public int RestoreCalls { get; private set; }

    public int SafetyNetCalls { get; private set; }

    public bool FailIsolation { get; set; }

    /// <summary>Restores that do nothing, to simulate Windows undoing them.</summary>
    public int IneffectiveRestores { get; set; }

    public Action? OnIsolate { get; set; }

    public Task<TopologySnapshot> CaptureAsync(CancellationToken cancel = default) => Task.FromResult(desktop.Current.Topology);

    public Task IsolateAsync(CancellationToken cancel)
    {
        IsolateCalls++;
        OnIsolate?.Invoke();
        if (FailIsolation)
        {
            throw new InvalidOperationException("virtual display never appeared");
        }

        desktop.Current = desktop.Current with { Topology = Desktops.Streaming().Topology };
        return Task.CompletedTask;
    }

    public Task<bool> IsIsolatedAsync(CancellationToken cancel = default) =>
        Task.FromResult(desktop.Current.HasVirtualDisplay && !desktop.Current.HasPhysicalDisplay);

    public Task<bool> IsVirtualDisplayActiveAsync(CancellationToken cancel = default) =>
        Task.FromResult(desktop.Current.HasVirtualDisplay);

    public Task RestoreAsync(TopologySnapshot target, CancellationToken cancel = default)
    {
        RestoreCalls++;
        if (IneffectiveRestores > 0)
        {
            IneffectiveRestores--;
            return Task.CompletedTask;
        }

        desktop.Current = desktop.Current with { Topology = target };
        return Task.CompletedTask;
    }

    public Task ApplySafetyNetAsync(CancellationToken cancel = default)
    {
        SafetyNetCalls++;
        return Task.CompletedTask;
    }
}

internal sealed class FakeAudio(FakeDesktop desktop) : IAudioController
{
    public int RestoreCalls { get; private set; }

    public Task<AudioSnapshot> CaptureAsync(CancellationToken cancel = default) => Task.FromResult(desktop.Current.Audio);

    public Task SetStreamingDefaultsAsync(string deviceName, CancellationToken cancel = default)
    {
        desktop.Current = desktop.Current with { Audio = Desktops.Streaming().Audio };
        return Task.CompletedTask;
    }

    public Task RestoreAsync(AudioSnapshot target, CancellationToken cancel = default)
    {
        RestoreCalls++;
        desktop.Current = desktop.Current with { Audio = target };
        return Task.CompletedTask;
    }
}

internal sealed class FakePower(FakeDesktop desktop) : IPowerController
{
    public Task SetHighPerformanceAsync(CancellationToken cancel = default) => Task.CompletedTask;

    public Task SetActiveAsync(string? schemeGuid, CancellationToken cancel = default)
    {
        desktop.Current = desktop.Current with { Topology = desktop.Current.Topology with { PowerPlan = schemeGuid } };
        return Task.CompletedTask;
    }
}

/// <summary>The simulated machine: what the controllers read and change.</summary>
internal sealed class FakeDesktop
{
    public DesktopSnapshot Current { get; set; } = Desktops.Home();
}

/// <summary>Poll and verify waits finish at once; grace waits finish only when the test releases them.</summary>
internal sealed class FakeDelay : IDelay
{
    private readonly List<TaskCompletionSource> _grace = [];

    public int PendingGraceCount
    {
        get
        {
            lock (_grace)
            {
                return _grace.Count(t => !t.Task.IsCompleted);
            }
        }
    }

    public Task DelayAsync(TimeSpan duration, DelayPurpose purpose, CancellationToken cancel = default)
    {
        if (purpose != DelayPurpose.Grace)
        {
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        cancel.Register(() => tcs.TrySetCanceled(cancel));
        lock (_grace)
        {
            _grace.Add(tcs);
        }

        return tcs.Task;
    }

    public void ReleaseGrace()
    {
        lock (_grace)
        {
            foreach (var tcs in _grace)
            {
                tcs.TrySetResult();
            }
        }
    }
}

/// <summary>In-memory store that copies records on every write, like a real database would.</summary>
internal sealed class InMemoryStore : IStateStore
{
    private static readonly JsonSerializerOptions Json = new();
    private readonly List<SessionRecord> _sessions = [];
    private DesktopSnapshot? _baseline;
    private NexusSettings _settings = new();

    public List<(long? SessionId, string Kind)> Events { get; } = [];

    public IReadOnlyList<SessionRecord> Sessions => _sessions;

    public DesktopSnapshot? LoadBaseline() => _baseline;

    public void SaveBaseline(DesktopSnapshot snapshot) => _baseline = snapshot;

    public long CreateSession(SessionRecord session)
    {
        session.Id = _sessions.Count + 1;
        _sessions.Add(Copy(session));
        return session.Id;
    }

    public void UpdateSession(SessionRecord session) => _sessions[(int)session.Id - 1] = Copy(session);

    public SessionRecord? LoadLatestDirtySession() => _sessions.LastOrDefault(s => s.Dirty) is { } s ? Copy(s) : null;

    public SessionRecord? LoadLatestSession() => _sessions.LastOrDefault() is { } s ? Copy(s) : null;

    public void AppendEvent(long? sessionId, string kind, object? detail = null)
    {
        lock (Events)
        {
            Events.Add((sessionId, kind));
        }
    }

    public NexusSettings LoadSettings() => _settings;

    public void SaveSettings(NexusSettings settings) => _settings = settings;

    private static SessionRecord Copy(SessionRecord session) =>
        JsonSerializer.Deserialize<SessionRecord>(JsonSerializer.Serialize(session, Json), Json)!;
}

internal sealed class ListLog : ILog
{
    public List<string> Messages { get; } = [];

    public void Write(string level, string message, object? data = null, long? sessionId = null)
    {
        lock (Messages)
        {
            Messages.Add($"{level}: {message}");
        }
    }
}

/// <summary>Everything a test needs, wired together.</summary>
internal sealed class Rig
{
    public Rig(InMemoryStore? store = null, FakeDesktop? desktop = null, bool saveBaseline = true)
    {
        Desktop = desktop ?? new FakeDesktop();
        Store = store ?? new InMemoryStore();
        Display = new FakeDisplay(Desktop);
        Audio = new FakeAudio(Desktop);
        Power = new FakePower(Desktop);
        if (saveBaseline && Store.LoadBaseline() is null)
        {
            Store.SaveBaseline(Desktop.Current);
        }

        Orchestrator = new SessionOrchestrator(Display, Audio, Power, Store, Delay, Log, () => Settings);
    }

    public FakeDesktop Desktop { get; }

    public InMemoryStore Store { get; }

    public FakeDisplay Display { get; }

    public FakeAudio Audio { get; }

    public FakePower Power { get; }

    public FakeDelay Delay { get; } = new();

    public ListLog Log { get; } = new();

    public NexusSettings Settings { get; set; } = new();

    public SessionOrchestrator Orchestrator { get; }

    public Task Signal(SessionSignal signal) => Orchestrator.HandleAsync(signal);

    public Task Started(string client = "Steam Deck") => Signal(new SessionStarted(DateTimeOffset.UtcNow, client));

    public Task Disconnected() => Signal(new ClientDisconnected(DateTimeOffset.UtcNow));

    public Task Reconnected() => Signal(new ClientReconnected(DateTimeOffset.UtcNow));

    public Task Ended() => Signal(new SessionEnded(DateTimeOffset.UtcNow));

    /// <summary>Lets the grace timer run out and waits for the restore it triggers.</summary>
    public async Task ExpireGrace()
    {
        var pending = Orchestrator.PendingGrace;
        Delay.ReleaseGrace();
        if (pending is not null)
        {
            await pending.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }

    public bool DesktopIsHome() => DesktopComparer.Compare(Desktops.Home(), Desktop.Current).Count == 0;
}
