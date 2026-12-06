namespace Nexus.Core;

/// <summary>One active display path as Windows reports it.</summary>
public sealed record DisplayInfo(
    string AdapterLuid,
    uint TargetId,
    uint SourceId,
    string MonitorDevicePath,
    string FriendlyName,
    string AdapterDevicePath,
    string GdiDeviceName,
    uint OutputTechnology,
    bool IsVirtual,
    bool Active,
    bool Primary,
    int PositionX,
    int PositionY,
    uint Width,
    uint Height,
    uint RefreshNumerator,
    uint RefreshDenominator,
    uint Rotation,
    uint Scaling,
    bool HdrSupported,
    bool HdrEnabled)
{
    /// <summary>Stable key for one monitor on one adapter.</summary>
    public string Key => $"{AdapterLuid}:{TargetId}";
}

/// <summary>Default audio endpoint for one data flow and role.</summary>
public sealed record AudioEndpoint(string Flow, string Role, string? DeviceId, string? FriendlyName);

/// <summary>Display topology and power plan at one moment.</summary>
public sealed record TopologySnapshot(
    DateTimeOffset CapturedAt,
    string WindowsBuild,
    IReadOnlyList<DisplayInfo> Displays,
    string? PowerPlan,
    string? Error);

/// <summary>Default audio endpoints for every flow and role at one moment.</summary>
public sealed record AudioSnapshot(
    DateTimeOffset CapturedAt,
    IReadOnlyList<AudioEndpoint> Endpoints,
    string? Error);
