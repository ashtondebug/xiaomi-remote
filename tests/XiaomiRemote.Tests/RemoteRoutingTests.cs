using XiaomiRemote.Core.Diagnostics;
using XiaomiRemote.Core.Etw;
using XiaomiRemote.Core.Input;
using Xunit;

namespace XiaomiRemote.Tests;

public class RemoteRoutingTests
{
    private const ulong TargetAddress = 0xA842A7A0B0A0UL;
    private const ushort ReportAttr = 0x002E;
    private const int HciEvent = RemotePacketRouter.KindHciEvent;
    private const int AclData = 3;

    private static RemotePacketRouter NewRouter(ulong? target = TargetAddress) =>
        new(target, ReportAttr, NullLog.Instance);

    private static byte[] LeConnCompleteStandard(ushort conn, ulong address)
    {
        var p = new byte[14];
        p[0] = 0x3E; // LE Meta
        p[1] = 0x13; // 参数长度（非 0x0E/0x0A 即可）
        p[2] = 0x0E; // LE Connection Complete
        p[3] = 0x00; // status
        p[4] = (byte)conn;
        p[5] = (byte)(conn >> 8);
        p[6] = 0x01; // role
        p[7] = 0x00; // peer address type
        for (var i = 0; i < 6; i++) p[8 + i] = (byte)(address >> (8 * i));
        return p;
    }

    private static byte[] LeConnCompleteBthPortLayout(ushort conn, ulong address)
    {
        var p = new byte[12];
        p[0] = 0x3E;
        p[1] = 0x0E; // subevent（此处省略参数长度字段）
        p[2] = 0x00; // status
        p[3] = (byte)conn;
        p[4] = (byte)(conn >> 8);
        p[5] = 0x00; // role
        for (var i = 0; i < 6; i++) p[6 + i] = (byte)(address >> (8 * i));
        return p;
    }

    private static byte[] Disconnect(ushort conn, byte reason)
    {
        return new byte[] { 0x05, 0x04, 0x00, (byte)(conn & 0xFF), (byte)(conn >> 8), reason };
    }

    private static byte[] WrapAtt(ushort conn, byte[] att, int? l2capLenOverride = null, int? aclLenOverride = null)
    {
        var l2capLen = l2capLenOverride ?? att.Length;
        var aclLen = aclLenOverride ?? (l2capLen + 4);
        var p = new byte[8 + att.Length];
        var header = (ushort)(conn | 0x2000);
        p[0] = (byte)header;
        p[1] = (byte)(header >> 8);
        p[2] = (byte)aclLen;
        p[3] = (byte)(aclLen >> 8);
        p[4] = (byte)l2capLen;
        p[5] = (byte)(l2capLen >> 8);
        p[6] = 4; // ATT CID
        p[7] = 0;
        att.CopyTo(p, 8);
        return p;
    }

    private static byte[] ReportPacket(ushort conn, ushort attr, byte[] value)
    {
        var att = new byte[3 + value.Length];
        att[0] = 0x1B;
        att[1] = (byte)(attr & 0xFF);
        att[2] = (byte)(attr >> 8);
        value.CopyTo(att, 3);
        return WrapAtt(conn, att);
    }

    private static byte[] KeyboardReport(params ushort[] usages)
    {
        var v = new byte[8];
        for (var i = 0; i < usages.Length && i < 6; i++) v[2 + i] = (byte)usages[i];
        return v;
    }

    [Fact]
    public void BindsByBluetoothAddressThenDispatchesKeyEdges()
    {
        var router = NewRouter();
        var conn = router.Process(LeConnCompleteStandard(0x0200, TargetAddress), HciEvent);
        Assert.Empty(conn.Edges);
        Assert.Equal((ushort)0x0200, router.BoundConnection);

        var down = router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData);
        Assert.Equal(new[] { new KeyEdge(ButtonCatalog.UsageVoice, true) }, down.Edges);

