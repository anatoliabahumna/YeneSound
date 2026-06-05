using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Animation;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;
using YeneSound.Hotkeys;
using YeneSound.Settings;
using YeneSound.UI;
using YeneSound.UI.Controls;

namespace YeneSound;

public partial class MainWindow : Window
{
    private bool _drawerOpen;
    private bool _loadingSettingsUi;

    public MainWindow()
    {
        InitializeComponent();
        MicaHelper.Apply(this);

        Loaded += (_, _) =>
        {
            RefreshSettingsUi();
            RefreshDeviceLists();
        };

        App.Current.Audio.DevicesChanged += (_, _) => Dispatcher.BeginInvoke(RefreshDeviceLists);
        App.Current.HotkeysReloaded += (_, _) => Dispatcher.BeginInvoke(RefreshDeviceLists);
    }

    private void RefreshDeviceLists()
    {
        var hotkeys = App.Current.Settings.Hotkeys;
        var outputs = App.Current.Audio.GetPlaybackDevices();
        var inputs = App.Current.Audio.GetCaptureDevices();

        OutputList.Items.Clear();
        foreach (var d in outputs)
        {
            OutputList.Items.Add(BuildDeviceCard(d, hotkeys.FirstOrDefault(h =>
                h.Action == HotkeyAction.SetOutputDevice && h.TargetDeviceId == d.Id), OnOutputSelected));
        }
        OutputCount.Text = outputs.Count.ToString();
        CurrentOutputText.Text = outputs.FirstOrDefault(d => d.IsDefault)?.PrimaryDisplayName ?? "No output device";

        InputList.Items.Clear();
        foreach (var d in inputs)
        {
            InputList.Items.Add(BuildDeviceCard(d, hotkeys.FirstOrDefault(h =>
                h.Action == HotkeyAction.SetInputDevice && h.TargetDeviceId == d.Id), OnInputSelected));
        }
        InputCount.Text = inputs.Count.ToString();
        CurrentInputText.Text = inputs.FirstOrDefault(d => d.IsDefault)?.PrimaryDisplayName ?? "No input device";

        HotkeyHint.Text = CycleHotkeyHint();
        RefreshVoiceMappingText();
    }

