using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;
using YeneSound.Hotkeys;
using YeneSound.Settings;
using YeneSound.UI;
using YeneSound.UI.Controls;

namespace YeneSound;

public partial class MainWindow : Window
{
    private enum DrawerState
    {
        Closed,
        Opening,
        Open,
        Closing,
    }

    private readonly Dictionary<Guid, DeviceCard> _outputCards = new();
    private readonly Dictionary<Guid, DeviceCard> _inputCards = new();
    private readonly List<(AudioProfile Profile, DeviceType Type, TextBlock Label)> _profileDeviceLabels = new();
    private DrawerState _drawerState = DrawerState.Closed;
    private bool _loadingSettingsUi;
    private DispatcherTimer? _deviceRefreshTimer;
    private int _refreshVersion;
    private int _drawerVersion;
    private IInputElement? _focusBeforeDrawer;
    private bool _switchingDevice;

    public MainWindow()
    {
        InitializeComponent();
        MicaHelper.Apply(this);

        Loaded += (_, _) =>
        {
            RefreshSettingsUi();
            QueueRefreshDeviceLists(immediate: true);
        };

        App.Current.Audio.DevicesChanged += (_, _) => QueueRefreshDeviceLists();
        App.Current.HotkeysReloaded += (_, _) => QueueRefreshDeviceLists();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) App.Current.Audio.RequestRefresh();
        };
    }

    private void QueueRefreshDeviceLists(bool immediate = false)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => QueueRefreshDeviceLists(immediate));
            return;
        }

        _deviceRefreshTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(140) };
        _deviceRefreshTimer.Tick -= OnDeviceRefreshTimerTick;
        _deviceRefreshTimer.Tick += OnDeviceRefreshTimerTick;
        _deviceRefreshTimer.Stop();

        if (immediate)
        {
            _ = RefreshDeviceListsAsync();
            return;
        }

        _deviceRefreshTimer.Start();
    }

    private void OnDeviceRefreshTimerTick(object? sender, EventArgs e)
    {
        _deviceRefreshTimer?.Stop();
        _ = RefreshDeviceListsAsync();
    }

    private async Task RefreshDeviceListsAsync()
    {
        var version = ++_refreshVersion;
        var hotkeys = App.Current.Settings.Hotkeys.ToList();
        var outputsTask = Task.Run(() => App.Current.Audio.GetPlaybackDevices());
        var inputsTask = Task.Run(() => App.Current.Audio.GetCaptureDevices());
        await Task.WhenAll(outputsTask, inputsTask).ConfigureAwait(true);
        if (version != _refreshVersion) return;

        var outputs = outputsTask.Result;
        var inputs = inputsTask.Result;

        SyncDeviceList(OutputList, _outputCards, outputs, hotkeys, HotkeyAction.SetOutputDevice, OnOutputSelected);
        OutputCount.Text = outputs.Count.ToString();
        OutputEmpty.Visibility = outputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CurrentOutputText.Text = outputs.FirstOrDefault(d => d.IsDefault)?.PrimaryDisplayName ?? "No output device";

        SyncDeviceList(InputList, _inputCards, inputs, hotkeys, HotkeyAction.SetInputDevice, OnInputSelected);
        InputCount.Text = inputs.Count.ToString();
        InputEmpty.Visibility = inputs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        CurrentInputText.Text = inputs.FirstOrDefault(d => d.IsDefault)?.PrimaryDisplayName ?? "No input device";

        HotkeyHint.Text = CycleHotkeyHint();
        RefreshVoiceMappingText();
        RefreshProfileDeviceLabels();
    }

    private void SyncDeviceList(
        ListBox list,
        Dictionary<Guid, DeviceCard> cards,
        IReadOnlyList<AudioDeviceInfo> devices,
        IReadOnlyList<HotkeyBinding> hotkeys,
        HotkeyAction hotkeyAction,
        EventHandler<AudioDeviceInfo> selectedHandler)
    {
        var ids = devices.Select(d => d.Id).ToHashSet();
        foreach (var stale in cards.Where(kvp => !ids.Contains(kvp.Key)).ToList())
        {
            list.Items.Remove(stale.Value);
            cards.Remove(stale.Key);
        }

        for (var i = 0; i < devices.Count; i++)
        {
            var d = devices[i];
            if (!cards.TryGetValue(d.Id, out var card))
            {
                card = BuildDeviceCard(selectedHandler);
                cards[d.Id] = card;
            }

            var hotkey = hotkeys.FirstOrDefault(h => h.Action == hotkeyAction && h.TargetDeviceId == d.Id);
            card.Bind(new DeviceRowViewModel(d, hotkey));

            var currentIndex = list.Items.IndexOf(card);
            if (currentIndex == i) continue;
            if (currentIndex >= 0) list.Items.RemoveAt(currentIndex);
            list.Items.Insert(Math.Min(i, list.Items.Count), card);
        }
    }

    private DeviceCard BuildDeviceCard(EventHandler<AudioDeviceInfo> selectedHandler)
    {
        var card = new DeviceCard();
        card.DeviceSelected += selectedHandler;

        var setDefault = new MenuItem { Header = "Set default" };
        setDefault.Click += (_, _) =>
        {
            if (card.Device is not null)
                selectedHandler(card, card.Device);
        };
        card.ContextMenu = new ContextMenu();
        card.ContextMenu.Items.Add(setDefault);

        return card;
    }

    private string CycleHotkeyHint()
    {
        var hk = App.Current.Settings.Hotkeys;
        var o = hk.FirstOrDefault(h => h.Action == HotkeyAction.CycleOutput)?.DisplayText ?? "-";
        var i = hk.FirstOrDefault(h => h.Action == HotkeyAction.CycleInput)?.DisplayText ?? "-";
        return $"{o}  /  {i}";
    }

    private async void OnOutputSelected(object? sender, AudioDeviceInfo d) => await SwitchDeviceAsync(d, DeviceType.Playback);

    private async void OnInputSelected(object? sender, AudioDeviceInfo d) => await SwitchDeviceAsync(d, DeviceType.Capture);

    private async Task SwitchDeviceAsync(AudioDeviceInfo device, DeviceType type)
    {
        if (_switchingDevice) return;
        _switchingDevice = true;
        OutputList.IsEnabled = InputList.IsEnabled = false;
        SetSwitchStatus(type == DeviceType.Playback ? "Switching output…" : "Switching input…");
        try
        {
            var result = await App.Current.Audio.SetDefaultAsync(device.Id, type);
            if (Dispatcher.HasShutdownStarted) return;
            SetSwitchStatus(result.Succeeded
                ? $"{(type == DeviceType.Playback ? "Output" : "Input")}: {device.PrimaryDisplayName}"
                : result.Message, error: !result.Succeeded);
            QueueRefreshDeviceLists(immediate: true);
        }
        finally
        {
            _switchingDevice = false;
            OutputList.IsEnabled = InputList.IsEnabled = true;
        }
    }

    private void SetSwitchStatus(string text, bool error = false)
    {
        SwitchStatus.Text = text;
        SwitchStatus.SetResourceReference(TextBlock.ForegroundProperty, error ? "DangerBrush" : "Text2Brush");
        System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(SwitchStatus)
            ?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnCloseClick(object sender, RoutedEventArgs e) => Hide();

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Never actually close; just hide to tray.
        e.Cancel = true;
        Hide();
    }

    private void OnSettingsClick(object sender, RoutedEventArgs e) => ToggleDrawer();

    private void OnCloseSettingsClick(object sender, RoutedEventArgs e) => SetDrawerOpen(false);

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key == Key.Escape && _drawerState is DrawerState.Open or DrawerState.Opening)
        {
            SetDrawerOpen(false);
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ToggleDrawer();
            e.Handled = true;
        }
        else if (e.Key == Key.F5 && Keyboard.Modifiers == ModifierKeys.None)
        {
            App.Current.Audio.RequestRefresh();
            e.Handled = true;
        }
    }

    private void OnScrimClick(object sender, MouseButtonEventArgs e) => ToggleDrawer(false);

    private void ToggleDrawer(bool? forceOpen = null)
    {
        var open = forceOpen ?? _drawerState is DrawerState.Closed or DrawerState.Closing;
        SetDrawerOpen(open);
    }

    private void SetDrawerOpen(bool open)
    {
        if (open && _drawerState is DrawerState.Open or DrawerState.Opening
            || !open && _drawerState is DrawerState.Closed or DrawerState.Closing) return;

        var version = ++_drawerVersion;
        var fromX = DrawerTransform.X;
        var fromOpacity = DrawerScrim.Opacity;
        DrawerTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, null);
        DrawerScrim.BeginAnimation(OpacityProperty, null);
        DrawerTransform.X = fromX;
        DrawerScrim.Opacity = fromOpacity;

        if (open)
        {
            _focusBeforeDrawer ??= Keyboard.FocusedElement;
            _drawerState = DrawerState.Opening;
            Drawer.Visibility = Visibility.Visible;
            DrawerScrim.Visibility = Visibility.Visible;
            DashboardContent.IsEnabled = false;
            CloseSettingsBtn.Focus();
        }
        else
        {
            _drawerState = DrawerState.Closing;
        }

        var to = open ? 0 : Drawer.Width;
        var duration = SystemParameters.ClientAreaAnimation ? TimeSpan.FromMilliseconds(180) : TimeSpan.Zero;
        var anim = new DoubleAnimation(fromX, to, new Duration(duration))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
            FillBehavior = FillBehavior.Stop,
        };
        anim.Completed += (_, _) =>
        {
            if (version != _drawerVersion) return;
            DrawerTransform.X = to;
            DrawerScrim.Opacity = open ? 1 : 0;
            if (open)
            {
                _drawerState = DrawerState.Open;
            }
            else if (_drawerState == DrawerState.Closing)
            {
                _drawerState = DrawerState.Closed;
                Drawer.Visibility = Visibility.Collapsed;
                DrawerScrim.Visibility = Visibility.Collapsed;
                DashboardContent.IsEnabled = true;
                if (_focusBeforeDrawer is UIElement { IsVisible: true, IsEnabled: true } previous)
                    Keyboard.Focus(previous);
                else
                    SettingsBtn.Focus();
                _focusBeforeDrawer = null;
            }
        };
        DrawerTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim, HandoffBehavior.SnapshotAndReplace);

        var scrimAnim = new DoubleAnimation(fromOpacity, open ? 1 : 0, new Duration(duration)) { FillBehavior = FillBehavior.Stop };
        DrawerScrim.BeginAnimation(OpacityProperty, scrimAnim, HandoffBehavior.SnapshotAndReplace);
    }

    private void RefreshSettingsUi()
    {
        _loadingSettingsUi = true;
        AutostartToggle.IsChecked = AutostartManager.IsEnabled();
        OverlayToggle.IsChecked = App.Current.Settings.ShowOverlayOnSwitch;
        AutoSwitchToggle.IsChecked = App.Current.Settings.AutoSwitchEnabled;
        FallbackHotkeyBtn.Content = App.Current.Settings.FallbackToggleHotkey.DisplayText;
        VoiceControlToggle.IsChecked = App.Current.Settings.VoiceControl.Enabled;
        VoiceHotkeyBtn.Content = App.Current.Settings.VoiceControl.Hotkey.DisplayText;
        RefreshVoiceMappingText();
        _loadingSettingsUi = false;
        BuildProfileRows();
        BuildCycleHotkeyRows();
        BuildDeviceHotkeyRows();
    }

    private void BuildProfileRows()
    {
        if (ProfilesList is null) return;

        ProfilesList.Children.Clear();
        _profileDeviceLabels.Clear();
        ProfilesList.Children.Add(BuildProfileRow(App.Current.Settings.DeskProfile, isCustom: false));
        ProfilesList.Children.Add(BuildProfileRow(App.Current.Settings.HeadsetProfile, isCustom: false));
        foreach (var profile in App.Current.Settings.CustomProfiles.ToList())
            ProfilesList.Children.Add(BuildProfileRow(profile, isCustom: true));
    }

    private UIElement BuildProfileRow(AudioProfile profile, bool isCustom)
    {
        var border = new Border
        {
            Background = (Brush)FindResource("Bg2Brush"),
            BorderBrush = (Brush)FindResource("Stroke0Brush"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 8),
        };

        var panel = new StackPanel();
        border.Child = panel;

        var header = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (isCustom)
        {
            var nameBox = new TextBox
            {
                Text = profile.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Text0Brush"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(0),
                MaxLength = 80,
            };
            AutomationProperties.SetName(nameBox, "Profile name");
            nameBox.LostFocus += (_, _) =>
            {
                var next = string.IsNullOrWhiteSpace(nameBox.Text) ? "Custom profile" : nameBox.Text.Trim();
                nameBox.Text = next;
                if (profile.Name == next) return;
                profile.Name = next;
                SaveProfileSettings(rebuildRows: false);
            };
            Grid.SetColumn(nameBox, 0);
            header.Children.Add(nameBox);
        }
        else
        {
            var title = new TextBlock
            {
                Text = profile.Name,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)FindResource("Text0Brush"),
                VerticalAlignment = VerticalAlignment.Center,
            };
            Grid.SetColumn(title, 0);
            header.Children.Add(title);
        }

        if (isCustom)
        {
            var remove = new Button
            {
                Content = new TextBlock { Text = "\uE74D", FontFamily = (FontFamily)FindResource("IconFont") },
                Style = (Style)FindResource("GhostButton"),
                ToolTip = "Remove profile",
                Padding = new Thickness(9, 4, 9, 4),
            };
            AutomationProperties.SetName(remove, $"Remove {profile.Name}");
            remove.Click += (_, _) => RemoveCustomProfile(profile);
            Grid.SetColumn(remove, 1);
            header.Children.Add(remove);
        }

        panel.Children.Add(header);
        panel.Children.Add(BuildProfileDeviceRow(profile, "Output", DeviceType.Playback));
        panel.Children.Add(BuildProfileDeviceRow(profile, "Input", DeviceType.Capture));
        panel.Children.Add(BuildProfileHotkeyRow(profile));
        return border;
    }

    private UIElement BuildProfileDeviceRow(AudioProfile profile, string label, DeviceType type)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = (Brush)FindResource("Text2Brush"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var value = new TextBlock
        {
            Text = ProfileDeviceLabel(profile, type),
            Foreground = (Brush)FindResource("Text0Brush"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);
        _profileDeviceLabels.Add((profile, type, value));
        value.ToolTip = value.Text;

        var choose = new Button
        {
            Content = "Choose",
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(9, 4, 9, 4),
        };
        AutomationProperties.SetName(choose, $"Choose {label.ToLowerInvariant()} for {profile.Name}");
        choose.Click += (_, _) => ChooseProfileDevice(profile, type);
        Grid.SetColumn(choose, 2);
        grid.Children.Add(choose);

        return grid;
    }

    private UIElement BuildProfileHotkeyRow(AudioProfile profile)
    {
        var grid = new Grid { Margin = new Thickness(0, 2, 0, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(58) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        grid.Children.Add(new TextBlock
        {
            Text = "Hotkey",
            Foreground = (Brush)FindResource("Text2Brush"),
            FontSize = 11,
            VerticalAlignment = VerticalAlignment.Center,
        });

        var value = new TextBlock
        {
            Text = profile.Hotkey?.DisplayText ?? "Not set",
            Foreground = (Brush)FindResource("Text0Brush"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(value, 1);
        grid.Children.Add(value);

        var set = new Button
        {
            Content = "Set",
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(9, 4, 9, 4),
        };
        AutomationProperties.SetName(set, $"Set hotkey for {profile.Name}");
        set.Click += (_, _) => CaptureProfileHotkey(profile);
        Grid.SetColumn(set, 2);
        grid.Children.Add(set);

        var clear = new Button
        {
            Content = "Clear",
            Style = (Style)FindResource("GhostButton"),
            Padding = new Thickness(9, 4, 9, 4),
            Margin = new Thickness(4, 0, 0, 0),
            IsEnabled = profile.Hotkey is not null,
        };
        AutomationProperties.SetName(clear, $"Clear hotkey for {profile.Name}");
        clear.Click += (_, _) =>
        {
            profile.Hotkey = null;
            SaveProfileSettings();
        };
        Grid.SetColumn(clear, 3);
        grid.Children.Add(clear);

        return grid;
    }

    private string ProfileDeviceLabel(AudioProfile profile, DeviceType type)
    {
        var id = type == DeviceType.Playback ? profile.OutputDeviceId : profile.InputDeviceId;
        if (id is not Guid deviceId) return "Not mapped";

        var devices = type == DeviceType.Playback
            ? App.Current.Audio.GetPlaybackDevices()
            : App.Current.Audio.GetCaptureDevices();
        return devices.FirstOrDefault(d => d.Id == deviceId)?.PrimaryDisplayName ?? "(missing device)";
    }

    private void RefreshProfileDeviceLabels()
    {
        foreach (var (profile, type, label) in _profileDeviceLabels)
        {
            label.Text = ProfileDeviceLabel(profile, type);
            label.ToolTip = label.Text;
        }
    }

    private void ChooseProfileDevice(AudioProfile profile, DeviceType type)
    {
        var dlg = new DevicePickerWindow
        {
            Owner = this, DeviceTypeFilter = type,
            InitialDeviceId = type == DeviceType.Playback ? profile.OutputDeviceId : profile.InputDeviceId,
        };
        if (dlg.ShowDialog() != true || dlg.SelectedDevice is null) return;

        if (type == DeviceType.Playback)
            profile.OutputDeviceId = dlg.SelectedDevice.Id;
        else
            profile.InputDeviceId = dlg.SelectedDevice.Id;

        SaveProfileSettings();
        App.Current.RequestHeadsetPresenceCheck();
    }

    private void CaptureProfileHotkey(AudioProfile profile)
    {
        var dlg = CaptureShortcut(profile.Hotkey, HotkeyAction.SetProfile, targetProfileId: profile.Id);
        if (dlg is null) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(dlg.CapturedModifiers);

        profile.Hotkey ??= new HotkeyBinding();
        profile.Hotkey.Action = HotkeyAction.SetProfile;
        profile.Hotkey.TargetProfileId = profile.Id;
        profile.Hotkey.TargetDeviceId = null;
        profile.Hotkey.Modifiers = modifiers;
        profile.Hotkey.Key = dlg.CapturedKey;
        SaveProfileSettings();
    }

    private void RemoveCustomProfile(AudioProfile profile)
    {
        if (MessageBox.Show(this, $"Remove '{profile.Name}' and its device mappings and shortcut?",
                "Remove profile", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes)
            return;
        App.Current.Settings.CustomProfiles.Remove(profile);
        if (App.Current.Settings.LastSelectedProfileId == profile.Id)
            App.Current.Settings.LastSelectedProfileId = null;
        SaveProfileSettings();
    }

    private void SaveProfileSettings(bool rebuildRows = true)
    {
        App.Current.Settings.Save();
        App.Current.RequestHotkeyReload();
        App.Current.RefreshTrayMenu();
        if (rebuildRows) BuildProfileRows();
    }

    private void OnAddCustomProfile(object sender, RoutedEventArgs e)
    {
        var index = App.Current.Settings.CustomProfiles.Count + 1;
        var profile = new AudioProfile
        {
            Name = $"Custom profile {index}",
            ManualOnly = true,
            OutputDeviceId = App.Current.Audio.GetPlaybackDevices().FirstOrDefault(d => d.IsDefault)?.Id,
            InputDeviceId = App.Current.Audio.GetCaptureDevices().FirstOrDefault(d => d.IsDefault)?.Id,
        };
        App.Current.Settings.CustomProfiles.Add(profile);
        SaveProfileSettings();
    }

    private void OnAutoSwitchChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettingsUi) return;
        App.Current.Settings.AutoSwitchEnabled = AutoSwitchToggle.IsChecked == true;
        App.Current.Settings.Save();
        App.Current.RequestHeadsetPresenceCheck();
    }

    private void OnCaptureFallbackHotkey(object sender, RoutedEventArgs e)
    {
        var hotkey = App.Current.Settings.FallbackToggleHotkey;
        var dlg = CaptureShortcut(hotkey, HotkeyAction.ToggleMainProfile);
        if (dlg is null) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(dlg.CapturedModifiers);

        hotkey.Modifiers = modifiers;
        hotkey.Key = dlg.CapturedKey;
        hotkey.Action = HotkeyAction.ToggleMainProfile;
        hotkey.TargetDeviceId = null;
        hotkey.TargetProfileId = null;

        App.Current.Settings.Save();
        App.Current.RequestHotkeyReload();
        FallbackHotkeyBtn.Content = hotkey.DisplayText;
    }

    private void RefreshVoiceMappingText()
    {
        var outputs = App.Current.Audio.GetPlaybackDevices();
        SpeakerVoiceDeviceText.Text = VoiceMappingLabel(
            App.Current.Settings.VoiceControl.SpeakerDeviceId, outputs);
        HeadphonesVoiceDeviceText.Text = VoiceMappingLabel(
            App.Current.Settings.VoiceControl.HeadphonesDeviceId, outputs);
    }

    private static string VoiceMappingLabel(Guid? id, IReadOnlyList<AudioDeviceInfo> outputs)
    {
        if (id is not Guid deviceId) return "Not mapped";
        return outputs.FirstOrDefault(d => d.Id == deviceId)?.PrimaryDisplayName ?? "(missing device)";
    }

    private void BuildCycleHotkeyRows()
    {
        CycleHotkeysList.Children.Clear();
        CycleHotkeysList.Children.Add(BuildHotkeyRow(
            "Cycle output device",
            App.Current.Settings.Hotkeys.FirstOrDefault(h => h.Action == HotkeyAction.CycleOutput),
            HotkeyAction.CycleOutput, null));
        CycleHotkeysList.Children.Add(BuildHotkeyRow(
            "Cycle input device",
            App.Current.Settings.Hotkeys.FirstOrDefault(h => h.Action == HotkeyAction.CycleInput),
            HotkeyAction.CycleInput, null));
    }

    private void BuildDeviceHotkeyRows()
    {
        DeviceHotkeysList.Children.Clear();
        var all = App.Current.Audio.GetPlaybackDevices().Concat(App.Current.Audio.GetCaptureDevices()).ToList();
        foreach (var b in App.Current.Settings.Hotkeys
                     .Where(h => h.Action is HotkeyAction.SetOutputDevice or HotkeyAction.SetInputDevice)
                     .ToList())
        {
            var dev = all.FirstOrDefault(d => d.Id == b.TargetDeviceId);
            var label = dev?.PrimaryDisplayName ?? "(missing device)";
            var row = BuildHotkeyRow(label, b, b.Action, b);
            DeviceHotkeysList.Children.Add(row);
        }
        if (DeviceHotkeysList.Children.Count == 0)
        {
            DeviceHotkeysList.Children.Add(new TextBlock
            {
                Text = "None yet.",
                FontSize = 11,
                Foreground = (Brush)FindResource("Text2Brush"),
                Margin = new Thickness(0, 0, 0, 8),
            });
        }
    }

    private UIElement BuildHotkeyRow(string label, HotkeyBinding? binding, HotkeyAction action, HotkeyBinding? editable)
    {
        var grid = new Grid { Margin = new Thickness(0, 0, 0, 8) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var labelBlock = new TextBlock
        {
            Text = label,
            VerticalAlignment = VerticalAlignment.Center,
            Foreground = (Brush)FindResource("Text0Brush"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(labelBlock, 0);
        grid.Children.Add(labelBlock);

        var btn = new Button
        {
            Content = binding?.DisplayText ?? "Set hotkey",
            Style = (Style)FindResource("GhostButton"),
            FontFamily = (FontFamily)FindResource("UiFont"),
            MinWidth = 100,
        };
        btn.Click += (_, _) => CaptureHotkey(btn, binding, action, editable);
        Grid.SetColumn(btn, 1);
        grid.Children.Add(btn);

        if (editable is not null)
        {
            var del = new Button
            {
                Content = new TextBlock { Text = "\uE74D", FontFamily = (FontFamily)FindResource("IconFont") },
                Style = (Style)FindResource("GhostButton"),
                Margin = new Thickness(4, 0, 0, 0),
                ToolTip = "Remove",
            };
            AutomationProperties.SetName(del, $"Remove hotkey for {label}");
            del.Click += (_, _) =>
            {
                App.Current.Settings.Hotkeys.Remove(editable);
                App.Current.Settings.Save();
                App.Current.RequestHotkeyReload();
                BuildDeviceHotkeyRows();
            };
            Grid.SetColumn(del, 2);
            grid.Children.Add(del);
        }

        return grid;
    }

    private void CaptureHotkey(Button target, HotkeyBinding? existing, HotkeyAction action, HotkeyBinding? editable)
    {
        var dlg = CaptureShortcut(editable ?? existing, action);
        if (dlg is null) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(dlg.CapturedModifiers);

        var binding = editable ?? existing ?? new HotkeyBinding { Action = action };
        binding.Modifiers = modifiers;
        binding.Key = dlg.CapturedKey;
        binding.Action = action;
        if (!App.Current.Settings.Hotkeys.Contains(binding))
            App.Current.Settings.Hotkeys.Add(binding);

        App.Current.Settings.Save();
        App.Current.RequestHotkeyReload();

        target.Content = binding.DisplayText;
        BuildCycleHotkeyRows();
        BuildDeviceHotkeyRows();
    }

    private void OnAutostartChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettingsUi) return;

        try
        {
            if (AutostartToggle.IsChecked == true) AutostartManager.Enable();
            else AutostartManager.Disable();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "Startup setting failed", MessageBoxButton.OK, MessageBoxImage.Warning);
            _loadingSettingsUi = true;
            AutostartToggle.IsChecked = AutostartManager.IsEnabled();
            _loadingSettingsUi = false;
        }
    }

    private void OnOverlayChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettingsUi) return;
        App.Current.Settings.ShowOverlayOnSwitch = OverlayToggle.IsChecked == true;
        App.Current.Settings.Save();
    }

    private void OnVoiceControlChanged(object sender, RoutedEventArgs e)
    {
        if (_loadingSettingsUi) return;
        App.Current.Settings.VoiceControl.Enabled = VoiceControlToggle.IsChecked == true;
        if (!App.Current.Settings.VoiceControl.Enabled) App.Current.CancelVoiceHold();
        App.Current.Settings.Save();
        App.Current.RequestHotkeyReload();
    }

    private void OnCaptureVoiceHotkey(object sender, RoutedEventArgs e)
    {
        var hotkey = App.Current.Settings.VoiceControl.Hotkey;
        var dlg = CaptureShortcut(hotkey, HotkeyAction.StartVoiceCommand);
        if (dlg is null) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(dlg.CapturedModifiers);

        hotkey.Modifiers = modifiers;
        hotkey.Key = dlg.CapturedKey;
        hotkey.Action = HotkeyAction.StartVoiceCommand;
        hotkey.TargetDeviceId = null;
        hotkey.TargetProfileId = null;

        App.Current.Settings.Save();
        App.Current.RequestHotkeyReload();
        VoiceHotkeyBtn.Content = hotkey.DisplayText;
    }

    private void OnChooseSpeakerVoiceDevice(object sender, RoutedEventArgs e) => ChooseVoiceDevice(speaker: true);

    private void OnChooseHeadphonesVoiceDevice(object sender, RoutedEventArgs e) => ChooseVoiceDevice(speaker: false);

    private void OnClearSpeakerVoiceDevice(object sender, RoutedEventArgs e)
    {
        App.Current.Settings.VoiceControl.SpeakerDeviceId = null;
        App.Current.Settings.Save();
        RefreshVoiceMappingText();
    }

    private void OnClearHeadphonesVoiceDevice(object sender, RoutedEventArgs e)
    {
        App.Current.Settings.VoiceControl.HeadphonesDeviceId = null;
        App.Current.Settings.Save();
        RefreshVoiceMappingText();
    }

    private void ChooseVoiceDevice(bool speaker)
    {
        var dlg = new DevicePickerWindow
        {
            Owner = this, DeviceTypeFilter = DeviceType.Playback,
            InitialDeviceId = speaker ? App.Current.Settings.VoiceControl.SpeakerDeviceId : App.Current.Settings.VoiceControl.HeadphonesDeviceId,
        };
        if (dlg.ShowDialog() != true || dlg.SelectedDevice is null) return;

        if (speaker)
            App.Current.Settings.VoiceControl.SpeakerDeviceId = dlg.SelectedDevice.Id;
        else
            App.Current.Settings.VoiceControl.HeadphonesDeviceId = dlg.SelectedDevice.Id;

        App.Current.Settings.Save();
        RefreshVoiceMappingText();
    }

    private void OnAddDeviceHotkey(object sender, RoutedEventArgs e)
    {
        var dlg = new DevicePickerWindow { Owner = this, ConfirmButtonText = "Next" };
        if (dlg.ShowDialog() != true || dlg.SelectedDevice is null) return;
        var dev = dlg.SelectedDevice;

        var action = dev.Type == DeviceType.Playback ? HotkeyAction.SetOutputDevice : HotkeyAction.SetInputDevice;
        var capture = CaptureShortcut(null, action, targetDeviceId: dev.Id);
        if (capture is null) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(capture.CapturedModifiers);

        var binding = new HotkeyBinding
        {
            Action = action,
            TargetDeviceId = dev.Id,
            TargetProfileId = null,
            Modifiers = modifiers,
            Key = capture.CapturedKey,
        };
        App.Current.Settings.Hotkeys.Add(binding);
        App.Current.Settings.Save();
        App.Current.RequestHotkeyReload();
        BuildDeviceHotkeyRows();
        QueueRefreshDeviceLists(immediate: true);
    }

    private void OnDeviceListKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        if (sender is not ListBox { SelectedItem: DeviceCard card } || card.Device is null) return;

        e.Handled = true;
        if (card.Device.Type == DeviceType.Playback)
            OnOutputSelected(card, card.Device);
        else
            OnInputSelected(card, card.Device);
    }

    private HotkeyCaptureWindow? CaptureShortcut(HotkeyBinding? existing, HotkeyAction action,
        string? targetProfileId = null, Guid? targetDeviceId = null)
    {
        App.Current.CancelVoiceHold();
        using var suspension = App.Current.Hotkeys?.Suspend();
        var dialog = new HotkeyCaptureWindow
        {
            Owner = this,
            ValidateShortcut = (modifiers, key) => CanUseHotkey(HotkeyBinding.FromWpfModifiers(modifiers), key,
                existing, out var error, action, targetProfileId, targetDeviceId) ? null : error,
        };
        return dialog.ShowDialog() == true ? dialog : null;
    }

    private static bool CanUseHotkey(
        HotkeyModifiers modifiers,
        Key key,
        HotkeyBinding? existing,
        out string error,
        HotkeyAction? action = null,
        string? targetProfileId = null,
        Guid? targetDeviceId = null)
    {
        var candidate = new HotkeyBinding
        {
            Action = action ?? existing?.Action ?? HotkeyAction.CycleOutput,
            TargetDeviceId = targetDeviceId ?? existing?.TargetDeviceId,
            TargetProfileId = targetProfileId ?? existing?.TargetProfileId,
            Modifiers = modifiers,
            Key = key,
        };

        if (!candidate.IsValid(out var validationError))
        {
            error = validationError ?? "Choose a different hotkey.";
            return false;
        }

        var duplicate = AllConfiguredHotkeys()
            .Any(h => !ReferenceEquals(h, existing) && h.HasSameShortcut(candidate));
        if (duplicate)
        {
            error = "That hotkey is already assigned in YeneSound.";
            return false;
        }

        error = "";
        return true;
    }

    private static IEnumerable<HotkeyBinding> AllConfiguredHotkeys()
    {
        foreach (var hotkey in App.Current.Settings.Hotkeys)
            yield return hotkey;
        yield return App.Current.Settings.FallbackToggleHotkey;
        foreach (var profile in App.Current.Profiles.GetProfiles())
        {
            if (profile.Hotkey is not null)
                yield return profile.Hotkey;
        }
        yield return App.Current.Settings.VoiceControl.Hotkey;
    }
}
