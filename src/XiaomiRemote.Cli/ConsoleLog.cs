using System.Text;
using XiaomiRemote.Core.Diagnostics;

namespace XiaomiRemote.Cli;

/// <summary>带本地时间戳与控制台着色的日志输出（全部写 stdout 以保持顺序；可选同步追加到文件）。</summary>
internal sealed class ConsoleLog : ILog, IDisposable
{
    private readonly bool _debug;
    private readonly bool _color;
    private readonly object _gate = new();
    private readonly StreamWriter? _file;

    public ConsoleLog(bool debug, string? logFile = null)
    {
        _debug = debug;
        _color = !Console.IsOutputRedirected;
        if (!string.IsNullOrWhiteSpace(logFile))
        {
            var full = Path.GetFullPath(logFile);
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var stream = new FileStream(full, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            _file = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };
        }
    }

    public void Info(string message) => Write("信息", message, ConsoleColor.Gray);
    public void Warn(string message) => Write("警告", message, ConsoleColor.Yellow);
    public void Error(string message) => Write("错误", message, ConsoleColor.Red);

    public void Debug(string message)
    {
        if (_debug) Write("调试", message, ConsoleColor.DarkGray);
    }

    private void Write(string level, string message, ConsoleColor color)
    {
        lock (_gate)
        {
            var line = $"[{DateTime.Now:HH:mm:ss.fff}] [{level}] {message}";
            if (_color)
            {
                var old = Console.ForegroundColor;
                Console.ForegroundColor = color;
                Console.WriteLine(line);
                Console.ForegroundColor = old;
            }
            else
            {
                Console.WriteLine(line);
            }
            _file?.WriteLine(line);
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _file?.Dispose();
        }
    }
}
