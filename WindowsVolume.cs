using System.Runtime.InteropServices;

namespace EnigmaControl;

internal static class WindowsVolume
{
    internal readonly record struct AudioState(int Percent, bool Muted);
    internal readonly record struct VolumeChange(AudioState Before, AudioState After);

    public static VolumeChange? AdjustLevel(int delta)
    {
        try
        {
            return UseEndpoint((endpoint, context) =>
            {
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out var level));
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out var muted));
                var before = new AudioState(Math.Clamp((int)Math.Round(level * 100), 0, 100), muted);
                var after = before with { Percent = Math.Clamp(before.Percent + delta, 0, 100) };
                if (before != after)
                    Marshal.ThrowExceptionForHR(endpoint.SetMasterVolumeLevelScalar(after.Percent / 100f, ref context));
                return new VolumeChange(before, after);
            });
        }
        catch { return null; }
    }

    public static AudioState? ReadState()
    {
        try
        {
            return UseEndpoint((endpoint, _) =>
            {
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out var level));
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out var muted));
                return new AudioState(Math.Clamp((int)Math.Round(level * 100), 0, 100), muted);
            });
        }
        catch { return null; }
    }

    public static bool ApplyState(AudioState target) => Try(() => UseEndpoint((endpoint, context) =>
    {
        Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out var previousLevel));
        Marshal.ThrowExceptionForHR(endpoint.GetMute(out var previousMute));
        // Silence first when requested, and unmute only after the new level is set.
        try
        {
            if (target.Muted && !previousMute)
                Marshal.ThrowExceptionForHR(endpoint.SetMute(true, ref context));
            Marshal.ThrowExceptionForHR(endpoint.SetMasterVolumeLevelScalar(Math.Clamp(target.Percent, 0, 100) / 100f, ref context));
            if (!target.Muted && previousMute)
                Marshal.ThrowExceptionForHR(endpoint.SetMute(false, ref context));
            return true;
        }
        catch
        {
            endpoint.SetMasterVolumeLevelScalar(previousLevel, ref context);
            endpoint.SetMute(previousMute, ref context);
            return false;
        }
    }));
    private const int ClsCtxAll = 23;
    private static readonly Guid EndpointVolumeId = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    public static float? GetLevel()
    {
        try
        {
            return UseEndpoint((endpoint, _) =>
            {
                Marshal.ThrowExceptionForHR(endpoint.GetMasterVolumeLevelScalar(out var value));
                return Math.Clamp(value, 0f, 1f);
            });
        }
        catch { return null; }
    }

    public static bool? GetMuted()
    {
        try
        {
            return UseEndpoint((endpoint, _) =>
            {
                Marshal.ThrowExceptionForHR(endpoint.GetMute(out var muted));
                return muted;
            });
        }
        catch { return null; }
    }

    public static bool SetLevel(float level) => Try(() => UseEndpoint((endpoint, context) =>
    {
        Marshal.ThrowExceptionForHR(endpoint.SetMasterVolumeLevelScalar(Math.Clamp(level, 0f, 1f), ref context));
        return true;
    }));

    public static bool SetMuted(bool muted) => Try(() => UseEndpoint((endpoint, context) =>
    {
        Marshal.ThrowExceptionForHR(endpoint.SetMute(muted, ref context));
        return true;
    }));

    private static T? UseEndpoint<T>(Func<IAudioEndpointVolume, Guid, T> action)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        object? endpointObject = null;
        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            Marshal.ThrowExceptionForHR(enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia, out device));
            var iid = EndpointVolumeId;
            Marshal.ThrowExceptionForHR(device.Activate(ref iid, ClsCtxAll, IntPtr.Zero, out endpointObject));
            return action((IAudioEndpointVolume)endpointObject, Guid.Empty);
        }
        finally
        {
            if (endpointObject is not null && Marshal.IsComObject(endpointObject)) Marshal.ReleaseComObject(endpointObject);
            if (device is not null && Marshal.IsComObject(device)) Marshal.ReleaseComObject(device);
            if (enumerator is not null && Marshal.IsComObject(enumerator)) Marshal.ReleaseComObject(enumerator);
        }
    }

    private static bool Try(Func<bool?> action)
    {
        try { return action() ?? false; }
        catch { return false; }
    }

    internal enum DataFlow { Render = 0 }
    internal enum Role { Multimedia = 1 }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"), ClassInterface(ClassInterfaceType.None)]
    internal class MMDeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(DataFlow dataFlow, uint stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(DataFlow dataFlow, Role role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int classContext, IntPtr activationParameters, [MarshalAs(UnmanagedType.IUnknown)] out object interfacePointer);
        [PreserveSig] int OpenPropertyStore(int access, out IntPtr properties);
        [PreserveSig] int GetId(out IntPtr id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint channelCount);
        [PreserveSig] int SetMasterVolumeLevel(float level, ref Guid eventContext);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid eventContext);
        [PreserveSig] int GetMasterVolumeLevel(out float level);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid eventContext);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float level);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool muted, ref Guid eventContext);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool muted);
        [PreserveSig] int GetVolumeStepInfo(out uint step, out uint stepCount);
        [PreserveSig] int VolumeStepUp(ref Guid eventContext);
        [PreserveSig] int VolumeStepDown(ref Guid eventContext);
        [PreserveSig] int QueryHardwareSupport(out uint hardwareSupportMask);
        [PreserveSig] int GetVolumeRange(out float minDb, out float maxDb, out float incrementDb);
    }
}
