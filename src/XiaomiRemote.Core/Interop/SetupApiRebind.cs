using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace XiaomiRemote.Core.Interop;

public sealed record RebindOutcome(string InstanceId, string Description, string InfFileName, bool NeedReboot);

/// <summary>
/// 用 SetupAPI 枚举在场设备实例，并按设备实例 ID 调 newdev.dll!DiInstallDevice 改绑/恢复驱动。
/// 只针对具体实例安装，不使用会连坐同型号设备的 UpdateDriverForPlugAndPlayDevices。
/// </summary>
public static class SetupApiRebind
{
    private const uint DIGCF_PRESENT = 0x2;
    private const uint DIGCF_ALLCLASSES = 0x4;

    // 本机/参考实现实测：类驱动列表（含 keyboard.inf + input.inf）用 2；
    // 兼容列表（1）为空，且 Rust windows crate 的 SPDIT_CLASSDRIVER 常量与实测不符。
    internal const uint SpditClassDriver = 2;

    // ---- 以下结构体布局已用 Windows SDK 头文件在 x64 上用 cl 编译核对 ----

    [StructLayout(LayoutKind.Sequential)]
    internal struct SP_DEVINFO_DATA
    {
        public uint cbSize;
        public Guid ClassGuid;
        public uint DevInst;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SP_DRVINFO_DATA_V2_W
    {
        public uint cbSize;
        public uint DriverType;
        public IntPtr Reserved;
        // 用 ushort 而不是 char：保证结构体是纯 blittable，P/Invoke 直接钉住内存而不做字符集转换。
        public fixed ushort Description[256];
        public fixed ushort MfgName[256];
        public fixed ushort ProviderName[256];
        public long DriverDate;
        public ulong DriverVersion;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal unsafe struct SP_DRVINFO_DETAIL_DATA_W
    {
        public uint cbSize;
        // FILETIME 在原生布局里是 4 字节对齐（偏移 4），拆成两个 uint 保持偏移一致。
        public uint InfDateLow;
        public uint InfDateHigh;
        public uint CompatIDsOffset;
        public uint CompatIDsLength;
        public IntPtr Reserved;
        public fixed ushort SectionName[256];
        public fixed ushort InfFileName[260];
        public fixed ushort DrvDescription[256];
        public fixed ushort HardwareID[1];
    }

    static SetupApiRebind()
    {
        EnsureStructLayouts();
    }

    internal static void EnsureStructLayouts()
    {
        if (Marshal.SizeOf<SP_DEVINFO_DATA>() != 32 ||
            Marshal.SizeOf<SP_DRVINFO_DATA_V2_W>() != 1568 ||
            Marshal.SizeOf<SP_DRVINFO_DETAIL_DATA_W>() != 1584)
        {
            throw new InvalidOperationException("SetupAPI 结构体布局与本机 x64 预期不符。");
        }
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(IntPtr classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr deviceInfoSet, uint memberIndex, ref SP_DEVINFO_DATA deviceInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInstanceIdW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        StringBuilder deviceInstanceId,
        uint deviceInstanceIdSize,
        out uint requiredSize);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiBuildDriverInfoList(IntPtr deviceInfoSet, ref SP_DEVINFO_DATA deviceInfoData, uint driverType);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiEnumDriverInfoW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        uint driverType,
        uint memberIndex,
        ref SP_DRVINFO_DATA_V2_W driverInfoData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDriverInfoDetailW(
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref SP_DRVINFO_DATA_V2_W driverInfoData,
        IntPtr driverInfoDetailData,
        uint driverInfoDetailDataSize,
        out uint requiredSize);

    [DllImport("newdev.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool DiInstallDevice(
        IntPtr hwndParent,
        IntPtr deviceInfoSet,
        ref SP_DEVINFO_DATA deviceInfoData,
        ref SP_DRVINFO_DATA_V2_W driverInfoData,
        uint flags,
        out int needReboot);

    private static bool IsInvalidHandle(IntPtr handle) => handle == IntPtr.Zero || handle == new IntPtr(-1);

    /// <summary>枚举当前在场的所有设备实例 ID（HID\...、USB\...、BTH\... 等）。</summary>
    public static List<string> EnumeratePresentInstanceIds()
    {
        var list = new List<string>();
        var set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (IsInvalidHandle(set))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetClassDevsW 失败");
        try
        {
            var cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>();
            for (uint index = 0; ; index++)
            {
                var data = new SP_DEVINFO_DATA { cbSize = cbSize };
                if (!SetupDiEnumDeviceInfo(set, index, ref data)) break;
                var sb = new StringBuilder(512);
                if (SetupDiGetDeviceInstanceIdW(set, ref data, sb, (uint)sb.Capacity, out _))
                    list.Add(sb.ToString());
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return list;
    }

    /// <summary>
    /// 针对单个设备实例安装驱动：
    /// generic=true → input.inf / "HID-compliant device"（消除原生键盘按键）；
    /// generic=false → keyboard.inf / "HID Keyboard Device"（恢复原生键盘）。
    /// </summary>
    public static RebindOutcome InstallDriver(string instanceId, bool generic)
    {
        var set = SetupDiGetClassDevsW(IntPtr.Zero, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
        if (IsInvalidHandle(set))
            throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiGetClassDevsW 失败");
        try
        {
            if (!TryFindDeviceInfo(set, instanceId, out var info))
                throw new InvalidOperationException($"设备实例不在场或未找到: {instanceId}");

            if (!SetupDiBuildDriverInfoList(set, ref info, SpditClassDriver))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "SetupDiBuildDriverInfoList 失败");

            if (!TryFindDriver(set, ref info, generic, out var drv, out var desc, out var inf, out var seen))
            {
                var target = generic ? "input.inf / HID-compliant device" : "keyboard.inf / HID Keyboard Device";
                throw new InvalidOperationException(
                    $"在类驱动列表中找不到目标驱动（{target}）。已枚举: [{string.Join("; ", seen)}]");
            }

            if (!DiInstallDevice(IntPtr.Zero, set, ref info, ref drv, 0, out var needReboot))
                throw new Win32Exception(Marshal.GetLastWin32Error(), $"DiInstallDevice 失败（{inf} / {desc}）");

            return new RebindOutcome(instanceId, desc, inf, needReboot != 0);
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    private static bool TryFindDeviceInfo(IntPtr set, string instanceId, out SP_DEVINFO_DATA found)
    {
        var cbSize = (uint)Marshal.SizeOf<SP_DEVINFO_DATA>();
        for (uint index = 0; ; index++)
        {
            var data = new SP_DEVINFO_DATA { cbSize = cbSize };
            if (!SetupDiEnumDeviceInfo(set, index, ref data)) break;
            var sb = new StringBuilder(512);
            if (SetupDiGetDeviceInstanceIdW(set, ref data, sb, (uint)sb.Capacity, out _)
                && sb.ToString().Equals(instanceId, StringComparison.OrdinalIgnoreCase))
            {
                found = data;
                return true;
            }
        }
        found = default;
        return false;
    }

    private static unsafe bool TryFindDriver(
        IntPtr set,
        ref SP_DEVINFO_DATA info,
        bool generic,
        out SP_DRVINFO_DATA_V2_W found,
        out string foundDesc,
        out string foundInf,
        out List<string> seen)
    {
        var drvSize = (uint)Marshal.SizeOf<SP_DRVINFO_DATA_V2_W>();
        seen = new List<string>();
        // 两轮：先优先精确匹配 INF 文件名，再退回按驱动描述匹配。
        for (var pass = 0; pass < 2; pass++)
        {
            for (uint index = 0; ; index++)
            {
                var drv = new SP_DRVINFO_DATA_V2_W { cbSize = drvSize };
                if (!SetupDiEnumDriverInfoW(set, ref info, SpditClassDriver, index, ref drv))
                    break;

                var (inf, detailDesc) = GetDriverDetail(set, ref info, ref drv);
                var desc = string.IsNullOrWhiteSpace(detailDesc)
                    ? GetFixedString(drv.Description, 256)
                    : detailDesc;
                if (string.IsNullOrWhiteSpace(desc)) desc = generic ? "HID-compliant device" : "HID Keyboard Device";
                if (pass == 0)
                {
                    var infName = Path.GetFileName(inf);
                    seen.Add($"{infName} / {desc}");
                }

                bool match;
                if (pass == 0)
                {
                    var infName = Path.GetFileName(inf);
                    match = generic
                        ? infName.Equals("input.inf", StringComparison.OrdinalIgnoreCase)
                        : infName.Equals("keyboard.inf", StringComparison.OrdinalIgnoreCase);
                }
                else
                {
                    match = generic
                        ? desc.Equals("HID-compliant device", StringComparison.OrdinalIgnoreCase)
                        : desc.Equals("HID Keyboard Device", StringComparison.OrdinalIgnoreCase);
                }

                if (match)
                {
                    found = drv;
                    foundDesc = desc;
                    foundInf = inf;
                    return true;
                }
            }
        }

        found = default;
        foundDesc = string.Empty;
        foundInf = string.Empty;
        return false;
    }

    private static unsafe (string InfFileName, string Description) GetDriverDetail(
        IntPtr set, ref SP_DEVINFO_DATA info, ref SP_DRVINFO_DATA_V2_W drv)
    {
        SetupDiGetDriverInfoDetailW(set, ref info, ref drv, IntPtr.Zero, 0, out var required);
        if (required == 0) return (string.Empty, string.Empty);

        var detailSize = (uint)Marshal.SizeOf<SP_DRVINFO_DETAIL_DATA_W>();
        var size = Math.Max(required, detailSize);
        var buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            NativeMemory.Clear((void*)buffer, (nuint)size);
            Marshal.WriteInt32(buffer, 0, (int)detailSize); // cbSize
            if (!SetupDiGetDriverInfoDetailW(set, ref info, ref drv, buffer, size, out _))
                return (string.Empty, string.Empty);
            var detail = (SP_DRVINFO_DETAIL_DATA_W*)buffer;
            var inf = GetFixedString(detail->InfFileName, 260);
            var desc = GetFixedString(detail->DrvDescription, 256);
            return (inf, desc);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static unsafe string GetFixedString(ushort* p, int maxChars)
    {
        var length = 0;
        while (length < maxChars && p[length] != 0) length++;
        return new string((char*)p, 0, length);
    }
}
