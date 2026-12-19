namespace XiaomiRemote.Core.Input;

/// <summary>单个 usage 的按下/抬起边沿。</summary>
public readonly record struct KeyEdge(ushort Usage, bool IsDown);

/// <summary>
/// 把连续的 8 字节 HID 键盘报告转换成 usage 级边沿。
/// 报告布局：byte0=修饰键，byte1=保留(0)，byte2..7=6 个 usage 槽（每个 1 字节）。
/// 同一个连接的报告构成完整键态；按键抬起由“下一份报告里该槽位消失”推出。
/// </summary>
public sealed class KeyReportTracker
{
    public const int ReportLength = 8;

    private readonly SortedSet<ushort> _down = new();
    private readonly HashSet<ushort> _suppressed = new();

    /// <summary>当前报告里按住的 usage（不含基线抑制的键）。</summary>
    public IReadOnlyCollection<ushort> Down => _down;

    public static bool TryDecodeUsages(ReadOnlySpan<byte> value, out ushort[] usages)
    {
        usages = Array.Empty<ushort>();
        if (value.Length != ReportLength) return false;
        if (value[1] != 0) return false; // 保留字节必须为 0，防止把其他 8 字节通知误当键盘报告

        var list = new List<ushort>(6);
        for (var i = 2; i < ReportLength; i++)
        {
            if (value[i] != 0) list.Add(value[i]);
        }
        usages = list.ToArray();
        return true;
    }

    /// <summary>
    /// 下一份报告只建立基线：调用方需已释放全部按键。此前仍按住的键标记为“抑制”，
    /// 之后不再为它们补发 UP；基线报告里新出现的按键照常产生 DOWN。
    /// </summary>
    public void BaselineNextReport()
    {
        foreach (var usage in _down) _suppressed.Add(usage);
    }

    public void Reset()
    {
        _down.Clear();
        _suppressed.Clear();
    }

    public List<KeyEdge> Apply(IReadOnlyCollection<ushort> usages)
    {
        var next = new SortedSet<ushort>(usages);
        var edges = new List<KeyEdge>();

        foreach (var usage in _down)
        {
            if (next.Contains(usage)) continue;
            if (_suppressed.Remove(usage)) continue;
            edges.Add(new KeyEdge(usage, false));
        }

        foreach (var usage in next)
        {
            if (_down.Contains(usage)) continue;
            edges.Add(new KeyEdge(usage, true));
        }

        _down.Clear();
        foreach (var usage in next) _down.Add(usage);
        return edges;
    }

    /// <summary>断连/解除绑定时合成全部抬起；基线抑制中的键不产生 UP。</summary>
    public List<KeyEdge> ReleaseAll()
    {
        var edges = _down
            .Where(usage => !_suppressed.Contains(usage))
            .Select(usage => new KeyEdge(usage, false))
            .ToList();
        _down.Clear();
        _suppressed.Clear();
        return edges;
    }
}
