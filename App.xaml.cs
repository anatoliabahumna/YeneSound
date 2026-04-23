using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AudioSwitcher.AudioApi;
using H.NotifyIcon;
using YeneSound.Audio;
using YeneSound.Hotkeys;
using YeneSound.Settings;
using YeneSound.UI;
using YeneSound.UI.Theme;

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
    private GlobalHotkeyManager? _hotkeys;
    private AppSettings _settings = new();
    private MainWindow? _main;
    private OverlayWindow? _overlay;
    private CancellationTokenSource? _pipeCts;
    private bool _shutdownStarted;

    public static new App Current => (App)Application.Current;
    public AppSettings Settings => _settings;
    public AudioDeviceService Audio => _audio!;
    public GlobalHotkeyManager Hotkeys => _hotkeys!;

    public event EventHandler? HotkeysReloaded;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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
        _audio.DevicesChanged += (_, _) => Dispatcher.BeginInvoke(ReloadHotkeys);

        _hotkeys = new GlobalHotkeyManager();
        _hotkeys.HotkeyPressed += OnHotkeyPressed;
        _hotkeys.RegistrationFailed += (_, err) =>
            Dispatcher.BeginInvoke(() => QueueOrShowNotification("Hotkey conflict",
                err + " - another app may own this combo."));

        BuildTray();
        ReloadHotkeys();
        StartShowPipe();

        var silent = e.Args.Any(a => a.Equals("--silent", StringComparison.OrdinalIgnoreCase));
        if (!silent && !_settings.StartMinimized) ShowDashboard();
    }

    private void BuildTray()
    {
        _tray = new TaskbarIcon
        {
            IconSource = new System.Windows.Media.Imaging.BitmapImage(
                new Uri("pack://application:,,,/Assets/tray.ico")),
            ToolTipText = "YeneSound - audio device switcher",
            ContextMenu = BuildTrayMenu(),
            LeftClickCommand = new RelayCommand(_ => ShowDashboard()),
        };
        // TaskbarIcon created programmatically (not in XAML) needs ForceCreate()
        // to actually register the Win32 NOTIFYICONDATA handle.
        _tray.ForceCreate();
        _trayReady = true;

        // Flush anything queued before the tray existed
        foreach (var msg in _pendingNotifications)
        {
            var parts = msg.Split('\u0001', 2);
            SafeShowNotification(parts[0], parts.Length > 1 ? parts[1] : "");
        }
        _pendingNotifications.Clear();
    }

    private void QueueOrShowNotification(string title, string message)
    {
        if (_trayReady) SafeShowNotification(title, message);
        else _pendingNotifications.Add($"{title}\u0001{message}");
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
        var open = new MenuItem { Header = "Open dashboard" };
        open.Click += (_, _) => ShowDashboard();
        var exit = new MenuItem { Header = "Quit YeneSound" };
        exit.Click += (_, _) => ShutdownAll();
        menu.Items.Add(open);
        menu.Items.Add(new Separator());
        menu.Items.Add(exit);
        return menu;
    }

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
            if (!_hotkeys.TryRegister(b, out var err) && err is not null)
                System.Diagnostics.Debug.WriteLine(err);
        }
        HotkeysReloaded?.Invoke(this, EventArgs.Empty);
    }

    private void OnHotkeyPressed(object? sender, HotkeyBinding b)
    {
        if (_audio is null) return;
        AudioDeviceInfo? result = null;
        switch (b.Action)
        {
            case HotkeyAction.CycleOutput:
                result = _audio.CycleDefault(DeviceType.Playback);
                break;
            case HotkeyAction.CycleInput:
                result = _audio.CycleDefault(DeviceType.Capture);
                break;
            case HotkeyAction.SetOutputDevice:
            case HotkeyAction.SetInputDevice:
                if (b.TargetDeviceId is Guid id && _audio.SetDefault(id))
                    result = _audio.FindById(id);
                break;
        }

        if (result is not null && _settings.ShowOverlayOnSwitch)
            ShowOverlay(result);
        else if (result is null && _audio.LastError is { Length: > 0 } error)
            QueueOrShowNotification("Audio switch failed", error);
    }

    private void ShowOverlay(AudioDeviceInfo d)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _overlay ??= new OverlayWindow();
            _overlay.ShowFor(d);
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
        MessageBox.Show(e.Exception.ToString(), "YeneSound error",
            MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }

    public void ShutdownAll()
    {
        if (_shutdownStarted) return;
        _shutdownStarted = true;
        _pipeCts?.Cancel();
        _tray?.Dispose();
        _hotkeys?.Dispose();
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
            _pipeCts?.Cancel();
            _tray?.Dispose();
            _hotkeys?.Dispose();
            _audio?.Dispose();
            try { _mutex?.ReleaseMutex(); }
            catch (ApplicationException) { }
            _mutex?.Dispose();
        }

        base.OnExit(e);
    }
}
