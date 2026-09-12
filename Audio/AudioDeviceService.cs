using AudioSwitcher.AudioApi;
using YeneSound.Diagnostics;

namespace YeneSound.Audio;

public sealed class AudioDeviceService : IDisposable
{
    private readonly object _snapshotGate = new();
    private readonly object _refreshGate = new();
    private readonly Func<DeviceType, IReadOnlyList<AudioDeviceInfo>> _getDevices;
    private readonly Func<Action, IDisposable> _subscribe;
    private readonly Func<AudioDeviceInfo, AudioSwitchResult> _setDefaultEndpoint;
    private readonly Func<DeviceType, Guid?> _getDefaultDeviceId;
    private readonly SemaphoreSlim _switchGate = new(1, 1);
    private IDisposable? _deviceNotifications;
    private Timer? _refreshDebounce;
    private Timer? _fallbackPoll;
    private IReadOnlyList<AudioDeviceInfo> _playbackSnapshot = Array.Empty<AudioDeviceInfo>();
    private IReadOnlyList<AudioDeviceInfo> _captureSnapshot = Array.Empty<AudioDeviceInfo>();
    private volatile bool _disposed;
    private bool _started;
    private bool _hasSnapshot;
    private bool _refreshing;
    private bool _refreshRequested;

    public event EventHandler? DevicesChanged;
    public string? LastError { get; private set; }

    public AudioDeviceService() : this(NativeAudioDeviceApi.GetDevices, NativeAudioDeviceApi.SubscribeToDeviceChanges) { }

    internal AudioDeviceService(
        Func<DeviceType, IReadOnlyList<AudioDeviceInfo>> getDevices,
        Func<Action, IDisposable> subscribe,
        Func<AudioDeviceInfo, AudioSwitchResult>? setDefaultEndpoint = null,
        Func<DeviceType, Guid?>? getDefaultDeviceId = null)
    {
        _getDevices = getDevices;
        _subscribe = subscribe;
        _setDefaultEndpoint = setDefaultEndpoint ?? NativeAudioDeviceApi.SetDefaultEndpoint;
        _getDefaultDeviceId = getDefaultDeviceId ?? NativeAudioDeviceApi.GetDefaultDeviceId;
    }

