using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;
using YeneSound.Hotkeys;

namespace YeneSound.UI.Controls;

public partial class DeviceCard : UserControl
{
    public event EventHandler<AudioDeviceInfo>? DeviceSelected;

    public AudioDeviceInfo? Device { get; private set; }

    public DeviceCard()
    {
        InitializeComponent();
        MouseEnter += OnMouseEnter;
        MouseLeave += OnMouseLeave;
        PreviewMouseLeftButtonDown += OnClick;
        KeyDown += OnKeyDown;
    }

    public void Bind(AudioDeviceInfo d, HotkeyBinding? hotkey)
    {
        Bind(new DeviceRowViewModel(d, hotkey));
    }

    public void Bind(DeviceRowViewModel row)
    {
        var d = row.Device;
        var hotkey = row.Hotkey;
        Device = d;
        NameText.Text = d.PrimaryDisplayName;
        SubText.Text = d.SecondaryDisplayName;
        System.Windows.Automation.AutomationProperties.SetName(this,
            $"{(d.IsDefault ? "Current " : "")}{DeviceRole(d)} device: {d.DisplayName}");
        System.Windows.Automation.AutomationProperties.SetHelpText(this, "Press Enter or Space to make this the default device.");
        Icon.Text = d.Type == DeviceType.Playback ? "\uE7F6" : "\uE720"; // Speaker / Microphone
        ActiveBar.Visibility = d.IsDefault ? Visibility.Visible : Visibility.Collapsed;
        DefaultBadge.Visibility = d.IsDefault ? Visibility.Visible : Visibility.Collapsed;

        if (hotkey is not null)
        {
            HotkeyPill.Visibility = Visibility.Visible;
            HotkeyText.Text = hotkey.DisplayText;
        }
        else
        {
            HotkeyPill.Visibility = Visibility.Collapsed;
        }

        if (d.IsDefault)
        {
            Shell.Background = (Brush)FindResource("RowActiveBrush");
            Icon.Foreground = (Brush)FindResource("AccentBrush");
        }
        else
        {
            Shell.Background = (Brush)FindResource("RowSurfaceBrush");
            Icon.Foreground = (Brush)FindResource("Text1Brush");
        }
    }

    private static string DeviceRole(AudioDeviceInfo d) =>
        d.Type == DeviceType.Playback ? "Playback" : "Capture";

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        Shell.Background = (Brush)FindResource("RowHoverBrush");
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        Shell.Background = Device?.IsDefault == true
            ? (Brush)FindResource("RowActiveBrush")
            : (Brush)FindResource("RowSurfaceBrush");
    }

    private void OnClick(object sender, MouseButtonEventArgs e)
    {
        SelectDevice();
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Space)) return;
        e.Handled = true;
        SelectDevice();
    }

    private void SelectDevice()
    {
        if (Device is null) return;
        Shell.Background = (Brush)FindResource("RowPressedBrush");
        var anim = new DoubleAnimation(0.985, 1.0, new Duration(TimeSpan.FromMilliseconds(120)))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
        };
        Scale.BeginAnimation(ScaleTransform.ScaleXProperty, anim);
        Scale.BeginAnimation(ScaleTransform.ScaleYProperty, anim);
        DeviceSelected?.Invoke(this, Device);
    }
}
