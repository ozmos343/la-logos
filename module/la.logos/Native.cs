// ported from shell/Logos.Shell/Native.cs when la.logos became a
// casu-deck module; the standalone shell stays in tree as
// reference and is retired, so fixes land here now.
#nullable disable
using System;
using System.Runtime.InteropServices;
using System.Text;

namespace CasuDeck.LaLogos;

// win32 surface the module needs: sendinput (insertion +
// the deliberate double-tap caps flip), foreground app.
// no keyboard hook here: la.keys owns it (hold binds,
// contract v16). capture lives in MicCapture (winmm).
internal static class Native
{
    public const ushort VK_CAPITAL = 0x14;
    public const ushort VK_CONTROL = 0x11;
    public const ushort VK_V = 0x56;
    public const ushort VK_RETURN = 0x0D;
    public const ushort VK_BACK = 0x08;

    // marks our own injected caps toggle. la.keys ignores
    // injected events, so the flip reaches windows and
    // never re-triggers the hold bind.
    public static readonly IntPtr CapsToggleMagic = new IntPtr(0x10C05);

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public INPUTUNION u;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUTUNION
    {
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    public const uint INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_KEYUP = 0x0002;
    public const uint KEYEVENTF_UNICODE = 0x0004;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    public static bool SendKey(ushort vk, bool up, IntPtr extraInfo)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = vk,
                    dwFlags = up ? KEYEVENTF_KEYUP : 0,
                    dwExtraInfo = extraInfo,
                },
            },
        };
        return SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) == 1;
    }

    public static bool SendUnicodeChar(char c, bool up)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUTUNION
            {
                ki = new KEYBDINPUT
                {
                    wScan = c,
                    dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0),
                },
            },
        };
        return SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>()) == 1;
    }

    public static bool ToggleCaps()
    {
        // down+up injected: la.keys ignores injected
        // events, windows flips caps state, nothing else
        // sees a gesture.
        return SendKey(VK_CAPITAL, up: false, CapsToggleMagic)
            && SendKey(VK_CAPITAL, up: true, CapsToggleMagic);
    }

    // enter-ended take: synthesized enter after insertion
    // lands (end + send). injected, so la.keys ignores it
    // and it never re-triggers conditional enter.
    public static bool SendEnter()
    {
        return SendKey(VK_RETURN, up: false, CapsToggleMagic)
            && SendKey(VK_RETURN, up: true, CapsToggleMagic);
    }

    // streaming final replace: delete the streamed
    // insertion span before inserting parakeet's text.
    // injected, la.keys ignores.
    public static bool SendBackspaces(int count)
    {
        for (var i = 0; i < count; i++)
            if (!SendKey(VK_BACK, up: false, CapsToggleMagic)
                || !SendKey(VK_BACK, up: true, CapsToggleMagic))
                return false;
        return true;
    }

    [DllImport("user32.dll")]
    public static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    public static extern int GetWindowText(IntPtr hWnd, StringBuilder text, int count);

    [DllImport("user32.dll")]
    public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public static string ForegroundApp()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return "";
            GetWindowThreadProcessId(hwnd, out var pid);
            using var proc = System.Diagnostics.Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return "";
        }
    }
}
