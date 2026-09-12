using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AudioSwitcher.AudioApi;
using Microsoft.Win32;
using YeneSound.Diagnostics;

namespace YeneSound.Audio;

internal static class NativeAudioDeviceApi
{
    private const uint DeviceStateActive = 0x00000001;
    private static readonly Guid MMDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid PolicyConfigClsid = new("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9");
    private static readonly Regex EndpointGuidRegex = new(@"\{(?<id>[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\}\s*$", RegexOptions.Compiled);
    private static readonly string[] EndpointNameProperties =
    [
        "{a45c254e-df1c-4efd-8020-67d146a850e0},2",
        "{a45c254e-df1c-4efd-8020-67d146a850e0},14",
    ];

    private static readonly string[] InterfaceNameProperties =
    [
        "{026e516e-b814-414b-83cd-856d6fef4822},2",
        "{b3f8fa53-0004-438e-9003-51a46e139bfc},6",
    ];

    public static IReadOnlyList<AudioDeviceInfo> GetDevices(DeviceType type) =>
        RunOnSta(() => GetDevicesCore(type));

    public static AudioDeviceInfo? FindDevice(Guid id, DeviceType? expectedType = null) =>
        RunOnSta(() => FindDeviceCore(id, expectedType));

    public static Guid? GetDefaultDeviceId(DeviceType type) =>
        RunOnSta(() => GetDefaultDeviceIdCore(type));

    public static AudioSwitchResult SetDefaultDevice(Guid id, DeviceType type) =>
        RunOnSta(() => SetDefaultDeviceCore(id, type));

    public static AudioSwitchResult SetDefaultEndpoint(AudioDeviceInfo device) =>
        RunOnSta(() => SetDefaultEndpointCore(device));

    public static IDisposable SubscribeToDeviceChanges(Action changed) =>
        RunOnSta(() => new DeviceNotificationSubscription(changed));

