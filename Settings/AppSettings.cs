using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Windows.Input;
using YeneSound.Diagnostics;
using YeneSound.Hotkeys;

namespace YeneSound.Settings;

public sealed class AppSettings
{
    public bool ShowOverlayOnSwitch { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    public AudioProfile DeskProfile { get; set; } = CreateMainProfile(ProfileIds.Desk, "Desk mode");
    public AudioProfile HeadsetProfile { get; set; } = CreateMainProfile(ProfileIds.Headset, "Headset mode");
    public List<AudioProfile> CustomProfiles { get; set; } = new();
    public bool AutoSwitchEnabled { get; set; }
    public HotkeyBinding FallbackToggleHotkey { get; set; } = CreateFallbackToggleHotkey();
    public string? LastSelectedProfileId { get; set; }
    public List<HotkeyBinding> Hotkeys { get; set; } = new();
    public VoiceControlSettings VoiceControl { get; set; } = VoiceControlSettings.CreateDefault();

    internal string StoragePath { get; set; } = SettingsPath;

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
        var hadLoadError = false;
        try
        {
            if (File.Exists(SettingsPath))
            {
                var json = File.ReadAllText(SettingsPath);
                return FromJson(json);
            }
        }
        catch (JsonException ex)
        {
            hadLoadError = true;
            BackupMalformedSettings(ex);
        }
        catch (Exception ex)
        {
            AppLog.Error("settings", "Could not read settings; using defaults for this session.", ex);
        }

        var defaults = CreateDefaults();
        if (hadLoadError)
        {
            try { defaults.Save(); }
            catch (Exception ex) { AppLog.Error("settings", "Failed to save reset settings after malformed settings recovery.", ex); }
        }

        return defaults;
    }

    internal static AppSettings FromJson(string json) => Normalize(
        JsonSerializer.Deserialize<AppSettings>(json, JsonOpts)
        ?? throw new JsonException("Settings must contain a JSON object."));

    private static AppSettings CreateDefaults()
    {
        return new AppSettings
        {
            DeskProfile = CreateMainProfile(ProfileIds.Desk, "Desk mode"),
            HeadsetProfile = CreateMainProfile(ProfileIds.Headset, "Headset mode"),
            CustomProfiles = new List<AudioProfile>(),
            AutoSwitchEnabled = false,
            FallbackToggleHotkey = CreateFallbackToggleHotkey(),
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
        settings.DeskProfile = NormalizeMainProfile(settings.DeskProfile, ProfileIds.Desk, "Desk mode");
        settings.HeadsetProfile = NormalizeMainProfile(settings.HeadsetProfile, ProfileIds.Headset, "Headset mode");
        settings.CustomProfiles = NormalizeCustomProfiles(settings.CustomProfiles);
        settings.FallbackToggleHotkey = NormalizeFallbackHotkey(settings.FallbackToggleHotkey);
        settings.Hotkeys ??= new List<HotkeyBinding>();
        settings.VoiceControl = VoiceControlSettings.Normalize(settings.VoiceControl);
        settings.Hotkeys = settings.Hotkeys
            .Where(h => h is not null && h.IsValid(out _))
            .GroupBy(h => (Modifiers: h.Modifiers & ~HotkeyModifiers.NoRepeat, h.Key))
            .Select(g => g.First())
            .ToList();

        var defaults = CreateDefaults();
        var configured = settings.Hotkeys.Concat(new[] { settings.FallbackToggleHotkey, settings.VoiceControl.Hotkey })
            .Concat(new[] { settings.DeskProfile, settings.HeadsetProfile }.Concat(settings.CustomProfiles)
                .Select(p => p.Hotkey).OfType<HotkeyBinding>())
            .ToList();
        foreach (var defaultHotkey in defaults.Hotkeys)
        {
            if (!settings.Hotkeys.Any(h => h.Action == defaultHotkey.Action)
                && !configured.Any(h => h.HasSameShortcut(defaultHotkey)))
            {
                settings.Hotkeys.Add(defaultHotkey);
                configured.Add(defaultHotkey);
            }
        }

        var profiles = new[] { settings.DeskProfile, settings.HeadsetProfile }.Concat(settings.CustomProfiles);
        if (!profiles.Any(p => string.Equals(p.Id, settings.LastSelectedProfileId, StringComparison.OrdinalIgnoreCase)))
        {
            settings.LastSelectedProfileId = null;
        }

        return settings;
    }

    private static AudioProfile CreateMainProfile(string id, string name) => new()
    {
        Id = id,
        Name = name,
        ManualOnly = false,
    };

    private static AudioProfile NormalizeMainProfile(AudioProfile? profile, string id, string name)
    {
        profile ??= CreateMainProfile(id, name);
        profile.Id = id;
        if (string.IsNullOrWhiteSpace(profile.Name)) profile.Name = name;
        profile.ManualOnly = false;
        NormalizeProfileHotkey(profile);
        return profile;
    }

    private static List<AudioProfile> NormalizeCustomProfiles(List<AudioProfile>? profiles)
    {
        var result = new List<AudioProfile>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ProfileIds.Desk,
            ProfileIds.Headset,
        };

        foreach (var profile in profiles ?? new List<AudioProfile>())
        {
            if (profile is null) continue;
            if (string.IsNullOrWhiteSpace(profile.Id) || !seen.Add(profile.Id))
                profile.Id = Guid.NewGuid().ToString("N");
            seen.Add(profile.Id);

            if (string.IsNullOrWhiteSpace(profile.Name))
                profile.Name = "Custom profile";
            profile.ManualOnly = true;
            NormalizeProfileHotkey(profile);
            result.Add(profile);
        }

        return result;
    }

