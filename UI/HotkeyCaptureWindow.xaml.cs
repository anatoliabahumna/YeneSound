using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;

namespace YeneSound.UI;

public partial class HotkeyCaptureWindow : Window
{
    public Key CapturedKey { get; private set; } = Key.None;
    public ModifierKeys CapturedModifiers { get; private set; } = ModifierKeys.None;
    public bool Accepted { get; private set; }
    public Func<ModifierKeys, Key, string?>? ValidateShortcut { get; init; }
    private bool _finished;

    public HotkeyCaptureWindow()
    {
        InitializeComponent();
        PreviewKeyDown += OnKeyDown;
        KeyUp += (_, _) =>
        {
            if (CapturedKey == Key.None) KeyText.Text = FormatPreview(Keyboard.Modifiers, Key.None);
        };
        Loaded += (_, _) => Keyboard.Focus(this);
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (key == Key.Tab && (mods & ~ModifierKeys.Shift) == 0) return;
        if (key is Key.Space or Key.Enter && mods == ModifierKeys.None && Keyboard.FocusedElement is Button) return;
        e.Handled = true;
        if (e.IsRepeat) return;
        if (key == Key.Escape) { Finish(accepted: false); return; }
        if (key == Key.Enter && mods == ModifierKeys.None) { TryAccept(); return; }

        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            if (CapturedKey == Key.None) KeyText.Text = FormatPreview(mods, Key.None);
            return;
        }

        CapturedKey = key;
        CapturedModifiers = mods;
        KeyText.Text = FormatPreview(mods, key);
        UpdateValidation();
    }

    private static string FormatPreview(ModifierKeys m, Key k)
    {
        var parts = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (k != Key.None) parts.Add(k.ToString());
        return parts.Count == 0 ? "Press a key combination" : string.Join(" + ", parts);
    }

    private bool UpdateValidation()
    {
        var error = CapturedKey == Key.None ? "Press a key combination first."
            : ValidateShortcut?.Invoke(CapturedModifiers, CapturedKey);
        ConfirmButton.IsEnabled = error is null;
        StatusText.Text = error ?? "Ready. Press Enter or choose Use shortcut.";
        StatusText.SetResourceReference(ForegroundProperty, error is null ? "Text1Brush" : "DangerBrush");
        UIElementAutomationPeer.FromElement(StatusText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        return error is null;
    }

    private void TryAccept() { if (UpdateValidation()) Finish(accepted: true); }
    private void OnConfirm(object sender, RoutedEventArgs e) => TryAccept();
    private void OnCancel(object sender, RoutedEventArgs e) => Finish(accepted: false);

    private void Finish(bool accepted)
    {
        if (_finished) return;
        _finished = true;
        Accepted = accepted;
        try
        {
            DialogResult = accepted;
        }
        catch (InvalidOperationException)
        {
            Close();
        }
    }
}
