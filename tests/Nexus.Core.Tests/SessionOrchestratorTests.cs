namespace Nexus.Core.Tests;

public sealed class SessionOrchestratorTests
{
    [Fact]
    public async Task Started_from_idle_isolates_and_streams()
    {
        var rig = new Rig();

        await rig.Started();

        Assert.Equal(SessionState.Streaming, rig.Orchestrator.State);
        Assert.Equal(1, rig.Display.IsolateCalls);
        Assert.True(rig.Desktop.Current.HasVirtualDisplay);
        var session = Assert.Single(rig.Store.Sessions);
        Assert.True(session.Dirty);
        Assert.Equal(SessionState.Streaming, session.State);
        Assert.Equal("Steam Deck", session.ClientName);
        Assert.NotNull(session.PreSession);
        Assert.False(session.PreSession!.HasVirtualDisplay);
    }

    [Fact]
    public async Task Session_row_and_dirty_flag_are_written_before_the_desktop_changes()
    {
        var rig = new Rig();
        SessionRecord? atIsolation = null;
        rig.Display.OnIsolate = () => atIsolation = rig.Store.LoadLatestDirtySession();

        await rig.Started();

        Assert.NotNull(atIsolation);
        Assert.True(atIsolation!.Dirty);
        Assert.NotNull(atIsolation.PreSession);
    }

    [Fact]
    public async Task Isolation_failure_restores_immediately()
    {
        var rig = new Rig();
        rig.Display.FailIsolation = true;

        await rig.Started();

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.True(rig.DesktopIsHome());
        Assert.False(rig.Store.Sessions.Single().Dirty);
        Assert.Contains(rig.Store.Events, e => e.Kind == "isolation-failed");
    }

    [Fact]
    public async Task Disconnect_starts_the_grace_period_without_restoring()
    {
        var rig = new Rig();
        await rig.Started();

        await rig.Disconnected();

        Assert.Equal(SessionState.GracePeriod, rig.Orchestrator.State);
        Assert.Equal(0, rig.Display.RestoreCalls);
        Assert.True(rig.Desktop.Current.HasVirtualDisplay);
    }

    [Fact]
    public async Task Reconnect_inside_the_grace_period_keeps_streaming()
    {
        var rig = new Rig();
        await rig.Started();
        await rig.Disconnected();

        await rig.Reconnected();
        await rig.ExpireGrace();

        Assert.Equal(SessionState.Streaming, rig.Orchestrator.State);
        Assert.Equal(0, rig.Display.RestoreCalls);
        Assert.Equal(1, rig.Display.IsolateCalls);
    }

    [Fact]
    public async Task Session_started_during_the_grace_period_counts_as_a_reconnect()
    {
        var rig = new Rig();
        await rig.Started();
        await rig.Disconnected();

        await rig.Started();

        Assert.Equal(SessionState.Streaming, rig.Orchestrator.State);
        Assert.Single(rig.Store.Sessions);
    }

    [Fact]
    public async Task Reconnect_isolates_again_if_isolation_was_lost()
    {
        var rig = new Rig();
        await rig.Started();
        await rig.Disconnected();
        rig.Desktop.Current = Desktops.Home();

        await rig.Reconnected();

        Assert.Equal(SessionState.Streaming, rig.Orchestrator.State);
        Assert.Equal(2, rig.Display.IsolateCalls);
    }

    [Fact]
    public async Task Grace_period_expiry_restores_and_verifies()
    {
        var rig = new Rig();
        await rig.Started();
        await rig.Disconnected();

        await rig.ExpireGrace();

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.True(rig.DesktopIsHome());
        Assert.False(rig.Store.Sessions.Single().Dirty);
        Assert.NotNull(rig.Store.Sessions.Single().EndedAt);
        Assert.Null(rig.Orchestrator.Current);
    }

    [Fact]
    public async Task Session_ended_while_streaming_restores_without_grace()
    {
        var rig = new Rig();
        await rig.Started();

        await rig.Ended();

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.True(rig.DesktopIsHome());
        Assert.Equal(0, rig.Delay.PendingGraceCount);
    }

    [Fact]
    public async Task Session_ended_during_grace_restores_once()
    {
        var rig = new Rig();
        await rig.Started();
        await rig.Disconnected();

        await rig.Ended();
        await rig.ExpireGrace();

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.Equal(1, rig.Display.RestoreCalls);
    }

    [Fact]
    public async Task Second_start_while_streaming_is_ignored()
    {
        var rig = new Rig();
        await rig.Started();

        await rig.Started("Tablet");

        Assert.Equal(SessionState.Streaming, rig.Orchestrator.State);
        Assert.Single(rig.Store.Sessions);
        Assert.Equal(1, rig.Display.IsolateCalls);
    }

