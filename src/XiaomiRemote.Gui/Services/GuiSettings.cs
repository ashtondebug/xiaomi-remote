using System.IO;
using System.Text.Json;

namespace XiaomiRemote.Gui.Services;

/// <summary>
/// GUI 用户偏好（%APPDATA%\XiaomiRemote\gui.json），与遥控器配置分离：
/// 目前保存“关闭窗口时的选择”（exit | tray）。
/// </summary>
public static class GuiSettings
{
    private sealed class Settings
    {
        public string? CloseAction { get; set; }
    }

    public static string FilePath
    {
        get
        {
            var dir = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(dir, "XiaomiRemote", "gui.json");
        }
    }

    /// <summary>返回记住的关闭行为（"exit"/"tray"），未记住或文件损坏返回 null（弹窗询问）。</summary>
    public static string? LoadCloseAction()
    {
        try
        {
            if (!File.Exists(FilePath)) return null;
            var settings = JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath));
            return settings?.CloseAction is "exit" or "tray" ? settings.CloseAction : null;
        }
        catch
        {
            return null;
        }
    }

    public static void SaveCloseAction(string action)
    {
        try
        {
            var dir = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var json = JsonSerializer.Serialize(
                new Settings { CloseAction = action },
                new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(FilePath, json);
        }
        catch
        {
            // 偏好写失败不影响功能（下次仍会弹窗询问）
        }
    }

    public static void ClearCloseAction()
    {
        try
        {
            if (File.Exists(FilePath)) File.Delete(FilePath);
        }
        catch
        {
            // 忽略
        }
    }
}
