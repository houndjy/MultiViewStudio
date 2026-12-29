using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace MultiViewStudio.Services;

public sealed class GlobalHotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int HOTKEY_BASE_ID = 9100;

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    private HwndSource? _source;
    private IntPtr _hwnd;
    private bool _registered;

    public int RegisteredCount { get; private set; }
    public bool HasConflict => _registered && RegisteredCount < 10;

    public event Action<int>? SlotAudioTriggered; // 0..8
    public event Action? MuteAllTriggered;

    public void Attach(Window window, bool enable)
    {
        var helper = new WindowInteropHelper(window);
        _hwnd = helper.Handle;
        if (_hwnd == IntPtr.Zero) return;

        _source = HwndSource.FromHwnd(_hwnd);
        _source?.AddHook(WndProc);

        if (enable) RegisterAll();
    }

    public void SetEnabled(bool enable)
    {
        if (enable && !_registered) RegisterAll();
        else if (!enable && _registered) UnregisterAll();
    }

    private void RegisterAll()
    {
        if (_hwnd == IntPtr.Zero || _registered) return;
        int ok = 0;
        // Alt + 1..9
        for (int i = 0; i < 9; i++)
        {
            if (RegisterHotKey(_hwnd, HOTKEY_BASE_ID + i, MOD_ALT | MOD_NOREPEAT, (uint)(0x31 + i)))
                ok++;
        }
        // Alt + 0 -> Mute All
        if (RegisterHotKey(_hwnd, HOTKEY_BASE_ID + 9, MOD_ALT | MOD_NOREPEAT, 0x30))
            ok++;
        RegisteredCount = ok;
        _registered = true;
    }

    private void UnregisterAll()
    {
        if (_hwnd == IntPtr.Zero || !_registered) return;
        for (int i = 0; i < 10; i++)
        {
            UnregisterHotKey(_hwnd, HOTKEY_BASE_ID + i);
        }
        RegisteredCount = 0;
        _registered = false;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (id >= HOTKEY_BASE_ID && id < HOTKEY_BASE_ID + 9)
            {
                SlotAudioTriggered?.Invoke(id - HOTKEY_BASE_ID);
                handled = true;
            }
            else if (id == HOTKEY_BASE_ID + 9)
            {
                MuteAllTriggered?.Invoke();
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source?.RemoveHook(WndProc);
    }
}
