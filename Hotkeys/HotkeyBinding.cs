using System.Text;
using System.Text.Json.Serialization;
using System.Windows.Input;

namespace YeneSound.Hotkeys;

public enum HotkeyAction
{
    CycleOutput,
    CycleInput,
    SetOutputDevice,
    SetInputDevice,
    ToggleMainProfile,
    SetProfile,
    StartVoiceCommand,
}

[Flags]
public enum HotkeyModifiers : uint
{
    None = 0x0,
    Alt = 0x1,
    Control = 0x2,
    Shift = 0x4,
    Win = 0x8,
    NoRepeat = 0x4000,
}

public sealed class HotkeyBinding
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public HotkeyAction Action { get; set; }
    public Guid? TargetDeviceId { get; set; }
    public string? TargetProfileId { get; set; }
    public HotkeyModifiers Modifiers { get; set; }

    /// <summary>WPF <see cref="Key"/> value. Converted to VK on register.</summary>
    public Key Key { get; set; }

    [JsonIgnore]
    public string DisplayText
    {
        get
        {
            var sb = new StringBuilder();
            if (Modifiers.HasFlag(HotkeyModifiers.Control)) sb.Append("Ctrl+");
            if (Modifiers.HasFlag(HotkeyModifiers.Alt)) sb.Append("Alt+");
            if (Modifiers.HasFlag(HotkeyModifiers.Shift)) sb.Append("Shift+");
            if (Modifiers.HasFlag(HotkeyModifiers.Win)) sb.Append("Win+");
            sb.Append(Key);
            return sb.ToString();
        }
    }

    public static HotkeyModifiers FromWpfModifiers(ModifierKeys m)
    {
        var r = HotkeyModifiers.None;
        if (m.HasFlag(ModifierKeys.Control)) r |= HotkeyModifiers.Control;
        if (m.HasFlag(ModifierKeys.Alt)) r |= HotkeyModifiers.Alt;
        if (m.HasFlag(ModifierKeys.Shift)) r |= HotkeyModifiers.Shift;
        if (m.HasFlag(ModifierKeys.Windows)) r |= HotkeyModifiers.Win;
        return r;
    }

    public bool IsValid(out string? error)
    {
        error = null;

        const HotkeyModifiers knownModifiers = HotkeyModifiers.Control | HotkeyModifiers.Alt
            | HotkeyModifiers.Shift | HotkeyModifiers.Win | HotkeyModifiers.NoRepeat;
        if (!Enum.IsDefined(Action) || !Enum.IsDefined(Key) || (Modifiers & ~knownModifiers) != 0)
        {
            error = "Choose a supported key combination and action.";
            return false;
        }

        if (Key is Key.None or Key.Escape or Key.Enter or Key.Tab or Key.Back or Key.Delete
            or Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            error = "Choose a non-reserved key with at least one modifier.";
            return false;
        }

        if (Action == HotkeyAction.StartVoiceCommand)
        {
            if ((Modifiers & (HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win)) == 0
                && !IsSafeSingleVoiceKey(Key))
            {
                error = "Choose a function key, or use a shortcut with at least one modifier.";
                return false;
            }

            return true;
        }

        if ((Modifiers & (HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.Shift | HotkeyModifiers.Win)) == 0)
        {
            error = "Choose at least one modifier key.";
            return false;
        }

        if ((Action is HotkeyAction.SetOutputDevice or HotkeyAction.SetInputDevice)
            && (TargetDeviceId is null || TargetDeviceId == Guid.Empty))
        {
            error = "Per-device hotkeys need a target device.";
            return false;
        }

        if (Action == HotkeyAction.SetProfile && string.IsNullOrWhiteSpace(TargetProfileId))
        {
            error = "Profile hotkeys need a target profile.";
            return false;
        }

        return true;
    }

    public bool HasSameShortcut(HotkeyBinding other) =>
        Key == other.Key && (Modifiers & ~HotkeyModifiers.NoRepeat) == (other.Modifiers & ~HotkeyModifiers.NoRepeat);

    private static bool IsSafeSingleVoiceKey(Key key) => key >= Key.F1 && key <= Key.F24;
}
