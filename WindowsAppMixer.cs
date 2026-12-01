using System.Diagnostics;
using System.Runtime.InteropServices;

namespace EnigmaControl;

internal static class WindowsAppMixer
{
    internal sealed record Row(uint ProcessId, string Name, int Percent, bool Muted);

    internal static Row[]? Read() => VisitSessions((_, _) => { });

    internal static bool Change(uint processId, int? percent, bool? mute)
    {
        var changed = false;
        var failed = false;
        VisitSessions((row, volume) =>
        {
            if (row.ProcessId != processId) return;
            var context = Guid.Empty;
            var status = percent is { } level ? volume.SetMasterVolume(Math.Clamp(level, 0, 100) / 100f, ref context)
                : volume.SetMute(mute == true, ref context);
            changed |= status >= 0;
            failed |= status < 0;
        });
        return changed && !failed;
    }

    private static Row[]? VisitSessions(Action<Row, ISimpleAudioVolume> visit)
    {
        object? devices = null, endpointObject = null, manager = null, sessionsObject = null;
        try
        {
            devices = new WindowsVolume.MMDeviceEnumerator();
            var endpoints = (WindowsVolume.IMMDeviceEnumerator)devices;
            Marshal.ThrowExceptionForHR(endpoints.GetDefaultAudioEndpoint(WindowsVolume.DataFlow.Render, WindowsVolume.Role.Multimedia, out var endpoint));
            endpointObject = endpoint;
            var iid = typeof(IAudioSessionManager2).GUID;
            Marshal.ThrowExceptionForHR(endpoint.Activate(ref iid, 23, IntPtr.Zero, out manager));
            Marshal.ThrowExceptionForHR(((IAudioSessionManager2)manager).GetSessionEnumerator(out var sessions));
            sessionsObject = sessions;
            Marshal.ThrowExceptionForHR(sessions.GetCount(out var count));
            var rows = new List<Row>();
            for (var i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var session) < 0) continue;
                try
                {
                    if (session is not IAudioSessionControl2 control || session is not ISimpleAudioVolume volume ||
                        control.GetState(out var state) < 0 || state == 2 || control.GetProcessId(out var pid) < 0) continue;
                    if (control.IsSystemSoundsSession() == 0) pid = 0;
                    if (volume.GetMasterVolume(out var level) < 0 || volume.GetMute(out var muted) < 0) continue;
                    var row = new Row(pid, ProcessLabel(pid), (int)Math.Round(Math.Clamp(level, 0, 1) * 100), muted);
                    visit(row, volume);
                    rows.Add(row);
                }
                finally { Release(session); }
            }
            return rows.GroupBy(row => row.ProcessId)
                .Select(group => group.First() with { Muted = group.All(row => row.Muted) })
                .OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.ProcessId).ToArray();
        }
        catch (Exception error) when (error is COMException or InvalidCastException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Core Audio session enumeration failed: {error}");
            return null;
        }
        finally { Release(sessionsObject); Release(manager); Release(endpointObject); Release(devices); }
    }

    private static string ProcessLabel(uint pid)
    {
        if (pid == 0) return UiLanguage.T("MixerSystemSounds");
        try { using var process = Process.GetProcessById((int)pid); return process.ProcessName; }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        { return $"PID {pid}"; }
    }

    private static void Release(object? value)
    {
        if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr sessionGuid, uint flags, out IntPtr control);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr sessionGuid, uint flags, out IntPtr volume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator sessions);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, [MarshalAs(UnmanagedType.IUnknown)] out object session);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName(out IntPtr value);
        [PreserveSig] int SetDisplayName(IntPtr value, IntPtr context);
        [PreserveSig] int GetIconPath(out IntPtr value);
        [PreserveSig] int SetIconPath(IntPtr value, IntPtr context);
        [PreserveSig] int GetGroupingParam(out Guid value);
        [PreserveSig] int SetGroupingParam(IntPtr value, IntPtr context);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier(out IntPtr value);
        [PreserveSig] int GetSessionInstanceIdentifier(out IntPtr value);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid context);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
    }
}
