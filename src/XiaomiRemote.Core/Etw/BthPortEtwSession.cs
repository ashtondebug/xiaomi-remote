using System.Runtime.InteropServices;
using XiaomiRemote.Core.Diagnostics;

namespace XiaomiRemote.Core.Etw;

/// <summary>
/// 实时消费 BthPort ETW（provider Microsoft-Windows-Bth-BTHPORT，Event 402，HCIRAW keyword）的 HCI 包。
/// 参考 SayAll 的 C#/Rust 探针参数：64KB 缓冲 ×4..16、FlushTimer=1s 并每 100ms 主动 FLUSH（否则实时投递会压批约 1.3s）。
/// 回调里只复制载荷并把 (kind, packet, timestamp) 交给 onPacket；onPacket 必须快速返回（不得阻塞）。
/// 需要管理员权限。
/// </summary>
public sealed class BthPortEtwSession : IDisposable
{
    public const string SessionName = "XiaomiRemoteBthEtw";
    public static readonly Guid ProviderId = new("8a1f9517-3a8c-4a9e-a018-4f17a200f277");

    private const ushort EventIdPacket = 402;
    private const ulong HciRawKeyword = 0x8000_0000_0000_0000UL;
    private const byte TraceLevelVerbose = 5;

    private const uint ErrorSuccess = 0;
    private const uint ErrorAccessDenied = 5;
    private const uint ErrorAlreadyExists = 183;
    private const uint WnodeFlagTracedGuid = 0x0002_0000;
    private const uint EventTraceRealTimeMode = 0x0000_0100;
    private const uint ProcessTraceModeRealTime = 0x0000_0100;
    private const uint ProcessTraceModeEventRecord = 0x1000_0000;
    private const uint EventTraceControlQuery = 0;
    private const uint EventTraceControlStop = 1;
    private const uint EventTraceControlFlush = 3;
    private const uint EventControlCodeEnableProvider = 1;

    private const int SessionBufferSizeKb = 64;
    private const int SessionMinimumBuffers = 4;
    private const int SessionMaximumBuffers = 16;
    private const int SessionFlushTimerSeconds = 1;
    private const int FlushIntervalMs = 100;

    // EVENT_TRACE_LOGFILEW (x64, 448 字节) 字段偏移（已用 SDK 头文件编译核对）：
    private const int LogfileLoggerNameOffset = 8;
    private const int LogfileProcessTraceModeOffset = 28;
    private const int LogfileEventRecordCallbackOffset = 424;
    private const int LogfileStructSize = 448;

    // EVENT_RECORD (x64, 112 字节) 字段偏移：
    private const int RecordTimeStampOffset = 16;       // EventHeader.TimeStamp (FILETIME)
    private const int RecordProviderIdOffset = 24;      // EventHeader.ProviderId (GUID)
    private const int RecordEventIdOffset = 40;         // EventHeader.EventDescriptor.Id (USHORT)
    private const int RecordUserDataLengthOffset = 86;  // USHORT
    private const int RecordUserDataOffset = 96;        // PVOID

