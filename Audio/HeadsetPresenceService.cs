using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using AudioSwitcher.AudioApi;
using Microsoft.Win32;
using YeneSound.Diagnostics;
using YeneSound.Settings;

namespace YeneSound.Audio;

public sealed class HeadsetPresenceChangedEventArgs(bool connected) : EventArgs
{
    public bool Connected { get; } = connected;
}

public sealed class HeadsetDetectionUnavailableEventArgs(string message) : EventArgs
{
    public string Message { get; } = message;
}

public sealed record HeadsetPresenceSnapshot(bool Supported, bool Connected, string Source, string Message);

public sealed class HeadsetPresenceService : IDisposable
{
    private static readonly TimeSpan ConnectDebounce = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan ReliableDisconnectDebounce = TimeSpan.FromMilliseconds(750);
    private static readonly TimeSpan HidDisconnectDebounce = TimeSpan.FromSeconds(8);

    private readonly AppSettings _settings;
    private readonly AudioDeviceService _audio;
    private readonly object _gate = new();
    private Timer? _timer;
    private bool? _published;
    private bool? _pending;
    private DateTime _pendingSince;
    private bool _reportedUnsupported;
    private bool _disposed;
    private bool _powerEventsSubscribed;
    private string? _reportedDetectorSource;
    private int _checking;

    public event EventHandler<HeadsetPresenceChangedEventArgs>? PresenceChanged;
    public event EventHandler<HeadsetDetectionUnavailableEventArgs>? DetectionUnavailable;

