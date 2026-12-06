namespace Nexus.Core;

/// <summary>
/// Keeps the idle baseline current. A snapshot is saved only while the orchestrator is idle, when it has at
/// least one active physical display, no active virtual display, and differs from the saved baseline.
/// </summary>
public sealed class BaselineTracker(IStateStore store, Func<SessionState> currentState, ILog log)
{
    public bool TryUpdate(DesktopSnapshot snapshot)
    {
        if (currentState() != SessionState.Idle)
        {
            return false;
        }

        if (!snapshot.IsComplete || snapshot.HasVirtualDisplay || !snapshot.HasPhysicalDisplay)
        {
            return false;
        }

        var saved = store.LoadBaseline();
        if (saved is not null && DesktopComparer.Compare(saved, snapshot).Count == 0)
        {
            return false;
        }

        store.SaveBaseline(snapshot);
        log.Info("baseline updated", Summarise(snapshot));
        return true;
    }

    public static object Summarise(DesktopSnapshot snapshot) => new
    {
        displays = snapshot.Topology.Displays.Select(d => new
        {
            d.Key,
            d.FriendlyName,
            d.Primary,
            d.IsVirtual,
            size = $"{d.Width}x{d.Height}",
            d.HdrEnabled,
        }),
        audio = snapshot.Audio.Endpoints.Where(e => e.Flow == "render").Select(e => new { e.Role, e.FriendlyName }),
        snapshot.Topology.PowerPlan,
    };
}