    [StructLayout(LayoutKind.Sequential)]
    internal struct WNODE_HEADER
    {
        public uint BufferSize;
        public uint ProviderId;
        public ulong HistoricalContext;
        public long TimeStamp;
        public Guid Guid;
        public uint ClientContext;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct EVENT_TRACE_PROPERTIES
    {
        public WNODE_HEADER Wnode;
        public uint BufferSize;
        public uint MinimumBuffers;
        public uint MaximumBuffers;
        public uint MaximumFileSize;
        public uint LogFileMode;
        public uint FlushTimer;
        public uint EnableFlags;
        public int AgeLimit; // union { AgeLimit; FlushThreshold; }，查询结果里通常为 0
        public uint NumberOfBuffers;
        public uint FreeBuffers;
        public uint EventsLost;
        public uint BuffersWritten;
        public uint LogBuffersLost;
        public uint RealTimeBuffersLost;
        public IntPtr LoggerThreadId;
        public uint LogFileNameOffset;
        public uint LoggerNameOffset;
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void EventRecordCallback(IntPtr recordPtr);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint StartTraceW(out ulong sessionHandle, string sessionName, IntPtr properties);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint ControlTraceW(ulong sessionHandle, string? sessionName, IntPtr properties, uint controlCode);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint EnableTraceEx2(
        ulong traceHandle,
        ref Guid providerId,
        uint controlCode,
        byte level,
        ulong matchAnyKeyword,
        ulong matchAllKeyword,
        uint timeout,
        IntPtr enableParameters);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern ulong OpenTraceW(IntPtr logfile);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint ProcessTrace(ulong[] handleArray, uint handleCount, IntPtr startTime, IntPtr endTime);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern uint CloseTrace(ulong traceHandle);

    private readonly Action<int, byte[], long> _onPacket;
    private readonly ILog _log;
    private readonly object _gate = new();
    private readonly object _controlLock = new();

    private IntPtr _propsBuffer;
    private int _propsSize;
    private int _nameBytes;
    private IntPtr _nameBuffer;
    private IntPtr _logfileBuffer;
    private ulong _sessionHandle;
    private ulong _traceHandle;
    private EventRecordCallback? _callback;
    private Thread? _worker;
    private Thread? _flusher;
    private ManualResetEventSlim? _flushStop;
    private bool _started;
    private long _receivedRecords;
    private long _callbackErrors;

    /// <summary>onPacket(kind, packet, eventTimeStampFileTime)。回调在 ETW 线程上执行，必须立即返回。</summary>
    public BthPortEtwSession(Action<int, byte[], long> onPacket, ILog log)
    {
        _onPacket = onPacket;
        _log = log;
        if (Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() != 120 || Marshal.SizeOf<WNODE_HEADER>() != 48)
            throw new InvalidOperationException("EVENT_TRACE_PROPERTIES 结构布局与本机 x64 预期不符。");
    }

    public long ReceivedRecords => Interlocked.Read(ref _receivedRecords);
    public long CallbackErrors => Interlocked.Read(ref _callbackErrors);
    public bool IsStarted { get { lock (_gate) return _started; } }

    /// <summary>
    /// 解析 Event 402 的原始 UserData：kind 在 byte3，长度在 bytes4..8（LE32），包体从 byte8 开始。
    /// </summary>
    public static bool TryParseUserData(ReadOnlySpan<byte> userData, out int kind, out byte[] packet)
    {
        kind = 0;
        packet = Array.Empty<byte>();
        if (userData.Length < 8) return false;
        kind = userData[3];
        var declared = (uint)(userData[4] | (userData[5] << 8) | (userData[6] << 16) | (userData[7] << 24));
        if (declared == 0 || declared > (uint)(userData.Length - 8)) return false;
        packet = userData.Slice(8, (int)declared).ToArray();
        return true;
    }

    /// <summary>
    /// 查询是否有同名实时会话在运行：true=运行中，false=未运行，null=无权查询（会话由管理员进程启动时，普通权限查询会返回拒绝访问）。
    /// </summary>
    public static bool? IsSessionRunning()
    {
        var nameBytes = (SessionName.Length + 1) * 2;
        var total = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>() + nameBytes * 2;
        var buffer = Marshal.AllocHGlobal(total);
        try
        {
            unsafe { NativeMemory.Clear((void*)buffer, (nuint)total); }
            Marshal.WriteInt32(buffer, 0, total); // Wnode.BufferSize
            var status = ControlTraceW(0, SessionName, buffer, EventTraceControlQuery);
            if (status == ErrorSuccess) return true;
            // 会话由管理员进程创建时，普通权限调用者可能收到 ERROR_ACCESS_DENIED。
            return status == ErrorAccessDenied ? null : false;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started) return;
            try
            {
                StartCore();
                _started = true;
            }
            catch
            {
                CleanupFailedStart();
                throw;
            }
        }
    }

