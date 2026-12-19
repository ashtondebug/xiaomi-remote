using Microsoft.Win32;

namespace XiaomiRemote.Core.Input;

/// <summary>
/// 读取当前用户的键盘重复设置（HKCU\Control Panel\Keyboard），
/// 让注入按键的连发节奏与真实长按物理键盘一致。
/// 注：Windows 不会对 SendInput 注入的按键做自动重复（连发是键盘硬件/驱动层行为），
/// 因此由 MappingEngine 按这里的节奏自行重发按下事件。
/// </summary>
public static class KeyboardRepeat
{
    /// <summary>首次连发前的延迟（毫秒）。KeyboardDelay 0..3 → 250/500/750/1000ms，默认 500。</summary>
    public static int ReadDelayMs()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
            var text = key?.GetValue("KeyboardDelay") is { } raw ? Convert.ToString(raw) : null;
            var delay = int.TryParse(text, out var d) ? Math.Clamp(d, 0, 3) : 1;
            return (delay + 1) * 250;
        }
        catch
        {
            return 500;
        }
    }

    /// <summary>连发间隔（毫秒）。KeyboardSpeed 0..31 → 约 500ms..35ms（31 为最快档），默认 35。</summary>
    public static int ReadIntervalMs()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Control Panel\Keyboard");
            var text = key?.GetValue("KeyboardSpeed") is { } raw ? Convert.ToString(raw) : null;
            var speed = int.TryParse(text, out var s) ? Math.Clamp(s, 0, 31) : 31;
            return Math.Clamp(500 - speed * 15, 15, 500);
        }
        catch
        {
            return 35;
        }
    }
}
