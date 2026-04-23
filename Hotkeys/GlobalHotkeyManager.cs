using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace YeneSound.Hotkeys;

/// <summary>
/// Global hotkeys via <c>RegisterHotKey</c> with <c>hWnd = NULL</c>, which delivers
/// <c>WM_HOTKEY</c> to the calling thread's message queue. We then intercept that
/// message through <see cref="ComponentDispatcher.ThreadFilterMessage"/>; no hidden
/// Window or HwndSource is required, which avoids the flakiness of <c>HWND_MESSAGE</c>
/// windows occasionally not receiving hotkey messages on Windows 11.
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private readonly Dictionary<int, HotkeyBinding> _registered = new();
    private readonly Dispatcher _dispatcher;
    private int _nextId = 1;
    private bool _hooked;
    private bool _disposed;

    public event EventHandler<HotkeyBinding>? HotkeyPressed;
    public event EventHandler<string>? RegistrationFailed;

    public GlobalHotkeyManager()
    {
        _dispatcher = Dispatcher.CurrentDispatcher;
        ComponentDispatcher.ThreadFilterMessage += OnThreadFilterMessage;
        _hooked = true;
    }

    public bool TryRegister(HotkeyBinding binding, out string? error)
    {
        if (!_dispatcher.CheckAccess())
        {
            string? dispatcherError = null;
            var result = _dispatcher.Invoke(() => TryRegister(binding, out dispatcherError));
            error = dispatcherError;
            return result;
        }

        error = null;
        if (_disposed)
        {
            error = "Hotkey manager has been disposed";
            return false;
        }

        if (!binding.IsValid(out error)) return false;

        uint vk;
        try { vk = (uint)KeyInterop.VirtualKeyFromKey(binding.Key); }
        catch (Exception ex) { error = ex.Message; return false; }
        if (vk == 0) { error = "Invalid key"; return false; }

        var id = _nextId++;
        var mods = (uint)(binding.Modifiers | HotkeyModifiers.NoRepeat);
        // hWnd = IntPtr.Zero posts WM_HOTKEY to this thread's message queue.
        if (!RegisterHotKey(IntPtr.Zero, id, mods, vk))
        {
            error = $"{binding.DisplayText}: RegisterHotKey failed (Win32 {Marshal.GetLastWin32Error()})";
            RegistrationFailed?.Invoke(this, error);
            return false;
        }
        _registered[id] = binding;
        return true;
    }

    public void UnregisterAll()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.Invoke(UnregisterAll);
            return;
        }

        foreach (var id in _registered.Keys.ToList())
            UnregisterHotKey(IntPtr.Zero, id);
        _registered.Clear();
    }

    private void OnThreadFilterMessage(ref MSG msg, ref bool handled)
    {
        if (msg.message != WM_HOTKEY) return;
        if (!_registered.TryGetValue((int)msg.wParam, out var binding)) return;
        handled = true;
        HotkeyPressed?.Invoke(this, binding);
    }

    public void Dispose()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.Invoke(Dispose);
            return;
        }

        if (_disposed) return;
        _disposed = true;
        UnregisterAll();
        if (_hooked)
        {
            ComponentDispatcher.ThreadFilterMessage -= OnThreadFilterMessage;
            _hooked = false;
        }
    }
}
