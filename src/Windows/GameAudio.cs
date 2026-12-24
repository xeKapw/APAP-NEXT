using System.Diagnostics;
using System.Runtime.InteropServices;
using Apap.Core;

namespace Apap.Windows;

public sealed record GameVolume(int Level, bool Muted);

// The desktop-side RDP host owns the redirected output, including launcher sounds.
internal static class GameAudio
{
    public static GameVolume? Volume(Process host, GameVolume? change)
    {
        if (host.HasExited) return null;
        if (change is { Level: < 0 or > 100 }) throw new DataError("audio.failed");
        var devices = (IDevices)new Enumerator();
        try
        {
            devices.EnumAudioEndpoints(0, 1, out var outputs); // eRender, DEVICE_STATE_ACTIVE
            try
            {
                outputs.GetCount(out uint count);
                GameVolume? state = null;
                bool active = false;
                COMException? failure = null;
                for (uint i = 0; i < count; i++)
                {
                    try
                    {
                        outputs.Item(i, out var endpoint);
                        try { OnEndpoint(endpoint, host, change, ref state, ref active); }
                        finally { Marshal.ReleaseComObject(endpoint); }
                    }
                    catch (COMException ex) { failure = ex; } // Output device removed mid-scan.
                }
                if (state == null && failure != null) throw new DataError("audio.failed", failure);
                return state;
            }
            finally { Marshal.ReleaseComObject(outputs); }
        }
        finally { Marshal.ReleaseComObject(devices); }
    }

    private static void OnEndpoint(IEndpoint endpoint, Process host, GameVolume? change, ref GameVolume? result, ref bool active)
    {
        var iid = typeof(IManager).GUID;
        endpoint.Activate(ref iid, 23, 0, out var manager);
        try
        {
            manager.GetSessionEnumerator(out var sessions);
            try
            {
                sessions.GetCount(out int count);
                for (int i = 0; i < count; i++)
                {
                    sessions.GetSession(i, out var session);
                    try
                    {
                        var control = (IControl)session;
                        control.GetState(out int state);
                        // Only S_OK identifies one process. Exclude shared sessions and system sounds.
                        if (state == 2 || control.GetProcessId(out int pid) != 0 || pid != host.Id || host.HasExited) continue;
                        var volume = (IVolume)session;
                        if (change != null)
                        {
                            volume.SetMasterVolume(change.Level / 100f, 0);
                            volume.SetMute(change.Muted, 0);
                        }
                        volume.GetMasterVolume(out float level);
                        volume.GetMute(out bool muted);
                        if (!active) result = new((int)Math.Round(level * 100), muted);
                        active |= state == 1;
                    }
                    finally { Marshal.ReleaseComObject(session); }
                }
            }
            finally { Marshal.ReleaseComObject(sessions); }
        }
        finally { Marshal.ReleaseComObject(manager); }
    }

    // Core Audio: mmdeviceapi.h, audiopolicy.h, audioclient.h. Unused slots preserve vtable order.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class Enumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevices { void EnumAudioEndpoints(int flow, uint mask, out IOutputs outputs); }
    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IOutputs { void GetCount(out uint count); void Item(uint index, out IEndpoint endpoint); }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEndpoint { void Activate(ref Guid iid, uint context, nint args, out IManager manager); }
    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IManager
    {
        void GetAudioSessionControl(); void GetSimpleAudioVolume();
        void GetSessionEnumerator(out ISessions sessions);
    }
    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISessions
    {
        void GetCount(out int count);
        void GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }
    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IControl
    {
        void GetState(out int state);
        void GetDisplayName(); void SetDisplayName(); void GetIconPath(); void SetIconPath();
        void GetGroupingParam(); void SetGroupingParam(); void RegisterNotification(); void UnregisterNotification();
        void GetSessionIdentifier(); void GetSessionInstanceIdentifier();
        [PreserveSig] int GetProcessId(out int pid);
    }
    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IVolume
    {
        void SetMasterVolume(float level, nint context); void GetMasterVolume(out float level);
        void SetMute(bool muted, nint context); void GetMute(out bool muted);
    }
}
