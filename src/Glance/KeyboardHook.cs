using System.Runtime.InteropServices;

namespace Glance;

/// <summary>
/// Low-level keyboard hook (installed on the UI thread, which has the message loop it needs).
/// On a plain Space key-down it asks <see cref="ShouldSwallow"/>; if that says yes the key
/// (and its key-up) is eaten and <see cref="Triggered"/> is posted to the UI thread.
/// The decision callback must be fast and must not make shell/COM calls.
/// </summary>
internal sealed class KeyboardHook : IDisposable
{
    readonly Native.HookProc _proc;   // keep delegate alive
    IntPtr _hook;
    bool _down, _swallowUp;

    public Func<bool>? ShouldSwallow { get; set; }
    public Action? Triggered { get; set; }
    /// <summary>Control whose UI thread receives <see cref="Triggered"/> (via BeginInvoke, after the hook returns).</summary>
    public Control? Marshal { get; set; }

    public KeyboardHook()
    {
        _proc = Callback;
        _hook = Native.SetWindowsHookExW(Native.WH_KEYBOARD_LL, _proc, IntPtr.Zero, 0);
        if (_hook == IntPtr.Zero) throw new System.ComponentModel.Win32Exception(System.Runtime.InteropServices.Marshal.GetLastWin32Error(), "SetWindowsHookEx failed");
    }

    IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            int vk = System.Runtime.InteropServices.Marshal.ReadInt32(lParam);
            if (vk == Native.VK_SPACE)
            {
                int msg = (int)wParam;
                if (msg == Native.WM_KEYDOWN || msg == Native.WM_SYSKEYDOWN)
                {
                    if (_down)   // auto-repeat
                        return _swallowUp ? (IntPtr)1 : Native.CallNextHookEx(_hook, nCode, wParam, lParam);
                    _down = true;
                    if (!Native.ModifierDown() && (ShouldSwallow?.Invoke() ?? false))
                    {
                        _swallowUp = true;
                        var t = Triggered;
                        if (t != null && Marshal is { IsHandleCreated: true } m) m.BeginInvoke(t);
                        return (IntPtr)1;
                    }
                }
                else if (msg == Native.WM_KEYUP || msg == Native.WM_SYSKEYUP)
                {
                    _down = false;
                    if (_swallowUp) { _swallowUp = false; return (IntPtr)1; }
                }
            }
        }
        return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public void Dispose()
    {
        if (_hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
    }
}
