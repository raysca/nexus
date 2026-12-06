using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Native.Interop;
using static Nexus.Native.Interop.DisplayConfigNative;

namespace Nexus.Native;

/// <summary>Reads the active display topology and power plan.</summary>
public static class TopologyReader
{
    public static TopologySnapshot Capture()
    {
        var now = DateTimeOffset.UtcNow;
        string? powerPlan = TryReadPowerPlan();
        try
        {
            return new TopologySnapshot(now, WindowsBuild(), ReadDisplays(), powerPlan, null);
        }
        catch (Exception ex)
        {
            return new TopologySnapshot(now, WindowsBuild(), [], powerPlan, ex.Message);
        }
    }

    public static string WindowsBuild() => Environment.OSVersion.Version.ToString();

    private static List<DisplayInfo> ReadDisplays()
    {
        DISPLAYCONFIG_PATH_INFO[] paths;
        DISPLAYCONFIG_MODE_INFO[] modes;
        uint pathCount, modeCount;
        int result;

        // The topology can change between the size query and the read; retry a few times.
        int attempts = 0;
        do
        {
            result = GetDisplayConfigBufferSizes(QDC_ONLY_ACTIVE_PATHS, out pathCount, out modeCount);
            if (result != ERROR_SUCCESS)
            {
                throw new InvalidOperationException($"GetDisplayConfigBufferSizes failed: {result}");
            }

            paths = new DISPLAYCONFIG_PATH_INFO[pathCount];
            modes = new DISPLAYCONFIG_MODE_INFO[modeCount];
            result = QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS, ref pathCount, paths, ref modeCount, modes, IntPtr.Zero);
        }
        while (result == ERROR_INSUFFICIENT_BUFFER && ++attempts < 5);

        if (result != ERROR_SUCCESS)
        {
            throw new InvalidOperationException($"QueryDisplayConfig failed: {result}");
        }

        var displays = new List<DisplayInfo>((int)pathCount);
        for (int i = 0; i < pathCount; i++)
        {
            var path = paths[i];
            var target = path.TargetInfo;
            var source = path.SourceInfo;

            int x = 0, y = 0;
            uint width = 0, height = 0;
            if (source.ModeInfoIdx != DISPLAYCONFIG_PATH_MODE_IDX_INVALID && source.ModeInfoIdx < modeCount)
            {
                var mode = modes[source.ModeInfoIdx];
                if (mode.InfoType == DISPLAYCONFIG_MODE_INFO_TYPE_SOURCE)
                {
                    x = mode.SourcePositionX;
                    y = mode.SourcePositionY;
                    width = mode.SourceWidth;
                    height = mode.SourceHeight;
                }
            }

            var (friendlyName, monitorPath, outputTech) = ReadTargetName(target.AdapterId, target.Id, target.OutputTechnology);
            var (hdrSupported, hdrEnabled) = ReadAdvancedColor(target.AdapterId, target.Id);

            displays.Add(new DisplayInfo(
                AdapterLuid: target.AdapterId.ToString(),
                TargetId: target.Id,
                SourceId: source.Id,
                MonitorDevicePath: monitorPath,
                FriendlyName: friendlyName,
                AdapterDevicePath: ReadAdapterName(target.AdapterId),
                GdiDeviceName: ReadSourceName(source.AdapterId, source.Id),
                OutputTechnology: outputTech,
                IsVirtual: IsVirtual(outputTech, monitorPath),
                Active: true,
                Primary: x == 0 && y == 0,
                PositionX: x,
                PositionY: y,
                Width: width,
                Height: height,
                RefreshNumerator: target.RefreshRate.Numerator,
                RefreshDenominator: target.RefreshRate.Denominator,
                Rotation: target.Rotation,
                Scaling: target.Scaling,
                HdrSupported: hdrSupported,
                HdrEnabled: hdrEnabled));
        }

