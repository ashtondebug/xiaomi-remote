namespace XiaomiRemote.Core.Input;

/// <summary>模拟按键的虚拟键定义。</summary>
public readonly record struct KeySpec(string Name, ushort VirtualKey, bool Extended)
{
    public override string ToString() => Name;
}

public static class KeyCatalog
{
    private static readonly Dictionary<string, KeySpec> Map = Build();
    private static readonly Dictionary<ushort, KeySpec> ByVirtualKey = BuildReverse();

    private static Dictionary<ushort, KeySpec> BuildReverse()
    {
        var d = new Dictionary<ushort, KeySpec>();
        foreach (var spec in Map.Values)
        {
            if (!d.ContainsKey(spec.VirtualKey)) d[spec.VirtualKey] = spec;
        }
        return d;
    }

    private static Dictionary<string, KeySpec> Build()
    {
        var d = new Dictionary<string, KeySpec>(StringComparer.OrdinalIgnoreCase);

        void Add(string name, ushort vk, bool extended = false, params string[] aliases)
        {
            var spec = new KeySpec(name, vk, extended);
            d[Normalize(name)] = spec;
            foreach (var alias in aliases) d[Normalize(alias)] = spec;
        }

        // 修饰键：默认使用左键；需要区分时用 RightCtrl/RightAlt/RightShift/RightWin。
        Add("LeftCtrl", 0xA2, false, "Ctrl", "Control", "LCtrl", "LControl");
        Add("RightCtrl", 0xA3, true, "RCtrl", "RControl");
        Add("LeftShift", 0xA0, false, "Shift", "LShift");
        Add("RightShift", 0xA1, false, "RShift");
        Add("LeftAlt", 0xA4, false, "Alt", "LAlt", "MenuAlt");
        Add("RightAlt", 0xA5, true, "RAlt", "AltGr");
        Add("LeftWin", 0x5B, true, "Win", "LWin", "LeftWindows", "Windows");
        Add("RightWin", 0x5C, true, "RWin", "RightWindows");

        // 控制键
        Add("Backspace", 0x08, false, "Back", "Bksp");
        Add("Tab", 0x09);
        Add("Enter", 0x0D, false, "Return");
        Add("Esc", 0x1B, false, "Escape");
        Add("Space", 0x20, false, "Spacebar");
        Add("PageUp", 0x21, true, "PgUp");
        Add("PageDown", 0x22, true, "PgDn");
        Add("End", 0x23, true);
        Add("Home", 0x24, true);
        Add("Left", 0x25, true, "ArrowLeft");
        Add("Up", 0x26, true, "ArrowUp");
        Add("Right", 0x27, true, "ArrowRight");
        Add("Down", 0x28, true, "ArrowDown");
        Add("Insert", 0x2D, true, "Ins");
        Add("Delete", 0x2E, true, "Del");
        Add("PrintScreen", 0x2C, true, "PrtSc");
        Add("Pause", 0x13);
        Add("CapsLock", 0x14);
        Add("NumLock", 0x90, true);
        Add("ScrollLock", 0x91);
        Add("Apps", 0x5D, true, "ContextMenu", "MenuKey");

        // 数字键（主键盘）
        for (var i = 0; i <= 9; i++) Add(i.ToString(), (ushort)(0x30 + i));

        // 字母键
        for (var c = 'A'; c <= 'Z'; c++) Add(c.ToString(), (ushort)c);

        // 功能键
        for (var i = 1; i <= 24; i++) Add($"F{i}", (ushort)(0x70 + i - 1));

        // 小键盘
        for (var i = 0; i <= 9; i++) Add($"NumPad{i}", (ushort)(0x60 + i), false, $"Numpad{i}");
        Add("Multiply", 0x6A, false, "NumMultiply");
        Add("Add", 0x6B, false, "NumAdd");
        Add("Separator", 0x6C);
        Add("Subtract", 0x6D, false, "NumSubtract");
        Add("Decimal", 0x6E, false, "NumDecimal");
        Add("Divide", 0x6F, true, "NumDivide");

        // 媒体 / 音量键（SendInput 的虚拟键）
        Add("VolumeMute", 0xAD, true, "Mute");
        Add("VolumeDown", 0xAE, true, "VolDown");
        Add("VolumeUp", 0xAF, true, "VolUp");
        Add("MediaNextTrack", 0xB0, true, "NextTrack");
        Add("MediaPrevTrack", 0xB1, true, "PrevTrack");
        Add("MediaStop", 0xB2, true);
        Add("MediaPlayPause", 0xB3, true, "PlayPause");

        return d;
    }

    private static string Normalize(string name) =>
        new string(name.Trim().Where(c => !char.IsWhiteSpace(c) && c != '_' && c != '-').Select(char.ToLowerInvariant).ToArray());

    public static bool TryResolve(string name, out KeySpec spec)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            spec = default;
            return false;
        }
        return Map.TryGetValue(Normalize(name), out spec);
    }

    /// <summary>按虚拟键码反查规范键名（GUI 快捷键录制用：WPF Key → VK → 配置键名）。</summary>
    public static bool TryResolveVirtualKey(ushort virtualKey, out KeySpec spec) =>
        ByVirtualKey.TryGetValue(virtualKey, out spec);

    public static string SupportedNamesSummary() =>
        "A-Z, 0-9, F1-F24, Left/Right/Up/Down, Enter, Esc, Tab, Space, Backspace, Delete, Insert, Home, End, PageUp, PageDown, " +
        "Ctrl/LeftCtrl/RightCtrl, Shift/LeftShift/RightShift, Alt/LeftAlt/RightAlt, Win/LeftWin/RightWin, Apps, " +
        "VolumeUp, VolumeDown, VolumeMute, MediaNextTrack, MediaPrevTrack, MediaPlayPause, MediaStop, CapsLock, NumPad0-9 等";
}
