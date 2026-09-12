using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using System.Windows.Input;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;
using YeneSound.Settings;

namespace YeneSound.RegressionTests;

internal static class UiFixture
{
    [STAThread]
    private static int Main() => Show(empty: true);

    internal static int Show(bool empty)
    {
        // Exercise the real windows without startup side effects, global hotkeys, or user settings writes.
        var app = new FixtureApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        foreach (var dictionary in new[] { "Colors", "Typography", "Controls" })
            app.Resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"pack://application:,,,/YeneSound;component/UI/Theme/{dictionary}.xaml"),
            });
        var settings = AppSettings.FromJson("{}");
        settings.StoragePath = Path.Combine(AppContext.BaseDirectory, "fixture-settings.json");
        var output = new AudioDeviceInfo
        {
            Id = Guid.NewGuid(), Name = "Speakers", InterfaceName = "Studio USB Audio",
            Type = DeviceType.Playback, State = DeviceState.Active, IsDefault = true,
        };
        var input = new AudioDeviceInfo
        {
            Id = Guid.NewGuid(), Name = "Microphone", InterfaceName = "Studio USB Microphone",
            Type = DeviceType.Capture, State = DeviceState.Active, IsDefault = true,
        };
        var failSwitch = false;
        using var audio = new AudioDeviceService(
            type => empty ? [] : type == DeviceType.Playback ? [output] : [input],
            _ => new NoopDisposable(),
            device =>
            {
                Thread.Sleep(1200);
                if (failSwitch) return AudioSwitchResult.Failure(AudioSwitchFailureReason.ApplyFailed, "Test device unavailable. Reconnect it and try again.");
                return device.Type == DeviceType.Playback ? AudioSwitchResult.Success("Output changed.", output: device)
                    : AudioSwitchResult.Success("Input changed.", input: device);
            },
            type => type == DeviceType.Playback ? output.Id : input.Id);
        audio.Start();
        SetService(app, "_settings", settings);
        SetService(app, "_audio", audio);
        SetService(app, "_profiles", new AudioProfileService(settings, audio));
        var window = new MainWindow { Title = empty ? "YeneSound — empty test fixture" : "YeneSound — UI test fixture" };
        InputManager.Current.PreProcessInput += (_, args) =>
        {
            if (args.StagingItem.Input is not KeyEventArgs e
                || e.RoutedEvent != Keyboard.PreviewKeyDownEvent || e.IsRepeat || Keyboard.Modifiers != ModifierKeys.None) return;
            if (e.Key == Key.F6)
            {
                empty = !empty;
                audio.RequestRefresh();
            }
            else if (e.Key == Key.F7) failSwitch = !failSwitch;
            else return;
            e.Handled = true;
        };
        return app.Run(window);
    }

    private static void SetService(App app, string field, object value) =>
        typeof(App).GetField(field, BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(app, value);

    private sealed class NoopDisposable : IDisposable
    {
        public void Dispose() { }
    }

    private sealed class FixtureApp : App
    {
        protected override void OnStartup(StartupEventArgs e) { }
    }
}
