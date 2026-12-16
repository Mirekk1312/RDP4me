using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>Low-level hook klávesnice – kým je okno technika aktívne, všetky klávesy idú na vzdialené PC.</summary>
    sealed class KeyboardHook : IDisposable
    {
        const int WH_KEYBOARD_LL = 13;
        const int WM_KEYUP = 0x0101, WM_SYSKEYUP = 0x0105;
        const uint LLKHF_EXTENDED = 0x01, LLKHF_INJECTED = 0x10;

        readonly Native.LowLevelKeyboardProc _proc;
        readonly Func<bool> _active;
        readonly Action<int, int, bool, bool> _onKey;
        IntPtr _hook;

        public KeyboardHook(Func<bool> active, Action<int, int, bool, bool> onKey)
        {
            _active = active;
            _onKey = onKey;
            _proc = Callback;
            _hook = Native.SetWindowsHookEx(WH_KEYBOARD_LL, _proc, Native.GetModuleHandle(null), 0);
        }

        IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
        {
            if (nCode >= 0)
            {
                try
                {
                    if (_active())
                    {
                        var k = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
                        if ((k.flags & LLKHF_INJECTED) == 0)
                        {
                            int msg = wParam.ToInt32();
                            bool up = msg == WM_KEYUP || msg == WM_SYSKEYUP;
                            _onKey((int)k.vkCode, (int)k.scanCode, (k.flags & LLKHF_EXTENDED) != 0, up);
                            return new IntPtr(1); // lokálne klávesu "zjeme"
                        }
                    }
                }
                catch { }
            }
            return Native.CallNextHookEx(_hook, nCode, wParam, lParam);
        }

        public void Dispose()
        {
            if (_hook == IntPtr.Zero) return;
            Native.UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }
}
