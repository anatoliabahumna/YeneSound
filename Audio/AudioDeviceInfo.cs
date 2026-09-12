using AudioSwitcher.AudioApi;

namespace YeneSound.Audio;

public sealed class AudioDeviceInfo
{
    public Guid Id { get; init; }
    public string RealId { get; init; } = "";
    public string Name { get; init; } = "";
    public string InterfaceName { get; init; } = "";
    public DeviceType Type { get; init; }
    public bool IsDefault { get; init; }
    public bool IsDefaultCommunications { get; init; }
    public DeviceState State { get; init; }

    public string DisplayName => string.IsNullOrWhiteSpace(InterfaceName) ? Name : $"{Name} ({InterfaceName})";
    public string PrimaryDisplayName => string.IsNullOrWhiteSpace(InterfaceName) ? Name : InterfaceName;
    public string SecondaryDisplayName =>
        string.IsNullOrWhiteSpace(InterfaceName) || string.Equals(Name, InterfaceName, StringComparison.CurrentCultureIgnoreCase)
            ? (Type == DeviceType.Playback ? "Output device" : "Input device")
            : Name;
}
