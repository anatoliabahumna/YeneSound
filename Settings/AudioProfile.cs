using System.Text.Json.Serialization;
using YeneSound.Hotkeys;

namespace YeneSound.Settings;

public static class ProfileIds
{
    public const string Desk = "desk";
    public const string Headset = "headset";
}

public sealed class AudioProfile
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Custom profile";
    public Guid? OutputDeviceId { get; set; }
    public Guid? InputDeviceId { get; set; }
    public HotkeyBinding? Hotkey { get; set; }
    public bool ManualOnly { get; set; } = true;

    [JsonIgnore]
    public bool IsComplete => OutputDeviceId is not null && OutputDeviceId != Guid.Empty
        && InputDeviceId is not null && InputDeviceId != Guid.Empty;
}
