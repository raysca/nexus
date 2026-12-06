namespace Nexus.Core.Tests;

public sealed class DesktopComparerTests
{
    [Fact]
    public void Identical_desktops_have_no_differences()
    {
        Assert.Empty(DesktopComparer.Compare(Desktops.Home(), Desktops.Home()));
    }

    [Fact]
    public void Virtual_displays_are_ignored()
    {
        var home = Desktops.Home();
        var withVirtual = home with
        {
            Topology = home.Topology with { Displays = [.. home.Topology.Displays, Desktops.Virtual() with { Primary = false }] },
        };

        Assert.Empty(DesktopComparer.Compare(home, withVirtual));
    }

    [Fact]
    public void Primary_hdr_audio_and_power_changes_are_reported()
    {
        var home = Desktops.Home();
        var tv = home.Topology.Displays[0];
        var dell = home.Topology.Displays[1];
        var changed = new DesktopSnapshot(
            home.Topology with
            {
                Displays = [tv with { Primary = false, HdrEnabled = false }, dell with { Primary = true }],
                PowerPlan = "other",
            },
            Desktops.Audio("steam", "Steam Streaming Speakers"));

        var differences = DesktopComparer.Compare(home, changed);

        Assert.Contains(differences, d => d.Kind == DifferenceKind.Display && d.Message.Contains("LG TV primary"));
        Assert.Contains(differences, d => d.Kind == DifferenceKind.Display && d.Message.Contains("HDR"));
        Assert.Contains(differences, d => d.Kind == DifferenceKind.Display && d.Message.Contains("Dell primary"));
        Assert.Equal(3, differences.Count(d => d.Kind == DifferenceKind.Audio));
        Assert.Single(differences, d => d.Kind == DifferenceKind.Power);
    }

    [Fact]
    public void A_missing_physical_display_is_reported()
    {
        var home = Desktops.Home();
        var onlyTv = home with { Topology = home.Topology with { Displays = [home.Topology.Displays[0]] } };

        var differences = DesktopComparer.Compare(home, onlyTv);

        Assert.Contains(differences, d => d.Message == "Dell is not active");
    }
}

public sealed class BaselineTrackerTests
{
    private static (BaselineTracker Tracker, InMemoryStore Store) Create(SessionState state = SessionState.Idle)
    {
        var store = new InMemoryStore();
        return (new BaselineTracker(store, () => state, new ListLog()), store);
    }

    [Fact]
    public void Saves_a_physical_desktop_while_idle()
    {
        var (tracker, store) = Create();

        Assert.True(tracker.TryUpdate(Desktops.Home()));
        Assert.NotNull(store.LoadBaseline());
    }

    [Fact]
    public void Does_not_save_while_a_session_is_active()
    {
        var (tracker, store) = Create(SessionState.Streaming);

        Assert.False(tracker.TryUpdate(Desktops.Home()));
        Assert.Null(store.LoadBaseline());
    }

    [Fact]
    public void Never_saves_a_desktop_with_a_virtual_display()
    {
        var (tracker, store) = Create();
        var home = Desktops.Home();
        var withVirtual = home with
        {
            Topology = home.Topology with { Displays = [.. home.Topology.Displays, Desktops.Virtual()] },
        };

        Assert.False(tracker.TryUpdate(withVirtual));
        Assert.False(tracker.TryUpdate(Desktops.Streaming()));
        Assert.Null(store.LoadBaseline());
    }

    [Fact]
    public void Does_not_save_an_incomplete_snapshot()
    {
        var (tracker, store) = Create();
        var broken = Desktops.Home() with { Audio = new AudioSnapshot(DateTimeOffset.UtcNow, [], "COM error") };

        Assert.False(tracker.TryUpdate(broken));
        Assert.Null(store.LoadBaseline());
    }

    [Fact]
    public void Does_not_rewrite_an_unchanged_baseline()
    {
        var (tracker, _) = Create();
        tracker.TryUpdate(Desktops.Home());

        Assert.False(tracker.TryUpdate(Desktops.Home()));
    }

    [Fact]
    public void Saves_again_when_the_desktop_changes()
    {
        var (tracker, store) = Create();
        tracker.TryUpdate(Desktops.Home());
        var home = Desktops.Home();
        var rearranged = home with { Topology = home.Topology with { Displays = [home.Topology.Displays[0]] } };

        Assert.True(tracker.TryUpdate(rearranged));
        Assert.Single(store.LoadBaseline()!.Topology.Displays);
    }
}
