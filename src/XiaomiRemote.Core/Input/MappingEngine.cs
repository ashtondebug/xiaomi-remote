using XiaomiRemote.Core.Config;
using XiaomiRemote.Core.Diagnostics;

namespace XiaomiRemote.Core.Input;

/// <summary>
/// 按键手势 -> 动作 的映射引擎（单线程使用）。
///
/// 手势语义：
/// - 未配置 hold 的按键：镜像遥控器按键状态——按下时按住 tap 键、松手时释放，
///   因此长按遥控器键 = 长按键盘上的映射键（系统按重复速率自动重复）；
/// - 配置了 hold 的按键：tap 在松手时点按一次，hold 在按住达到阈值后按下并保持到松手；
/// - 配置了 double 的按键：进入离散点击模式——第一击松手后等待 doubleThresholdMs，
///   窗口内出现第二击则触发 double（长按仍可用，长按优先），超时补发被延迟的单击；
///   代价是该键不再镜像按住、不再连发。ReleaseAll 会取消等待中的双击（不补发）。
///
/// 时间语义：
/// - HandleEdge 的 eventTimeMs 是 ETW 事件自身的发生时间（毫秒，FILETIME/10000），
///   因此按下到松手的真实时长用事件时间差判定，不受 ETW 刷写延迟影响；
/// - PumpDueHolds 用本地墙钟时间（同一时间轴）判断长按按键何时真正发出：
///   到达 HoldThresholdMs 后再多等 etwGraceMs（覆盖 ETW 实时刷写的投递延迟），
///   以便“阈值前已松手、但松手事件还在缓冲里”的情况仍能按事件时间判为点按。
/// </summary>
public sealed class MappingEngine
{
    private sealed class ActivePress
    {
        public required ResolvedBinding Binding { get; init; }
        public long DownEventMs { get; init; }
        public long DeadlineMs { get; init; }
        public long HoldStartAtMs { get; init; }
        public bool WaitingHold { get; set; }
        public bool HoldActive { get; set; }

        /// <summary>未配置 hold 时：tap 键当前处于按下状态（镜像遥控器按键）。</summary>
        public bool TapHeld { get; set; }

        /// <summary>镜像按住期间，下一次连发按下事件的墙钟时间。</summary>
        public long NextRepeatAtMs { get; set; }

        /// <summary>本次按下是双击序列的第二击（第一击松手后在窗口内再次按下）。</summary>
        public bool IsDoubleSecond { get; set; }
    }

    private IReadOnlyDictionary<ushort, ResolvedBinding> _bindings;
    private readonly IInputInjector _injector;
    private readonly int _tapHoldMs;
    private readonly int _etwGraceMs;
    private readonly int _repeatDelayMs;
    private readonly int _repeatIntervalMs;
    private readonly ILog _log;
    private readonly Func<long> _wallNowMs;
    private readonly Dictionary<ushort, ActivePress> _active = new();

    /// <summary>等待第二击的 usage → 墙钟截止时间（到期未按第二击则补发被延迟的单击）。</summary>
    private readonly Dictionary<ushort, long> _pendingDoubleUntil = new();

    /// <summary>本地墙钟（毫秒，自 1601-01-01 UTC 起，与 ETW 事件 TimeStamp/10000 同一时间轴）。</summary>
    public static long WallNowMs() => DateTime.UtcNow.ToFileTimeUtc() / 10_000L;

    public MappingEngine(
        IReadOnlyDictionary<ushort, ResolvedBinding> bindings,
        IInputInjector injector,
        int tapHoldMs,
        int etwGraceMs,
        ILog log,
        Func<long>? wallNowMs = null,
        int? repeatDelayMs = null,
        int? repeatIntervalMs = null)
    {
        _bindings = bindings;
        _injector = injector;
        _tapHoldMs = Math.Max(0, tapHoldMs);
        _etwGraceMs = Math.Max(0, etwGraceMs);
        _repeatDelayMs = Math.Max(1, repeatDelayMs ?? KeyboardRepeat.ReadDelayMs());
        _repeatIntervalMs = Math.Max(1, repeatIntervalMs ?? KeyboardRepeat.ReadIntervalMs());
        _log = log;
        _wallNowMs = wallNowMs ?? WallNowMs;
    }

    /// <summary>被按住（含等待长按判定）的 usage 数量。</summary>
    public int ActivePressCount => _active.Count;