    [Fact]
    public async Task Verification_reapplies_and_succeeds_on_a_later_pass()
    {
        var rig = new Rig();
        await rig.Started();
        rig.Display.IneffectiveRestores = 1;

        await rig.Ended();

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.Equal(2, rig.Display.RestoreCalls);
        Assert.Contains("pass 2", rig.Orchestrator.LastRestoreResult ?? "");
    }

    [Fact]
    public async Task Verification_failing_three_times_applies_the_safety_net_and_keeps_the_session_dirty()
    {
        var rig = new Rig();
        await rig.Started();
        rig.Display.IneffectiveRestores = 10;

        await rig.Ended();

        Assert.Equal(SessionState.Failed, rig.Orchestrator.State);
        Assert.Equal(1, rig.Display.SafetyNetCalls);
        var session = rig.Store.Sessions.Single();
        Assert.True(session.Dirty);
        Assert.Equal(SessionState.Failed, session.State);
        Assert.NotNull(session.FailureReason);
    }

    [Fact]
    public async Task Manual_restore_from_failed_tries_again()
    {
        var rig = new Rig();
        await rig.Started();
        rig.Display.IneffectiveRestores = 10;
        await rig.Ended();
        rig.Display.IneffectiveRestores = 0;

        await rig.Orchestrator.RestoreNowAsync("hotkey");

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.True(rig.DesktopIsHome());
    }

    [Fact]
    public async Task Manual_restore_from_idle_returns_to_the_baseline()
    {
        var rig = new Rig();
        rig.Desktop.Current = Desktops.Streaming();

        await rig.Orchestrator.RestoreNowAsync("tray");

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.True(rig.DesktopIsHome());
        Assert.Equal("manual", rig.Store.Sessions.Single().Kind);
    }

    [Fact]
    public async Task Manual_restore_skips_the_grace_period()
    {
        var rig = new Rig();
        await rig.Started();
        await rig.Disconnected();

        await rig.Orchestrator.RestoreNowAsync("hotkey");

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.Equal(0, rig.Delay.PendingGraceCount);
    }

    [Fact]
    public async Task Agent_killed_mid_stream_is_recovered_on_restart()
    {
        var store = new InMemoryStore();
        var desktop = new FakeDesktop();
        var first = new Rig(store, desktop);
        await first.Started();

        // The agent process dies here. A new agent starts with the same database and machine state.
        var second = new Rig(store, desktop);
        var states = new List<SessionState>();
        second.Orchestrator.StateChanged += states.Add;

        await second.Orchestrator.RecoverAsync(apolloSessionActive: false);

        Assert.Equal(SessionState.Dirty, states.First());
        Assert.Contains(SessionState.Restoring, states);
        Assert.Equal(SessionState.Idle, second.Orchestrator.State);
        Assert.True(second.DesktopIsHome());
        Assert.Null(store.LoadLatestDirtySession());
    }

    [Fact]
    public async Task Recovery_with_a_live_Apollo_session_resumes_streaming()
    {
        var store = new InMemoryStore();
        var desktop = new FakeDesktop();
        await new Rig(store, desktop).Started();
        var second = new Rig(store, desktop);

        await second.Orchestrator.RecoverAsync(apolloSessionActive: true);

        Assert.Equal(SessionState.Streaming, second.Orchestrator.State);
        Assert.True(desktop.Current.HasVirtualDisplay);
    }

    [Fact]
    public async Task Recovery_with_nothing_dirty_does_nothing()
    {
        var rig = new Rig();

        await rig.Orchestrator.RecoverAsync(apolloSessionActive: false);

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.Empty(rig.Store.Sessions);
    }

    [Fact]
    public async Task Console_mode_off_ignores_session_signals()
    {
        var rig = new Rig { Settings = new NexusSettings { ConsoleModeEnabled = false } };

        await rig.Started();

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.Equal(0, rig.Display.IsolateCalls);
    }

    [Fact]
    public async Task Without_a_baseline_the_current_physical_desktop_is_used()
    {
        var rig = new Rig(saveBaseline: false);

        await rig.Started();
        await rig.Ended();

        Assert.Equal(SessionState.Idle, rig.Orchestrator.State);
        Assert.True(rig.DesktopIsHome());
    }

    [Fact]
    public async Task Without_any_usable_baseline_the_safety_net_runs_and_the_session_fails()
    {
        var desktop = new FakeDesktop { Current = Desktops.Streaming() };
        var rig = new Rig(desktop: desktop, saveBaseline: false);

        await rig.Started();
        await rig.Ended();

        Assert.Equal(SessionState.Failed, rig.Orchestrator.State);
        Assert.True(rig.Display.SafetyNetCalls >= 1);
    }
}
