using System.Collections.Concurrent;
using XiaomiRemote.Core.Config;
using XiaomiRemote.Core.Diagnostics;
using XiaomiRemote.Core.Etw;
using XiaomiRemote.Core.Input;

namespace XiaomiRemote.Core.Runtime;

public readonly record struct HciFrame(int Kind, byte[] Packet, long TimeStampFileTime)
{
    /// <summary>伪 kind：ETW 报告丢失，要求释放全部按键并把下一份报告当基线。</summary>
    public const int KindEventsLost = -1;

    /// <summary>伪 kind：配置热加载请求，在工作线程上重新读取配置文件并换入新映射。</summary>
    public const int KindReloadConfig = -2;
}

/// <summary>
/// 运行管线：ETW 回调线程只负责 Enqueue；独立工作线程消费队列，
/// 依次走 RemotePacketRouter（HCI/ATT → 按键边沿）→ MappingEngine（短按/长按 → 注入）。
/// 延时/长按判定也在工作线程里用短超时等待驱动，避免 ETW 回调阻塞。
/// </summary>
public sealed class RemotePipeline : IDisposable
{
    private const int IdleWaitMs = 20;

    /// <summary>按键边沿广播管道（后台 run → GUI 实时高亮；行格式 "0x52 down" / "0x52 up"）。</summary>
    public const string KeyEdgesPipeName = "XiaomiRemote.Run.KeyEdges";

    private readonly RemotePacketRouter _router;
    private readonly MappingEngine _engine;
    private readonly Func<CompiledConfig?>? _reloadFactory;
    private readonly Action<KeyEdge>? _onKeyEdge;
    private readonly ILog _log;
    private readonly BlockingCollection<HciFrame> _queue = new(new ConcurrentQueue<HciFrame>());
    private readonly Thread _worker;
    private long _processedFrames;
    private int _stopped;

    public RemotePipeline(CompiledConfig config, IInputInjector injector, ILog log,
        Func<CompiledConfig?>? reloadFactory = null, Action<KeyEdge>? onKeyEdge = null)
    {
        _log = log;
        _reloadFactory = reloadFactory;
        _onKeyEdge = onKeyEdge;
        _router = new RemotePacketRouter(config.TargetAddress, config.ReportAttribute, log);
        _engine = new MappingEngine(config.BindingsByUsage, injector, config.TapHoldMs, config.EtwDeliveryGraceMs, log);
        _worker = new Thread(RunWorker) { IsBackground = true, Name = "xiaomi-remote-pipeline" };
        _worker.Start();
    }

    public long ProcessedFrames => Interlocked.Read(ref _processedFrames);
    public ushort? BoundConnection => _router.BoundConnection;

    /// <summary>可从任意线程调用（ETW 回调线程）；队列关闭后静默丢弃。</summary>
    public void Enqueue(int kind, byte[] packet, long timestampFileTime)
    {
        if (packet is null || packet.Length == 0) return;
        try { _queue.Add(new HciFrame(kind, packet, timestampFileTime)); }
        catch (InvalidOperationException) { } // 含 ObjectDisposedException
    }

    /// <summary>通知 ETW 发生事件丢失（从任意线程调用）。</summary>
    public void NotifyEventsLost()
    {
        try { _queue.Add(new HciFrame(HciFrame.KindEventsLost, Array.Empty<byte>(), 0)); }
        catch (InvalidOperationException) { }
    }

    /// <summary>请求配置热加载（从任意线程调用；实际重读配置与换入映射在管线工作线程执行）。</summary>
    public void RequestConfigReload()
    {
        try { _queue.Add(new HciFrame(HciFrame.KindReloadConfig, Array.Empty<byte>(), 0)); }
        catch (InvalidOperationException) { }
    }

    /// <summary>工作线程上执行：重新读取+编译配置，成功则换入新映射，失败保留旧映射。</summary>
    private void ReloadConfig()
    {
        if (_reloadFactory is null)
        {
            _log.Warn("配置热加载：未配置重载回调，忽略。");
            return;
        }
        try
        {
            var fresh = _reloadFactory();
            if (fresh is null)
            {
                _log.Error("配置热加载失败：配置文件有错误，保留旧映射。");
                return;
            }
            _engine.UpdateBindings(fresh.BindingsByUsage);
            _log.Info($"配置热加载成功：{fresh.BindingsByUsage.Count} 个按键映射已生效（设备/报告配置需重启生效）。");
        }
        catch (Exception ex)
        {
            _log.Error($"配置热加载异常: {ex.Message}");
        }
    }

    private void RunWorker()
    {
        try
        {
            while (true)
            {
                var waitMs = _engine.MillisecondsUntilNextDeadline(IdleWaitMs);
                if (_queue.TryTake(out var frame, waitMs))
                {
                    if (frame.Kind == HciFrame.KindEventsLost)
                    {
                        _engine.ReleaseAll("ETW 事件丢失");
                        _router.HandleEventsLost();
                        continue;
                    }
                    if (frame.Kind == HciFrame.KindReloadConfig)
                    {
                        ReloadConfig();
                        continue;
                    }

                    var outcome = _router.Process(frame.Packet, frame.Kind);
                    if (outcome.ReleaseAll) _engine.ReleaseAll("遥控器连接断开或切换");
                    if (outcome.Edges.Count > 0)
                    {
                        var eventMs = frame.TimeStampFileTime > 0
                            ? frame.TimeStampFileTime / 10_000L
                            : MappingEngine.WallNowMs();
                        foreach (var edge in outcome.Edges)
                        {
                            // 先广播给实时高亮（与映射无关，所有按键都广播）；广播异常绝不影响注入
                            try { _onKeyEdge?.Invoke(edge); } catch { }
                            _engine.HandleEdge(edge, eventMs);
                        }
                    }
                    Interlocked.Increment(ref _processedFrames);
                }
                else if (_queue.IsCompleted)
                {
                    break;
                }

                _engine.PumpDueHolds();
            }
        }
        catch (Exception ex)
        {
            _log.Error($"按键处理线程异常: {ex}");
        }
        finally
        {
            try { _engine.ReleaseAll("程序退出"); }
            catch (Exception ex) { _log.Error($"退出时释放按键失败: {ex.Message}"); }
        }
    }

    /// <summary>停止接收新包，处理完队列剩余项（最多约 2 秒）后释放所有按键并等待线程退出（幂等）。</summary>
    public void Stop()
    {
        if (Interlocked.Exchange(ref _stopped, 1) != 0) return;
        _queue.CompleteAdding();
        if (!_worker.Join(2000))
            _log.Warn("按键处理线程未在 2 秒内退出。");
    }

    public void Dispose() => Stop();
}