    /// <summary>
    /// 热加载：原子替换按键映射。只能在管线工作线程上调用；
    /// 已在按住中的按键沿用按下时捕获的旧映射直到松手，新按下立即用新映射。
    /// 设备/报告配置（bluetoothAddress、reportAttribute 等）不在此层，修改需重启生效。
    /// </summary>
    public void UpdateBindings(IReadOnlyDictionary<ushort, ResolvedBinding> bindings) => _bindings = bindings;

    /// <summary>下一个“定时器到点”的墙钟时间（等待长按判定 + 镜像按住的连发 + 双击窗口到期）。</summary>
    public long? NextDeadlineMs()
    {
        long? min = null;
        foreach (var press in _active.Values)
        {
            long candidate;
            if (press.WaitingHold) candidate = press.HoldStartAtMs;
            else if (press.TapHeld) candidate = press.NextRepeatAtMs;
            else continue;
            if (min is null || candidate < min) min = candidate;
        }
        foreach (var until in _pendingDoubleUntil.Values)
        {
            if (min is null || until < min) min = until;
        }
        return min;
    }

    /// <summary>工作线程应等待的毫秒数（不超过 capMs，且不超过下一个长按到期时间）。</summary>
    public int MillisecondsUntilNextDeadline(int capMs)
    {
        if (capMs <= 0) return 0;
        var next = NextDeadlineMs();
        if (next is null) return capMs;
        var delta = next.Value - _wallNowMs();
        if (delta <= 0) return 0;
        return (int)Math.Min(capMs, delta);
    }

    /// <summary>处理一个按键边沿；eventTimeMs = 该份报告在 ETW 事件里的发生时间（毫秒）。</summary>
    public void HandleEdge(KeyEdge edge, long eventTimeMs)
    {
        if (!_bindings.TryGetValue(edge.Usage, out var binding))
        {
            if (edge.IsDown)
                _log.Debug($"未配置的按键 usage=0x{edge.Usage:X2}，忽略。");
            return;
        }

        if (edge.IsDown)
            OnDown(edge.Usage, binding, eventTimeMs);
        else
            OnUp(edge.Usage, eventTimeMs);
    }

