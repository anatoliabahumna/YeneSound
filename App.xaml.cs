using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioSwitcher.AudioApi;
using H.NotifyIcon;
using YeneSound.Audio;
using YeneSound.Diagnostics;
using YeneSound.Hotkeys;
using YeneSound.Settings;
using YeneSound.UI;
using YeneSound.UI.Theme;
using YeneSound.Voice;

namespace YeneSound;

public partial class App : Application
{
    private const string MutexName = @"Local\YeneSound.SingleInstance";
    private const string PipeName = "YeneSound.ShowPipe";

    private Mutex? _mutex;
    private TaskbarIcon? _tray;
    private bool _trayReady;
    private readonly List<string> _pendingNotifications = new();
    private AudioDeviceService? _audio;
    private AudioProfileService? _profiles;
    private HeadsetPresenceService? _headsetPresence;
    private GlobalHotkeyManager? _hotkeys;
    private VoiceCommandService? _voice;
    private AppSettings _settings = new();
    private MainWindow? _main;
    private OverlayWindow? _overlay;
    private CancellationTokenSource? _pipeCts;
    private CancellationTokenSource? _voiceHoldCts;
    private bool _shutdownStarted;
    private DispatcherTimer? _hotkeyReloadTimer;

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);

    public static new App Current => (App)Application.Current;
    public AppSettings Settings => _settings;
    public AudioDeviceService Audio => _audio!;
    public AudioProfileService Profiles => _profiles!;
    public GlobalHotkeyManager Hotkeys => _hotkeys!;

    public event EventHandler? HotkeysReloaded;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Any(a => a.Equals("--audio-switch-self-test", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(RunAudioSwitchSelfTest());
            return;
        }

        if (e.Args.Any(a => a.Equals("--headset-presence-self-test", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown(RunHeadsetPresenceSelfTest());
            return;
        }

        var profileSelfTestArg = e.Args.FirstOrDefault(a =>
            a.StartsWith("--profile-switch-self-test=", StringComparison.OrdinalIgnoreCase));
        if (profileSelfTestArg is not null)
        {
            var profileId = profileSelfTestArg.Split('=', 2)[1];
            Shutdown(RunProfileSwitchSelfTest(profileId));
            return;
        }

        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        if (!createdNew)
        {
            NotifyExistingInstance();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += OnUiException;
        ThemePalette.Apply(Resources);

        _settings = AppSettings.Load();
        _audio = new AudioDeviceService();
        _audio.Start();
        _audio.DevicesChanged += (_, _) =>
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_shutdownStarted) return;
                RefreshTrayMenu();
                _headsetPresence?.RequestCheck();
            });
        };

        _profiles = new AudioProfileService(_settings, _audio);
        _profiles.ProfileSwitchCompleted += OnProfileSwitchCompleted;

        _headsetPresence = new HeadsetPresenceService(_settings, _audio);
        _headsetPresence.PresenceChanged += (_, args) => Dispatcher.BeginInvoke(() =>
        {
            if (!_shutdownStarted) _profiles.OnHeadsetPresenceChanged(args.Connected);
        });
        _headsetPresence.DetectionUnavailable += (_, args) =>
            Dispatcher.BeginInvoke(() => QueueOrShowNotification("Headset auto-switch", args.Message));
        _headsetPresence.Start();

        _voice = new VoiceCommandService();
        _hotkeys = new GlobalHotkeyManager();
        _hotkeys.HotkeyPressed += OnHotkeyPressed;
        _hotkeys.RegistrationFailed += (_, err) =>
            Dispatcher.BeginInvoke(() =>
            {
                AppLog.Warn("hotkeys", err);
            });

        BuildTray();
        ReloadHotkeys();
        StartShowPipe();

        var silent = e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        if (!silent && !_settings.StartMinimized) ShowDashboard();
    }

    private static int RunAudioSwitchSelfTest()
    {
        try
        {
            using var audio = new AudioDeviceService();
            audio.Start();
            var output = audio.GetPlaybackDevices().FirstOrDefault(d => d.IsDefault);
            var input = audio.GetCaptureDevices().FirstOrDefault(d => d.IsDefault);
            if (output is null || input is null)
            {
                AppLog.Error("self-test", "Audio switch self-test failed: current output or input default was missing.");
                return 2;
            }

            var result = audio.SetDefaults(output.Id, input.Id);
            if (!result.Succeeded)
            {
                AppLog.Error("self-test", $"Audio switch self-test failed: {result.FailureReason} {result.Message}");
                return 3;
            }

            AppLog.Info("self-test", $"Audio switch self-test passed. output={output.DisplayName}; input={input.DisplayName}");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("self-test", "Audio switch self-test crashed.", ex);
            return 1;
        }
    }

    private static int RunHeadsetPresenceSelfTest()
    {
        try
        {
            var settings = AppSettings.Load();
            using var audio = new AudioDeviceService();
            audio.Start();
            using var presence = new HeadsetPresenceService(settings, audio);
            var snapshot = presence.CheckNowForDiagnostics();
            AppLog.Info("self-test",
                $"Headset presence self-test: supported={snapshot.Supported}; connected={snapshot.Connected}; source={snapshot.Source}; message={snapshot.Message}");

            return snapshot.Supported ? 0 : 4;
        }
        catch (Exception ex)
        {
            AppLog.Error("self-test", "Headset presence self-test crashed.", ex);
            return 1;
        }
    }

    private static int RunProfileSwitchSelfTest(string profileId)
    {
        try
        {
            var settings = AppSettings.Load();
            using var audio = new AudioDeviceService();
            audio.Start();
            var profiles = new AudioProfileService(settings, audio);
            var result = Task.Run(() => profiles.SwitchToProfileAsync(profileId, ProfileSwitchSource.Ui))
                .GetAwaiter()
                .GetResult();

            if (!result.Succeeded)
            {
                AppLog.Error("self-test", $"Profile switch self-test failed for {profileId}: {result.FailureReason} {result.Message}");
                return 5;
            }

            AppLog.Info("self-test", $"Profile switch self-test passed for {profileId}.");
            return 0;
        }
        catch (Exception ex)
        {
            AppLog.Error("self-test", $"Profile switch self-test crashed for {profileId}.", ex);
            return 1;
        }
    }

    private void BuildTray()
    {
        try
        {
            _tray = new TaskbarIcon
            {
                IconSource = new System.Windows.Media.Imaging.BitmapImage(
                    new Uri("pack://application:,,,/Assets/tray.ico")),
                ToolTipText = "YeneSound - audio profile switcher",
                ContextMenu = BuildTrayMenu(),
                LeftClickCommand = new RelayCommand(_ => ShowDashboard()),
            };
            // TaskbarIcon created programmatically (not in XAML) needs ForceCreate()
            // to actually register the Win32 NOTIFYICONDATA handle.
            _tray.ForceCreate();
            _trayReady = true;

            // Flush anything queued before the tray existed.
            foreach (var msg in _pendingNotifications)
            {
                var parts = msg.Split('\u0001', 2);
                SafeShowNotification(parts[0], parts.Length > 1 ? parts[1] : "");
            }
            _pendingNotifications.Clear();
        }
        catch (Exception ex)
        {
            _trayReady = false;
            AppLog.Error("tray", "Tray creation failed; app will continue without tray notifications.", ex);
        }
    }

    private void QueueOrShowNotification(string title, string message)
    {
        if (_trayReady) SafeShowNotification(title, message);
        else
        {
            _pendingNotifications.Add($"{title}\u0001{message}");
            AppLog.Warn("notification", $"{title}: {message}");
        }
    }

    private void SafeShowNotification(string title, string message)
    {
        try
        {
            _tray?.ShowNotification(title, message,
                H.NotifyIcon.Core.NotificationIcon.Warning);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Notification failed: {ex.Message}");
        }
    }

    private ContextMenu BuildTrayMenu()
    {
        var menu = new ContextMenu();
        AddProfileMenuItem(menu, _settings.DeskProfile, "Desk mode");
        AddProfileMenuItem(menu, _settings.HeadsetProfile, "Headset mode");

        if (_settings.CustomProfiles.Count > 0)
        {
            menu.Items.Add(new Separator());
            foreach (var profile in _settings.CustomProfiles)
                AddProfileMenuItem(menu, profile, profile.Name);
        }

        menu.Items.Add(new Separator());
        var toggle = new MenuItem { Header = "Toggle Desk/Headset" };
        toggle.IsEnabled = _settings.DeskProfile.IsComplete && _settings.HeadsetProfile.IsComplete;
        toggle.Click += (_, _) => _ = _profiles?.ToggleMainProfileAsync(ProfileSwitchSource.Tray);
        menu.Items.Add(toggle);

        menu.Items.Add(new Separator());
        var open = new MenuItem { Header = "Open dashboard" };
        open.Click += (_, _) => ShowDashboard();
        var exit = new MenuItem { Header = "Quit" };
        exit.Click += (_, _) => ShutdownAll();
        menu.Items.Add(open);
        menu.Items.Add(exit);
        return menu;
    }

    private void AddProfileMenuItem(ContextMenu menu, AudioProfile profile, string header)
    {
        var item = new MenuItem
        {
            Header = header,
            IsEnabled = _profiles?.CanSwitchProfile(profile) == true,
            IsCheckable = true,
            IsChecked = string.Equals(_settings.LastSelectedProfileId, profile.Id, StringComparison.OrdinalIgnoreCase),
        };
        item.Click += (_, _) => _ = _profiles?.SwitchToProfileAsync(profile.Id, ProfileSwitchSource.Tray);
        menu.Items.Add(item);
    }

    public void RefreshTrayMenu()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RefreshTrayMenu);
            return;
        }

        if (_tray is not null)
            _tray.ContextMenu = BuildTrayMenu();
    }

    public void RequestHeadsetPresenceCheck() => _headsetPresence?.RequestCheck();

    public void ShowDashboard()
    {
        if (_main is null)
        {
            _main = new MainWindow();
            _main.Closed += (_, _) => _main = null;
        }
        if (!_main.IsVisible) _main.Show();
        if (_main.WindowState == WindowState.Minimized) _main.WindowState = WindowState.Normal;
        _main.Activate();
        _main.Topmost = true;
        _main.Topmost = false;
        _main.Focus();
    }

    public void ReloadHotkeys()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.Invoke(ReloadHotkeys);
            return;
        }

        if (_hotkeys is null) return;
        _hotkeys.UnregisterAll();
        foreach (var b in _settings.Hotkeys)
        {
            RegisterHotkey(b, "Hotkey conflict");
        }

        RegisterHotkey(_settings.FallbackToggleHotkey, "Fallback hotkey conflict");
        foreach (var profile in _profiles?.GetProfiles() ?? Array.Empty<AudioProfile>())
        {
            if (profile.Hotkey is not null)
                RegisterHotkey(profile.Hotkey, "Profile hotkey conflict");
        }

        if (_settings.VoiceControl.Enabled)
        {
            var voiceHotkey = _settings.VoiceControl.Hotkey;
            RegisterHotkey(voiceHotkey, "Voice hotkey conflict");
        }

        HotkeysReloaded?.Invoke(this, EventArgs.Empty);
    }

    public void RequestHotkeyReload()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(RequestHotkeyReload);
            return;
        }

        if (_shutdownStarted) return;
        _hotkeyReloadTimer ??= new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(150),
        };
        _hotkeyReloadTimer.Tick -= OnHotkeyReloadTimerTick;
        _hotkeyReloadTimer.Tick += OnHotkeyReloadTimerTick;
        _hotkeyReloadTimer.Stop();
        _hotkeyReloadTimer.Start();
    }

    private void OnHotkeyReloadTimerTick(object? sender, EventArgs e)
    {
        _hotkeyReloadTimer?.Stop();
        ReloadHotkeys();
    }

    private void RegisterHotkey(HotkeyBinding binding, string notificationTitle)
    {
        if (_hotkeys is null) return;
        if (_hotkeys.TryRegister(binding, out var err) || err is null) return;

        AppLog.Warn("hotkeys", err);
        QueueOrShowNotification(notificationTitle, err + " - choose a different shortcut in settings.");
    }

    private async void OnHotkeyPressed(object? sender, HotkeyBinding b)
    {
        if (_audio is null || _shutdownStarted) return;
        if (b.Action == HotkeyAction.StartVoiceCommand)
        {
            StartVoiceHold(b);
            return;
        }

        if (b.Action == HotkeyAction.ToggleMainProfile)
        {
            if (_profiles is not null) await _profiles.ToggleMainProfileAsync(ProfileSwitchSource.Hotkey);
            return;
        }

        if (b.Action == HotkeyAction.SetProfile)
        {
            if (_profiles is not null && !string.IsNullOrWhiteSpace(b.TargetProfileId))
                await _profiles.SwitchToProfileAsync(b.TargetProfileId, ProfileSwitchSource.Hotkey);
            return;
        }

        AudioSwitchResult? result = null;
        switch (b.Action)
        {
            case HotkeyAction.CycleOutput:
                result = await _audio.CycleDefaultAsync(DeviceType.Playback);
                break;
            case HotkeyAction.CycleInput:
                result = await _audio.CycleDefaultAsync(DeviceType.Capture);
                break;
            case HotkeyAction.SetOutputDevice:
            case HotkeyAction.SetInputDevice:
                var expectedType = b.Action == HotkeyAction.SetOutputDevice
                    ? DeviceType.Playback
                    : DeviceType.Capture;
                if (b.TargetDeviceId is Guid id)
                    result = await _audio.SetDefaultAsync(id, expectedType);
                break;
        }

        if (_shutdownStarted || result is null) return;
        var device = result.Output ?? result.Input;
        if (result.Succeeded && device is not null && _settings.ShowOverlayOnSwitch)
            ShowOverlay(device);
        else if (!result.Succeeded)
            QueueOrShowNotification("Audio switch failed", result.Message);
    }

    private void StartVoiceHold(HotkeyBinding binding)
    {
        if (_voice is null || !_settings.VoiceControl.Enabled) return;

        if (_settings.VoiceControl.SpeakerDeviceId is null
            && _settings.VoiceControl.HeadphonesDeviceId is null)
        {
            QueueOrShowNotification("Voice control not mapped",
                "Choose speaker and headphones output devices in settings.");
            return;
        }

        if (_voiceHoldCts is not null) return;

        var vk = KeyInterop.VirtualKeyFromKey(binding.Key);
        if (vk == 0)
        {
            QueueOrShowNotification("Voice hotkey unavailable",
                "Choose a different voice key in settings.");
            return;
        }

        _voiceHoldCts = new CancellationTokenSource();
        _ = RunVoiceHoldAsync(vk, _voiceHoldCts);
    }

    private async Task RunVoiceHoldAsync(int vk, CancellationTokenSource holdCts)
    {
        var voice = _voice;
        if (voice is null) return;

        using var releaseCts = new CancellationTokenSource();
        try
        {
            var listenTask = voice.ListenForCommandAsync(releaseCts.Token, holdCts.Token);
            while (!listenTask.IsCompleted && !holdCts.IsCancellationRequested && IsVirtualKeyDown(vk))
            {
                await Task.Delay(40);
            }

            if (!listenTask.IsCompleted && !holdCts.IsCancellationRequested)
                releaseCts.Cancel();

            var command = await listenTask;
            if (_shutdownStarted || holdCts.IsCancellationRequested || !_settings.VoiceControl.Enabled) return;
            if (command is VoiceCommandKind kind)
            {
                await SwitchVoiceDeviceAsync(kind);
            }
            else if (!string.IsNullOrWhiteSpace(voice.LastError))
            {
                QueueOrShowNotification("Voice control", voice.LastError);
            }
        }
        catch (Exception ex)
        {
            if (!_shutdownStarted && !holdCts.IsCancellationRequested)
                QueueOrShowNotification("Voice control", ex.Message);
        }
        finally
        {
            if (ReferenceEquals(_voiceHoldCts, holdCts))
                _voiceHoldCts = null;
            holdCts.Dispose();
        }
    }

    public void CancelVoiceHold() => _voiceHoldCts?.Cancel();

    private async Task SwitchVoiceDeviceAsync(VoiceCommandKind command)
    {
        if (_audio is null || _shutdownStarted) return;

        var id = command == VoiceCommandKind.Speaker
            ? _settings.VoiceControl.SpeakerDeviceId
            : _settings.VoiceControl.HeadphonesDeviceId;
        var label = command == VoiceCommandKind.Speaker ? "speaker" : "headphones";

        if (id is not Guid targetId)
        {
            QueueOrShowNotification("Voice command not mapped",
                $"Choose an output device for {label} in settings.");
            return;
        }

        var result = await _audio.SetDefaultAsync(targetId, DeviceType.Playback);
        if (_shutdownStarted) return;
        if (result.Succeeded)
        {
            if (result.Output is not null && _settings.ShowOverlayOnSwitch)
                ShowOverlay(result.Output);
            return;
        }

        QueueOrShowNotification("Audio switch failed",
            result.Message);
    }

    private static bool IsVirtualKeyDown(int vk) => (GetAsyncKeyState(vk) & unchecked((short)0x8000)) != 0;

    private void ShowOverlay(AudioDeviceInfo d)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_shutdownStarted) return;
            _overlay ??= new OverlayWindow();
            _overlay.ShowFor(d);
        });
    }

    private void OnProfileSwitchCompleted(object? sender, ProfileSwitchEventArgs e)
    {
        Dispatcher.BeginInvoke(() =>
        {
            if (_shutdownStarted) return;
            RefreshTrayMenu();
            if (e.Result.Succeeded)
            {
                if (_settings.ShowOverlayOnSwitch && e.Result.Output is not null)
                    ShowOverlay(e.Result.Output);
                if (e.Result.Warning is not null)
                    QueueOrShowNotification("Profile settings not saved", e.Result.Warning);
            }
            else
            {
                QueueOrShowNotification("Profile switch failed", e.Result.Message);
            }
        });
    }

    private void NotifyExistingInstance()
    {
        try
        {
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", PipeName,
                System.IO.Pipes.PipeDirection.Out);
            client.Connect(500);
            using var w = new StreamWriter(client) { AutoFlush = true };
            w.WriteLine("SHOW");
        }
        catch { /* first instance may be shutting down - ignore */ }
    }

    private void StartShowPipe()
    {
        _pipeCts = new CancellationTokenSource();
        _ = Task.Run(() => PipeLoop(_pipeCts.Token));
    }

    private async Task PipeLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var server = new System.IO.Pipes.NamedPipeServerStream(PipeName,
                    System.IO.Pipes.PipeDirection.In, 1,
                    System.IO.Pipes.PipeTransmissionMode.Byte,
                    System.IO.Pipes.PipeOptions.Asynchronous);
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                using var r = new StreamReader(server);
                var line = await r.ReadLineAsync(ct).ConfigureAwait(false);
                if (line == "SHOW") await Dispatcher.BeginInvoke(ShowDashboard);
            }
            catch (OperationCanceledException) { break; }
            catch { await Task.Delay(200, ct).ConfigureAwait(false); }
        }
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("ui", "Unhandled UI exception.", e.Exception);
        MessageBox.Show(e.Exception.ToString(), "YeneSound error",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    public void ShutdownAll()
    {
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        _hotkeyReloadTimer?.Stop();
        _pipeCts?.Cancel();
        _voiceHoldCts?.Cancel();
        _headsetPresence?.Dispose();
        _tray?.Dispose();
        _hotkeys?.Dispose();
        _voice?.Dispose();
        _audio?.Dispose();
        try { _mutex?.ReleaseMutex(); }
        catch (ApplicationException) { }
        _mutex?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (!_shutdownStarted)
        {
            _shutdownStarted = true;
            _hotkeyReloadTimer?.Stop();
            _pipeCts?.Cancel();
            _voiceHoldCts?.Cancel();
            _headsetPresence?.Dispose();
            _tray?.Dispose();
            _hotkeys?.Dispose();
            _voice?.Dispose();
            _audio?.Dispose();
            try { _mutex?.ReleaseMutex(); }
            catch (ApplicationException) { }
            _mutex?.Dispose();
        }

        base.OnExit(e);
    }
}
