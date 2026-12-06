namespace Nexus.Core;

public enum DifferenceKind
{
    Display,
    Audio,
    Power,
}

public sealed record Difference(DifferenceKind Kind, string Message);

/// <summary>Compares a target desktop with the current one. Virtual displays are ignored on both sides.</summary>
public static class DesktopComparer
{
    public static IReadOnlyList<Difference> Compare(DesktopSnapshot target, DesktopSnapshot current)
    {
        var differences = new List<Difference>();
        CompareDisplays(target.Topology, current.Topology, differences);
        CompareAudio(target.Audio, current.Audio, differences);

        if (target.Topology.PowerPlan is not null
            && !string.Equals(target.Topology.PowerPlan, current.Topology.PowerPlan, StringComparison.OrdinalIgnoreCase))
        {
            differences.Add(new Difference(DifferenceKind.Power, $"power plan is {current.Topology.PowerPlan}, want {target.Topology.PowerPlan}"));
        }

        return differences;
    }

    private static void CompareDisplays(TopologySnapshot target, TopologySnapshot current, List<Difference> differences)
    {
        if (current.Error is not null)
        {
            differences.Add(new Difference(DifferenceKind.Display, $"could not read displays: {current.Error}"));
            return;
        }

        var want = ByKey(target.Displays);
        var have = ByKey(current.Displays);

        foreach (var (key, w) in want)
        {
            if (!have.TryGetValue(key, out var h))
            {
                differences.Add(new Difference(DifferenceKind.Display, $"{Name(w)} is not active"));
                continue;
            }

            if (w.Primary != h.Primary)
            {
                differences.Add(new Difference(DifferenceKind.Display, $"{Name(w)} primary is {h.Primary}, want {w.Primary}"));
            }

            if (w.PositionX != h.PositionX || w.PositionY != h.PositionY)
            {
                differences.Add(new Difference(DifferenceKind.Display, $"{Name(w)} is at {h.PositionX},{h.PositionY}, want {w.PositionX},{w.PositionY}"));
            }

            if (w.Width != h.Width || w.Height != h.Height)
            {
                differences.Add(new Difference(DifferenceKind.Display, $"{Name(w)} is {h.Width}x{h.Height}, want {w.Width}x{w.Height}"));
            }

            if (!SameRefresh(w, h))
            {
                differences.Add(new Difference(DifferenceKind.Display, $"{Name(w)} refresh is {Hz(h):0.##} Hz, want {Hz(w):0.##} Hz"));
            }

            if (w.HdrSupported && w.HdrEnabled != h.HdrEnabled)
            {
                differences.Add(new Difference(DifferenceKind.Display, $"{Name(w)} HDR is {(h.HdrEnabled ? "on" : "off")}, want {(w.HdrEnabled ? "on" : "off")}"));
            }
        }

        foreach (var (key, h) in have)
        {
            if (!want.ContainsKey(key))
            {
                differences.Add(new Difference(DifferenceKind.Display, $"{Name(h)} is active but was not in the target"));
            }
        }
    }

    private static void CompareAudio(AudioSnapshot target, AudioSnapshot current, List<Difference> differences)
    {
        if (current.Error is not null)
        {
            differences.Add(new Difference(DifferenceKind.Audio, $"could not read audio: {current.Error}"));
            return;
        }

        var have = current.Endpoints.GroupBy(e => (e.Flow, e.Role)).ToDictionary(g => g.Key, g => g.First());
        foreach (var w in target.Endpoints)
        {
            if (w.DeviceId is null)
            {
                continue;
            }

            var h = have.GetValueOrDefault((w.Flow, w.Role));
            if (!string.Equals(w.DeviceId, h?.DeviceId, StringComparison.OrdinalIgnoreCase))
            {
                differences.Add(new Difference(DifferenceKind.Audio,
                    $"{w.Flow}/{w.Role} is {h?.FriendlyName ?? "none"}, want {w.FriendlyName ?? w.DeviceId}"));
            }
        }
    }

    private static Dictionary<string, DisplayInfo> ByKey(IEnumerable<DisplayInfo> displays) =>
        displays.Where(d => d.Active && !d.IsVirtual).GroupBy(d => d.Key).ToDictionary(g => g.Key, g => g.First());

    private static string Name(DisplayInfo d) => d.FriendlyName.Length > 0 ? d.FriendlyName : d.Key;

    private static double Hz(DisplayInfo d) => d.RefreshDenominator == 0 ? 0 : (double)d.RefreshNumerator / d.RefreshDenominator;

    private static bool SameRefresh(DisplayInfo a, DisplayInfo b) => Math.Abs(Hz(a) - Hz(b)) < 0.5;
}
