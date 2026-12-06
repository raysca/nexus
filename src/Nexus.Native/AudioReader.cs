using System.Runtime.InteropServices;
using Nexus.Core;
using Nexus.Native.Interop;

namespace Nexus.Native;

/// <summary>Reads the default audio endpoint for every data flow and role.</summary>
public static class AudioReader
{
    private static readonly (EDataFlow Flow, string Name)[] Flows =
    [
        (EDataFlow.eRender, "render"),
        (EDataFlow.eCapture, "capture"),
    ];

    private static readonly (ERole Role, string Name)[] Roles =
    [
        (ERole.eConsole, "console"),
        (ERole.eMultimedia, "multimedia"),
        (ERole.eCommunications, "communications"),
    ];

    public static AudioSnapshot Capture()
    {
        var now = DateTimeOffset.UtcNow;
        IMMDeviceEnumerator? enumerator = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorComObject();
            var endpoints = new List<AudioEndpoint>(6);
            foreach (var (flow, flowName) in Flows)
            {
                foreach (var (role, roleName) in Roles)
                {
                    endpoints.Add(ReadDefault(enumerator, flow, flowName, role, roleName));
                }
            }

            return new AudioSnapshot(now, endpoints, null);
        }
        catch (Exception ex)
        {
            return new AudioSnapshot(now, [], ex.Message);
        }
        finally
        {
            if (enumerator is not null)
            {
                _ = Marshal.ReleaseComObject(enumerator);
            }
        }
    }

    private static AudioEndpoint ReadDefault(IMMDeviceEnumerator enumerator, EDataFlow flow, string flowName, ERole role, string roleName)
    {
        // E_NOTFOUND when there is no device for this flow; report it as null rather than failing.
        if (enumerator.GetDefaultAudioEndpoint(flow, role, out IMMDevice? device) != 0 || device is null)
        {
            return new AudioEndpoint(flowName, roleName, null, null);
        }

        try
        {
            _ = device.GetId(out string? id);
            return new AudioEndpoint(flowName, roleName, id, ReadFriendlyName(device));
        }
        finally
        {
            _ = Marshal.ReleaseComObject(device);
        }
    }

    private static string? ReadFriendlyName(IMMDevice device)
    {
        if (device.OpenPropertyStore(CoreAudioNative.STGM_READ, out IPropertyStore? store) != 0 || store is null)
        {
            return null;
        }

        try
        {
            var key = CoreAudioNative.DeviceFriendlyName;
            if (store.GetValue(ref key, out PROPVARIANT value) != 0)
            {
                return null;
            }

            try
            {
                return value.VarType == CoreAudioNative.VT_LPWSTR ? Marshal.PtrToStringUni(value.Pointer) : null;
            }
            finally
            {
                _ = CoreAudioNative.PropVariantClear(ref value);
            }
        }
        finally
        {
            _ = Marshal.ReleaseComObject(store);
        }
    }
}