    private void StartCore()
    {
        var propsSize = Marshal.SizeOf<EVENT_TRACE_PROPERTIES>();
        var nameChars = SessionName.Length + 1;
        _nameBytes = nameChars * 2;
        _propsSize = propsSize + _nameBytes * 2; // LoggerName 槽 + LogFileName 槽
        _propsBuffer = Marshal.AllocHGlobal(_propsSize);
        unsafe { NativeMemory.Clear((void*)_propsBuffer, (nuint)_propsSize); }

        var props = new EVENT_TRACE_PROPERTIES
        {
            Wnode = new WNODE_HEADER { BufferSize = (uint)_propsSize, Flags = WnodeFlagTracedGuid },
            BufferSize = SessionBufferSizeKb,
            MinimumBuffers = SessionMinimumBuffers,
            MaximumBuffers = SessionMaximumBuffers,
            LogFileMode = EventTraceRealTimeMode,
            FlushTimer = SessionFlushTimerSeconds,
            LoggerNameOffset = (uint)propsSize,
            LogFileNameOffset = (uint)(propsSize + _nameBytes),
        };
        Marshal.StructureToPtr(props, _propsBuffer, false);
        Marshal.Copy(SessionName.ToCharArray(), 0, IntPtr.Add(_propsBuffer, propsSize), SessionName.Length);

        // 只清理同名残留会话（唯一会话名，不会动别的会话）。
        ControlTraceW(0, SessionName, _propsBuffer, EventTraceControlStop);

        var status = StartTraceW(out _sessionHandle, SessionName, _propsBuffer);
        if (status == ErrorAlreadyExists)
        {
            ControlTraceW(0, SessionName, _propsBuffer, EventTraceControlStop);
            status = StartTraceW(out _sessionHandle, SessionName, _propsBuffer);
        }
        if (status != ErrorSuccess)
            throw new InvalidOperationException($"StartTraceW 失败: Win32={status}（需要管理员权限；会话名 {SessionName}）");

        var provider = ProviderId;
        var enable = EnableTraceEx2(_sessionHandle, ref provider, EventControlCodeEnableProvider,
            TraceLevelVerbose, HciRawKeyword, 0, 0, IntPtr.Zero);
        if (enable != ErrorSuccess)
            throw new InvalidOperationException($"EnableTraceEx2 失败: Win32={enable}（provider {ProviderId}）");

        _callback = OnEventRecord;
        _nameBuffer = Marshal.StringToHGlobalUni(SessionName);
        _logfileBuffer = Marshal.AllocHGlobal(LogfileStructSize);
        unsafe { NativeMemory.Clear((void*)_logfileBuffer, LogfileStructSize); }
        Marshal.WriteIntPtr(_logfileBuffer, LogfileLoggerNameOffset, _nameBuffer);
        var mode = (int)(ProcessTraceModeRealTime | ProcessTraceModeEventRecord);
        Marshal.WriteInt32(_logfileBuffer, LogfileProcessTraceModeOffset, mode);
        var callbackPtr = Marshal.GetFunctionPointerForDelegate(_callback);
        Marshal.WriteIntPtr(_logfileBuffer, LogfileEventRecordCallbackOffset, callbackPtr);

        _traceHandle = OpenTraceW(_logfileBuffer);
        if (_traceHandle == 0 || _traceHandle == ulong.MaxValue)
        {
            var error = Marshal.GetLastWin32Error();
            _traceHandle = 0;
            throw new InvalidOperationException($"OpenTraceW 失败: Win32={error}");
        }

        var traceHandle = _traceHandle;
        _flushStop = new ManualResetEventSlim(false);
        _worker = new Thread(() =>
        {
            var handles = new[] { traceHandle };
            ProcessTrace(handles, 1, IntPtr.Zero, IntPtr.Zero);
        })
        {
            IsBackground = true,
            Name = "xiaomi-remote-etw",
        };
        _flusher = new Thread(FlushLoop)
        {
            IsBackground = true,
            Name = "xiaomi-remote-etw-flush",
        };
        _worker.Start();
        _flusher.Start();
    }

    private void CleanupFailedStart()
    {
        if (_propsBuffer != IntPtr.Zero)
        {
            ControlTraceW(0, SessionName, _propsBuffer, EventTraceControlStop);
        }
        FreeNativeBuffers();
        _sessionHandle = 0;
        _traceHandle = 0;
        _callback = null;
        _started = false;
    }

    private void FlushLoop()
    {
        var stop = _flushStop;
        if (stop is null) return;
        while (!stop.Wait(FlushIntervalMs))
        {
            uint status;
            lock (_controlLock)
            {
                if (_propsBuffer == IntPtr.Zero) break;
                ResetControlBuffer();
                status = ControlTraceW(_sessionHandle, null, _propsBuffer, EventTraceControlFlush);
            }
            if (status != ErrorSuccess) break;
        }
    }

