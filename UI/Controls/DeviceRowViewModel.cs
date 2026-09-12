using YeneSound.Audio;
using YeneSound.Hotkeys;

namespace YeneSound.UI.Controls;

public sealed class DeviceRowViewModel(AudioDeviceInfo device, HotkeyBinding? hotkey)
{
    public AudioDeviceInfo Device { get; } = device;
    public HotkeyBinding? Hotkey { get; } = hotkey;
}
