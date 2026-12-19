using System.Collections.Concurrent;
using System.IO.Pipes;
using System.Text;
using XiaomiRemote.Core.Input;
using XiaomiRemote.Core.Runtime;

namespace XiaomiRemote.Cli;

/// <summary>
/// 把遥控器按键边沿通过命名管道推给 GUI（实时高亮校准用）。
/// - 只有一个消费者（GUI），无客户端时按键事件直接丢弃；
/// - 专用线程拥有管道：管线工作线程只入队（绝不阻塞、绝不抛出）；
/// - 客户端断开后自动重新等待连接；Stop() 关闭流以解除阻塞。
/// </summary>
internal sealed class KeyEdgeServer : IDisposable
{
    private readonly ConcurrentQueue<string> _pending = new();
    private readonly AutoResetEvent _dataAvailable = new(false);
    private readonly ManualResetEventSlim _stopped = new(false);
    private readonly Thread _thread;
    private NamedPipeServerStream? _current;

    public KeyEdgeServer()
    {
        _thread = new Thread(Run) { IsBackground = true, Name = "xiaomi-remote-keyedge-pipe" };
        _thread.Start();
    }

    /// <summary>从管线工作线程调用；非阻塞、不抛异常。</summary>
    public void Publish(KeyEdge edge)
    {
        if (_stopped.IsSet) return;
        try
        {
            _pending.Enqueue($"0x{edge.Usage:X2} {(edge.IsDown ? "down" : "up")}");
            _dataAvailable.Set();
        }
        catch
        {
            // 广播失败绝不影响按键注入
        }
    }

    private void Run()
    {
        while (!_stopped.IsSet)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    RemotePipeline.KeyEdgesPipeName,
                    PipeDirection.Out,
                    maxNumberOfServerInstances: 1,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous);
                _current = server;
                server.WaitForConnection(); // Dispose() 关闭流会解除此阻塞
                if (_stopped.IsSet) break;

                while (!_stopped.IsSet && server.IsConnected)
                {
                    // 等待新数据（最多 100ms 检查一次停止/连接状态）
                    while (!_stopped.IsSet && server.IsConnected && !_dataAvailable.WaitOne(100))
                    {
                    }
                    if (_stopped.IsSet) break;

                    while (_pending.TryDequeue(out var line))
                    {
                        if (_stopped.IsSet) break;
                        var bytes = Encoding.UTF8.GetBytes(line + "\r\n");
                        server.Write(bytes, 0, bytes.Length);
                        server.Flush();
                    }
                }
            }
            catch
            {
                // 客户端断开 / 停止时关闭流：退出本层，重建等待
            }
            finally
            {
                try { server?.Dispose(); } catch { }
                if (ReferenceEquals(_current, server)) _current = null;
            }

            if (!_stopped.IsSet) _stopped.Wait(50); // 断开后短暂退避
        }
    }

    public void Dispose()
    {
        if (_stopped.IsSet) return;
        _stopped.Set();
        _dataAvailable.Set();
        try { _current?.Dispose(); } catch { } // 解除 WaitForConnection 阻塞
        try { _thread.Join(1500); } catch { }
        _dataAvailable.Dispose();
        _stopped.Dispose();
    }
}
