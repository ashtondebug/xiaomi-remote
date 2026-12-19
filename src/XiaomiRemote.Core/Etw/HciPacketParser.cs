namespace XiaomiRemote.Core.Etw;

/// <summary>一条 L2CAP/ATT 帧（只保留需要的字段）。</summary>
public sealed class AttFrame
{
    public required ushort Connection { get; init; }
    public required byte Opcode { get; init; }
    public required ushort Attribute { get; init; }
    public required byte[] Payload { get; init; }
    public required bool Truncated { get; init; }

    public bool IsNotification => Opcode is HciPacketParser.AttNotify or HciPacketParser.AttIndicate;
}

/// <summary>解析 BthPort ETW Event 402 里的 HCI ACL → L2CAP → ATT 帧，以及连接/断开 HCI 事件。</summary>
public static class HciPacketParser
{
    public const byte AttNotify = 0x1B;
    public const byte AttIndicate = 0x1D;
    private const ushort L2capCidAtt = 4;

    public static ushort ReadU16(ReadOnlySpan<byte> s) => (ushort)(s[0] | (s[1] << 8));

    public static AttFrame? TryParseAtt(ReadOnlySpan<byte> packet)
    {
        if (packet.Length < 8) return null;

        var header = ReadU16(packet);
        var connection = (ushort)(header & 0x0FFF);
        if (connection > 0x0EFF) return null;
        if ((header & 0xD000) != 0) return null;

        var aclLen = ReadU16(packet[2..]);
        var l2capLen = ReadU16(packet[4..]);
        var cid = ReadU16(packet[6..]);
        if (aclLen != l2capLen + 4 || cid != L2capCidAtt) return null;

        var att = packet[8..];
        if (att.Length == 0 || att.Length > l2capLen) return null;

        var opcode = att[0];
        if (opcode is AttNotify or AttIndicate)
        {
            if (att.Length < 3) return null;
            var attribute = ReadU16(att[1..]);
            var truncated = l2capLen > 3 && att.Length == 3;
            if (truncated)
            {
                // 系统脱敏时只保留 3 字节 ATT 头；已知形状的 l2capLen 才接受（fail-closed）。
                if (l2capLen is not (4 or 5 or 6 or 11)) return null;
                return new AttFrame
                {
                    Connection = connection,
                    Opcode = opcode,
                    Attribute = attribute,
                    Payload = Array.Empty<byte>(),
                    Truncated = true,
                };
            }

            var valueLen = l2capLen - 3;
            if (att.Length < 3 + valueLen) return null;
            return new AttFrame
            {
                Connection = connection,
                Opcode = opcode,
                Attribute = attribute,
                Payload = att.Slice(3, valueLen).ToArray(),
                Truncated = false,
            };
        }

        if (att.Length < l2capLen) return null;
        return new AttFrame
        {
            Connection = connection,
            Opcode = opcode,
            Attribute = 0,
            Payload = att.Slice(1, l2capLen - 1).ToArray(),
            Truncated = false,
        };
    }

    /// <summary>
    /// HCI Disconnection Complete：标准事件布局 [0x05, 0x04, status=0, handle lo, handle hi, reason]。
    /// 返回 true 表示该包是断开事件（并给出句柄与原因码）。
    /// </summary>
    public static bool TryParseDisconnection(ReadOnlySpan<byte> packet, out ushort connection, out byte? reason)
    {
        connection = 0;
        reason = null;
        if (packet.Length < 5 || packet[0] != 0x05 || packet[1] != 0x04 || packet[2] != 0x00) return false;
        connection = (ushort)(ReadU16(packet[3..]) & 0x0FFF);
        if (packet.Length >= 6) reason = packet[5];
        return true;
    }

    /// <summary>
    /// LE Connection Complete（子事件 0x0E/0x0A，status=0）→（连接句柄，6 字节 LE 对端地址转成显示序 u64）。
    /// 同时兼容标准 HCI 事件（[3E, plen, subevent, status, handle...]）与 BthPort 省略参数长度字段的布局
    /// （[3E, subevent, status, handle...]）。
    /// </summary>
    public static bool TryParseLeConnectionComplete(ReadOnlySpan<byte> packet, out ushort connection, out ulong address)
    {
        connection = 0;
        address = 0;
        if (packet.Length < 11 || packet[0] != 0x3E) return false;

        // 标准布局：[0]=0x3E, [1]=参数长度(0x13/0x1F), [2]=子事件 0x0E/0x0A, [3]=status, [4..6]=handle,
        //           [6]=role, [7]=addr_type, [8..14]=addr(LE)
        if (packet.Length >= 14 && packet[2] is 0x0E or 0x0A && packet[3] == 0x00 && packet[1] != 0x0E && packet[1] != 0x0A)
        {
            connection = (ushort)(ReadU16(packet[4..]) & 0x0FFF);
            address = ReadLeAddress(packet.Slice(8, 6));
            return true;
        }

        // BthPort 省略参数长度的布局：[0]=0x3E, [1]=子事件, [2]=status, [3..5]=handle, [5]=role, [6..12]=addr(LE)
        if (packet[1] is 0x0E or 0x0A && packet[2] == 0x00)
        {
            connection = (ushort)(ReadU16(packet[3..]) & 0x0FFF);
            address = ReadLeAddress(packet.Slice(6, 6));
            return true;
        }

        return false;
    }

    private static ulong ReadLeAddress(ReadOnlySpan<byte> b)
    {
        ulong value = 0;
        for (var i = 5; i >= 0; i--) value = (value << 8) | b[i];
        return value;
    }
}