    public void Start()
    {
        lock (_refreshGate)
        {
            ThrowIfDisposed();
            if (_started) return;
            try
            {
                _deviceNotifications = _subscribe(RequestRefresh);
            }
            catch (Exception ex)
            {
                AppLog.Warn("audio", $"Device notifications unavailable; checking periodically. {ex.Message}");
                _fallbackPoll = new Timer(_ => RequestRefresh(), null, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));
            }
            RefreshSnapshots(publish: false, forcePublish: true);
            _started = true;
        }
    }

    public void RequestRefresh() => ScheduleDevicesChanged();

    private void ScheduleDevicesChanged()
    {
        lock (_snapshotGate)
        {
            if (_disposed) return;
            _refreshDebounce ??= new Timer(_ => RefreshSnapshotsOnWorker(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _refreshDebounce.Change(TimeSpan.FromMilliseconds(250), Timeout.InfiniteTimeSpan);
        }
    }

    private void RefreshSnapshotsOnWorker()
    {
        lock (_snapshotGate)
        {
            if (_disposed) return;
            if (_refreshing)
            {
                _refreshRequested = true;
                return;
            }
            _refreshing = true;
        }

        try
        {
            RefreshSnapshots(publish: true, forcePublish: false);
        }
        catch (Exception ex)
        {
            if (!_disposed) AppLog.Error("audio", "Native device refresh failed.", ex);
        }
        finally
        {
            lock (_snapshotGate)
            {
                _refreshing = false;
                if (_refreshRequested)
                {
                    _refreshRequested = false;
                    ScheduleDevicesChanged();
                }
            }
        }
    }

    private void RefreshSnapshots(bool publish, bool forcePublish)
    {
        var changed = forcePublish;
        lock (_refreshGate)
        {
            if (_disposed) return;
            var playback = _getDevices(DeviceType.Playback).ToList().AsReadOnly();
            var capture = _getDevices(DeviceType.Capture).ToList().AsReadOnly();
            lock (_snapshotGate)
            {
                if (_disposed) return;
                changed |= !SnapshotsEqual(_playbackSnapshot, playback) || !SnapshotsEqual(_captureSnapshot, capture);
                _playbackSnapshot = playback;
                _captureSnapshot = capture;
                _hasSnapshot = true;
            }
        }

        if (publish && changed)
        {
            AppLog.Info("audio", "Native audio device snapshot changed.");
            DevicesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static bool SnapshotsEqual(IReadOnlyList<AudioDeviceInfo> left, IReadOnlyList<AudioDeviceInfo> right)
    {
        if (left.Count != right.Count) return false;
        for (var i = 0; i < left.Count; i++)
        {
            var a = left[i];
            var b = right[i];
            if (a.Id != b.Id
                || a.RealId != b.RealId
                || a.Name != b.Name
                || a.InterfaceName != b.InterfaceName
                || a.Type != b.Type
                || a.IsDefault != b.IsDefault
                || a.IsDefaultCommunications != b.IsDefaultCommunications
                || a.State != b.State)
            {
                return false;
            }
        }

        return true;
    }

    public IReadOnlyList<AudioDeviceInfo> GetPlaybackDevices() => GetSnapshot(DeviceType.Playback);
    public IReadOnlyList<AudioDeviceInfo> GetCaptureDevices() => GetSnapshot(DeviceType.Capture);

    private IReadOnlyList<AudioDeviceInfo> GetSnapshot(DeviceType type)
    {
        ThrowIfDisposed();
        lock (_snapshotGate)
        {
            if (_hasSnapshot) return type == DeviceType.Playback ? _playbackSnapshot : _captureSnapshot;
        }

        RefreshSnapshots(publish: false, forcePublish: true);
        lock (_snapshotGate)
        {
            return type == DeviceType.Playback ? _playbackSnapshot : _captureSnapshot;
        }
    }

    public AudioDeviceInfo? FindById(Guid id)
    {
        ThrowIfDisposed();
        return GetPlaybackDevices().Concat(GetCaptureDevices()).FirstOrDefault(d => d.Id == id);
    }

    public bool SetDefault(Guid id)
    {
        var result = SetDefaultResult(id);
        LastError = result.Succeeded ? null : result.Message;
        return result.Succeeded;
    }

    public AudioSwitchResult SetDefaultResult(Guid id, DeviceType? expectedType = null) =>
        RunSwitch(() => SetDefaultCore(id, expectedType));

    public Task<AudioSwitchResult> SetDefaultAsync(Guid id, DeviceType? expectedType = null) =>
        RunSwitchAsync(() => SetDefaultCore(id, expectedType));

    public Task<AudioSwitchResult> SetDefaultsAsync(Guid outputId, Guid inputId) =>
        RunSwitchAsync(() => SetDefaultsCore(outputId, inputId));

    public Task<AudioSwitchResult> CycleDefaultAsync(DeviceType type) =>
        RunSwitchAsync(() => CycleDefaultCore(type));

    private AudioSwitchResult RunSwitch(Func<AudioSwitchResult> action)
    {
        _switchGate.Wait();
        try { return action(); }
        finally { _switchGate.Release(); }
    }

    private async Task<AudioSwitchResult> RunSwitchAsync(Func<AudioSwitchResult> action)
    {
        await _switchGate.WaitAsync().ConfigureAwait(false);
        try
        {
            // Keep one entire operation on an STA worker, including rollback and snapshot refresh.
            return await Task.Run(() => NativeAudioDeviceApi.RunOnSta(action)).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("audio", "Audio switch worker failed.", ex);
            return AudioSwitchResult.Failure(AudioSwitchFailureReason.Exception, ex.Message);
        }
        finally { _switchGate.Release(); }
    }

    private AudioSwitchResult SetDefaultCore(Guid id, DeviceType? expectedType)
    {
        try
        {
            ThrowIfDisposed();
            var device = ResolveDevice(id, expectedType);
            if (device is null)
            {
                LastError = "The selected device is no longer available.";
                return AudioSwitchResult.Failure(AudioSwitchFailureReason.DeviceMissing, LastError);
            }

            var result = _setDefaultEndpoint(device);
            LastError = result.Succeeded ? null : result.Message;
            TryRefreshSnapshots(publish: true, forcePublish: true);
            return result;
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("audio", $"Native SetDefault failed for {id}.", ex);
            return AudioSwitchResult.Failure(AudioSwitchFailureReason.Exception, ex.Message);
        }
    }

    public AudioSwitchResult SetDefaults(Guid outputId, Guid inputId) =>
        RunSwitch(() => SetDefaultsCore(outputId, inputId));

    private AudioSwitchResult SetDefaultsCore(Guid outputId, Guid inputId)
    {
        try
        {
            ThrowIfDisposed();
            var output = ResolveDevice(outputId, DeviceType.Playback);
            if (output is null)
            {
                LastError = "The selected output device is no longer available.";
                return AudioSwitchResult.Failure(AudioSwitchFailureReason.DeviceMissing, LastError);
            }

            var input = ResolveDevice(inputId, DeviceType.Capture);
            if (input is null)
            {
                LastError = "The selected input device is no longer available.";
                return AudioSwitchResult.Failure(AudioSwitchFailureReason.DeviceMissing, LastError);
            }

            var previousOutput = _getDefaultDeviceId(DeviceType.Playback);
            var previousInput = _getDefaultDeviceId(DeviceType.Capture);

            var outputResult = _setDefaultEndpoint(output);
            if (!outputResult.Succeeded)
            {
                LastError = outputResult.Message;
                return outputResult;
            }

            var inputResult = _setDefaultEndpoint(input);
            if (!inputResult.Succeeded)
            {
                var rollbackOk = TryRollback(previousOutput, previousInput);
                TryRefreshSnapshots(publish: true, forcePublish: true);
                LastError = rollbackOk
                    ? inputResult.Message + " Output was rolled back."
                    : inputResult.Message + " Rollback failed.";
                return AudioSwitchResult.Failure(
                    rollbackOk ? AudioSwitchFailureReason.ApplyFailed : AudioSwitchFailureReason.RollbackFailed,
                    LastError);
            }

            LastError = null;
            AppLog.Info("audio", $"Native profile defaults applied: output={output.DisplayName}; input={input.DisplayName}");
            TryRefreshSnapshots(publish: true, forcePublish: true);
            return AudioSwitchResult.Success("Profile applied.", output, input);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            AppLog.Error("audio", $"Native profile switch failed. output={outputId}; input={inputId}", ex);
            return AudioSwitchResult.Failure(AudioSwitchFailureReason.Exception, ex.Message);
        }
    }

    private AudioDeviceInfo? ResolveDevice(Guid id, DeviceType? expectedType)
    {
        var cached = expectedType switch
        {
            DeviceType.Playback => GetPlaybackDevices().FirstOrDefault(d => d.Id == id),
            DeviceType.Capture => GetCaptureDevices().FirstOrDefault(d => d.Id == id),
            _ => FindById(id),
        };

        if (cached is not null) return cached;
        return expectedType is DeviceType type
            ? _getDevices(type).FirstOrDefault(d => d.Id == id)
            : _getDevices(DeviceType.Playback).Concat(_getDevices(DeviceType.Capture)).FirstOrDefault(d => d.Id == id);
    }

    private bool TryRollback(Guid? outputId, Guid? inputId)
    {
        var ok = true;
        if (outputId is Guid previousOutput)
            ok &= RestoreDevice(previousOutput, DeviceType.Playback);
        if (inputId is Guid previousInput)
            ok &= RestoreDevice(previousInput, DeviceType.Capture);
        return ok;
    }

    private bool RestoreDevice(Guid id, DeviceType type)
    {
        var device = ResolveDevice(id, type);
        return device is not null && _setDefaultEndpoint(device).Succeeded;
    }

    public AudioDeviceInfo? CycleDefault(DeviceType type)
    {
        var result = RunSwitch(() => CycleDefaultCore(type));
        return result.Succeeded ? result.Output ?? result.Input : null;
    }

    private AudioSwitchResult CycleDefaultCore(DeviceType type)
    {
        try
        {
            var list = GetSnapshot(type);
            if (list.Count == 0)
            {
                LastError = type == DeviceType.Playback
                    ? "No output devices are connected. Connect speakers or headphones and try again."
                    : "No input devices are connected. Connect a microphone and try again.";
                return AudioSwitchResult.Failure(AudioSwitchFailureReason.DeviceMissing, LastError);
            }
            var currentIndex = list.ToList().FindIndex(d => d.IsDefault);
            return SetDefaultCore(list[(currentIndex + 1) % list.Count].Id, type);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            return AudioSwitchResult.Failure(AudioSwitchFailureReason.Exception, ex.Message);
        }
    }

    private void TryRefreshSnapshots(bool publish, bool forcePublish)
    {
        try
        {
            RefreshSnapshots(publish, forcePublish);
        }
        catch (Exception ex)
        {
            AppLog.Error("audio", "Native device snapshot refresh failed after switch.", ex);
        }
    }

    public void Dispose()
    {
        lock (_snapshotGate)
        {
            if (_disposed) return;
            _disposed = true;
            _refreshDebounce?.Dispose();
            _fallbackPoll?.Dispose();
        }
        try { _deviceNotifications?.Dispose(); }
        catch (Exception ex) { AppLog.Warn("audio", $"Could not unregister device notifications: {ex.Message}"); }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
