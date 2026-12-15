using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace RDP4me
{
    /// <summary>Vkladá vstup myši a klávesnice na spravovanom PC (SendInput).</summary>
    static class Injector
    {
        const uint MOVE = 0x0001, LEFTDOWN = 0x0002, LEFTUP = 0x0004, RIGHTDOWN = 0x0008, RIGHTUP = 0x0010,
                   MIDDLEDOWN = 0x0020, MIDDLEUP = 0x0040, XDOWN = 0x0080, XUP = 0x0100,
                   WHEEL = 0x0800, HWHEEL = 0x1000, VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000;
        const uint KEY_EXTENDED = 0x0001, KEY_UP = 0x0002;

        static readonly int InputSize = Marshal.SizeOf(typeof(Native.INPUT));

        /// <summary>x, y sú pixely relatívne k ľavému hornému rohu virtuálnej plochy.</summary>
        public static void MoveTo(int x, int y) => Mouse(x, y, 0, 0);

        public static void Button(int button, bool down, int x, int y)
        {
            uint flags, data = 0;
            switch (button)
            {
                case 1: flags = down ? LEFTDOWN : LEFTUP; break;
                case 2: flags = down ? RIGHTDOWN : RIGHTUP; break;
                case 3: flags = down ? MIDDLEDOWN : MIDDLEUP; break;
                case 4: flags = down ? XDOWN : XUP; data = 1; break;
                case 5: flags = down ? XDOWN : XUP; data = 2; break;
                default: return;
            }
            Mouse(x, y, flags, data);
        }

        public static void Wheel(int delta, bool horizontal)
        {
            var inp = new Native.INPUT { type = 0 };
            inp.U.mi = new Native.MOUSEINPUT { mouseData = unchecked((uint)delta), dwFlags = horizontal ? HWHEEL : WHEEL };
            Native.SendInput(1, new[] { inp }, InputSize);
        }

        public static void Key(int vk, int scan, bool extended, bool up)
        {
            if (vk <= 0 || vk > 254) return;
            var inp = new Native.INPUT { type = 1 };
            inp.U.ki = new Native.KEYBDINPUT
            {
                wVk = (ushort)vk,
                wScan = (ushort)scan,
                dwFlags = (extended ? KEY_EXTENDED : 0) | (up ? KEY_UP : 0)
            };
            Native.SendInput(1, new[] { inp }, InputSize);
        }

        static void Mouse(int x, int y, uint flags, uint data)
        {
            var vs = SystemInformation.VirtualScreen;
            x = Math.Max(0, Math.Min(vs.Width - 1, x));
            y = Math.Max(0, Math.Min(vs.Height - 1, y));
            var inp = new Native.INPUT { type = 0 };
            inp.U.mi = new Native.MOUSEINPUT
            {
                dx = (int)Math.Round(x * 65535.0 / Math.Max(1, vs.Width - 1)),
                dy = (int)Math.Round(y * 65535.0 / Math.Max(1, vs.Height - 1)),
                mouseData = data,
                dwFlags = flags | MOVE | ABSOLUTE | VIRTUALDESK
            };
            Native.SendInput(1, new[] { inp }, InputSize);
        }
    }
}