    private DeviceCard BuildDeviceCard(
        AudioDeviceInfo device,
        HotkeyBinding? hotkey,
        EventHandler<AudioDeviceInfo> selectedHandler)
    {
        var card = new DeviceCard();
        card.Bind(device, hotkey);
        card.DeviceSelected += selectedHandler;

        var setDefault = new MenuItem { Header = "Set default" };
        setDefault.Click += (_, _) => selectedHandler(card, device);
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

    private void OnOutputSelected(object? sender, AudioDeviceInfo d)
    {
        if (!App.Current.Audio.SetDefault(d.Id))
        {
            MessageBox.Show(this, App.Current.Audio.LastError ?? "Could not switch the output device.",
                "Audio switch failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RefreshDeviceLists();
    }

    private void OnInputSelected(object? sender, AudioDeviceInfo d)
    {
        if (!App.Current.Audio.SetDefault(d.Id))
        {
            MessageBox.Show(this, App.Current.Audio.LastError ?? "Could not switch the input device.",
                "Audio switch failed", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RefreshDeviceLists();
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

    private void OnScrimClick(object sender, MouseButtonEventArgs e) => ToggleDrawer(false);

    private void ToggleDrawer(bool? forceOpen = null)
    {
        var open = forceOpen ?? !_drawerOpen;
        _drawerOpen = open;

        Drawer.Visibility = Visibility.Visible;
        DrawerScrim.Visibility = Visibility.Visible;

        var to = open ? 0 : 360;
        var anim = new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(180)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        anim.Completed += (_, _) =>
        {
            if (!_drawerOpen)
            {
                Drawer.Visibility = Visibility.Collapsed;
                DrawerScrim.Visibility = Visibility.Collapsed;
            }
        };
        DrawerTransform.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, anim);

        var scrimAnim = new DoubleAnimation(open ? 1 : 0, new Duration(TimeSpan.FromMilliseconds(180)));
        DrawerScrim.BeginAnimation(OpacityProperty, scrimAnim);
    }

    private void RefreshSettingsUi()
    {
        _loadingSettingsUi = true;
        AutostartToggle.IsChecked = AutostartManager.IsEnabled();
        OverlayToggle.IsChecked = App.Current.Settings.ShowOverlayOnSwitch;
        VoiceControlToggle.IsChecked = App.Current.Settings.VoiceControl.Enabled;
        VoiceHotkeyBtn.Content = App.Current.Settings.VoiceControl.Hotkey.DisplayText;
        RefreshVoiceMappingText();
        _loadingSettingsUi = false;
        BuildCycleHotkeyRows();
        BuildDeviceHotkeyRows();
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
                Foreground = (System.Windows.Media.Brush)FindResource("Text2Brush"),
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
            Foreground = (System.Windows.Media.Brush)FindResource("Text0Brush"),
            FontSize = 12,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        Grid.SetColumn(labelBlock, 0);
        grid.Children.Add(labelBlock);

        var btn = new Button
        {
            Content = binding?.DisplayText ?? "Set hotkey",
            Style = (Style)FindResource("GhostButton"),
            FontFamily = (System.Windows.Media.FontFamily)FindResource("UiFont"),
            MinWidth = 100,
        };
        btn.Click += (_, _) => CaptureHotkey(btn, binding, action, editable);
        Grid.SetColumn(btn, 1);
        grid.Children.Add(btn);

        if (editable is not null)
        {
            var del = new Button
            {
                Content = "\uE74D",
                Style = (Style)FindResource("GhostButton"),
                Margin = new Thickness(4, 0, 0, 0),
                ToolTip = "Remove",
            };
            del.Click += (_, _) =>
            {
                App.Current.Settings.Hotkeys.Remove(editable);
                App.Current.Settings.Save();
                App.Current.ReloadHotkeys();
                BuildDeviceHotkeyRows();
            };
            Grid.SetColumn(del, 2);
            grid.Children.Add(del);
        }

        return grid;
    }

    private void CaptureHotkey(Button target, HotkeyBinding? existing, HotkeyAction action, HotkeyBinding? editable)
    {
        var dlg = new HotkeyCaptureWindow { Owner = this };
        if (dlg.ShowDialog() != true || dlg.CapturedKey == Key.None) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(dlg.CapturedModifiers);
        if (!CanUseHotkey(modifiers, dlg.CapturedKey, editable ?? existing, out var error))
        {
            MessageBox.Show(this, error, "Hotkey not available", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var binding = editable ?? existing ?? new HotkeyBinding { Action = action };
        binding.Modifiers = modifiers;
        binding.Key = dlg.CapturedKey;
        if (!App.Current.Settings.Hotkeys.Contains(binding))
            App.Current.Settings.Hotkeys.Add(binding);

        App.Current.Settings.Save();
        App.Current.ReloadHotkeys();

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
        App.Current.Settings.Save();
        App.Current.ReloadHotkeys();
    }

    private void OnCaptureVoiceHotkey(object sender, RoutedEventArgs e)
    {
        var dlg = new HotkeyCaptureWindow { Owner = this };
        if (dlg.ShowDialog() != true || dlg.CapturedKey == Key.None) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(dlg.CapturedModifiers);
        var hotkey = App.Current.Settings.VoiceControl.Hotkey;
        if (!CanUseHotkey(modifiers, dlg.CapturedKey, hotkey, out var error, HotkeyAction.StartVoiceCommand))
        {
            MessageBox.Show(this, error, "Hotkey not available", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        hotkey.Modifiers = modifiers;
        hotkey.Key = dlg.CapturedKey;
        hotkey.Action = HotkeyAction.StartVoiceCommand;
        hotkey.TargetDeviceId = null;

        App.Current.Settings.Save();
        App.Current.ReloadHotkeys();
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
        var dlg = new DevicePickerWindow { Owner = this, PlaybackOnly = true };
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
        var dlg = new DevicePickerWindow { Owner = this };
        if (dlg.ShowDialog() != true || dlg.SelectedDevice is null) return;
        var dev = dlg.SelectedDevice;

        var capture = new HotkeyCaptureWindow { Owner = this };
        if (capture.ShowDialog() != true || capture.CapturedKey == Key.None) return;

        var modifiers = HotkeyBinding.FromWpfModifiers(capture.CapturedModifiers);
        if (!CanUseHotkey(modifiers, capture.CapturedKey, null, out var error))
        {
            MessageBox.Show(this, error, "Hotkey not available", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var binding = new HotkeyBinding
        {
            Action = dev.Type == DeviceType.Playback ? HotkeyAction.SetOutputDevice : HotkeyAction.SetInputDevice,
            TargetDeviceId = dev.Id,
            Modifiers = modifiers,
            Key = capture.CapturedKey,
        };
        App.Current.Settings.Hotkeys.Add(binding);
        App.Current.Settings.Save();
        App.Current.ReloadHotkeys();
        BuildDeviceHotkeyRows();
        RefreshDeviceLists();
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

    private static bool CanUseHotkey(
        HotkeyModifiers modifiers,
        Key key,
        HotkeyBinding? existing,
        out string error,
        HotkeyAction? action = null)
    {
        var candidate = new HotkeyBinding
        {
            Action = action ?? existing?.Action ?? HotkeyAction.CycleOutput,
            TargetDeviceId = existing?.TargetDeviceId,
            Modifiers = modifiers,
            Key = key,
        };

        if (!candidate.IsValid(out var validationError))
        {
            error = validationError ?? "Choose a different hotkey.";
            return false;
        }

        var duplicate = App.Current.Settings.Hotkeys
            .Append(App.Current.Settings.VoiceControl.Hotkey)
            .Any(h => !ReferenceEquals(h, existing) && h.Modifiers == modifiers && h.Key == key);
        if (duplicate)
        {
            error = "That hotkey is already assigned in YeneSound.";
            return false;
        }

        error = "";
        return true;
    }
}
