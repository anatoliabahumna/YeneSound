using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Input;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;

namespace YeneSound.UI;

public partial class DevicePickerWindow : Window
{
    public AudioDeviceInfo? SelectedDevice { get; private set; }
    public bool PlaybackOnly { get; init; }
    public DeviceType? DeviceTypeFilter { get; init; }
    public Guid? InitialDeviceId { get; init; }
    public string ConfirmButtonText { get; init; } = "Choose";
    private bool _closed;

    public DevicePickerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            App.Current.Audio.DevicesChanged += OnDevicesChanged;
            OkBtn.Content = ConfirmButtonText;
            Populate();
            (List.SelectedItem as ListBoxItem)?.Focus();
            if (List.SelectedItem is null)
            {
                if (List.IsVisible) List.Focus();
                else RefreshBtn.Focus();
            }
            App.Current.Audio.RequestRefresh();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            App.Current.Audio.DevicesChanged -= OnDevicesChanged;
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) DialogResult = false;
            if (e.Key == Key.F5) { App.Current.Audio.RequestRefresh(); e.Handled = true; }
        };
    }

    private void OnDevicesChanged(object? sender, EventArgs e) => Dispatcher.BeginInvoke(() =>
    {
        if (!_closed) Populate();
    });

    private void Populate()
    {
        var selectedId = SelectedDevice?.Id ?? InitialDeviceId;
        var hadListFocus = List.IsKeyboardFocusWithin;
        List.Items.Clear();
        SelectedDevice = null;
        OkBtn.IsEnabled = false;
        var outputs = App.Current.Audio.GetPlaybackDevices();
        var inputs = App.Current.Audio.GetCaptureDevices();
        var filter = DeviceTypeFilter ?? (PlaybackOnly ? DeviceType.Playback : null);
        Title = filter == DeviceType.Playback ? "Choose output device" : filter == DeviceType.Capture ? "Choose input device" : "Choose device";
        TitleText.Text = Title.ToUpperInvariant();
        EmptyHelp.Text = filter == DeviceType.Playback ? "Connect speakers or headphones, then refresh the list."
            : filter == DeviceType.Capture ? "Connect a microphone, then refresh the list."
            : "Connect an audio device, then refresh the list.";
        var devices = filter switch
        {
            DeviceType.Playback => outputs,
            DeviceType.Capture => inputs,
            _ => outputs.Concat(inputs).ToList(),
        };
        foreach (var d in devices)
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock
            {
                Text = d.PrimaryDisplayName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            label.Children.Add(new TextBlock
            {
                Text = $"{(d.Type == DeviceType.Playback ? "Output" : "Input")} / {d.SecondaryDisplayName}",
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("Text2Brush"),
                Margin = new Thickness(0, 2, 0, 0),
                TextTrimming = TextTrimming.CharacterEllipsis,
            });
            var item = new ListBoxItem { Content = label, Tag = d, ToolTip = d.DisplayName };
            AutomationProperties.SetName(item, $"{(d.Type == DeviceType.Playback ? "Output" : "Input")}: {d.DisplayName}");
            item.MouseDoubleClick += (_, e) => { e.Handled = true; ConfirmSelection(); };
            List.Items.Add(item);
            if (d.Id == selectedId) List.SelectedItem = item;
        }
        EmptyState.Visibility = devices.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        List.Visibility = devices.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        if (List.SelectedItem is not null) List.ScrollIntoView(List.SelectedItem);
        if (selectedId is not null && SelectedDevice is null)
        {
            StatusText.Text = "That device disconnected. Choose another device or refresh the list.";
            StatusText.Visibility = Visibility.Visible;
        }
        if (hadListFocus)
        {
            if (List.SelectedItem is ListBoxItem selected) selected.Focus();
            else if (List.IsVisible) List.Focus();
            else RefreshBtn.Focus();
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is ListBoxItem { Tag: AudioDeviceInfo d })
        {
            SelectedDevice = d;
            OkBtn.IsEnabled = true;
            StatusText.Visibility = Visibility.Collapsed;
        }
        else
        {
            SelectedDevice = null;
            OkBtn.IsEnabled = false;
        }
    }

    private void OnOk(object sender, RoutedEventArgs e) => ConfirmSelection();
    private void OnRefresh(object sender, RoutedEventArgs e) => App.Current.Audio.RequestRefresh();

    private void ConfirmSelection()
    {
        if (SelectedDevice is null) return;
        var current = App.Current.Audio.FindById(SelectedDevice.Id);
        if (current is null || current.Type != SelectedDevice.Type)
        {
            Populate();
            StatusText.Text = "That device disconnected. Choose another device or refresh the list.";
            StatusText.Visibility = Visibility.Visible;
            return;
        }
        SelectedDevice = current;
        DialogResult = true;
    }
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
