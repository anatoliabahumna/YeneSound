using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using YeneSound.Hotkeys;

namespace YeneSound.Settings;

public sealed class AppSettings
{
    public bool ShowOverlayOnSwitch { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public List<HotkeyBinding> Hotkeys { get; set; } = new();
    public VoiceControlSettings VoiceControl { get; set; } = VoiceControlSettings.CreateDefault();

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "YeneSound", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                var s = JsonSerializer.Deserialize<AppSettings>(json, JsonOpts);
                if (s is not null) return Normalize(s);
            }
        }
        catch { /* fall through to defaults */ }

        return CreateDefaults();
    }

    private static AppSettings CreateDefaults()
    {
        return new AppSettings
        {
            VoiceControl = VoiceControlSettings.CreateDefault(),
            Hotkeys =
            {
                new HotkeyBinding
                {
                    Action = HotkeyAction.CycleOutput,
                    Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
                    Key = Key.F11,
                },
                new HotkeyBinding
                {
                    Action = HotkeyAction.CycleInput,
                    Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
                    Key = Key.F12,
                },
            },
        };
    }

    private static AppSettings Normalize(AppSettings settings)
    {
        settings.Hotkeys ??= new List<HotkeyBinding>();
        settings.VoiceControl = VoiceControlSettings.Normalize(settings.VoiceControl);
        settings.Hotkeys = settings.Hotkeys
            .Where(h => h.IsValid(out _))
            .GroupBy(h => (h.Modifiers, h.Key))
            .Select(g => g.First())
            .ToList();

        var defaults = CreateDefaults();
        if (!settings.Hotkeys.Any(h => h.Action == HotkeyAction.CycleOutput))
        {
            settings.Hotkeys.Add(defaults.Hotkeys.First(h => h.Action == HotkeyAction.CycleOutput));
        }

        if (!settings.Hotkeys.Any(h => h.Action == HotkeyAction.CycleInput))
        {
            settings.Hotkeys.Add(defaults.Hotkeys.First(h => h.Action == HotkeyAction.CycleInput));
        }

        return settings;
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(SettingsPath)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Path.GetRandomFileName());
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
        File.Move(tmp, SettingsPath, overwrite: true);
    }
}

public sealed class VoiceControlSettings
{
    public bool Enabled { get; set; }
    public HotkeyBinding Hotkey { get; set; } = CreateDefaultHotkey();
    public Guid? SpeakerDeviceId { get; set; }
    public Guid? HeadphonesDeviceId { get; set; }

    public static VoiceControlSettings CreateDefault() => new()
    {
        Enabled = false,
        Hotkey = CreateDefaultHotkey(),
    };

    public static VoiceControlSettings Normalize(VoiceControlSettings? settings)
    {
        settings ??= CreateDefault();
        settings.Hotkey ??= CreateDefaultHotkey();
        settings.Hotkey.Action = HotkeyAction.StartVoiceCommand;
        settings.Hotkey.TargetDeviceId = null;
        if (!settings.Hotkey.IsValid(out _))
            settings.Hotkey = CreateDefaultHotkey();
        return settings;
    }

    private static HotkeyBinding CreateDefaultHotkey() => new()
    {
        Action = HotkeyAction.StartVoiceCommand,
        Modifiers = HotkeyModifiers.None,
        Key = Key.F9,
    };
}