    public HeadsetPresenceService(AppSettings settings, AudioDeviceService audio)
    {
        _settings = settings;
        _audio = audio;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_disposed || _timer is not null) return;
            _timer = new Timer(_ => CheckOnWorker(), null, TimeSpan.Zero, TimeSpan.FromSeconds(1));
            TrySubscribePowerEvents();
        }
    }

    public void RequestCheck()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _timer?.Change(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1));
        }
    }

    public HeadsetPresenceSnapshot CheckNowForDiagnostics()
    {
        var result = ProbePresence();
        return new HeadsetPresenceSnapshot(result.Supported, result.Connected, result.Source, result.Message);
    }

    private void CheckOnWorker()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            if (!_settings.AutoSwitchEnabled) return;

            var result = ProbePresence();
            if (!result.Supported)
            {
                ReportUnsupported(result.Message);
                return;
            }

            _reportedUnsupported = false;
            ReportDetectorSource(result.Source);
            PublishDebounced(result);
        }
        catch (Exception ex)
        {
            AppLog.Error("headset", "Headset presence check failed.", ex);
        }
        finally
        {
            Interlocked.Exchange(ref _checking, 0);
        }
    }

    private PresenceProbeResult ProbePresence()
    {
        if (_settings.HeadsetProfile.OutputDeviceId is not Guid outputId
            || _settings.HeadsetProfile.InputDeviceId is not Guid inputId)
        {
            return PresenceProbeResult.Unsupported(
                "Headset presence unavailable: Headset mode needs both output and input devices.");
        }

        var output = _audio.FindById(outputId);
        var input = _audio.FindById(inputId);
        if (output is null || input is null)
        {
            return PresenceProbeResult.Unsupported(
                "Headset presence unavailable: the mapped headset output or input device is missing.");
        }

        if (!string.IsNullOrWhiteSpace(output.RealId))
        {
            var jack = CoreAudioJackDetector.TryGetPresence(output.RealId);
            if (jack.Supported)
                return jack;
        }

        var hid = HidTelephonyDetector.TryGetPresence(output, input);
        if (hid.Supported)
            return hid;

        return PresenceProbeResult.Unsupported(hid.Message);
    }

    private void ReportUnsupported(string message)
    {
        lock (_gate)
        {
            if (_reportedUnsupported) return;
            _reportedUnsupported = true;
            _reportedDetectorSource = null;
        }

        AppLog.Warn("headset", message);
        DetectionUnavailable?.Invoke(this, new HeadsetDetectionUnavailableEventArgs(message));
    }

    private void ReportDetectorSource(string source)
    {
        if (string.IsNullOrWhiteSpace(source)) return;

        lock (_gate)
        {
            if (string.Equals(_reportedDetectorSource, source, StringComparison.OrdinalIgnoreCase))
                return;

            _reportedDetectorSource = source;
        }

        AppLog.Info("headset", $"Headset presence detector active: {source}.");
    }

    private void PublishDebounced(PresenceProbeResult result)
    {
        var shouldPublish = false;
        var connected = result.Connected;
        lock (_gate)
        {
            if (_published == connected)
            {
                _pending = null;
                return;
            }

            var now = DateTime.UtcNow;
            if (_pending != connected)
            {
                _pending = connected;
                _pendingSince = now;
                return;
            }

            if (now - _pendingSince >= GetDebounceDelay(result))
            {
                _published = connected;
                _pending = null;
                shouldPublish = true;
            }
        }

        if (!shouldPublish) return;

        AppLog.Info("headset", connected ? "Headset presence detected: connected." : "Headset presence detected: disconnected.");
        PresenceChanged?.Invoke(this, new HeadsetPresenceChangedEventArgs(connected));
    }

    private static TimeSpan GetDebounceDelay(PresenceProbeResult result)
    {
        if (result.Connected)
            return ConnectDebounce;

        return result.Source.Contains("HID", StringComparison.OrdinalIgnoreCase)
            ? HidDisconnectDebounce
            : ReliableDisconnectDebounce;
    }

    private void TrySubscribePowerEvents()
    {
        if (_powerEventsSubscribed) return;

        try
        {
            SystemEvents.PowerModeChanged += OnPowerModeChanged;
            _powerEventsSubscribed = true;
        }
        catch (Exception ex)
        {
            AppLog.Warn("headset", $"Power resume headset checks unavailable: {ex.Message}");
        }
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
            RequestCheck();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _timer?.Dispose();
            if (_powerEventsSubscribed)
            {
                SystemEvents.PowerModeChanged -= OnPowerModeChanged;
                _powerEventsSubscribed = false;
            }
        }
    }

    private sealed record PresenceProbeResult(bool Supported, bool Connected, string Message, string Source)
    {
        public static PresenceProbeResult Unsupported(string message, string source = "") => new(false, false, message, source);
        public static PresenceProbeResult Available(bool connected, string source, string message = "") => new(true, connected, message, source);
    }

    private static class HidTelephonyDetector
    {
        private const ushort TelephonyUsagePage = 0x000B;
        private const ushort HeadsetUsage = 0x0005;
        private static readonly Regex VidPidRegex = new(@"VID_(?<vid>[0-9a-fA-F]{4})&PID_(?<pid>[0-9a-fA-F]{4})", RegexOptions.Compiled);
        private static readonly string[] EndpointHardwareProperties =
        [
            "{b3f8fa53-0004-438e-9003-51a46e139bfc},2",
            "{80f111c3-b103-42e1-afb6-db7a6fa8be1f},0",
            "{9dad2fed-3c19-4cde-b3c9-1bd56be25698},0",
            "{9dad2fed-48d0-4651-84a3-00ffd31a81ae},0",
        ];

        public static PresenceProbeResult TryGetPresence(AudioDeviceInfo output, AudioDeviceInfo input)
        {
            var signatures = GetUsbSignatures(output, input).ToList();
            if (signatures.Count == 0)
            {
                return PresenceProbeResult.Unsupported(
                    "Headset presence unsupported: the mapped headset endpoint does not expose a USB hardware id.");
            }

            var knownHyperXCloud = IsKnownHyperXCloudWireless(output, input, signatures);
            var sawMatchingHid = false;
            var sawTelephonyCollection = false;
            var sawReadableTelephonyReport = false;
            var lastError = "";

            foreach (var path in HidApi.EnumerateDevicePaths())
            {
                var signature = signatures.FirstOrDefault(s => path.Contains(s.PathNeedle, StringComparison.OrdinalIgnoreCase));
                if (signature is null) continue;

                sawMatchingHid = true;
                var details = HidApi.ReadDetails(path);
                if (details is null)
                    continue;

                lastError = details.Error;
                if (knownHyperXCloud
                    && signature.IsHyperXCloudWireless
                    && details.UsagePage == 0xff13
                    && details.Usage == 0x0001
                    && details.Report7 is { Length: > 1 } vendorReport)
                {
                    var connected = vendorReport.Skip(1).Any(b => b != 0);
                    return PresenceProbeResult.Available(
                        connected,
                        source: "HyperX vendor HID report",
                        message: connected
                            ? "HyperX vendor HID report indicates the headset is awake."
                            : "HyperX vendor HID report indicates the headset is powered off or asleep.");
                }

                if (details.UsagePage != TelephonyUsagePage || details.Usage != HeadsetUsage)
                    continue;

                sawTelephonyCollection = true;
                if (details.InputReportLength == 0 || details.ReadableInputReport)
                {
                    sawReadableTelephonyReport = true;
                    break;
                }
            }

            if (sawReadableTelephonyReport)
            {
                return PresenceProbeResult.Available(
                    connected: true,
                    source: "USB HID headset collection",
                    message: "Headset HID telephony collection is present and readable.");
            }

            if (knownHyperXCloud && sawMatchingHid)
            {
                return PresenceProbeResult.Available(
                    connected: false,
                    source: "USB HID headset collection",
                    message: sawTelephonyCollection
                        ? "HyperX headset HID collection is present but not returning state."
                        : "HyperX headset HID telephony collection is not currently visible.");
            }

            if (sawMatchingHid)
            {
                return PresenceProbeResult.Unsupported(
                    sawTelephonyCollection
                        ? "Headset presence unsupported: the HID headset collection did not return a readable state."
                        : "Headset presence unsupported: matching USB HID devices exist, but no HID headset collection was exposed.");
            }

            return PresenceProbeResult.Unsupported(
                string.IsNullOrWhiteSpace(lastError)
                    ? "Headset presence unsupported: no matching USB HID device was found for the mapped headset endpoint."
                    : "Headset presence unsupported: " + lastError);
        }

        private static IEnumerable<UsbSignature> GetUsbSignatures(params AudioDeviceInfo[] devices)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var device in devices)
            {
                foreach (var value in ReadEndpointHardwareValues(device))
                {
                    var match = VidPidRegex.Match(value);
                    if (!match.Success) continue;

                    var vid = match.Groups["vid"].Value.ToUpperInvariant();
                    var pid = match.Groups["pid"].Value.ToUpperInvariant();
                    if (!seen.Add($"{vid}:{pid}")) continue;

                    yield return new UsbSignature(vid, pid, device.DisplayName);
                }
            }
        }

        private static IEnumerable<string> ReadEndpointHardwareValues(AudioDeviceInfo device)
        {
            var flow = device.Type == DeviceType.Playback ? "Render" : "Capture";
            var path = $@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\{flow}\{{{device.Id:D}}}\Properties";

            using var key = Registry.LocalMachine.OpenSubKey(path);
            if (key is null) yield break;

            foreach (var property in EndpointHardwareProperties)
            {
                foreach (var value in ExpandRegistryValue(key.GetValue(property)))
                    yield return value;
            }
        }

        private static IEnumerable<string> ExpandRegistryValue(object? value)
        {
            switch (value)
            {
                case string text when !string.IsNullOrWhiteSpace(text):
                    yield return text;
                    break;
                case string[] values:
                    foreach (var item in values)
                    {
                        if (!string.IsNullOrWhiteSpace(item))
                            yield return item;
                    }
                    break;
            }
        }

        private static bool IsKnownHyperXCloudWireless(
            AudioDeviceInfo output,
            AudioDeviceInfo input,
            IReadOnlyList<UsbSignature> signatures)
        {
            if (signatures.Any(s =>
                    string.Equals(s.Vid, "03F0", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.Pid, "06BE", StringComparison.OrdinalIgnoreCase)))
            {
                return true;
            }

            return output.DisplayName.Contains("HyperX Cloud III", StringComparison.OrdinalIgnoreCase)
                || input.DisplayName.Contains("HyperX Cloud III", StringComparison.OrdinalIgnoreCase);
        }

        private sealed record UsbSignature(string Vid, string Pid, string Label)
        {
            public string PathNeedle { get; } = $"vid_{Vid}&pid_{Pid}";
            public bool IsHyperXCloudWireless { get; } =
                string.Equals(Vid, "03F0", StringComparison.OrdinalIgnoreCase)
                && string.Equals(Pid, "06BE", StringComparison.OrdinalIgnoreCase);
        }

        private sealed record HidDetails(
            ushort UsagePage,
            ushort Usage,
            ushort InputReportLength,
            bool ReadableInputReport,
            byte[]? Report7,
            string Error);

        private static class HidApi
        {
            private const uint DigcfPresent = 0x00000002;
            private const uint DigcfDeviceInterface = 0x00000010;
            private const uint FileShareRead = 0x00000001;
            private const uint FileShareWrite = 0x00000002;
            private const uint OpenExisting = 3;
            private const uint GenericRead = 0x80000000;
            private const uint GenericWrite = 0x40000000;
            private static readonly IntPtr InvalidHandleValue = new(-1);

            public static IEnumerable<string> EnumerateDevicePaths()
            {
                HidD_GetHidGuid(out var hidGuid);
                var deviceInfoSet = SetupDiGetClassDevs(
                    ref hidGuid,
                    IntPtr.Zero,
                    IntPtr.Zero,
                    DigcfPresent | DigcfDeviceInterface);

                if (deviceInfoSet == InvalidHandleValue)
                    yield break;

                try
                {
                    for (uint index = 0; ; index++)
                    {
                        var interfaceData = new SpDeviceInterfaceData
                        {
                            CbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>(),
                        };

                        if (!SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData))
                            yield break;

                        SetupDiGetDeviceInterfaceDetail(
                            deviceInfoSet,
                            ref interfaceData,
                            IntPtr.Zero,
                            0,
                            out var requiredSize,
                            IntPtr.Zero);

                        if (requiredSize == 0)
                            continue;

                        var detailData = Marshal.AllocHGlobal((int)requiredSize);
                        try
                        {
                            Marshal.WriteInt32(detailData, IntPtr.Size == 8 ? 8 : 6);
                            var deviceInfoData = new SpDevinfoData
                            {
                                CbSize = (uint)Marshal.SizeOf<SpDevinfoData>(),
                            };

                            if (!SetupDiGetDeviceInterfaceDetail(
                                    deviceInfoSet,
                                    ref interfaceData,
                                    detailData,
                                    requiredSize,
                                    out _,
                                    ref deviceInfoData))
                            {
                                continue;
                            }

                            var path = Marshal.PtrToStringUni(IntPtr.Add(detailData, 4));
                            if (!string.IsNullOrWhiteSpace(path))
                                yield return path;
                        }
                        finally
                        {
                            Marshal.FreeHGlobal(detailData);
                        }
                    }
                }
                finally
                {
                    SetupDiDestroyDeviceInfoList(deviceInfoSet);
                }
            }

            public static HidDetails? ReadDetails(string path)
            {
                var handle = Open(path, GenericRead | GenericWrite, out var canRead);
                if (handle == InvalidHandleValue)
                    handle = Open(path, GenericRead, out canRead);
                if (handle == InvalidHandleValue)
                    handle = Open(path, 0, out canRead);
                if (handle == InvalidHandleValue)
                    return new HidDetails(0, 0, 0, false, null, "Could not open HID device: " + Marshal.GetLastWin32Error());

                try
                {
                    if (!HidD_GetPreparsedData(handle, out var preparsedData))
                        return new HidDetails(0, 0, 0, false, null, "Could not read HID preparsed data: " + Marshal.GetLastWin32Error());

                    try
                    {
                        _ = HidP_GetCaps(preparsedData, out var caps);
                        var report7 = canRead ? TryReadInputReport(handle, caps.InputReportByteLength, 7) : null;
                        var readable = report7 is not null || canRead && CanReadAnyInputReport(handle, caps.InputReportByteLength);
                        return new HidDetails(caps.UsagePage, caps.Usage, caps.InputReportByteLength, readable, report7, "");
                    }
                    finally
                    {
                        HidD_FreePreparsedData(preparsedData);
                    }
                }
                finally
                {
                    CloseHandle(handle);
                }
            }

            private static IntPtr Open(string path, uint access, out bool canRead)
            {
                canRead = (access & GenericRead) != 0;
                return CreateFile(
                    path,
                    access,
                    FileShareRead | FileShareWrite,
                    IntPtr.Zero,
                    OpenExisting,
                    0,
                    IntPtr.Zero);
            }

            private static bool CanReadAnyInputReport(IntPtr handle, ushort inputReportLength)
            {
                if (inputReportLength == 0) return false;

                for (var reportId = 0; reportId <= 15; reportId++)
                {
                    if (TryReadInputReport(handle, inputReportLength, reportId) is not null)
                        return true;
                }

                return false;
            }

            private static byte[]? TryReadInputReport(IntPtr handle, ushort inputReportLength, int reportId)
            {
                if (inputReportLength == 0) return null;

                var buffer = new byte[inputReportLength];
                buffer[0] = (byte)reportId;
                return HidD_GetInputReport(handle, buffer, buffer.Length) ? buffer : null;
            }

            [DllImport("hid.dll")]
            private static extern void HidD_GetHidGuid(out Guid hidGuid);

            [DllImport("hid.dll", SetLastError = true)]
            private static extern bool HidD_GetPreparsedData(IntPtr hidDeviceObject, out IntPtr preparsedData);

            [DllImport("hid.dll", SetLastError = true)]
            private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

            [DllImport("hid.dll", SetLastError = true)]
            private static extern bool HidD_GetInputReport(IntPtr hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

            [DllImport("hid.dll")]
            private static extern int HidP_GetCaps(IntPtr preparsedData, out HidpCaps capabilities);

            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern IntPtr SetupDiGetClassDevs(
                ref Guid classGuid,
                IntPtr enumerator,
                IntPtr hwndParent,
                uint flags);

            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern bool SetupDiEnumDeviceInterfaces(
                IntPtr deviceInfoSet,
                IntPtr deviceInfoData,
                ref Guid interfaceClassGuid,
                uint memberIndex,
                ref SpDeviceInterfaceData deviceInterfaceData);

            [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool SetupDiGetDeviceInterfaceDetail(
                IntPtr deviceInfoSet,
                ref SpDeviceInterfaceData deviceInterfaceData,
                IntPtr deviceInterfaceDetailData,
                uint deviceInterfaceDetailDataSize,
                out uint requiredSize,
                IntPtr deviceInfoData);

            [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern bool SetupDiGetDeviceInterfaceDetail(
                IntPtr deviceInfoSet,
                ref SpDeviceInterfaceData deviceInterfaceData,
                IntPtr deviceInterfaceDetailData,
                uint deviceInterfaceDetailDataSize,
                out uint requiredSize,
                ref SpDevinfoData deviceInfoData);

            [DllImport("setupapi.dll", SetLastError = true)]
            private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

            [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
            private static extern IntPtr CreateFile(
                string fileName,
                uint desiredAccess,
                uint shareMode,
                IntPtr securityAttributes,
                uint creationDisposition,
                uint flagsAndAttributes,
                IntPtr templateFile);

            [DllImport("kernel32.dll", SetLastError = true)]
            private static extern bool CloseHandle(IntPtr handle);

            [StructLayout(LayoutKind.Sequential)]
            private struct SpDeviceInterfaceData
            {
                public uint CbSize;
                public Guid InterfaceClassGuid;
                public uint Flags;
                public UIntPtr Reserved;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct SpDevinfoData
            {
                public uint CbSize;
                public Guid ClassGuid;
                public uint DevInst;
                public UIntPtr Reserved;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct HidpCaps
            {
                public ushort Usage;
                public ushort UsagePage;
                public ushort InputReportByteLength;
                public ushort OutputReportByteLength;
                public ushort FeatureReportByteLength;
                [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
                public ushort[] Reserved;
                public ushort NumberLinkCollectionNodes;
                public ushort NumberInputButtonCaps;
                public ushort NumberInputValueCaps;
                public ushort NumberInputDataIndices;
                public ushort NumberOutputButtonCaps;
                public ushort NumberOutputValueCaps;
                public ushort NumberOutputDataIndices;
                public ushort NumberFeatureButtonCaps;
                public ushort NumberFeatureValueCaps;
                public ushort NumberFeatureDataIndices;
            }
        }
    }

    private static class CoreAudioJackDetector
    {
        private const uint ClsCtxAll = 23;
        private const uint ClsCtxInprocServer = 1;
        private const uint JackPresenceDetectCapability = 0x00000001;
        private static readonly Guid MMDeviceEnumeratorClsid = new("BCDE0395-E52F-467C-8E3D-C4579291692E");

        public static PresenceProbeResult TryGetPresence(string realDeviceId)
        {
            object? enumeratorObject = null;
            object? topologyObject = null;
            object? partObject = null;
            object? jackObject = null;
            object? jack2Object = null;
            IMMDevice? device = null;
            IConnector? connectorFrom = null;
            IConnector? connectorTo = null;

            try
            {
                var enumeratorType = Type.GetTypeFromCLSID(MMDeviceEnumeratorClsid, throwOnError: true);
                enumeratorObject = Activator.CreateInstance(enumeratorType!);
                if (enumeratorObject is null)
                    return PresenceProbeResult.Unsupported("Headset presence unsupported: Windows audio device enumerator could not be created.");

                var enumerator = (IMMDeviceEnumerator)enumeratorObject;
                Marshal.ThrowExceptionForHR(enumerator.GetDevice(realDeviceId, out device));

                var topologyId = typeof(IDeviceTopology).GUID;
                Marshal.ThrowExceptionForHR(device.Activate(ref topologyId, ClsCtxAll, IntPtr.Zero, out topologyObject));
                var topology = (IDeviceTopology)topologyObject;

                Marshal.ThrowExceptionForHR(topology.GetConnector(0, out connectorFrom));
                var hr = connectorFrom.GetConnectedTo(out connectorTo);
                if (hr < 0)
                    return PresenceProbeResult.Unsupported("Headset presence unsupported: endpoint topology has no connected adapter jack.");

                var partId = typeof(IPart).GUID;
                var part = TryQueryInterface<IPart>(connectorTo, partId, out partObject);
                if (part is null)
                    return PresenceProbeResult.Unsupported("Headset presence unsupported: adapter connector does not expose jack-part details.");

                var jack2Id = typeof(IKsJackDescription2).GUID;
                hr = part.Activate(ClsCtxInprocServer, ref jack2Id, out jack2Object);
                if (hr < 0)
                    return PresenceProbeResult.Unsupported("Headset presence unsupported: driver does not expose jack detection capability.");

                var jack2 = (IKsJackDescription2)jack2Object;
                Marshal.ThrowExceptionForHR(jack2.GetJackCount(out var jack2Count));
                var hasPresenceCapability = false;
                for (uint i = 0; i < jack2Count; i++)
                {
                    Marshal.ThrowExceptionForHR(jack2.GetJackDescription2(i, out var desc2));
                    if ((desc2.JackCapabilities & JackPresenceDetectCapability) != 0)
                        hasPresenceCapability = true;
                }

                if (!hasPresenceCapability)
                    return PresenceProbeResult.Unsupported("Headset presence unsupported: jack reports no presence-detect capability.");

                var jackId = typeof(IKsJackDescription).GUID;
                hr = part.Activate(ClsCtxInprocServer, ref jackId, out jackObject);
                if (hr < 0)
                    return PresenceProbeResult.Unsupported("Headset presence unsupported: driver exposes capability but not jack state.");

                var jack = (IKsJackDescription)jackObject;
                Marshal.ThrowExceptionForHR(jack.GetJackCount(out var jackCount));
                if (jackCount == 0)
                    return PresenceProbeResult.Unsupported("Headset presence unsupported: no jack descriptions are available.");

                var anyConnected = false;
                for (uint i = 0; i < jackCount; i++)
                {
                    Marshal.ThrowExceptionForHR(jack.GetJackDescription(i, out var desc));
                    anyConnected |= desc.IsConnected;
                }

                return PresenceProbeResult.Available(anyConnected, "CoreAudio jack topology");
            }
            catch (InvalidCastException)
            {
                return PresenceProbeResult.Unsupported("Headset presence unsupported: Windows did not expose jack-presence details for this endpoint.");
            }
            catch (Exception ex)
            {
                return PresenceProbeResult.Unsupported("Headset presence unsupported: " + ex.Message);
            }
            finally
            {
                Release(jack2Object);
                Release(jackObject);
                Release(partObject);
                Release(connectorTo);
                Release(connectorFrom);
                Release(topologyObject);
                Release(device);
                Release(enumeratorObject);
            }
        }

        private static void Release(object? comObject)
        {
            // Let the CLR own RCW lifetime. Manual FinalReleaseComObject can detach
            // wrappers that COM interop may still reuse on later audio calls.
        }

        private static T? TryQueryInterface<T>(object source, Guid iid, out object? queried)
            where T : class
        {
            queried = null;
            var unknown = IntPtr.Zero;
            var iface = IntPtr.Zero;
            try
            {
                unknown = Marshal.GetIUnknownForObject(source);
                var hr = Marshal.QueryInterface(unknown, in iid, out iface);
                if (hr < 0 || iface == IntPtr.Zero)
                    return null;

                queried = Marshal.GetObjectForIUnknown(iface);
                return queried as T;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (iface != IntPtr.Zero) Marshal.Release(iface);
                if (unknown != IntPtr.Zero) Marshal.Release(unknown);
            }
        }

        [ComImport]
        [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDeviceEnumerator
        {
            int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            int GetDefaultAudioEndpoint(int dataFlow, int role, out IntPtr endpoint);
            int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
            int RegisterEndpointNotificationCallback(IntPtr callback);
            int UnregisterEndpointNotificationCallback(IntPtr callback);
        }

        [ComImport]
        [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IMMDevice
        {
            int Activate(ref Guid iid, uint clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            int OpenPropertyStore(int access, out IntPtr properties);
            int GetId(out IntPtr id);
            int GetState(out int state);
        }

        [ComImport]
        [Guid("2A07407E-6497-4A18-9787-32F79BD0D98F")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IDeviceTopology
        {
            int GetConnectorCount(out uint count);
            int GetConnector(uint index, out IConnector connector);
        }

        [ComImport]
        [Guid("9c2c4058-23f5-41de-877a-df3af236a09e")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IConnector
        {
            int GetType(out int type);
            int GetDataFlow(out int flow);
            int ConnectTo(IConnector connectTo);
            int Disconnect();
            int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool connected);
            int GetConnectedTo(out IConnector connector);
            int GetConnectorIdConnectedTo(out IntPtr connectorId);
            int GetDeviceIdConnectedTo(out IntPtr deviceId);
        }

        [ComImport]
        [Guid("AE2DE0E4-5BCA-4F2D-AA46-5D13F8FDB3A9")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IPart
        {
            int GetName(out IntPtr name);
            int GetLocalId(out uint id);
            int GetGlobalId(out IntPtr id);
            int GetPartType(out int partType);
            int GetSubType(out Guid subType);
            int GetControlInterfaceCount(out uint count);
            int GetControlInterface(uint index, out IntPtr controlInterface);
            int EnumPartsIncoming(out IntPtr parts);
            int EnumPartsOutgoing(out IntPtr parts);
            int GetTopologyObject(out IntPtr topology);
            int Activate(uint clsContext, ref Guid iid, [MarshalAs(UnmanagedType.IUnknown)] out object instance);
            int RegisterControlChangeCallback(ref Guid iid, IntPtr notify);
            int UnregisterControlChangeCallback(IntPtr notify);
        }

        [ComImport]
        [Guid("4509F757-2D46-4637-8E62-CE7DB944F57B")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IKsJackDescription
        {
            int GetJackCount(out uint count);
            int GetJackDescription(uint index, out KsJackDescription description);
        }

        [ComImport]
        [Guid("478F3A9B-E0C9-4827-9228-6F5505FFE76A")]
        [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IKsJackDescription2
        {
            int GetJackCount(out uint count);
            int GetJackDescription2(uint index, out KsJackDescription2 description);
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KsJackDescription
        {
            public uint ChannelMapping;
            public uint Color;
            public int ConnectionType;
            public int GeoLocation;
            public int GenLocation;
            public int PortConnection;
            [MarshalAs(UnmanagedType.Bool)]
            public bool IsConnected;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KsJackDescription2
        {
            public uint DeviceStateInfo;
            public uint JackCapabilities;
        }
    }
}
