using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Encodings.Web;

namespace XiaomiRemote.Core.Config;

/// <summary>用户配置模型（config.json）。字段名使用 camelCase。</summary>
public sealed class AppConfig
{
    public int Version { get; set; } = 1;
    public DeviceConfig Device { get; set; } = new();
    public Dictionary<string, BindingConfig> Bindings { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public OptionsConfig Options { get; set; } = new();

    [JsonIgnore]
    public string? SourcePath { get; set; }

    public static AppConfig CreateDefault()
    {
        var cfg = new AppConfig();
        cfg.Bindings["voice"] = new BindingConfig
        {
            Tap = new List<string> { "LeftCtrl", "LeftWin", "Tab" },
            Hold = new List<string> { "RightAlt" },
            HoldThresholdMs = 400,
        };
        cfg.Bindings["up"] = new BindingConfig { Tap = new List<string> { "Up" } };
        cfg.Bindings["down"] = new BindingConfig { Tap = new List<string> { "Down" } };
        cfg.Bindings["left"] = new BindingConfig { Tap = new List<string> { "Left" } };
        cfg.Bindings["right"] = new BindingConfig { Tap = new List<string> { "Right" } };
        cfg.Bindings["ok"] = new BindingConfig { Tap = new List<string> { "Enter" } };
        cfg.Bindings["home"] = new BindingConfig { Tap = new List<string> { "LeftCtrl", "V" } };
        cfg.Bindings["back"] = new BindingConfig { Tap = new List<string> { "Backspace" } };
        cfg.Bindings["menu"] = new BindingConfig { Tap = new List<string> { "Space" } };
        cfg.Bindings["volume_up"] = new BindingConfig { Tap = new List<string> { "VolumeUp" } };
        cfg.Bindings["volume_down"] = new BindingConfig { Tap = new List<string> { "VolumeDown" } };
        cfg.Bindings["power"] = new BindingConfig { Tap = new List<string> { "Esc" } };
        return cfg;
    }
}

public sealed class DeviceConfig
{
    public string Name { get; set; } = "小米蓝牙语音遥控器";

    /// <summary>蓝牙地址（设备实例 DEV_ 后面的 12 位十六进制，不带分隔符）。</summary>
    public string BluetoothAddress { get; set; } = "A842A7A0B0A0";

    /// <summary>键盘子设备实例 ID 里必须包含的型号串，用于只改绑本型号遥控器。</summary>
    public string HardwareIdContains { get; set; } = "VID&012717_PID&32B8";

    /// <summary>键盘报告特征（Report 0x2A4D）的 ATT 属性句柄；本机实测为 0x002E。</summary>
    public string ReportAttribute { get; set; } = "0x002E";
}

public sealed class BindingConfig
{
    /// <summary>触发一次的点按组合键；空数组表示不执行任何动作。</summary>
    public List<string> Tap { get; set; } = new();

    /// <summary>可选：写有长按组合键时，按住达到 holdThresholdMs 后按下这些键，松手释放。</summary>
    public List<string>? Hold { get; set; }

    /// <summary>长按判定阈值（毫秒）。只有配置了 hold 时生效。</summary>
    public int HoldThresholdMs { get; set; } = 400;

    /// <summary>可选：快速连按两下时执行的组合键；null 或 [] 表示未启用双击。</summary>
    public List<string>? Double { get; set; }

    /// <summary>双击窗口（毫秒）：第一击松手后等待第二击的时长。只有配置了 double 时生效。</summary>
    public int DoubleThresholdMs { get; set; } = 350;
}

public sealed class OptionsConfig
{
    /// <summary>启动时把遥控器键盘子设备改绑为通用 HID 驱动以消除原生按键。</summary>
    public bool RebindOnStart { get; set; } = true;

    /// <summary>正常退出（Ctrl+C）时恢复原键盘驱动。</summary>
    public bool RestoreOnExit { get; set; } = true;

    /// <summary>模拟组合键时按下到松开的保持时间（毫秒）。</summary>
    public int TapHoldMs { get; set; } = 25;

    /// <summary>
    /// ETW 投递宽限（毫秒）：长按到期后再等这么久才真正按下 hold 键，
    /// 用来覆盖 BthPort ETW 约 100ms 的刷写/投递延迟，使“阈值前松手”仍按事件时间判为点按。
    /// </summary>
    public int EtwDeliveryGraceMs { get; set; } = 150;

    /// <summary>info 或 debug。</summary>
    public string LogLevel { get; set; } = "info";
}

public static class ConfigLoader
{
    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static string Serialize(AppConfig config) => JsonSerializer.Serialize(config, JsonOptions);

    public static AppConfig Deserialize(string json)
    {
        var cfg = JsonSerializer.Deserialize<AppConfig>(json, JsonOptions)
                  ?? throw new InvalidDataException("配置文件内容为空或不是有效 JSON 对象。");
        cfg.Bindings = new Dictionary<string, BindingConfig>(cfg.Bindings ?? new(), StringComparer.OrdinalIgnoreCase);
        cfg.Device ??= new DeviceConfig();
        cfg.Options ??= new OptionsConfig();
        return cfg;
    }

    public static AppConfig Load(string path)
    {
        var full = Path.GetFullPath(path);
        if (!File.Exists(full))
            throw new FileNotFoundException($"找不到配置文件: {full}", full);
        var cfg = Deserialize(File.ReadAllText(full));
        cfg.SourcePath = full;
        return cfg;
    }

    /// <summary>按顺序搜索：显式路径 → 当前目录 config.json → 当前目录 config/config.json → 程序目录 config.json → %APPDATA%\XiaomiRemote\config.json。</summary>
    public static string? FindConfigPath(string? explicitPath = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
            return Path.GetFullPath(explicitPath);

        var candidates = new List<string>
        {
            Path.Combine(Environment.CurrentDirectory, "config.json"),
            Path.Combine(Environment.CurrentDirectory, "config", "config.json"),
            Path.Combine(AppContext.BaseDirectory, "config.json"),
            Path.Combine(AppContext.BaseDirectory, "config", "config.json"),
        };
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (!string.IsNullOrEmpty(appData))
            candidates.Add(Path.Combine(appData, "XiaomiRemote", "config.json"));

        return candidates.FirstOrDefault(File.Exists);
    }

    public static AppConfig LoadOrDefault(string? explicitPath = null)
    {
        var path = FindConfigPath(explicitPath);
        if (path is null)
        {
            var cfg = AppConfig.CreateDefault();
            cfg.SourcePath = null;
            return cfg;
        }
        return Load(path);
    }

    public static void Save(string path, AppConfig config)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, Serialize(config) + Environment.NewLine);
    }
}
