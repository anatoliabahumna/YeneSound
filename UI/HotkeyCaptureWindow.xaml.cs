using System.Windows;
using System.Windows.Input;

namespace YeneSound.UI;

public partial class HotkeyCaptureWindow : Window
{
    public Key CapturedKey { get; private set; } = Key.None;
    public ModifierKeys CapturedModifiers { get; private set; } = ModifierKeys.None;

    public HotkeyCaptureWindow()
    {
        InitializeComponent();
        KeyDown += OnKeyDown;
        Deactivated += (_, _) => { if (!IsLoaded) return; DialogResult = false; };
    }

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape) { DialogResult = false; return; }

        var mods = Keyboard.Modifiers;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            KeyText.Text = FormatPreview(mods, Key.None);
            e.Handled = true;
            return;
        }

        if (key == Key.Enter && CapturedKey != Key.None) { DialogResult = true; return; }

        CapturedKey = key;
        CapturedModifiers = mods;
        KeyText.Text = FormatPreview(mods, key);
        e.Handled = true;
    }

    private static string FormatPreview(ModifierKeys m, Key k)
    {
        var parts = new List<string>();
        if (m.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (m.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (m.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (m.HasFlag(ModifierKeys.Windows)) parts.Add("Win");
        if (k != Key.None) parts.Add(k.ToString());
        return parts.Count == 0 ? "..." : string.Join(" + ", parts);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (CapturedKey != Key.None) DialogResult = true;
    }
}
