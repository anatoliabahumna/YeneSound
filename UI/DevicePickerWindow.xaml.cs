using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;

namespace YeneSound.UI;

public partial class DevicePickerWindow : Window
{
    public AudioDeviceInfo? SelectedDevice { get; private set; }

    public DevicePickerWindow()
    {
        InitializeComponent();
        Loaded += (_, _) => Populate();
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) DialogResult = false;
        };
    }

    private void Populate()
    {
        var outputs = App.Current.Audio.GetPlaybackDevices();
        var inputs = App.Current.Audio.GetCaptureDevices();
        foreach (var d in outputs.Concat(inputs))
        {
            var label = new StackPanel();
            label.Children.Add(new TextBlock
            {
                Text = d.PrimaryDisplayName,
                FontSize = 13,
                FontWeight = FontWeights.SemiBold,
            });
            label.Children.Add(new TextBlock
            {
                Text = $"{(d.Type == DeviceType.Playback ? "Output" : "Input")} / {d.SecondaryDisplayName}",
                FontSize = 11,
                Foreground = (System.Windows.Media.Brush)FindResource("Text2Brush"),
                Margin = new Thickness(0, 2, 0, 0),
            });
            List.Items.Add(new ListBoxItem { Content = label, Tag = d });
        }
    }

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (List.SelectedItem is ListBoxItem { Tag: AudioDeviceInfo d })
        {
            SelectedDevice = d;
            OkBtn.IsEnabled = true;
        }
    }

    private void OnOk(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnCancel(object sender, RoutedEventArgs e) => DialogResult = false;
}