    private void OnDown(ushort usage, ResolvedBinding binding, long eventTimeMs)
    {
        if (_active.ContainsKey(usage)) return;

        // 双击判定：第一击松手后处于等待窗口内的再次按下 = 第二击；
        // 窗口已过期则先补发被延迟的单击，本次按下作为新序列的第一击。
        var isDoubleSecond = false;
        if (_pendingDoubleUntil.Remove(usage, out var pendingUntil))
        {
            if (_wallNowMs() <= pendingUntil) isDoubleSecond = true;
            else PlayTap(binding, holdDurationMs: null);
        }

        var hasHold = binding.HasHold;
        var deadline = hasHold ? eventTimeMs + binding.HoldThresholdMs : long.MaxValue;
        var press = new ActivePress
        {
            Binding = binding,
            DownEventMs = eventTimeMs,
            DeadlineMs = deadline,
            HoldStartAtMs = hasHold ? deadline + _etwGraceMs : long.MaxValue,
            IsDoubleSecond = isDoubleSecond,
        };
        _active[usage] = press;

        if (binding.HasDouble && !hasHold)
        {
            // 双击键进入离散点击模式：按下不镜像、不动作，等松手后判定单击/双击。
            // （配置了 double 就意味着放弃了该键的镜像按住与连发。）
            _log.Debug($"{ButtonCatalog.DisplayName(binding.Button)} 按下（双击模式，等待松手判定）。");
        }
        else if (!hasHold)
        {
            // 没配置 hold：镜像遥控器按键状态——按下时按住 tap 键、松手时释放。
            // 这样“长按遥控器键”与“长按键盘上的映射键”行为一致（含系统自动重复）。
            if (binding.Tap.Count == 0)
            {
                _log.Debug($"{ButtonCatalog.DisplayName(binding.Button)} 按下（无动作）。");
            }
            else
            {
                foreach (var key in binding.Tap)
                {
                    if (!_injector.KeyDown(key))
                        _log.Warn($"发送按键按下失败: {key.Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
                }
                press.TapHeld = true;
                press.NextRepeatAtMs = _wallNowMs() + _repeatDelayMs;
                _log.Info($"按下: {ButtonCatalog.DisplayName(binding.Button)} -> 按住 {FormatKeys(binding.Tap)}");
            }
        }
        else if (binding.HoldThresholdMs <= 0)
        {
            StartHold(press);
        }
        else
        {
            press.WaitingHold = true;
            _log.Debug($"{ButtonCatalog.DisplayName(binding.Button)} 按下，等待长按判定 {binding.HoldThresholdMs}ms。");
        }
    }

    private void OnUp(ushort usage, long eventTimeMs)
    {
        if (!_active.Remove(usage, out var press)) return;
        var binding = press.Binding;

        if (press.WaitingHold)
        {
            press.WaitingHold = false;
            if (eventTimeMs >= press.DeadlineMs)
            {
                // 事件时间已达到/超过阈值，但松手事件先于墙钟长按定时器被处理：
                // 按长按处理，补发一次 hold 按下并保持 tapHoldMs 后松开。
                _log.Debug($"长按定时器尚未触发，但松手事件时间已超过阈值（{eventTimeMs - press.DownEventMs}ms >= {binding.HoldThresholdMs}ms）。");
                PressAndReleaseHold(press);
            }
            else if (binding.HasDouble)
            {
                // 双击键的短按不立即执行：第一击进入等待窗口，第二击触发双击动作。
                if (press.IsDoubleSecond) FireDouble(press);
                else StartPendingDouble(usage, binding);
            }
            else
            {
                PlayTap(binding, eventTimeMs - press.DownEventMs);
            }
            return;
        }

        if (press.HoldActive)
        {
            EndHold(press);
            return;
        }

        if (press.TapHeld)
        {
            press.TapHeld = false;
            ReleaseKeys(binding.Tap, $"释放: {ButtonCatalog.DisplayName(binding.Button)}");
            return;
        }

        // 无 hold 的离散键：双击键等松手后判定单击/双击；tap 为空则无动作。
        if (binding.HasDouble)
        {
            if (press.IsDoubleSecond) FireDouble(press);
            else StartPendingDouble(usage, binding);
        }
    }

    /// <summary>第一击松手：进入双击等待窗口，窗口内出现第二击则改判双击，否则超时补发单击。</summary>
    private void StartPendingDouble(ushort usage, ResolvedBinding binding)
    {
        _pendingDoubleUntil[usage] = _wallNowMs() + binding.DoubleThresholdMs;
        _log.Debug($"{ButtonCatalog.DisplayName(binding.Button)} 第一击完成，等待 {binding.DoubleThresholdMs}ms 内的第二击...");
    }

    private void FireDouble(ActivePress press)
    {
        PlayCombo(press.Binding.Double, $"双击: {ButtonCatalog.DisplayName(press.Binding.Button)}", holdDurationMs: null);
    }

    /// <summary>检查所有已到期的定时器（长按判定 + 镜像按住的连发 + 双击窗口超时）；由工作线程定期调用（本地墙钟）。</summary>
    public void PumpDueHolds()
    {
        var now = _wallNowMs();
        List<ActivePress>? due = null;
        List<ActivePress>? dueRepeat = null;
        foreach (var press in _active.Values)
        {
            if (press.WaitingHold && press.HoldStartAtMs <= now)
                (due ??= new List<ActivePress>()).Add(press);
            else if (press.TapHeld && press.NextRepeatAtMs <= now)
                (dueRepeat ??= new List<ActivePress>()).Add(press);
        }
        if (due is not null)
        {
            due.Sort((a, b) => a.HoldStartAtMs.CompareTo(b.HoldStartAtMs));
            foreach (var press in due)
            {
                if (press.WaitingHold) StartHold(press);
            }
        }
        if (dueRepeat is not null)
        {
            foreach (var press in dueRepeat)
            {
                if (press.TapHeld) RepeatTap(press, now);
            }
        }

        // 双击窗口超时：补发被延迟的单击
        if (_pendingDoubleUntil.Count > 0)
        {
            foreach (var usage in _pendingDoubleUntil.Where(kv => kv.Value <= now).Select(kv => kv.Key).ToList())
            {
                _pendingDoubleUntil.Remove(usage);
                if (_bindings.TryGetValue(usage, out var pending))
                {
                    _log.Debug($"双击窗口超时，补发单击: {ButtonCatalog.DisplayName(pending.Button)}");
                    PlayTap(pending, holdDurationMs: null);
                }
            }
        }
    }

    /// <summary>
    /// 镜像按住期间的连发：Windows 不会对 SendInput 注入的按键自动重复（连发是键盘硬件/驱动行为），
    /// 这里按系统键盘重复速率（KeyboardRepeat）重发按下事件，效果与长按物理键盘一致。
    /// </summary>
    private void RepeatTap(ActivePress press, long now)
    {
        foreach (var key in press.Binding.Tap)
        {
            if (!_injector.KeyDown(key))
                _log.Warn($"连发按键按下失败: {key.Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        press.NextRepeatAtMs = now + _repeatIntervalMs;
        _log.Debug($"连发: {ButtonCatalog.DisplayName(press.Binding.Button)} -> {FormatKeys(press.Binding.Tap)}");
    }

    private void StartHold(ActivePress press)
    {
        press.WaitingHold = false;
        press.HoldActive = true;
        foreach (var key in press.Binding.Hold)
        {
            if (!_injector.KeyDown(key))
                _log.Warn($"发送按键按下失败: {key.Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        _log.Info($"长按: {ButtonCatalog.DisplayName(press.Binding.Button)} -> 按住 {FormatKeys(press.Binding.Hold)}");
    }

    private void PressAndReleaseHold(ActivePress press)
    {
        press.HoldActive = true;
        foreach (var key in press.Binding.Hold)
        {
            if (!_injector.KeyDown(key))
                _log.Warn($"发送按键按下失败: {key.Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        if (_tapHoldMs > 0) Thread.Sleep(_tapHoldMs);
        for (var i = press.Binding.Hold.Count - 1; i >= 0; i--)
        {
            if (!_injector.KeyUp(press.Binding.Hold[i]))
                _log.Warn($"发送按键抬起失败: {press.Binding.Hold[i].Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        press.HoldActive = false;
        _log.Info($"长按(松手确认): {ButtonCatalog.DisplayName(press.Binding.Button)} -> {FormatKeys(press.Binding.Hold)}（按住 {press.Binding.HoldThresholdMs}ms+）");
    }

    private void EndHold(ActivePress press)
    {
        ReleaseKeys(press.Binding.Hold, $"长按释放: {ButtonCatalog.DisplayName(press.Binding.Button)}");
        press.HoldActive = false;
    }

    private void ReleaseKeys(IReadOnlyList<KeySpec> keys, string reason)
    {
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            if (!_injector.KeyUp(keys[i]))
                _log.Warn($"发送按键抬起失败: {keys[i].Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        _log.Info($"{reason} -> {FormatKeys(keys)}");
    }

    private void PlayTap(ResolvedBinding binding, long? holdDurationMs) =>
        PlayCombo(binding.Tap, $"点按: {ButtonCatalog.DisplayName(binding.Button)}", holdDurationMs);

    private void PlayCombo(IReadOnlyList<KeySpec> keys, string label, long? holdDurationMs)
    {
        if (keys.Count == 0)
        {
            _log.Debug($"{label} -> (无动作)");
            return;
        }

        for (var i = 0; i < keys.Count; i++)
        {
            if (!_injector.KeyDown(keys[i]))
                _log.Warn($"发送按键按下失败: {keys[i].Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        if (_tapHoldMs > 0) Thread.Sleep(_tapHoldMs);
        for (var i = keys.Count - 1; i >= 0; i--)
        {
            if (!_injector.KeyUp(keys[i]))
                _log.Warn($"发送按键抬起失败: {keys[i].Name} (Win32={System.Runtime.InteropServices.Marshal.GetLastWin32Error()})");
        }
        var duration = holdDurationMs is null ? string.Empty : $"（按住 {holdDurationMs}ms）";
        _log.Info($"{label} -> {FormatKeys(keys)}{duration}");
    }

    /// <summary>
    /// 断连/退出时收尾：取消等待中的点按与双击（不补发），释放所有已按住的按键。
    /// 由工作线程调用，避免与 HandleEdge/PumpDueHolds 并发访问状态。
    /// </summary>
    public void ReleaseAll(string reason)
    {
        if (_pendingDoubleUntil.Count > 0)
        {
            _log.Debug($"释放全部按键 ({reason}): 取消 {_pendingDoubleUntil.Count} 个等待中的双击（延迟单击不补发）。");
            _pendingDoubleUntil.Clear();
        }
        if (_active.Count == 0)
        {
            _log.Debug($"释放全部按键 ({reason}): 无活动按键。");
            return;
        }

        foreach (var press in _active.Values.ToList())
        {
            if (press.HoldActive)
            {
                ReleaseKeys(press.Binding.Hold, $"释放长按 ({reason}): {ButtonCatalog.DisplayName(press.Binding.Button)}");
            }
            else if (press.TapHeld)
            {
                press.TapHeld = false;
                ReleaseKeys(press.Binding.Tap, $"释放 ({reason}): {ButtonCatalog.DisplayName(press.Binding.Button)}");
            }
        }
        _active.Clear();
    }

    private static string FormatKeys(IReadOnlyList<KeySpec> keys) => string.Join("+", keys.Select(k => k.Name));
}
