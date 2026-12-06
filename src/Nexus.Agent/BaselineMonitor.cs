using Microsoft.Win32;
using Nexus.Core;
using Nexus.Native;

namespace Nexus.Agent;

/// <summary>
/// Re-captures the desktop 2 s after a display change (debounced), and every 5 s to catch audio default
/// changes, then hands the snapshot to <see cref="BaselineTracker"/>, which saves it only when it is safe to.
/// </summary>
internal sealed class BaselineMonitor(BaselineTracker tracker, ILog log) : IDisposable
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private System.Threading.Timer? _debounce;
    private System.Threading.Timer? _poll;
    private string? _lastAudio;

    public void Start()
    {
        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _debounce = new System.Threading.Timer(_ => Capture("display change"), null, Timeout.Infinite, Timeout.Infinite);
        _poll = new System.Threading.Timer(_ => PollAudio(), null, TimeSpan.Zero, PollInterval);
        Capture("startup");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        _debounce?.Change(Debounce, Timeout.InfiniteTimeSpan);

    private void PollAudio()
    {
        var audio = AudioReader.Capture();
        var fingerprint = string.Join("|", audio.Endpoints.Select(a => $"{a.Flow}/{a.Role}={a.DeviceId}"));
        if (fingerprint != _lastAudio)
        {
            bool first = _lastAudio is null;
            _lastAudio = fingerprint;
            if (!first)
            {
                _debounce?.Change(Debounce, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private void Capture(string reason)
    {
        lock (_gate)
        {
            try
            {
                var snapshot = new DesktopSnapshot(TopologyReader.Capture(), AudioReader.Capture());
                if (tracker.TryUpdate(snapshot))
                {
                    log.Info("baseline saved", new { reason });
                }
            }
            catch (Exception ex)
            {
                log.Error("baseline capture failed", new { reason, error = ex.Message });
            }
        }
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _debounce?.Dispose();
        _poll?.Dispose();
    }
}