        return displays;
    }

    /// <summary>
    /// Indirect display drivers (IddCx, which SudoVDA is built on) report an indirect output technology.
    /// Task 0 confirms the exact SudoVDA identifiers; until then this heuristic is logged, not trusted.
    /// </summary>
    public static bool IsVirtual(uint outputTechnology, string monitorDevicePath) =>
        outputTechnology is DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_WIRED or DISPLAYCONFIG_OUTPUT_TECHNOLOGY_INDIRECT_VIRTUAL
        || monitorDevicePath.Contains("SudoMaker", StringComparison.OrdinalIgnoreCase)
        || monitorDevicePath.Contains("SudoVDA", StringComparison.OrdinalIgnoreCase);

    private static (string FriendlyName, string DevicePath, uint OutputTechnology) ReadTargetName(LUID adapter, uint targetId, uint fallbackTech)
    {
        var request = new DISPLAYCONFIG_TARGET_DEVICE_NAME
        {
            Header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                Type = DISPLAYCONFIG_DEVICE_INFO_GET_TARGET_NAME,
                Size = (uint)Marshal.SizeOf<DISPLAYCONFIG_TARGET_DEVICE_NAME>(),
                AdapterId = adapter,
                Id = targetId,
            },
            MonitorFriendlyDeviceName = string.Empty,
            MonitorDevicePath = string.Empty,
        };

        return DisplayConfigGetDeviceInfo(ref request) == ERROR_SUCCESS
            ? (request.MonitorFriendlyDeviceName ?? string.Empty, request.MonitorDevicePath ?? string.Empty, request.OutputTechnology)
            : (string.Empty, string.Empty, fallbackTech);
    }

    private static string ReadAdapterName(LUID adapter)
    {
        var request = new DISPLAYCONFIG_ADAPTER_NAME
        {
            Header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                Type = DISPLAYCONFIG_DEVICE_INFO_GET_ADAPTER_NAME,
                Size = (uint)Marshal.SizeOf<DISPLAYCONFIG_ADAPTER_NAME>(),
                AdapterId = adapter,
            },
            AdapterDevicePath = string.Empty,
        };

        return DisplayConfigGetDeviceInfo(ref request) == ERROR_SUCCESS ? request.AdapterDevicePath ?? string.Empty : string.Empty;
    }

    private static string ReadSourceName(LUID adapter, uint sourceId)
    {
        var request = new DISPLAYCONFIG_SOURCE_DEVICE_NAME
        {
            Header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                Type = DISPLAYCONFIG_DEVICE_INFO_GET_SOURCE_NAME,
                Size = (uint)Marshal.SizeOf<DISPLAYCONFIG_SOURCE_DEVICE_NAME>(),
                AdapterId = adapter,
                Id = sourceId,
            },
            ViewGdiDeviceName = string.Empty,
        };

        return DisplayConfigGetDeviceInfo(ref request) == ERROR_SUCCESS ? request.ViewGdiDeviceName ?? string.Empty : string.Empty;
    }

    private static (bool Supported, bool Enabled) ReadAdvancedColor(LUID adapter, uint targetId)
    {
        var request = new DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO
        {
            Header = new DISPLAYCONFIG_DEVICE_INFO_HEADER
            {
                Type = DISPLAYCONFIG_DEVICE_INFO_GET_ADVANCED_COLOR_INFO,
                Size = (uint)Marshal.SizeOf<DISPLAYCONFIG_GET_ADVANCED_COLOR_INFO>(),
                AdapterId = adapter,
                Id = targetId,
            },
        };

        if (DisplayConfigGetDeviceInfo(ref request) != ERROR_SUCCESS)
        {
            return (false, false);
        }

        return ((request.Value & 0x1) != 0, (request.Value & 0x2) != 0);
    }

    private static string? TryReadPowerPlan()
    {
        try
        {
            if (PowerGetActiveScheme(IntPtr.Zero, out IntPtr guidPtr) != 0 || guidPtr == IntPtr.Zero)
            {
                return null;
            }

            try
            {
                return Marshal.PtrToStructure<Guid>(guidPtr).ToString();
            }
            finally
            {
                _ = LocalFree(guidPtr);
            }
        }
        catch (Exception)
        {
            return null;
        }
    }
}
