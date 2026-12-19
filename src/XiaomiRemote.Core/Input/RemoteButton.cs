namespace XiaomiRemote.Core.Input;

/// <summary>遥控器 12 个按键（以本机 ETW 实测 HID usage 为准）。</summary>
public enum RemoteButton
{
    Power,
    Voice,
    Up,
    Down,
    Left,
    Right,
    Ok,
    Home,
    Back,
    Menu,
    VolumeUp,
    VolumeDown,
}

public static class ButtonCatalog
{
    public const ushort UsagePower = 0x66;
    public const ushort UsageVoice = 0x3E;
    public const ushort UsageUp = 0x52;
    public const ushort UsageDown = 0x51;
    public const ushort UsageLeft = 0x50;
    public const ushort UsageRight = 0x4F;
    public const ushort UsageOk = 0x28;
    public const ushort UsageHome = 0x4A;
    public const ushort UsageBack = 0xF1;
    public const ushort UsageMenu = 0x65;
    public const ushort UsageVolumeUp = 0x80;
    public const ushort UsageVolumeDown = 0x81;

    private static readonly Dictionary<ushort, RemoteButton> ByUsage = new()
    {
        [UsagePower] = RemoteButton.Power,
        [UsageVoice] = RemoteButton.Voice,
        [UsageUp] = RemoteButton.Up,
        [UsageDown] = RemoteButton.Down,
        [UsageLeft] = RemoteButton.Left,
        [UsageRight] = RemoteButton.Right,
        [UsageOk] = RemoteButton.Ok,
        [UsageHome] = RemoteButton.Home,
        [UsageBack] = RemoteButton.Back,
        [UsageMenu] = RemoteButton.Menu,
        [UsageVolumeUp] = RemoteButton.VolumeUp,
        [UsageVolumeDown] = RemoteButton.VolumeDown,
    };

    private static readonly Dictionary<string, RemoteButton> ByName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["power"] = RemoteButton.Power,
        ["voice"] = RemoteButton.Voice,
        ["up"] = RemoteButton.Up,
        ["down"] = RemoteButton.Down,
        ["left"] = RemoteButton.Left,
        ["right"] = RemoteButton.Right,
        ["ok"] = RemoteButton.Ok,
        ["enter"] = RemoteButton.Ok,
        ["home"] = RemoteButton.Home,
        ["back"] = RemoteButton.Back,
        ["menu"] = RemoteButton.Menu,
        ["volume_up"] = RemoteButton.VolumeUp,
        ["volumeup"] = RemoteButton.VolumeUp,
        ["volume+"] = RemoteButton.VolumeUp,
        ["vol_up"] = RemoteButton.VolumeUp,
        ["volume_down"] = RemoteButton.VolumeDown,
        ["volumedown"] = RemoteButton.VolumeDown,
        ["volume-"] = RemoteButton.VolumeDown,
        ["vol_down"] = RemoteButton.VolumeDown,
    };

    /// <summary>界面/摘要展示用顺序：语音、方向、确定、主页、返回、菜单、音量、电源。</summary>
    public static readonly IReadOnlyList<RemoteButton> DisplayOrder = new[]
    {
        RemoteButton.Voice,
        RemoteButton.Up,
        RemoteButton.Down,
        RemoteButton.Left,
        RemoteButton.Right,
        RemoteButton.Ok,
        RemoteButton.Home,
        RemoteButton.Back,
        RemoteButton.Menu,
        RemoteButton.VolumeUp,
        RemoteButton.VolumeDown,
        RemoteButton.Power,
    };

    public static IReadOnlyDictionary<ushort, RemoteButton> AllByUsage => ByUsage;

    public static bool TryFromUsage(ushort usage, out RemoteButton button) => ByUsage.TryGetValue(usage, out button);

    public static bool TryFromName(string name, out RemoteButton button) => ByName.TryGetValue(name.Trim(), out button);

    public static ushort UsageOf(RemoteButton button) => button switch
    {
        RemoteButton.Power => UsagePower,
        RemoteButton.Voice => UsageVoice,
        RemoteButton.Up => UsageUp,
        RemoteButton.Down => UsageDown,
        RemoteButton.Left => UsageLeft,
        RemoteButton.Right => UsageRight,
        RemoteButton.Ok => UsageOk,
        RemoteButton.Home => UsageHome,
        RemoteButton.Back => UsageBack,
        RemoteButton.Menu => UsageMenu,
        RemoteButton.VolumeUp => UsageVolumeUp,
        RemoteButton.VolumeDown => UsageVolumeDown,
        _ => throw new ArgumentOutOfRangeException(nameof(button)),
    };

    /// <summary>配置里使用的规范名字（snake_case）。</summary>
    public static string CanonicalName(RemoteButton button) => button switch
    {
        RemoteButton.Power => "power",
        RemoteButton.Voice => "voice",
        RemoteButton.Up => "up",
        RemoteButton.Down => "down",
        RemoteButton.Left => "left",
        RemoteButton.Right => "right",
        RemoteButton.Ok => "ok",
        RemoteButton.Home => "home",
        RemoteButton.Back => "back",
        RemoteButton.Menu => "menu",
        RemoteButton.VolumeUp => "volume_up",
        RemoteButton.VolumeDown => "volume_down",
        _ => button.ToString().ToLowerInvariant(),
    };

    public static string DisplayName(RemoteButton button) => button switch
    {
        RemoteButton.Power => "电源",
        RemoteButton.Voice => "语音",
        RemoteButton.Up => "方向上",
        RemoteButton.Down => "方向下",
        RemoteButton.Left => "方向左",
        RemoteButton.Right => "方向右",
        RemoteButton.Ok => "确定",
        RemoteButton.Home => "主页",
        RemoteButton.Back => "返回",
        RemoteButton.Menu => "菜单",
        RemoteButton.VolumeUp => "音量加",
        RemoteButton.VolumeDown => "音量减",
        _ => button.ToString(),
    };
}
