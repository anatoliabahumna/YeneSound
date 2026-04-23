using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AudioSwitcher.AudioApi;
using YeneSound.Audio;

namespace YeneSound;

public partial class OverlayWindow : Window
{
    private const uint MONITOR_DEFAULTTONEAREST = 0x00000002;
    private readonly DispatcherTimer _hideTimer;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    public OverlayWindow()
    {
        InitializeComponent();
        _hideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
        _hideTimer.Tick += (_, _) =>
        {
            _hideTimer.Stop();
            FadeOut();
        };
    }

    public void ShowFor(AudioDeviceInfo d)
    {
        RoleText.Text = d.Type == DeviceType.Playback ? "OUTPUT" : "INPUT";
        NameText.Text = d.PrimaryDisplayName;
        IconGlyph.Text = d.Type == DeviceType.Playback ? "\uE7F6" : "\uE720";

        if (!IsVisible) Show();
        PositionBottomRight();

        _hideTimer.Stop();
        Shell.BeginAnimation(OpacityProperty, null);
        var fadeIn = new DoubleAnimation(1.0, new Duration(TimeSpan.FromMilliseconds(120)));
        Shell.BeginAnimation(OpacityProperty, fadeIn);
        _hideTimer.Start();
    }

    private void FadeOut()
    {
        var fade = new DoubleAnimation(0.0, new Duration(TimeSpan.FromMilliseconds(260)));
        fade.Completed += (_, _) => Hide();
        Shell.BeginAnimation(OpacityProperty, fade);
    }

    private void PositionBottomRight()
    {
        var area = GetCurrentMonitorWorkArea();
        UpdateLayout();
        Left = area.Right - ActualWidth - 28;
        Top = area.Bottom - ActualHeight - 28;
    }

    private Rect GetCurrentMonitorWorkArea()
    {
        if (!GetCursorPos(out var point)) return SystemParameters.WorkArea;

        var monitor = MonitorFromPoint(point, MONITOR_DEFAULTTONEAREST);
        if (monitor == IntPtr.Zero) return SystemParameters.WorkArea;

        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(monitor, ref info)) return SystemParameters.WorkArea;

        var source = PresentationSource.FromVisual(this);
        var transform = source?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var topLeft = transform.Transform(new Point(info.rcWork.Left, info.rcWork.Top));
        var bottomRight = transform.Transform(new Point(info.rcWork.Right, info.rcWork.Bottom));
        return new Rect(topLeft, bottomRight);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }
}
