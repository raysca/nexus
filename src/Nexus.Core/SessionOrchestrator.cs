namespace Nexus.Core;

/// <summary>
/// Owns one streaming session at a time. Every transition is persisted before Nexus acts on it, so a crash at
/// any point leaves a dirty session that <see cref="RecoverAsync"/> can restore.
/// </summary>
public sealed class SessionOrchestrator
{
    private static readonly TimeSpan IsolationTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan DetachTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan VerifyInterval = TimeSpan.FromSeconds(1);
    private const int VerifyPasses = 3;

    private readonly IDisplayController _display;
    private readonly IAudioController _audio;
    private readonly IPowerController _power;
    private readonly IStateStore _store;
    private readonly IDelay _delay;
    private readonly ILog _log;
    private readonly Func<NexusSettings> _settings;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private CancellationTokenSource? _graceCancel;

    public SessionOrchestrator(
        IDisplayController display,
        IAudioController audio,
        IPowerController power,
        IStateStore store,
        IDelay delay,
        ILog log,
        Func<NexusSettings> settings)
    {
        _display = display;
        _audio = audio;
        _power = power;
        _store = store;
        _delay = delay;
        _log = log;
        _settings = settings;
    }

    public SessionState State { get; private set; } = SessionState.Idle;

    public SessionRecord? Current { get; private set; }

    /// <summary>Outcome of the most recent restore, for the tray and the Control Center.</summary>
    public string? LastRestoreResult { get; private set; }

    public event Action<SessionState>? StateChanged;

    /// <summary>The running grace timer, if any. Exposed so tests can wait for it.</summary>
    internal Task? PendingGrace { get; private set; }

    public Task HandleAsync(SessionSignal signal) => RunExclusiveAsync(() => HandleCoreAsync(signal));

    /// <summary>Restore now, from any state: hotkey, tray, Control Center.</summary>
    public Task RestoreNowAsync(string reason) => RunExclusiveAsync(() => ManualRestoreCoreAsync(reason));

    /// <summary>At agent start, logon and resume: restore a session left dirty by a crash, reboot or sleep.</summary>
    public Task RecoverAsync(bool apolloSessionActive) => RunExclusiveAsync(() => RecoverCoreAsync(apolloSessionActive));

    private async Task RunExclusiveAsync(Func<Task> action)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error("orchestrator action failed", new { error = ex.ToString() }, Current?.Id);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task HandleCoreAsync(SessionSignal signal)
    {
        _log.Info("signal received", new { signal = signal.GetType().Name, signal.At, state = State.ToString() }, Current?.Id);
        _store.AppendEvent(Current?.Id, "signal", new { signal = signal.GetType().Name, state = State.ToString() });

        if (!_settings().ConsoleModeEnabled && signal is not GraceExpired)
        {
            _log.Info("console mode is off; signal ignored", null, Current?.Id);
            return;
        }

        switch (signal, State)
        {
            case (SessionStarted started, SessionState.Idle):
                await StartSessionAsync(started).ConfigureAwait(false);
                break;

            case (SessionStarted, SessionState.GracePeriod):
            case (ClientReconnected, SessionState.GracePeriod):
                await ReconnectAsync().ConfigureAwait(false);
                break;

            case (ClientDisconnected, SessionState.Streaming):
                StartGracePeriod();
                break;

            case (GraceExpired expired, SessionState.GracePeriod) when expired.SessionId == Current?.Id:
                CancelGrace();
                await RestoreCoreAsync("grace period expired", waitForDetach: true).ConfigureAwait(false);
                break;

            case (SessionEnded, SessionState.Streaming or SessionState.GracePeriod or SessionState.Preparing):
                CancelGrace();
                await RestoreCoreAsync("session ended", waitForDetach: true).ConfigureAwait(false);
                break;

            default:
                _log.Info("signal ignored in this state", new { signal = signal.GetType().Name, state = State.ToString() }, Current?.Id);
                break;
        }
    }

