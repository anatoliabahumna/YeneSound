using System.Collections.Generic;
using System.Linq;
using AudioSwitcher.AudioApi;
using AudioSwitcher.AudioApi.CoreAudio;

namespace YeneSound.Audio;

public sealed class AudioDeviceService : IDisposable
{
    private readonly CoreAudioController _controller = new();
    private readonly object _gate = new();
    private IDisposable? _subscription;
    private Timer? _refreshDebounce;
    private bool _disposed;

    public event EventHandler? DevicesChanged;
    public string? LastError { get; private set; }

    public void Start()
    {
        ThrowIfDisposed();
        _subscription = _controller.AudioDeviceChanged.Subscribe(
            new ActionObserver<DeviceChangedArgs>(_ => ScheduleDevicesChanged()));
    }

    private void ScheduleDevicesChanged()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _refreshDebounce ??= new Timer(_ => RaiseDevicesChanged(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            _refreshDebounce.Change(TimeSpan.FromMilliseconds(250), Timeout.InfiniteTimeSpan);
        }
    }

    private void RaiseDevicesChanged()
    {
        if (_disposed) return;
        DevicesChanged?.Invoke(this, EventArgs.Empty);
    }

    private sealed class ActionObserver<T>(Action<T> action) : IObserver<T>
    {
        public void OnCompleted() { }
        public void OnError(Exception error) { }
        public void OnNext(T value) => action(value);
    }

    public IReadOnlyList<AudioDeviceInfo> GetPlaybackDevices() => Snapshot(DeviceType.Playback);
    public IReadOnlyList<AudioDeviceInfo> GetCaptureDevices() => Snapshot(DeviceType.Capture);

    private IReadOnlyList<AudioDeviceInfo> Snapshot(DeviceType type)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            return _controller
                .GetDevices(type, DeviceState.Active)
                .Select(ToInfo)
                .OrderBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.InterfaceName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(d => d.Id)
                .ToList();
        }
    }

    public AudioDeviceInfo? FindById(Guid id)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            var dev = _controller.GetDevice(id);
            return dev is null ? null : ToInfo(dev);
        }
    }

    public bool SetDefault(Guid id)
    {
        ThrowIfDisposed();
        lock (_gate)
        {
            LastError = null;
            try
            {
                var dev = _controller.GetDevice(id);
                if (dev is null)
                {
                    LastError = "The selected device is no longer available.";
                    return false;
                }

                if (!dev.State.HasFlag(DeviceState.Active))
                {
                    LastError = "The selected device is not active.";
                    return false;
                }

                dev.SetAsDefault();
                dev.SetAsDefaultCommunications();
                return true;
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
                return false;
            }
        }
    }

    public AudioDeviceInfo? CycleDefault(DeviceType type)
    {
        var list = Snapshot(type);
        if (list.Count == 0) return null;
        var currentIndex = list.ToList().FindIndex(d => d.IsDefault);
        var nextIndex = (currentIndex + 1) % list.Count;
        var next = list[nextIndex];
        return SetDefault(next.Id) ? next : null;
    }

    private static AudioDeviceInfo ToInfo(CoreAudioDevice d) => new()
    {
        Id = d.Id,
        Name = d.Name ?? "",
        InterfaceName = d.InterfaceName ?? "",
        Type = d.DeviceType,
        IsDefault = d.IsDefaultDevice,
        IsDefaultCommunications = d.IsDefaultCommunicationsDevice,
        State = d.State,
    };

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _refreshDebounce?.Dispose();
            _subscription?.Dispose();
            _controller.Dispose();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }
}
