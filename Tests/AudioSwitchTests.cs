using System.Collections.Concurrent;
using System.IO;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;
using YeneSound.Settings;
using static YeneSound.RegressionTests.Program;

namespace YeneSound.RegressionTests;

internal static class AudioSwitchTests
{
    internal static IEnumerable<(string Name, Action Run)> Cases =>
    [
        ("Switches yield and keep profile operations together", SerializedSwitches),
        ("Rapid cycle requests use the latest default", RapidCycles),
        ("Input failure rolls output back and refreshes visible defaults", Rollback),
        ("Empty cycle reports its own failure", EmptyCycle),
        ("Queued switches do not apply after disposal", DisposedQueue),
        ("A settings-save failure preserves audio success and reports a warning", SaveFailure),
        ("Incomplete profiles do not change audio or settings", IncompleteProfile),
        ("Concurrent profiles report busy without interleaving", BusyProfile),
        ("Profile completion stays on the caller's UI context", CallerContext),
    ];

    private static void SerializedSwitches()
    {
        var backend = new FakeAudioBackend();
        using var audio = backend.CreateService();
        audio.Start();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        backend.BeforeApply = device =>
        {
            if (device.Id != backend.OutputB) return;
            entered.Set();
            Check(release.Wait(TimeSpan.FromSeconds(5)), "The asynchronous switch blocked the caller.");
        };
        var profile = audio.SetDefaultsAsync(backend.OutputB, backend.InputB);
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "The native worker never started.");
            Check(!profile.IsCompleted, "The calling thread waited for the native switch.");
            var single = audio.SetDefaultAsync(backend.OutputA, DeviceType.Playback);
            Check(!single.IsCompleted, "A competing switch bypassed serialization.");
            release.Set();
            Check(profile.GetAwaiter().GetResult().Succeeded && single.GetAwaiter().GetResult().Succeeded, "Switch failed.");
            Check(backend.Applied.SequenceEqual(new[] { backend.OutputB, backend.InputB, backend.OutputA }),
                "A single-device switch interrupted the profile's output/input pair.");
        }
        finally { release.Set(); }
    }

    private static void RapidCycles()
    {
        var backend = new FakeAudioBackend();
        using var audio = backend.CreateService();
        audio.Start();
        var results = Task.WhenAll(Enumerable.Range(0, 3).Select(_ => audio.CycleDefaultAsync(DeviceType.Playback))).GetAwaiter().GetResult();
        Check(results.All(r => r.Succeeded), "A cycle failed.");
        Check(backend.Applied.SequenceEqual(new[] { backend.OutputB, backend.OutputA, backend.OutputB }), "Cycles read stale defaults.");
    }

    private static void Rollback()
    {
        var backend = new FakeAudioBackend();
        backend.FailDevice = backend.InputB;
        using var audio = backend.CreateService();
        audio.Start();
        var result = audio.SetDefaultsAsync(backend.OutputB, backend.InputB).GetAwaiter().GetResult();
        Check(!result.Succeeded && result.FailureReason == AudioSwitchFailureReason.ApplyFailed, "Input failure was hidden.");
        Check(audio.GetPlaybackDevices().Single(d => d.IsDefault).Id == backend.OutputA, "Output was not restored in the snapshot.");
        Check(audio.GetCaptureDevices().Single(d => d.IsDefault).Id == backend.InputA, "Input default changed on failure.");
        Check(backend.Applied.SequenceEqual(new[] { backend.OutputB, backend.InputB, backend.OutputA, backend.InputA }), "Rollback did not finish before completion.");
    }

    private static void EmptyCycle()
    {
        using var audio = new AudioDeviceService(_ => [], _ => new NoopDisposable());
        audio.Start();
        audio.SetDefaultResult(Guid.NewGuid());
        var result = audio.CycleDefaultAsync(DeviceType.Capture).GetAwaiter().GetResult();
        Check(!result.Succeeded && result.Message.Contains("microphone", StringComparison.OrdinalIgnoreCase), "Cycle reused an unrelated previous error.");
    }

    private static void DisposedQueue()
    {
        var backend = new FakeAudioBackend();
        using var audio = backend.CreateService();
        audio.Start();
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        backend.BeforeApply = _ => { entered.Set(); Check(release.Wait(TimeSpan.FromSeconds(5)), "Worker was not released."); };
        var first = audio.SetDefaultAsync(backend.OutputB);
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "Worker never started.");
            var queued = audio.SetDefaultAsync(backend.OutputA);
            audio.Dispose();
            release.Set();
            first.GetAwaiter().GetResult();
            Check(!queued.GetAwaiter().GetResult().Succeeded, "A queued request applied after disposal.");
            Check(backend.Applied.Count == 1, "Disposed audio reached the native setter.");
        }
        finally { release.Set(); }
    }

    private static void SaveFailure()
    {
        using var scratch = new TestSettingsFolder();
        Directory.CreateDirectory(scratch.SettingsPath); // A directory cannot be replaced by the settings file.
        var backend = new FakeAudioBackend();
        using var audio = backend.CreateService();
        audio.Start();
        var settings = CreateSettings(scratch.SettingsPath, backend);
        var profiles = new AudioProfileService(settings, audio);
        AudioSwitchResult? published = null;
        profiles.ProfileSwitchCompleted += (_, e) => published = e.Result;
        var result = profiles.SwitchToProfileAsync(ProfileIds.Desk, ProfileSwitchSource.Ui).GetAwaiter().GetResult();
        Check(result.Succeeded && result.Warning is not null, "Persistence failure was reported as audio failure or was hidden.");
        Check(ReferenceEquals(published, result), "Completion feedback was lost after the save error.");
        Check(settings.LastSelectedProfileId == ProfileIds.Desk, "The active session forgot its selected profile.");
        Check(Directory.GetFiles(scratch.Path).Length == 0, "A failed save left temporary files.");
    }

    private static void IncompleteProfile()
    {
        using var scratch = new TestSettingsFolder();
        var backend = new FakeAudioBackend();
        using var audio = backend.CreateService();
        audio.Start();
        var settings = CreateSettings(scratch.SettingsPath, backend);
        settings.DeskProfile.InputDeviceId = null;
        var profiles = new AudioProfileService(settings, audio);
        var result = profiles.SwitchToProfileAsync(ProfileIds.Desk, ProfileSwitchSource.Ui).GetAwaiter().GetResult();
        Check(result.FailureReason == AudioSwitchFailureReason.InvalidProfile, "An incomplete profile was accepted.");
        Check(backend.Applied.Count == 0 && !File.Exists(scratch.SettingsPath), "Incomplete setup changed audio or settings.");
    }

    private static void BusyProfile()
    {
        using var scratch = new TestSettingsFolder();
        var backend = new FakeAudioBackend();
        using var audio = backend.CreateService();
        audio.Start();
        var profiles = new AudioProfileService(CreateSettings(scratch.SettingsPath, backend), audio);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        backend.BeforeApply = _ => { entered.Set(); Check(release.Wait(TimeSpan.FromSeconds(5)), "Worker was not released."); };
        var first = profiles.SwitchToProfileAsync(ProfileIds.Desk, ProfileSwitchSource.Ui);
        try
        {
            Check(entered.Wait(TimeSpan.FromSeconds(5)), "Profile worker never started.");
            var second = profiles.SwitchToProfileAsync(ProfileIds.Headset, ProfileSwitchSource.Hotkey).GetAwaiter().GetResult();
            Check(second.FailureReason == AudioSwitchFailureReason.Busy, "A second profile interleaved with the first.");
            release.Set();
            Check(first.GetAwaiter().GetResult().Succeeded, "First profile failed.");
            Check(backend.Applied.Count == 2, "Busy profile reached the native setter.");
        }
        finally { release.Set(); }
    }

    private static void CallerContext()
    {
        using var scratch = new TestSettingsFolder();
        var backend = new FakeAudioBackend();
        using var audio = backend.CreateService();
        audio.Start();
        var profiles = new AudioProfileService(CreateSettings(scratch.SettingsPath, backend), audio);
        using var context = new PumpContext();
        var previousContext = SynchronizationContext.Current;
        var callerThread = Environment.CurrentManagedThreadId;
        var completionThread = -1;
        profiles.ProfileSwitchCompleted += (_, _) => completionThread = Environment.CurrentManagedThreadId;
        SynchronizationContext.SetSynchronizationContext(context);
        try
        {
            var task = profiles.SwitchToProfileAsync(ProfileIds.Desk, ProfileSwitchSource.Ui);
            context.PumpUntil(task);
            Check(task.GetAwaiter().GetResult().Succeeded, "Profile failed on the UI context.");
            Check(completionThread == callerThread, "Profile state changed off its caller's UI context.");
        }
        finally { SynchronizationContext.SetSynchronizationContext(previousContext); }
    }

    private static AppSettings CreateSettings(string path, FakeAudioBackend backend)
    {
        var settings = AppSettings.FromJson("{}");
        settings.StoragePath = path;
        settings.DeskProfile.OutputDeviceId = backend.OutputB;
        settings.DeskProfile.InputDeviceId = backend.InputB;
        return settings;
    }

    internal sealed class FakeAudioBackend
    {
        private readonly object _gate = new();
        public Guid OutputA { get; } = Guid.NewGuid();
        public Guid OutputB { get; } = Guid.NewGuid();
        public Guid InputA { get; } = Guid.NewGuid();
        public Guid InputB { get; } = Guid.NewGuid();
        private Guid _output;
        private Guid _input;
        public Guid? FailDevice { get; set; }
        public Action<AudioDeviceInfo>? BeforeApply { get; set; }
        public ConcurrentQueue<Guid> Applied { get; } = new();

        public FakeAudioBackend() { _output = OutputA; _input = InputA; }
        public AudioDeviceService CreateService() => new(GetDevices, _ => new NoopDisposable(), Apply, GetDefault);

        private IReadOnlyList<AudioDeviceInfo> GetDevices(DeviceType type)
        {
            lock (_gate)
            {
                var ids = type == DeviceType.Playback ? new[] { OutputA, OutputB } : new[] { InputA, InputB };
                return ids.Select((id, i) => new AudioDeviceInfo
                {
                    Id = id, Name = $"Test {type} {i + 1}", Type = type, State = DeviceState.Active,
                    IsDefault = id == (type == DeviceType.Playback ? _output : _input),
                }).ToArray();
            }
        }

        private Guid? GetDefault(DeviceType type) { lock (_gate) return type == DeviceType.Playback ? _output : _input; }

        private AudioSwitchResult Apply(AudioDeviceInfo device)
        {
            BeforeApply?.Invoke(device);
            Applied.Enqueue(device.Id);
            lock (_gate)
            {
                if (device.Id == FailDevice) return AudioSwitchResult.Failure(AudioSwitchFailureReason.ApplyFailed, "Simulated device failure.");
                if (device.Type == DeviceType.Playback) _output = device.Id; else _input = device.Id;
                return device.Type == DeviceType.Playback ? AudioSwitchResult.Success("Output changed.", output: device)
                    : AudioSwitchResult.Success("Input changed.", input: device);
            }
        }
    }

    private sealed class NoopDisposable : IDisposable { public void Dispose() { } }

    private sealed class TestSettingsFolder : IDisposable
    {
        public string Path { get; } = Directory.CreateTempSubdirectory("YeneSoundRegression-").FullName;
        public string SettingsPath => System.IO.Path.Combine(Path, "settings.json");
        public void Dispose()
        {
            if (File.Exists(SettingsPath)) File.Delete(SettingsPath);
            if (Directory.Exists(SettingsPath)) Directory.Delete(SettingsPath);
            Directory.Delete(Path);
        }
    }

    private sealed class PumpContext : SynchronizationContext, IDisposable
    {
        private readonly BlockingCollection<(SendOrPostCallback Callback, object? State)> _queue = new();
        public override void Post(SendOrPostCallback d, object? state) => _queue.Add((d, state));
        public void PumpUntil(Task task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!task.IsCompleted && DateTime.UtcNow < deadline)
                if (_queue.TryTake(out var work, 50)) work.Callback(work.State);
            Check(task.IsCompleted, "UI completion timed out.");
        }
        public void Dispose() => _queue.Dispose();
    }
}
