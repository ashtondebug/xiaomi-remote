using System.Runtime.InteropServices;

namespace XiaomiRemote.Core.Input;

public interface IInputInjector
{
    bool KeyDown(KeySpec key);
    bool KeyUp(KeySpec key);
}

/// <summary>用 SendInput 模拟键盘输入（不带 KEYEVENTF_KEYUP 以外的任何标记；是否被输入法接受由实测决定）。</summary>
public sealed class SendInputInjector : IInputInjector
{
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
        [FieldOffset(0)] public HARDWAREINPUT hi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HARDWAREINPUT
    {
        public uint uMsg;
        public ushort wParamL;
        public ushort wParamH;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyW(uint uCode, uint uMapType);

    public bool KeyDown(KeySpec key) => SendKey(key, down: true);

    public bool KeyUp(KeySpec key) => SendKey(key, down: false);

    private static bool SendKey(KeySpec key, bool down)
    {
        var flags = 0u;
        if (down == false) flags |= KEYEVENTF_KEYUP;
        if (key.Extended) flags |= KEYEVENTF_EXTENDEDKEY;

        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            U = new InputUnion
            {
                ki = new KEYBDINPUT
                {
                    wVk = key.VirtualKey,
                    wScan = (ushort)(MapVirtualKeyW(key.VirtualKey, 0) & 0xFF),
                    dwFlags = flags,
                    time = 0,
                    dwExtraInfo = IntPtr.Zero,
                },
            },
        };
        var inputs = new[] { input };
        var sent = SendInput(1, inputs, Marshal.SizeOf<INPUT>());
        return sent == 1;
    }
}

/// <summary>--dry-run 用：只记录动作，不真正注入。</summary>
public sealed class DryRunInjector : IInputInjector
{
    public bool KeyDown(KeySpec key) => true;
    public bool KeyUp(KeySpec key) => true;
}
