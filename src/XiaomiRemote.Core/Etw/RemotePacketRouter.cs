using XiaomiRemote.Core.Diagnostics;
using XiaomiRemote.Core.Input;

namespace XiaomiRemote.Core.Etw;

public sealed class RouterOutcome
{
    public List<KeyEdge> Edges { get; } = new();
    public bool ReleaseAll { get; set; }
}

/// <summary>把 Event 402 里的 HCI 包路由成按键边沿 / 释放全部 指令（纯逻辑，可单测）。</summary>
public sealed class RemotePacketRouter
{
    /// <summary>Event 402 里 HCI 事件（LE Connection Complete / Disconnection Complete）的 BIP 类型。</summary>
    public const int KindHciEvent = 2;

    private readonly ushort _reportAttribute;
    private readonly ILog _log;
    private readonly RemoteBindingTracker _binding;
    private readonly KeyReportTracker _reports = new();
    private bool _warnedTruncated;

    public RemotePacketRouter(ulong? targetAddress, ushort reportAttribute, ILog log)
    {
        _reportAttribute = reportAttribute;
        _log = log;
        _binding = new RemoteBindingTracker(targetAddress);
    }

    public ushort? BoundConnection => _binding.Bound;

    public RouterOutcome Process(ReadOnlySpan<byte> packet, int kind = KindHciEvent)
    {
        var outcome = new RouterOutcome();

        if (kind == KindHciEvent)
        {
            if (HciPacketParser.TryParseLeConnectionComplete(packet, out var conn, out var address))
            {
                var change = _binding.ObserveConnection(conn, address);
                switch (change)
                {
                    case BindingChange.Bound:
                        _reports.Reset();
                        _log.Info($"已按蓝牙地址绑定遥控器连接: conn=0x{conn:X4} address={address:X12}");
                        break;
                    case BindingChange.Rebound:
                        _reports.Reset();
                        outcome.ReleaseAll = true;
                        _log.Info($"遥控器重连，切换绑定: conn=0x{conn:X4} address={address:X12}");
                        break;
                    case BindingChange.Unbound:
                        _reports.Reset();
                        outcome.ReleaseAll = true;
                        _log.Warn($"连接 0x{conn:X4} 的地址 {address:X12} 不是目标遥控器，已解除绑定。");
                        break;
                }
                return outcome;
            }

            if (HciPacketParser.TryParseDisconnection(packet, out conn, out var reason))
            {
                var wasBound = _binding.ObserveDisconnect(conn);
                if (wasBound)
                {
                    _reports.Reset();
                    outcome.ReleaseAll = true;
                    _log.Warn($"遥控器连接断开: conn=0x{conn:X4} reason={(reason is null ? "?" : $"0x{reason:X2}")}");
                }
                else
                {
                    _log.Debug($"非绑定连接断开: conn=0x{conn:X4}");
                }
                return outcome;
            }
        }

        var frame = HciPacketParser.TryParseAtt(packet);
        if (frame is null || !frame.IsNotification) return outcome;

        if (frame.Attribute != _reportAttribute)
        {
            _log.Debug($"通知 conn=0x{frame.Connection:X4} attr=0x{frame.Attribute:X4} len={frame.Payload.Length}（非报告特征，忽略）");
            return outcome;
        }

        if (frame.Truncated)
        {
            if (!_warnedTruncated)
            {
                _warnedTruncated = true;
                _log.Error("ETW 键盘报告被系统脱敏（只有 ATT 头）。请确认 BthPort ETW 注册表已生效并已完整重启系统。");
            }
            if (_binding.Unbind(frame.Connection))
            {
                _reports.Reset();
                outcome.ReleaseAll = true;
            }
            return outcome;
        }

        if (!KeyReportTracker.TryDecodeUsages(frame.Payload, out var usages)) return outcome;

        _log.Debug($"报告 conn=0x{frame.Connection:X4} attr=0x{frame.Attribute:X4} value={Convert.ToHexString(frame.Payload)}");
        var decision = _binding.ObserveReport(frame.Connection);
        if (decision == ReportDecision.Ignore) return outcome;

        if (decision == ReportDecision.DispatchNewBinding)
        {
            _reports.Reset();
            _log.Info($"已绑定遥控器连接: conn=0x{frame.Connection:X4}（来源: 报告特征 0x{_reportAttribute:X4}）");
        }

        outcome.Edges.AddRange(_reports.Apply(usages));
        return outcome;
    }

    /// <summary>
    /// ETW 事件丢失后由调用方（已先释放全部按键）调用：下一份报告只重建键态基线，
    /// 仍在按住的键不补发 DOWN（由下一份报告里的消失产生 UP 无副作用）。
    /// </summary>
    public void HandleEventsLost()
    {
        _reports.BaselineNextReport();
        _log.Warn("ETW 事件丢失：等待下一份按键报告重建基线。");
    }
}