    private static IReadOnlyList<AudioDeviceInfo> GetDevicesCore(DeviceType type)
    {
        object? enumeratorObject = null;
        IMMDeviceCollection? collection = null;
        try
        {
            var enumerator = CreateEnumerator(out enumeratorObject);
            Marshal.ThrowExceptionForHR(enumerator.EnumAudioEndpoints(ToDataFlow(type), DeviceStateActive, out collection));
            Marshal.ThrowExceptionForHR(collection.GetCount(out var count));

            var defaultId = TryGetDefaultEndpointId(enumerator, ToDataFlow(type), ERole.Multimedia);
            var communicationsId = TryGetDefaultEndpointId(enumerator, ToDataFlow(type), ERole.Communications);
            var result = new List<AudioDeviceInfo>();
            for (uint i = 0; i < count; i++)
            {
                IMMDevice? device = null;
                try
                {
                    Marshal.ThrowExceptionForHR(collection.Item(i, out device));
                    var info = ToInfo(device, type, defaultId, communicationsId);
                    if (info is not null)
                        result.Add(info);
                }
                finally
                {
                    Release(device);
                }
            }

            return result
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.InterfaceName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.Id)
                .ToList();
        }
        finally
        {
            Release(collection);
            Release(enumeratorObject);
        }
    }

    private static AudioDeviceInfo? FindDeviceCore(Guid id, DeviceType? expectedType = null)
    {
        if (expectedType is DeviceType type)
            return GetDevicesCore(type).FirstOrDefault(d => d.Id == id);

        return GetDevicesCore(DeviceType.Playback)
            .Concat(GetDevicesCore(DeviceType.Capture))
            .FirstOrDefault(d => d.Id == id);
    }

    private static Guid? GetDefaultDeviceIdCore(DeviceType type)
    {
        object? enumeratorObject = null;
        IMMDevice? device = null;
        try
        {
            var enumerator = CreateEnumerator(out enumeratorObject);
            var hr = enumerator.GetDefaultAudioEndpoint(ToDataFlow(type), ERole.Multimedia, out device);
            if (hr < 0 || device is null) return null;
            var endpointId = GetDeviceId(device);
            return ParseEndpointGuid(endpointId);
        }
        finally
        {
            Release(device);
            Release(enumeratorObject);
        }
    }

    private static AudioSwitchResult SetDefaultDeviceCore(Guid id, DeviceType type)
    {
        var device = FindDeviceCore(id, type);
        if (device is null)
        {
            return AudioSwitchResult.Failure(AudioSwitchFailureReason.DeviceMissing,
                type == DeviceType.Playback
                    ? "The selected output device is no longer available."
                    : "The selected input device is no longer available.");
        }

        return SetDefaultEndpointCore(device);
    }

    private static AudioSwitchResult SetDefaultEndpointCore(AudioDeviceInfo device)
    {
        if (string.IsNullOrWhiteSpace(device.RealId))
        {
            return AudioSwitchResult.Failure(AudioSwitchFailureReason.DeviceMissing,
                "The selected device does not have a Windows endpoint id.");
        }

        object? policyObject = null;
        try
        {
            var policyType = Type.GetTypeFromCLSID(PolicyConfigClsid, throwOnError: true);
            policyObject = Activator.CreateInstance(policyType!);
            if (policyObject is not IPolicyConfig policy)
            {
                return AudioSwitchResult.Failure(AudioSwitchFailureReason.Unsupported,
                    "Windows default-device policy API is unavailable.");
            }

            foreach (var role in new[] { ERole.Console, ERole.Multimedia, ERole.Communications })
            {
                var hr = policy.SetDefaultEndpoint(device.RealId, role);
                if (hr < 0)
                    Marshal.ThrowExceptionForHR(hr);
            }

            AppLog.Info("audio", $"Native default switch applied: {device.Type} {device.DisplayName}");
            return device.Type == DeviceType.Playback
                ? AudioSwitchResult.Success("Default output changed.", output: device)
                : AudioSwitchResult.Success("Default input changed.", input: device);
        }
        catch (Exception ex)
        {
            AppLog.Error("audio", $"Native default switch failed for {device.Id} / {device.RealId}.", ex);
            return AudioSwitchResult.Failure(AudioSwitchFailureReason.Exception, ex.Message);
        }
        finally
        {
            Release(policyObject);
        }
    }

    private static AudioDeviceInfo? ToInfo(IMMDevice device, DeviceType type, string? defaultId, string? communicationsId)
    {
        var endpointId = GetDeviceId(device);
        var id = ParseEndpointGuid(endpointId);
        if (id is not Guid deviceGuid)
        {
            AppLog.Warn("audio", $"Skipping endpoint with unrecognized id format: {endpointId}");
            return null;
        }

        Marshal.ThrowExceptionForHR(device.GetState(out var stateValue));
        var names = TryGetFriendlyNames(device, type, deviceGuid);
        return new AudioDeviceInfo
        {
            Id = deviceGuid,
            RealId = endpointId,
            Name = names.Name,
            InterfaceName = names.InterfaceName,
            Type = type,
            IsDefault = string.Equals(endpointId, defaultId, StringComparison.OrdinalIgnoreCase),
            IsDefaultCommunications = string.Equals(endpointId, communicationsId, StringComparison.OrdinalIgnoreCase),
            State = ToDeviceState(stateValue),
        };
    }

    private static (string Name, string InterfaceName) TryGetFriendlyNames(IMMDevice device, DeviceType type, Guid fallbackId)
    {
        try
        {
            var registryFlow = type == DeviceType.Playback ? "Render" : "Capture";
            var path = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{registryFlow}\{{{fallbackId:D}}}\Properties";
            using var key = Registry.LocalMachine.OpenSubKey(path);

            var name = FirstRegistryString(key, EndpointNameProperties);
            var interfaceName = FirstRegistryString(key, InterfaceNameProperties);

            if (string.IsNullOrWhiteSpace(name))
                name = type == DeviceType.Playback ? "Output endpoint" : "Input endpoint";
            if (string.IsNullOrWhiteSpace(interfaceName))
                interfaceName = fallbackId.ToString("D");
            return (name, interfaceName);
        }
        catch (Exception ex)
        {
            AppLog.Warn("audio", $"Friendly-name lookup failed for endpoint {fallbackId}: {ex.Message}");
            return (type == DeviceType.Playback ? "Output endpoint" : "Input endpoint", fallbackId.ToString("D"));
        }
    }

    private static string FirstRegistryString(RegistryKey? key, IEnumerable<string> valueNames)
    {
        if (key is null) return "";
        foreach (var valueName in valueNames)
        {
            if (key.GetValue(valueName) is string value && !string.IsNullOrWhiteSpace(value))
                return value;
        }

        return "";
    }

    private static Guid? ParseEndpointGuid(string endpointId)
    {
        var match = EndpointGuidRegex.Match(endpointId);
        return match.Success && Guid.TryParse(match.Groups["id"].Value, out var guid)
            ? guid
            : null;
    }

    private static IMMDeviceEnumerator CreateEnumerator(out object enumeratorObject)
    {
        var enumeratorType = Type.GetTypeFromCLSID(MMDeviceEnumeratorClsid, throwOnError: true);
        enumeratorObject = Activator.CreateInstance(enumeratorType!)!;
        return (IMMDeviceEnumerator)enumeratorObject;
    }

    private static EDataFlow ToDataFlow(DeviceType type) =>
        type == DeviceType.Playback ? EDataFlow.Render : EDataFlow.Capture;

    private static DeviceState ToDeviceState(uint state) =>
        (state & DeviceStateActive) != 0 ? DeviceState.Active : DeviceState.Disabled;

    private static void Release(object? comObject)
    {
        // Do not manually release MMDevice RCWs. The CLR can reuse RCWs for the
        // same COM identity; FinalReleaseComObject can detach a wrapper that
        // another freshly-created call is about to use, causing InvalidComObjectException.
    }

    internal static T RunOnSta<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return action();

        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try
            {
                result = action();
            }
            catch (Exception ex)
            {
                error = ex;
            }
        })
        {
            IsBackground = true,
            Name = "YeneSound CoreAudio STA",
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();

        if (error is not null)
            throw error;
        return result!;
    }

    private static string? TryGetDefaultEndpointId(IMMDeviceEnumerator enumerator, EDataFlow flow, ERole role)
    {
        IMMDevice? device = null;
        try
        {
            var hr = enumerator.GetDefaultAudioEndpoint(flow, role, out device);
            if (hr < 0 || device is null) return null;
            return GetDeviceId(device);
        }
        finally
        {
            Release(device);
        }
    }

    private static string GetDeviceId(IMMDevice device)
    {
        IntPtr ptr = IntPtr.Zero;
        try
        {
            Marshal.ThrowExceptionForHR(device.GetId(out ptr));
            return Marshal.PtrToStringUni(ptr) ?? "";
        }
        finally
        {
            if (ptr != IntPtr.Zero)
                Marshal.FreeCoTaskMem(ptr);
        }
    }

    private enum EDataFlow
    {
        Render = 0,
        Capture = 1,
    }

    private enum ERole
    {
        Console = 0,
        Multimedia = 1,
        Communications = 2,
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig]
        int EnumAudioEndpoints(EDataFlow dataFlow, uint stateMask, [MarshalAs(UnmanagedType.Interface)] out IMMDeviceCollection devices);
        [PreserveSig]
        int GetDefaultAudioEndpoint(EDataFlow dataFlow, ERole role, [MarshalAs(UnmanagedType.Interface)] out IMMDevice endpoint);
        [PreserveSig]
        int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
        [PreserveSig]
        int RegisterEndpointNotificationCallback(IntPtr callback);
        [PreserveSig]
        int UnregisterEndpointNotificationCallback(IntPtr callback);
    }

    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class DeviceNotificationSubscription : IMMNotificationClient, IDisposable
    {
        private readonly IMMDeviceEnumerator _enumerator;
        private readonly Action _changed;
        private IntPtr _callbackPointer;
        private int _disposed;
        private int _queued;

        public DeviceNotificationSubscription(Action changed)
        {
            _changed = changed;
            _enumerator = CreateEnumerator(out _);
            // Windows does not AddRef the callback. Keep this reference until unregistration.
            _callbackPointer = Marshal.GetComInterfaceForObject(this, typeof(IMMNotificationClient));
            try
            {
                Marshal.ThrowExceptionForHR(_enumerator.RegisterEndpointNotificationCallback(_callbackPointer));
            }
            catch
            {
                Marshal.Release(_callbackPointer);
                _callbackPointer = IntPtr.Zero;
                throw;
            }
        }

        private int QueueChange()
        {
            // Notification callbacks must not block, enumerate devices, or unregister COM objects.
            if (Volatile.Read(ref _disposed) == 0 && Interlocked.Exchange(ref _queued, 1) == 0)
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    Interlocked.Exchange(ref _queued, 0);
                    if (Volatile.Read(ref _disposed) == 0) _changed();
                });
            return 0;
        }

        public int OnDeviceStateChanged(string id, uint state) => QueueChange();
        public int OnDeviceAdded(string id) => QueueChange();
        public int OnDeviceRemoved(string id) => QueueChange();
        public int OnDefaultDeviceChanged(int flow, int role, string? id) => QueueChange();
        public int OnPropertyValueChanged(string id, PropertyKey key) => QueueChange();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            RunOnSta(() =>
            {
                Marshal.ThrowExceptionForHR(_enumerator.UnregisterEndpointNotificationCallback(_callbackPointer));
                Marshal.Release(_callbackPointer);
                _callbackPointer = IntPtr.Zero;
                return true;
            });
        }
    }

    [ComImport]
    [Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        [PreserveSig]
        int GetCount(out uint count);
        [PreserveSig]
        int Item(uint index, [MarshalAs(UnmanagedType.Interface)] out IMMDevice device);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
        [PreserveSig]
        int OpenPropertyStore(uint access, IntPtr properties);
        [PreserveSig]
        int GetId(out IntPtr id);
        [PreserveSig]
        int GetState(out uint state);
    }

    [ComImport]
    [Guid("F8679F50-850A-41CF-9C72-430F290290C8")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPolicyConfig
    {
        int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr format);
        int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, [MarshalAs(UnmanagedType.Bool)] bool defaultFormat, IntPtr format);
        int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName);
        int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr endpointFormat, IntPtr mixFormat);
        int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, [MarshalAs(UnmanagedType.Bool)] bool defaultPeriod, IntPtr defaultPeriodValue, IntPtr minimumPeriodValue);
        int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr period);
        int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr mode);
        int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr mode);
        int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr key, IntPtr value);
        int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string deviceName, IntPtr key, IntPtr value);
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string deviceName, ERole role);
        int SetEndpointVisibility([MarshalAs(UnmanagedType.LPWStr)] string deviceName, [MarshalAs(UnmanagedType.Bool)] bool visible);
    }

}

// These types must be public (including their enclosing type) for the COM callback wrapper.
[ComVisible(true)]
[Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
public interface IMMNotificationClient
{
    [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, uint state);
    [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
    [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string? id);
    [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, PropertyKey key);
}

[StructLayout(LayoutKind.Sequential)]
public struct PropertyKey
{
    public Guid FormatId;
    public uint PropertyId;
}
