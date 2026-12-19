using System.Diagnostics;
using System.Text;

namespace XiaomiRemote.Boot;

/// <summary>
/// 无窗口启动器（WinExe，GUI 子系统，不分配控制台）。
/// 用于计划任务开机/登录自启：以隐藏、无窗口方式启动同目录的 xiaomi-remote.exe run ...
/// 并持续排空子进程的 stdout/stderr，避免管道写满阻塞；等待子进程退出后随之退出。
/// </summary>
internal static class Program
{
    private static int Main(string[] args)
    {
        var baseDir = AppContext.BaseDirectory;
        var cliPath = Path.Combine(baseDir, "xiaomi-remote.exe");

        try
        {
            if (!File.Exists(cliPath))
            {
                WriteBootError(baseDir, $"找不到同目录下的 xiaomi-remote.exe: {cliPath}");
                return 1;
            }

            // 默认补上 run 子命令；若调用方已显式指定子命令则原样转发（方便手动用 boot 测试其它命令）。
            var forward = new List<string>(args.Length + 1);
            if (args.Length == 0 || !string.Equals(args[0], "run", StringComparison.OrdinalIgnoreCase))
                forward.Add("run");
            forward.AddRange(args);

            var psi = new ProcessStartInfo
            {
                FileName = cliPath,
                WorkingDirectory = baseDir,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (var a in forward) psi.ArgumentList.Add(a);

            using var process = new Process { StartInfo = psi };
            // 只排空、不落盘（CLI 自身已通过 --log-file 写日志），防止重定向管道写满导致子进程阻塞。
            process.OutputDataReceived += static (_, _) => { };
            process.ErrorDataReceived += static (_, _) => { };

            if (!process.Start())
            {
                WriteBootError(baseDir, "启动 xiaomi-remote.exe 失败：Process.Start 返回 false。");
                return 1;
            }

            try { process.StandardInput.Close(); } catch { }
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            process.WaitForExit();
            // 等待异步输出读取回调收尾，避免丢失尾部数据/句柄未释放。
            process.WaitForExit();

            var code = process.ExitCode;
            if (code != 0)
                WriteBootError(baseDir, $"xiaomi-remote.exe 退出码非 0: {code}（启动参数: {string.Join(' ', forward)}）");
            return code;
        }
        catch (Exception ex)
        {
            WriteBootError(baseDir, $"启动器异常: {ex}");
            return 1;
        }
    }

    private static void WriteBootError(string baseDir, string message)
    {
        try
        {
            var logDir = Path.Combine(baseDir, "logs");
            Directory.CreateDirectory(logDir);
            var path = Path.Combine(logDir, "boot-error.log");
            var line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}";
            File.AppendAllText(path, line, new UTF8Encoding(false));
        }
        catch
        {
            // 启动器为无窗口后台进程，写日志失败时只能静默忽略。
        }
    }
}