    private async Task StartSessionAsync(SessionStarted started)
    {
        var preSession = await ChoosePreSessionSnapshotAsync().ConfigureAwait(false);
        var session = new SessionRecord
        {
            State = SessionState.Preparing,
            Kind = "stream",
            ClientName = started.ClientName,
            ClientId = started.ClientId,
            StartedAt = started.At,
            PreSession = preSession,
            Dirty = true,
        };

        // Persist the session and the dirty flag before touching the desktop.
        session.Id = _store.CreateSession(session);
        Current = session;
        SetState(SessionState.Preparing, persist: false);
        _log.Info("session started", new { session.ClientName, session.ClientId, baseline = preSession is null ? null : BaselineTracker.Summarise(preSession) }, session.Id);

        try
        {
            using var timeout = new CancellationTokenSource(IsolationTimeout);
            await _display.IsolateAsync(timeout.Token).ConfigureAwait(false);
            await _audio.SetStreamingDefaultsAsync(_settings().StreamingAudioDevice, timeout.Token).ConfigureAwait(false);
            await _power.SetHighPerformanceAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error("isolation failed", new { error = ex.Message }, session.Id);
            _store.AppendEvent(session.Id, "isolation-failed", new { error = ex.Message });
            await RestoreCoreAsync("isolation failed", waitForDetach: false).ConfigureAwait(false);
            return;
        }

        var applied = await CaptureDesktopAsync().ConfigureAwait(false);
        _store.AppendEvent(session.Id, "isolated", BaselineTracker.Summarise(applied));
        SetState(SessionState.Streaming);
    }

    /// <summary>The saved idle baseline; if there is none, the current desktop as long as it has no virtual display.</summary>
    private async Task<DesktopSnapshot?> ChoosePreSessionSnapshotAsync()
    {
        var baseline = _store.LoadBaseline();
        if (baseline is not null)
        {
            return baseline;
        }

        var now = await CaptureDesktopAsync().ConfigureAwait(false);
        if (now.IsComplete && now.HasPhysicalDisplay && !now.HasVirtualDisplay)
        {
            _log.Warn("no saved baseline; using the current desktop", null);
            return now;
        }

        _log.Error("no saved baseline and the current desktop is not usable as one", null);
        return null;
    }