        var up = router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport()), AclData);
        Assert.Equal(new[] { new KeyEdge(ButtonCatalog.UsageVoice, false) }, up.Edges);
    }

    [Fact]
    public void BindsByReportSignatureWithoutConnectionEvent()
    {
        var router = NewRouter();
        var first = router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageUp)), AclData);
        Assert.Equal((ushort)0x0200, router.BoundConnection);
        Assert.Equal(new[] { new KeyEdge(ButtonCatalog.UsageUp, true) }, first.Edges);

        // 其他特征（鼠标 0x18 / 电池 0x1D）与非目标连接都被忽略。
        Assert.Empty(router.Process(ReportPacket(0x0201, 0x0018, KeyboardReport(0x01)), AclData).Edges);
        Assert.Empty(router.Process(ReportPacket(0x0200, 0x001D, new byte[] { 0x5F }), AclData).Edges);
        Assert.Empty(router.Process(ReportPacket(0x0201, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData).Edges);
        Assert.Equal((ushort)0x0200, router.BoundConnection);
    }

    [Fact]
    public void IgnoresNonTargetConnection()
    {
        var router = NewRouter();
        var outcome = router.Process(LeConnCompleteStandard(0x0201, 0x112233445566UL), HciEvent);
        Assert.Empty(outcome.Edges);
        Assert.False(outcome.ReleaseAll);
        Assert.Null(router.BoundConnection);

        var report = router.Process(ReportPacket(0x0201, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData);
        Assert.Empty(report.Edges);
        Assert.Null(router.BoundConnection);
    }

    [Fact]
    public void SupportsBthPortLeConnectionCompleteLayout()
    {
        var router = NewRouter();
        router.Process(LeConnCompleteBthPortLayout(0x0233, TargetAddress), HciEvent);
        Assert.Equal((ushort)0x0233, router.BoundConnection);
    }

    [Fact]
    public void ReconnectRebindsAndRequestsReleaseAll()
    {
        var router = NewRouter();
        router.Process(LeConnCompleteStandard(0x0200, TargetAddress), HciEvent);
        router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData);

        var reconnect = router.Process(LeConnCompleteStandard(0x0240, TargetAddress), HciEvent);
        Assert.True(reconnect.ReleaseAll);
        Assert.Equal((ushort)0x0240, router.BoundConnection);

        // 旧连接的残留报告不再派发。
        Assert.Empty(router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport()), AclData).Edges);

        // 新连接重新建立基线：同一按键再次产生 DOWN。
        var down = router.Process(ReportPacket(0x0240, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData);
        Assert.Equal(new[] { new KeyEdge(ButtonCatalog.UsageVoice, true) }, down.Edges);
    }

    [Fact]
    public void DisconnectRequestsReleaseAllAndUnbinds()
    {
        var router = NewRouter();
        router.Process(LeConnCompleteStandard(0x0200, TargetAddress), HciEvent);
        router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData);

        var outcome = router.Process(Disconnect(0x0200, 0x13), HciEvent);
        Assert.True(outcome.ReleaseAll);
        Assert.Empty(outcome.Edges);
        Assert.Null(router.BoundConnection);
    }

    [Fact]
    public void TruncatedReportUnbindsAndRequestsReleaseAll()
    {
        var router = NewRouter();
        router.Process(LeConnCompleteStandard(0x0200, TargetAddress), HciEvent);
        router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData);

        // 脱敏：只有 3 字节 ATT 头，l2capLen=11（完整通知应为 11 字节）。
        var attHeader = new byte[] { 0x1B, (byte)(ReportAttr & 0xFF), (byte)(ReportAttr >> 8) };
        var truncated = WrapAtt(0x0200, attHeader, l2capLenOverride: 11);
        var outcome = router.Process(truncated, AclData);

        Assert.True(outcome.ReleaseAll);
        Assert.Empty(outcome.Edges);
        Assert.Null(router.BoundConnection);
    }

    [Fact]
    public void EventsLostSetsBaselineForNextReport()
    {
        var router = NewRouter();
        router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData);
        router.HandleEventsLost();

        // 下一份报告里语音键仍按住 → 不重复 DOWN；随后松开正常产生 UP。
        Assert.Empty(router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageVoice)), AclData).Edges);
        Assert.Empty(router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport()), AclData).Edges);

        // 新按下的键正常产生 DOWN。
        var down = router.Process(ReportPacket(0x0200, ReportAttr, KeyboardReport(ButtonCatalog.UsageOk)), AclData);
        Assert.Equal(new[] { new KeyEdge(ButtonCatalog.UsageOk, true) }, down.Edges);
    }

    [Fact]
    public void NonKeyboardEightByteReportShapeIsIgnored()
    {
        var router = NewRouter();
        router.Process(LeConnCompleteStandard(0x0200, TargetAddress), HciEvent);
        var nonKeyboard = new byte[] { 0x00, 0x01, 0x3E, 0x00, 0x00, 0x00, 0x00, 0x00 };
        Assert.Empty(router.Process(ReportPacket(0x0200, ReportAttr, nonKeyboard), AclData).Edges);
    }

    [Fact]
    public void ParsesUserDataLayout()
    {
        var userData = new byte[] { 0x00, 0x22, 0x0D, 0x03, 0x04, 0x00, 0x00, 0x00, 0xAA, 0xBB, 0xCC, 0xDD };
        Assert.True(BthPortEtwSession.TryParseUserData(userData, out var kind, out var packet));
        Assert.Equal(3, kind);
        Assert.Equal(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }, packet);

        Assert.False(BthPortEtwSession.TryParseUserData(new byte[] { 1, 2, 3 }, out _, out _));
        Assert.False(BthPortEtwSession.TryParseUserData(new byte[] { 0, 0, 0, 2, 5, 0, 0, 0, 1, 2 }, out _, out _));
        Assert.False(BthPortEtwSession.TryParseUserData(new byte[] { 0, 0, 0, 2, 0, 0, 0, 0 }, out _, out _));
    }
}
