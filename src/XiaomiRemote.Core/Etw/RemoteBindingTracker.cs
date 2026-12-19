namespace XiaomiRemote.Core.Etw;

public enum BindingChange
{
    None,
    Bound,
    Rebound,
    Unbound,
}

public enum ReportDecision
{
    Ignore,
    Dispatch,
    DispatchNewBinding,
}

/// <summary>
/// 跟踪哪一条 ACL 连接属于目标遥控器：
/// - 看到 LE Connection Complete 且对端地址等于目标地址 → 权威绑定；
/// - 没有连接事件时，用目标报告特征句柄上的 8 字节键盘报告做候选绑定（首次报告即绑定）；
/// - 出现第二个候选连接时进入歧义态并 fail-closed；断开/切换时解除旧绑定。
/// </summary>
public sealed class RemoteBindingTracker
{
    private readonly ulong? _targetAddress;
    private readonly Dictionary<ushort, ulong> _connections = new();
    private readonly HashSet<ushort> _candidates = new();
    private ushort? _bound;
    private ushort? _authoritative;
    private bool _ambiguous;

    public RemoteBindingTracker(ulong? targetAddress) => _targetAddress = targetAddress;

    public ushort? Bound => _bound;
    public bool IsAmbiguous => _ambiguous;

    public BindingChange ObserveConnection(ushort connection, ulong address)
    {
        _connections[connection] = address;

        if (_targetAddress is { } target && address == target)
        {
            if (_authoritative == connection && _bound == connection)
                return BindingChange.None;

            _authoritative = connection;
            _ambiguous = false;
            _candidates.Clear();
            _candidates.Add(connection);

            if (_bound == connection) return BindingChange.None;
            var hadDifferentBinding = _bound is not null;
            _bound = connection;
            return hadDifferentBinding ? BindingChange.Rebound : BindingChange.Bound;
        }

        // 非目标设备：如果是当前绑定/候选，解除它（不得继续把别的 BLE 设备当遥控器）。
        _candidates.Remove(connection);
        if (_authoritative == connection) _authoritative = null;
        if (_bound == connection)
        {
            _bound = null;
            _ambiguous = false;
            return BindingChange.Unbound;
        }
        if (_ambiguous && _candidates.Count == 0)
        {
            _ambiguous = false;
        }
        return BindingChange.None;
    }

    public ReportDecision ObserveReport(ushort connection)
    {
        if (_bound == connection) return ReportDecision.Dispatch;
        if (_bound is not null) return ReportDecision.Ignore; // 已绑定一个连接时不接受其他连接的帧
        if (_ambiguous) return ReportDecision.Ignore;

        if (_connections.TryGetValue(connection, out var address) &&
            _targetAddress is { } target && address != target)
            return ReportDecision.Ignore;

        _candidates.Add(connection);
        if (_candidates.Count == 1)
        {
            _bound = connection;
            return ReportDecision.DispatchNewBinding;
        }

        _ambiguous = true;
        return ReportDecision.Ignore;
    }

    /// <summary>连接断开；返回 true 表示断开的是当前绑定连接（调用方应释放所有按键）。</summary>
    public bool ObserveDisconnect(ushort connection)
    {
        _connections.Remove(connection);
        _candidates.Remove(connection);
        if (_authoritative == connection) _authoritative = null;

        if (_bound == connection)
        {
            _bound = null;
            _ambiguous = false;
            _candidates.Clear();
            return true;
        }

        if (_ambiguous)
        {
            if (_candidates.Count == 1)
            {
                _bound = _candidates.First();
                _ambiguous = false;
            }
            else if (_candidates.Count == 0)
            {
                _ambiguous = false;
            }
        }
        return false;
    }

    /// <summary>强制解除某连接的绑定（例如收到脱敏报告时 fail-closed）。</summary>
    public bool Unbind(ushort connection)
    {
        _candidates.Remove(connection);
        if (_authoritative == connection) _authoritative = null;
        if (_bound == connection)
        {
            _bound = null;
            _ambiguous = false;
            return true;
        }
        return false;
    }

    public void Reset()
    {
        _connections.Clear();
        _candidates.Clear();
        _bound = null;
        _authoritative = null;
        _ambiguous = false;
    }
}