    private void StartGracePeriod()
    {
        var session = Current!;
        CancelGrace();
        SetState(SessionState.GracePeriod);

        var cancel = new CancellationTokenSource();
        _graceCancel = cancel;

        // Take the token now: a reconnect can cancel and dispose the source before the task below starts,
        // and reading Token from a disposed source throws. A token taken earlier stays valid and cancelled.
        var token = cancel.Token;
        var grace = _settings().GracePeriod;
        _log.Info("grace period started", new { seconds = grace.TotalSeconds }, session.Id);

        PendingGrace = Task.Run(async () =>
        {
            try
            {
                await _delay.DelayAsync(grace, DelayPurpose.Grace, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            await HandleAsync(new GraceExpired(DateTimeOffset.UtcNow, session.Id)).ConfigureAwait(false);
        });
    }

    private void CancelGrace()
    {
        _graceCancel?.Cancel();
        _graceCancel?.Dispose();
        _graceCancel = null;
    }

    private async Task ReconnectAsync()
    {
        CancelGrace();
        SetState(SessionState.Streaming);

        if (!await _display.IsIsolatedAsync().ConfigureAwait(false))
        {
            _log.Warn("isolation was lost while disconnected; isolating again", null, Current?.Id);
            try
            {
                using var timeout = new CancellationTokenSource(IsolationTimeout);
                await _display.IsolateAsync(timeout.Token).ConfigureAwait(false);
                await _audio.SetStreamingDefaultsAsync(_settings().StreamingAudioDevice, timeout.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                _log.Error("re-isolation failed", new { error = ex.Message }, Current?.Id);
            }
        }
    }

    private async Task ManualRestoreCoreAsync(string reason)
    {
        CancelGrace();
        if (Current is null)
        {
            var session = new SessionRecord
            {
                State = SessionState.Restoring,
                Kind = "manual",
                StartedAt = DateTimeOffset.UtcNow,
                PreSession = _store.LoadBaseline(),
                Dirty = true,
            };
            session.Id = _store.CreateSession(session);
            Current = session;
        }

        await RestoreCoreAsync(reason, waitForDetach: false).ConfigureAwait(false);
    }

    private async Task RecoverCoreAsync(bool apolloSessionActive)
    {
        var dirty = _store.LoadLatestDirtySession();
        if (dirty is null)
        {
            return;
        }

        Current = dirty;
        _log.Warn("found a dirty session", new { dirty.Id, state = dirty.State.ToString() }, dirty.Id);
        SetState(SessionState.Dirty);

        if (apolloSessionActive)
        {
            _log.Info("Apollo session is still live; resuming as streaming", null, dirty.Id);
            SetState(SessionState.Streaming);
            return;
        }

        await RestoreCoreAsync("recovery", waitForDetach: true).ConfigureAwait(false);
    }

    private async Task RestoreCoreAsync(string reason, bool waitForDetach)
    {
        var session = Current!;
        var target = session.PreSession ?? _store.LoadBaseline();
        SetState(SessionState.Restoring);
        _log.Info("restoring", new { reason, waitForDetach }, session.Id);

        if (target is null)
        {
            await SafetyNetAsync(session).ConfigureAwait(false);
            Fail(session, "no baseline to restore to; applied the physical display safety net");
            return;
        }

        if (waitForDetach)
        {
            await WaitForVirtualDetachAsync(session).ConfigureAwait(false);
        }

        await ApplyAsync(target, display: true, audio: true, power: true, session).ConfigureAwait(false);
        SetState(SessionState.Verifying);

        IReadOnlyList<Difference> differences = [];
        for (int pass = 1; pass <= VerifyPasses; pass++)
        {
            await _delay.DelayAsync(VerifyInterval, DelayPurpose.Verify).ConfigureAwait(false);
            var now = await CaptureDesktopAsync().ConfigureAwait(false);
            differences = DesktopComparer.Compare(target, now);
            _store.AppendEvent(session.Id, "verify", new { pass, differences = differences.Select(d => d.Message) });

            if (differences.Count == 0)
            {
                Complete(session, pass);
                return;
            }

            _log.Warn("restore verification found differences", new { pass, differences = differences.Select(d => d.Message) }, session.Id);
            await ApplyAsync(
                target,
                display: differences.Any(d => d.Kind == DifferenceKind.Display),
                audio: differences.Any(d => d.Kind == DifferenceKind.Audio),
                power: differences.Any(d => d.Kind == DifferenceKind.Power),
                session).ConfigureAwait(false);
        }

        await SafetyNetAsync(session).ConfigureAwait(false);
        Fail(session, "still different after 3 passes: " + string.Join("; ", differences.Select(d => d.Message)));
    }

    private async Task WaitForVirtualDetachAsync(SessionRecord session)
    {
        var waited = TimeSpan.Zero;
        while (waited < DetachTimeout)
        {
            if (!await _display.IsVirtualDisplayActiveAsync().ConfigureAwait(false))
            {
                return;
            }

            await _delay.DelayAsync(PollInterval, DelayPurpose.Poll).ConfigureAwait(false);
            waited += PollInterval;
        }

        _log.Warn("virtual display still active after 10 s; restoring anyway", null, session.Id);
    }

    private async Task ApplyAsync(DesktopSnapshot target, bool display, bool audio, bool power, SessionRecord session)
    {
        if (display)
        {
            await TryAsync("restore displays", () => _display.RestoreAsync(target.Topology), session).ConfigureAwait(false);
        }

        if (audio)
        {
            await TryAsync("restore audio", () => _audio.RestoreAsync(target.Audio), session).ConfigureAwait(false);
        }

        if (power)
        {
            await TryAsync("restore power plan", () => _power.SetActiveAsync(target.Topology.PowerPlan), session).ConfigureAwait(false);
        }
    }

    private Task SafetyNetAsync(SessionRecord session) =>
        TryAsync("physical display safety net", () => _display.ApplySafetyNetAsync(), session);

    private async Task TryAsync(string what, Func<Task> action, SessionRecord session)
    {
        try
        {
            await action().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _log.Error($"{what} failed", new { error = ex.Message }, session.Id);
            _store.AppendEvent(session.Id, "error", new { what, error = ex.Message });
        }
    }

    private async Task<DesktopSnapshot> CaptureDesktopAsync()
    {
        var topology = await _display.CaptureAsync().ConfigureAwait(false);
        var audio = await _audio.CaptureAsync().ConfigureAwait(false);
        return new DesktopSnapshot(topology, audio);
    }

    private void Complete(SessionRecord session, int pass)
    {
        session.Dirty = false;
        session.EndedAt = DateTimeOffset.UtcNow;
        session.FailureReason = null;
        LastRestoreResult = $"restored and verified on pass {pass} at {session.EndedAt:HH:mm:ss}";
        _log.Info("restore verified", new { pass }, session.Id);
        SetState(SessionState.Idle);
        Current = null;
    }

    private void Fail(SessionRecord session, string reason)
    {
        session.FailureReason = reason;
        LastRestoreResult = "restore failed: " + reason;
        _log.Error("restore failed", new { reason }, session.Id);
        SetState(SessionState.Failed);
    }

    private void SetState(SessionState state, bool persist = true)
    {
        var previous = State;
        State = state;
        if (Current is not null)
        {
            Current.State = state;
            if (persist)
            {
                _store.UpdateSession(Current);
            }

            _store.AppendEvent(Current.Id, "state", new { from = previous.ToString(), to = state.ToString() });
        }

        _log.Info("state changed", new { from = previous.ToString(), to = state.ToString() }, Current?.Id);
        StateChanged?.Invoke(state);
    }

    /// <summary>Internal signal raised when the grace timer for a session runs out.</summary>
    private sealed record GraceExpired(DateTimeOffset At, long SessionId) : SessionSignal(At);
}
