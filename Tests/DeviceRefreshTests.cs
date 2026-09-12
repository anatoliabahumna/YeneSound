using AudioSwitcher.AudioApi;
using YeneSound.Audio;
using static YeneSound.RegressionTests.Program;

namespace YeneSound.RegressionTests;

internal static class DeviceRefreshTests
{
    internal static IEnumerable<(string Name, Action Run)> Cases =>
    [
        ("Empty device snapshots are cached", EmptySnapshots),
        ("Device notifications update lists and defaults", ChangedDevices),
        ("Unchanged snapshots do not rebuild the UI", UnchangedDevices),
        ("Device change bursts are debounced", Bursts),
        ("Notifications during an active refresh are retained", DuringRefresh),
        ("Disposal cancels pending refreshes and notifications", Disposal),
    ];

    private static AudioDeviceInfo Device(Guid id, bool isDefault = true) => new()
    {
        Id = id, Name = "Test output", Type = DeviceType.Playback, State = DeviceState.Active, IsDefault = isDefault,
    };

    private static void WaitFor(Func<bool> condition, string message) =>
        Check(SpinWait.SpinUntil(condition, TimeSpan.FromSeconds(5)), message);

    private static void EmptySnapshots()
    {
        var source = new DeviceSource();
        using var audio = source.CreateService();
        audio.Start();
        for (var i = 0; i < 100; i++)
        {
            Check(audio.GetCaptureDevices().Count == 0, "Empty input snapshot changed.");
            Check(audio.GetPlaybackDevices().Count == 0, "Empty output snapshot changed.");
            Check(audio.FindById(Guid.NewGuid()) is null, "An unknown device was found.");
        }
        Check(source.Reads == 2, $"Empty reads performed {source.Reads} enumerations instead of 2.");
        audio.Start();
        Check(source.Subscriptions == 1, "Starting twice duplicated a subscription.");
    }

    private static void ChangedDevices()
    {
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var source = new DeviceSource { Outputs = [Device(first)] };
        using var audio = source.CreateService();
        audio.Start();
        var events = 0;
        audio.DevicesChanged += (_, _) => Interlocked.Increment(ref events);
        source.Outputs = [Device(first, false), Device(second)];
        source.Notify();
        WaitFor(() => Volatile.Read(ref events) == 1, "Device arrival was not published.");
        Check(audio.GetPlaybackDevices().Single(d => d.IsDefault).Id == second, "New Windows default was not reflected.");
        source.Outputs = [];
        source.Notify();
        WaitFor(() => Volatile.Read(ref events) == 2, "Device removal was not published.");
        Check(audio.GetPlaybackDevices().Count == 0, "Removed endpoints remain visible.");
    }

    private static void UnchangedDevices()
    {
        var source = new DeviceSource { Outputs = [Device(Guid.NewGuid())] };
        using var audio = source.CreateService();
        audio.Start();
        var events = 0;
        audio.DevicesChanged += (_, _) => Interlocked.Increment(ref events);
        source.Notify();
        WaitFor(() => source.Reads >= 4, "Refresh did not run.");
        Check(events == 0, "Unchanged devices generated a UI rebuild.");
    }

    private static void Bursts()
    {
        var source = new DeviceSource();
        using var audio = source.CreateService();
        audio.Start();
        source.Outputs = [Device(Guid.NewGuid())];
        using var changed = new ManualResetEventSlim();
        audio.DevicesChanged += (_, _) => changed.Set();
        for (var i = 0; i < 50; i++) source.Notify();
        Check(changed.Wait(TimeSpan.FromSeconds(5)), "The burst never refreshed.");
        Check(source.Reads == 4, $"A 50-event burst caused {source.Reads / 2} snapshots instead of one refresh.");
    }

    private static void DuringRefresh()
    {
        var source = new DeviceSource();
        using var audio = source.CreateService();
        audio.Start();
        using var reading = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        source.OnRead = () =>
        {
            source.OnRead = null;
            reading.Set();
            Check(release.Wait(TimeSpan.FromSeconds(5)), "Test refresh was not released.");
        };
        source.Notify();
        Check(reading.Wait(TimeSpan.FromSeconds(5)), "First refresh did not start.");
        try
        {
            source.Outputs = [Device(Guid.NewGuid())];
            source.Notify();
            // Allow the second debounced request to arrive while enumeration is blocked.
            Thread.Sleep(350);
        }
        finally { release.Set(); }
        WaitFor(() => audio.GetPlaybackDevices().Count == 1, "A change during enumeration was lost.");
    }

    private static void Disposal()
    {
        var source = new DeviceSource();
        var audio = source.CreateService();
        audio.Start();
        source.Notify();
        audio.Dispose();
        source.Notify();
        audio.Dispose();
        Thread.Sleep(350);
        Check(source.Reads == 2 && source.Unsubscriptions == 1, "Work or duplicate cleanup occurred after disposal.");
    }

    internal static void LiveAudio()
    {
        // Read-only: verify the real COM contract, without setting any Windows defaults.
        using var subscription = NativeAudioDeviceApi.SubscribeToDeviceChanges(() => { });
        var outputs = NativeAudioDeviceApi.GetDevices(DeviceType.Playback);
        var inputs = NativeAudioDeviceApi.GetDevices(DeviceType.Capture);
        Check(outputs.All(d => d.Type == DeviceType.Playback && d.Id != Guid.Empty), "Invalid native output.");
        Check(inputs.All(d => d.Type == DeviceType.Capture && d.Id != Guid.Empty), "Invalid native input.");
        Console.WriteLine($"  Windows: {outputs.Count} outputs, {inputs.Count} inputs; notification registration succeeded.");
    }

    private sealed class DeviceSource
    {
        public IReadOnlyList<AudioDeviceInfo> Outputs = [];
        public Action? OnRead;
        private Action? _changed;
        public int Reads;
        public int Subscriptions;
        public int Unsubscriptions;

        public AudioDeviceService CreateService() => new(type =>
        {
            var devices = type == DeviceType.Playback ? Outputs : [];
            if (type == DeviceType.Playback) OnRead?.Invoke();
            Interlocked.Increment(ref Reads);
            return devices;
        }, changed =>
        {
            Subscriptions++;
            _changed = changed;
            return new Cleanup(() => { _changed = null; Unsubscriptions++; });
        });

        public void Notify() => _changed?.Invoke();
    }

    private sealed class Cleanup(Action cleanup) : IDisposable
    {
        public void Dispose() => cleanup();
    }
}
