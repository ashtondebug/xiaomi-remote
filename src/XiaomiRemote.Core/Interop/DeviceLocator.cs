using Microsoft.Win32;

namespace XiaomiRemote.Core.Interop;

public enum DriverBinding
{
    Unknown,
    Native,
    Generic,
}

public sealed record RemoteDeviceInfo(
    string InstanceId,
    string? DriverKey,
    string? InfPath,
    string? Service,
    string? DriverDesc,
    DriverBinding Binding)
{
    public string BindingText => Binding switch
    {
        DriverBinding.Generic => "通用 HID (input.inf)",
        DriverBinding.Native => "原生键盘 (keyboard.inf / kbdhid)",
        _ => "未知驱动",
    };
}

/// <summary>
/// 按设备实例 ID 特征（HID\ 开头 + 型号串 + 蓝牙地址）定位遥控器的键盘子设备，
/// 并从注册表读取当前绑定的 INF/服务以判断是原生 keyboard.inf/kbdhid 还是通用 input.inf。
/// 只读，不需要管理员权限。
/// </summary>
public static class DeviceLocator
{
    private const string EnumRoot = @"SYSTEM\CurrentControlSet\Enum\";
    private const string ClassRoot = @"SYSTEM\CurrentControlSet\Control\Class\";

    public static IReadOnlyList<RemoteDeviceInfo> FindKeyboards(string? hardwareIdContains, string? bluetoothAddress = null)
    {
        var marker = (hardwareIdContains ?? string.Empty).Trim();
        var address = StripAddressSeparators(bluetoothAddress);
        var result = new List<RemoteDeviceInfo>();
        foreach (var id in SetupApiRebind.EnumeratePresentInstanceIds())
        {
            // 只认 HID 子设备：BTHLEDEVICE 服务实例本来就属 HIDClass，会漏掉键盘子设备。
            if (!id.StartsWith(@"HID\", StringComparison.OrdinalIgnoreCase)) continue;
            if (marker.Length > 0 && !id.Contains(marker, StringComparison.OrdinalIgnoreCase)) continue;
            if (address.Length > 0 && !id.Contains(address, StringComparison.OrdinalIgnoreCase)) continue;
            result.Add(Describe(id));
        }
        return result;
    }

    public static RemoteDeviceInfo Describe(string instanceId)
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);

        string? driverKey, enumService = null;
        using (var enumKey = hklm.OpenSubKey(EnumRoot + instanceId, writable: false))
        {
            driverKey = enumKey?.GetValue("Driver", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            enumService = enumKey?.GetValue("Service", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }

        string? infPath = null, service = null, driverDesc = null;
        if (!string.IsNullOrEmpty(driverKey))
        {
            using var classKey = hklm.OpenSubKey(ClassRoot + driverKey, writable: false);
            infPath = classKey?.GetValue("InfPath", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            service = classKey?.GetValue("Service", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
            driverDesc = classKey?.GetValue("DriverDesc", null, RegistryValueOptions.DoNotExpandEnvironmentNames) as string;
        }
        if (string.IsNullOrWhiteSpace(service)) service = enumService;

        return new RemoteDeviceInfo(instanceId, driverKey, infPath, service, driverDesc, Classify(infPath, service));
    }

    public static DriverBinding Classify(string? infPath, string? service)
    {
        var inf = Path.GetFileName((infPath ?? string.Empty).Trim());
        if (inf.Equals("input.inf", StringComparison.OrdinalIgnoreCase)) return DriverBinding.Generic;
        if (inf.Equals("keyboard.inf", StringComparison.OrdinalIgnoreCase)) return DriverBinding.Native;
        if (string.Equals(service?.Trim(), "kbdhid", StringComparison.OrdinalIgnoreCase)) return DriverBinding.Native;
        return DriverBinding.Unknown;
    }

    private static string StripAddressSeparators(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return string.Empty;
        return new string(text.Where(c => c != ':' && c != '-' && !char.IsWhiteSpace(c)).ToArray());
    }
}
