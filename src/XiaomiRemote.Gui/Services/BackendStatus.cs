using System.Diagnostics;
using XiaomiRemote.Core.Etw;
using XiaomiRemote.Core.Interop;

namespace XiaomiRemote.Gui.Services;

/// <summary>后台运行状态查询与启停（全部走已验证免管理员的通道）。</summary>
public static class BackendStatus
{
    public static bool IsRunProcessRunning()
    {
        try
        {
            return Process.GetProcessesByName("xiaomi-remote").Length > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>计划任务 XiaomiRemote 是否已安装（schtasks /query 退出码 0=已安装）。</summary>
    public static bool QueryTaskInstalled()
    {
        try
        {
            var psi = new ProcessStartInfo("schtasks.exe", "/query /tn XiaomiRemote")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return false;
            _ = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(5000))
            {
                try { p.Kill(); } catch { }
                return false;
            }
            return p.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>启动后台接管（schtasks /run，任务作者的普通权限即可）。</summary>
    public static async Task<(bool Ok, string Message)> StartTaskAsync()
    {
        var (ok, code) = await RunProcessAsync("schtasks.exe", "/run /tn XiaomiRemote");
        if (!ok) return (false, $"启动失败（schtasks 退出码 {code}）。计划任务可能未安装：先运行 tools\\autostart.ps1 install");
        return (true, "已请求启动后台接管，正在等待改绑与监听就绪…");
    }

    /// <summary>停止后台接管：直接置命名事件（与 `xiaomi-remote stop` 同一事件，无需 CLI 进程，普通权限即可）。</summary>
    public static (bool Ok, string Message) StopRun()
    {
        try
        {
            using var stopEvent = EventWaitHandle.OpenExisting("XiaomiRemote.Run.Stop");
            stopEvent.Set();
            return (true, "已发送停止信号，后台正在释放按键并恢复原生键盘驱动…");
        }
        catch (WaitHandleCannotBeOpenedException)
        {
            return (true, "没有正在运行的 xiaomi-remote run 实例。");
        }
        catch (Exception ex)
        {
            return (false, $"发送停止信号失败: {ex.Message}");
        }
    }

    /// <summary>驱动状态（普通权限可读，SetupAPI 枚举）。</summary>
    public static string QueryDriverState(string hardwareIdContains, string bluetoothAddress)
    {
        try
        {
            var matches = DeviceLocator.FindKeyboards(hardwareIdContains, bluetoothAddress).ToList();
            return matches.Count switch
            {
                0 => "未找到匹配设备（未配对/未连接）",
                _ => matches[0].BindingText,
            };
        }
        catch (Exception ex)
        {
            return "查询失败: " + ex.Message;
        }
    }

    public static (bool Configured, string Text) QueryEtwRegistry()
    {
        try
        {
            var status = BthPortRegistry.Read();
            return status.IsConfigured
                ? (true, "已配置")
                : (false, "未配置（run 前需 bth-etw.ps1 enable 并重启）");
        }
        catch (Exception ex)
        {
            return (false, "查询失败: " + ex.Message);
        }
    }

    private static async Task<(bool Ok, int ExitCode)> RunProcessAsync(string fileName, string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(fileName, arguments)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var p = Process.Start(psi);
            if (p is null) return (false, -1);
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            await p.WaitForExitAsync();
            _ = await stdout;
            _ = await stderr;
            return (true, p.ExitCode);
        }
        catch (Exception)
        {
            return (false, -1);
        }
    }
}
