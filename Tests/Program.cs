using System.Text.Json;
using System.Windows.Input;
using YeneSound.Hotkeys;
using YeneSound.Settings;

namespace YeneSound.RegressionTests;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--ui-fixture"))
        {
            try { return UiFixture.Show(args.Contains("--empty")); }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        }
        var tests = new List<(string Name, Action Run)>
        {
            ("New device shortcuts require and accept the selected device", DeviceShortcuts),
            ("Invalid persisted enum values are rejected", InvalidEnums),
            ("NoRepeat does not make a shortcut unique", ShortcutIdentity),
            ("Null entries preserve valid user settings", NullEntries),
            ("Missing cycle defaults never steal a configured shortcut", DefaultConflicts),
            ("Legacy voice and cycle settings survive normalization", LegacySettings),
            ("Invalid profile IDs and empty device IDs are repaired", ProfileNormalization),
            ("A JSON null document is recognized as malformed", NullDocument),
        };
        tests.AddRange(DeviceRefreshTests.Cases);
        tests.AddRange(AudioSwitchTests.Cases);
        tests.AddRange(VoiceCommandTests.Cases);
        tests.AddRange(HotkeySuspensionTests.Cases);
        if (args.Contains("--live-audio")) tests.Add(("Windows enumeration and notification registration", DeviceRefreshTests.LiveAudio));
        var failures = 0;
        foreach (var (name, run) in tests)
        {
            try { run(); Console.WriteLine($"PASS {name}"); }
            catch (Exception ex) { failures++; Console.Error.WriteLine($"FAIL {name}: {ex}"); }
        }
        Console.WriteLine($"{tests.Count - failures}/{tests.Count} regression checks passed.");
        return failures == 0 ? 0 : 1;
    }

    internal static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static HotkeyBinding Shortcut(HotkeyAction action = HotkeyAction.CycleOutput) => new()
    {
        Action = action, Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift, Key = Key.F11,
    };

    private static void DeviceShortcuts()
    {
        foreach (var action in new[] { HotkeyAction.SetOutputDevice, HotkeyAction.SetInputDevice })
        {
            var shortcut = Shortcut(action);
            Check(!shortcut.IsValid(out _), "Missing device must fail.");
            shortcut.TargetDeviceId = Guid.Empty;
            Check(!shortcut.IsValid(out _), "Empty device ID must fail.");
            shortcut.TargetDeviceId = Guid.NewGuid();
            Check(shortcut.IsValid(out var error), error ?? "Valid assignment rejected.");
        }
    }

    private static void InvalidEnums()
    {
        var shortcut = Shortcut();
        shortcut.Action = (HotkeyAction)900;
        Check(!shortcut.IsValid(out _), "Unknown action accepted.");
        shortcut = Shortcut();
        shortcut.Key = (Key)900;
        Check(!shortcut.IsValid(out _), "Unknown key accepted.");
        shortcut = Shortcut();
        shortcut.Modifiers |= (HotkeyModifiers)0x200;
        Check(!shortcut.IsValid(out _), "Unknown modifiers accepted.");
    }

    private static void ShortcutIdentity()
    {
        var first = Shortcut();
        var second = Shortcut(HotkeyAction.CycleInput);
        second.Modifiers |= HotkeyModifiers.NoRepeat;
        Check(first.HasSameShortcut(second), "NoRepeat changes registration behavior, not the physical shortcut.");
    }

    private static void NullEntries()
    {
        var settings = AppSettings.FromJson("""
            {"ShowOverlayOnSwitch":false,"Hotkeys":[null,{"Action":"CycleOutput","Modifiers":"Control","Key":"F8"}],
             "CustomProfiles":[null,{"Id":"music","Name":"Music"}],"DeskProfile":null,"HeadsetProfile":null,"VoiceControl":null}
            """);
        Check(!settings.ShowOverlayOnSwitch, "Unrelated preference was reset.");
        Check(settings.CustomProfiles.Single().Name == "Music", "Valid custom profile was lost.");
        Check(settings.Hotkeys.Any(h => h.Key == Key.F8), "Valid shortcut was lost.");
        Check(settings.DeskProfile.Id == ProfileIds.Desk, "Main profile was not restored.");
    }

    private static void DefaultConflicts()
    {
        var settings = AppSettings.FromJson("""
            {"Hotkeys":[{"Action":"CycleInput","Modifiers":"Control, Shift, NoRepeat","Key":"F11"}]}
            """);
        Check(settings.Hotkeys.Count == 1, "A default was added over an existing shortcut.");
        Check(settings.Hotkeys[0].Action == HotkeyAction.CycleInput, "User assignment changed.");
    }

    private static void LegacySettings()
    {
        var settings = AppSettings.FromJson("""
            {"StartMinimized":true,"VoiceControl":{"Enabled":true,"Hotkey":{"Action":"StartVoiceCommand","Key":"F9"}}}
            """);
        Check(settings.StartMinimized && settings.VoiceControl.Enabled, "Legacy preferences changed.");
        Check(settings.Hotkeys.Count == 2 && settings.VoiceControl.Hotkey.Key == Key.F9, "Legacy defaults were not restored.");
    }

    private static void ProfileNormalization()
    {
        var settings = AppSettings.FromJson("""
            {"LastSelectedProfileId":"gone","CustomProfiles":[{"Id":"desk"},{"Id":"desk"}],
             "DeskProfile":{"OutputDeviceId":"00000000-0000-0000-0000-000000000000"}}
            """);
        Check(settings.LastSelectedProfileId is null, "Stale active profile survived.");
        Check(settings.CustomProfiles.Select(p => p.Id).Distinct().Count() == 2, "Custom IDs are duplicated.");
        Check(settings.CustomProfiles.All(p => p.Id != ProfileIds.Desk && p.ManualOnly), "Custom IDs collide with built-in profiles.");
        Check(settings.DeskProfile.OutputDeviceId is null && !settings.DeskProfile.IsComplete, "Empty device ID was retained.");
    }

    private static void NullDocument()
    {
        try { AppSettings.FromJson("null"); }
        catch (JsonException) { return; }
        throw new InvalidOperationException("A null settings document was silently accepted.");
    }
}
