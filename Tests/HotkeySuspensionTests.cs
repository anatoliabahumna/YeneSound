using System.Windows.Input;
using YeneSound.Hotkeys;
using static YeneSound.RegressionTests.Program;

namespace YeneSound.RegressionTests;

internal static class HotkeySuspensionTests
{
    internal static IEnumerable<(string Name, Action Run)> Cases =>
    [
        ("Shortcut capture releases registrations and restores them once", NestedCapture),
        ("Settings reload during capture waits and restores the latest shortcuts", ReloadDuringCapture),
        ("Closing the app during capture never re-registers shortcuts", DisposeDuringCapture),
        ("Shortcut restoration reports conflicts and continues with other keys", RestoreConflict),
    ];

    private static HotkeyBinding Binding(Key key) => new()
    {
        Action = HotkeyAction.CycleOutput, Key = key, Modifiers = HotkeyModifiers.Control | HotkeyModifiers.Shift,
    };

    private static void NestedCapture()
    {
        var native = new FakeRegistration();
        using var manager = native.CreateManager();
        Check(manager.TryRegister(Binding(Key.F10), out _), "Initial registration failed.");
        var originalId = native.Active.Single().Key;
        using var outer = manager.Suspend();
        using var inner = manager.Suspend();
        Check(native.Active.Count == 0, "A global shortcut remained active while capturing.");
        outer.Dispose();
        outer.Dispose();
        Check(native.Active.Count == 0, "An overlapping capture resumed shortcuts early.");
        inner.Dispose();
        Check(native.Active.Count == 1 && !native.Active.ContainsKey(originalId),
            "Shortcuts did not resume, or reused an ID that could deliver a stale queued hotkey.");
        Check(native.RegistrationCount == 2, "Capture restored the shortcut more than once.");
    }

    private static void ReloadDuringCapture()
    {
        var native = new FakeRegistration();
        using var manager = native.CreateManager();
        manager.TryRegister(Binding(Key.F10), out _);
        using var suspension = manager.Suspend();
        manager.UnregisterAll();
        Check(manager.TryRegister(Binding(Key.F11), out _), "Reload rejected a valid pending shortcut.");
        Check(native.Active.Count == 0 && native.RegistrationCount == 1, "Reload reactivated shortcuts during capture.");
        suspension.Dispose();
        Check(native.Active.Values.SequenceEqual(new[] { (uint)KeyInterop.VirtualKeyFromKey(Key.F11) }),
            "Restoration resurrected the old shortcut instead of the changed settings.");
    }

    private static void DisposeDuringCapture()
    {
        var native = new FakeRegistration();
        using var manager = native.CreateManager();
        manager.TryRegister(Binding(Key.F10), out _);
        using var suspension = manager.Suspend();
        manager.Dispose();
        suspension.Dispose();
        Check(native.Active.Count == 0 && native.RegistrationCount == 1, "A capture restored shortcuts after app shutdown.");
        Check(!manager.TryRegister(Binding(Key.F11), out _), "Disposed manager accepted a shortcut.");
    }

    private static void RestoreConflict()
    {
        var native = new FakeRegistration();
        using var manager = native.CreateManager();
        manager.TryRegister(Binding(Key.F10), out _);
        manager.TryRegister(Binding(Key.F11), out _);
        var failures = new List<string>();
        manager.RegistrationFailed += (_, error) => failures.Add(error);
        using var suspension = manager.Suspend();
        native.UnavailableKey = (uint)KeyInterop.VirtualKeyFromKey(Key.F10);
        suspension.Dispose();
        Check(failures.Count == 1 && failures[0].Contains("F10"), "A registration conflict was silent.");
        Check(native.Active.Values.SequenceEqual(new[] { (uint)KeyInterop.VirtualKeyFromKey(Key.F11) }),
            "One conflict prevented the remaining shortcuts from resuming.");
    }

    private sealed class FakeRegistration
    {
        public Dictionary<int, uint> Active { get; } = new();
        public int RegistrationCount { get; private set; }
        public uint? UnavailableKey { get; set; }

        public GlobalHotkeyManager CreateManager() => new(
            (id, modifiers, key) =>
            {
                RegistrationCount++;
                if (key == UnavailableKey) return false;
                Check((modifiers & (uint)HotkeyModifiers.NoRepeat) != 0, "Restoration enabled key-repeat actions.");
                Active.Add(id, key);
                return true;
            },
            id => Check(Active.Remove(id), "An unregistered shortcut was released twice."));
    }
}