    /// <summary>在 _controlLock 内调用：清空属性缓冲并只设置 Wnode.BufferSize，供 FLUSH/QUERY/STOP 使用。</summary>
    private void ResetControlBuffer()
    {
        unsafe { NativeMemory.Clear((void*)_propsBuffer, (nuint)_propsSize); }
        Marshal.WriteInt32(_propsBuffer, 0, _propsSize); // Wnode.BufferSize
    }

    /// <summary>查询会话累计丢失计数（EventsLost, RealTimeBuffersLost）；会话未运行为 null。</summary>
    public (uint EventsLost, uint RealTimeBuffersLost)? QueryStats()
    {
        lock (_gate)
        {
            if (!_started) return null;
            lock (_controlLock)
            {
                if (_propsBuffer == IntPtr.Zero) return null;
                ResetControlBuffer();
                var status = ControlTraceW(0, SessionName, _propsBuffer, EventTraceControlQuery);
                if (status != ErrorSuccess) return null;
                var props = Marshal.PtrToStructure<EVENT_TRACE_PROPERTIES>(_propsBuffer);
                return (props.EventsLost, props.RealTimeBuffersLost);
            }
        }
    }

    private void OnEventRecord(IntPtr recordPtr)
    {
        try
        {
            if (recordPtr == IntPtr.Zero) return;

            var provider = Marshal.PtrToStructure<Guid>(IntPtr.Add(recordPtr, RecordProviderIdOffset));
            if (provider != ProviderId) return;
            if (Marshal.ReadInt16(recordPtr, RecordEventIdOffset) != EventIdPacket) return;

            var length = (ushort)Marshal.ReadInt16(recordPtr, RecordUserDataLengthOffset);
            var userDataPtr = Marshal.ReadIntPtr(recordPtr, RecordUserDataOffset);
            if (userDataPtr == IntPtr.Zero || length < 8) return;

            Interlocked.Increment(ref _receivedRecords);

            var userData = new byte[length];
            Marshal.Copy(userDataPtr, userData, 0, length);
            if (!TryParseUserData(userData, out var kind, out var packet)) return;

            var timestamp = Marshal.ReadInt64(recordPtr, RecordTimeStampOffset);
            _onPacket(kind, packet, timestamp);
        }
        catch
        {
            Interlocked.Increment(ref _callbackErrors);
        }
    }

    /// <summary>停止会话并等待处理线程退出（幂等）。</summary>
    public void Stop()
    {
        Thread? worker;
        Thread? flusher;
        lock (_gate)
        {
            if (!_started) return;
            _started = false;
            _flushStop?.Set();
            flusher = _flusher;
            _flusher = null;
            worker = _worker;
            _worker = null;
        }

        flusher?.Join(1500);

        if (_propsBuffer != IntPtr.Zero)
        {
            lock (_controlLock)
            {
                ResetControlBuffer();
                ControlTraceW(0, SessionName, _propsBuffer, EventTraceControlStop);
            }
        }

        var exited = worker?.Join(3000) ?? true;
        if (!exited)
        {
            _log.Warn("ETW 处理线程未在 3 秒内退出；为避免访问已释放内存，本次不释放原生缓冲。");
            return;
        }

        if (_traceHandle != 0)
        {
            CloseTrace(_traceHandle);
            _traceHandle = 0;
        }

        lock (_gate)
        {
            _flushStop?.Dispose();
            _flushStop = null;
            FreeNativeBuffers();
            _callback = null;
            _sessionHandle = 0;
        }
    }

    private void FreeNativeBuffers()
    {
        if (_logfileBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_logfileBuffer); _logfileBuffer = IntPtr.Zero; }
        if (_nameBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_nameBuffer); _nameBuffer = IntPtr.Zero; }
        if (_propsBuffer != IntPtr.Zero) { Marshal.FreeHGlobal(_propsBuffer); _propsBuffer = IntPtr.Zero; _propsSize = 0; }
    }

    public void Dispose() => Stop();
}