    private static void NormalizeProfileHotkey(AudioProfile profile)
    {
        if (profile.OutputDeviceId == Guid.Empty) profile.OutputDeviceId = null;
        if (profile.InputDeviceId == Guid.Empty) profile.InputDeviceId = null;
        if (profile.Hotkey is null) return;
        profile.Hotkey.Action = HotkeyAction.SetProfile;
        profile.Hotkey.TargetProfileId = profile.Id;
        profile.Hotkey.TargetDeviceId = null;
        if (!profile.Hotkey.IsValid(out _))
            profile.Hotkey = null;
    }

    private static HotkeyBinding CreateFallbackToggleHotkey() => new()
    {
        Action = HotkeyAction.ToggleMainProfile,
        Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
        Key = Key.F10,
        TargetDeviceId = null,
        TargetProfileId = null,
    };

    private static HotkeyBinding NormalizeFallbackHotkey(HotkeyBinding? hotkey)
    {
        hotkey ??= CreateFallbackToggleHotkey();
        hotkey.Action = HotkeyAction.ToggleMainProfile;
        hotkey.TargetDeviceId = null;
        hotkey.TargetProfileId = null;
        return hotkey.IsValid(out _) ? hotkey : CreateFallbackToggleHotkey();
    }

    private static void BackupMalformedSettings(Exception ex)
    {
        try
        {
            if (!File.Exists(SettingsPath)) return;

            var dir = Path.GetDirectoryName(SettingsPath)!;
            Directory.CreateDirectory(dir);
            var backup = Path.Combine(dir, $"settings.malformed.{DateTime.Now:yyyyMMdd-HHmmss}.json");
            File.Copy(SettingsPath, backup, overwrite: false);
            AppLog.Warn("settings", $"Malformed settings backed up to {backup}. {ex.Message}");
        }
        catch (Exception backupEx)
        {
            AppLog.Error("settings", "Failed to back up malformed settings.", backupEx);
        }
    }

    public void Save()
    {
        var dir = Path.GetDirectoryName(StoragePath)!;
        Directory.CreateDirectory(dir);
        var tmp = Path.Combine(dir, Path.GetRandomFileName());
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOpts));
            File.Move(tmp, StoragePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tmp)) File.Delete(tmp);
        }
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
