using System.Text;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Security.Cryptography;

namespace XiaomiRemote.Gui.Services;

/// <summary>遥控器 GATT 信息读取结果（读不到的字段为 null）。</summary>
public sealed class GattInfo
{
    public string? DeviceName { get; set; }
    public bool? Connected { get; set; }
    public string? Model { get; set; }
    public string? Firmware { get; set; }
    public string? Manufacturer { get; set; }
    public int? BatteryPercent { get; set; }
    public string? BatteryError { get; set; }
    public string? Error { get; set; }
}

/// <summary>
/// 用 WinRT GATT 读取遥控器信息：设备名/连接状态、设备信息服务 DIS(0x180A) 的型号/固件/厂商、
/// 电池服务(0x180F)的电量特征(0x2A19)。普通权限即可，与后台 run（ETW 管线）共存已实测。
/// 遥控器休眠时 GATT 操作会失败/超时，调用方给出“按任意键唤醒”的提示。
/// 注意：WinRT 的服务类型名是 GattDeviceService（不是 GattService）。
/// </summary>
public static class GattInfoReader
{
    private static readonly Guid DisService = new("0000180a-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryService = new("0000180f-0000-1000-8000-00805f9b34fb");
    private static readonly Guid ModelNumberChar = new("00002a24-0000-1000-8000-00805f9b34fb");
    private static readonly Guid FirmwareRevChar = new("00002a26-0000-1000-8000-00805f9b34fb");
    private static readonly Guid ManufacturerChar = new("00002a29-0000-1000-8000-00805f9b34fb");
    private static readonly Guid BatteryLevelChar = new("00002a19-0000-1000-8000-00805f9b34fb");

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(8);

    public static async Task<GattInfo> ReadAsync(ulong address)
    {
        var core = ReadCoreAsync(address);
        var done = await Task.WhenAny(core, Task.Delay(Timeout));
        if (done != core)
            return new GattInfo { Error = "读取超时（遥控器可能已休眠，按任意键唤醒后点“刷新”）" };
        try
        {
            return await core;
        }
        catch (Exception ex)
        {
            return new GattInfo { Error = ex.Message };
        }
    }

    private static async Task<GattInfo> ReadCoreAsync(ulong address)
    {
        var info = new GattInfo();
        var device = await BluetoothLEDevice.FromBluetoothAddressAsync(address);
        if (device is null)
        {
            info.Error = "找不到蓝牙设备（未配对或超出范围）";
            return info;
        }

        using (device)
        {
            info.DeviceName = string.IsNullOrWhiteSpace(device.Name) ? null : device.Name;
            info.Connected = device.ConnectionStatus == BluetoothConnectionStatus.Connected;

            // 设备信息服务 DIS 0x180A：型号 2A24 / 固件 2A26 / 厂商 2A29
            try
            {
                var disResult = await device.GetGattServicesForUuidAsync(DisService);
                if (disResult.Services.Count > 0)
                {
                    var dis = disResult.Services[0];
                    info.Model = await ReadTextAsync(dis, ModelNumberChar);
                    info.Firmware = await ReadTextAsync(dis, FirmwareRevChar);
                    info.Manufacturer = await ReadTextAsync(dis, ManufacturerChar);
                }
            }
            catch
            {
                // DIS 不可读不影响其他信息
            }

            // 电池服务 0x180F：电量特征 2A19（uint8 0..100）
            try
            {
                var batResult = await device.GetGattServicesForUuidAsync(BatteryService);
                if (batResult.Services.Count > 0)
                {
                    var bat = batResult.Services[0];
                    var chars = await bat.GetCharacteristicsForUuidAsync(BatteryLevelChar);
                    if (chars.Characteristics.Count > 0)
                    {
                        var read = await chars.Characteristics[0].ReadValueAsync();
                        if (read.Status == GattCommunicationStatus.Success)
                        {
                            CryptographicBuffer.CopyToByteArray(read.Value, out var bytes);
                            if (bytes.Length > 0)
                                info.BatteryPercent = Math.Clamp((int)bytes[0], 0, 100);
                        }
                        else
                        {
                            info.BatteryError = read.Status.ToString();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                info.BatteryError = ex.Message;
            }
        }

        return info;
    }

    private static async Task<string?> ReadTextAsync(GattDeviceService service, Guid charUuid)
    {
        var chars = await service.GetCharacteristicsForUuidAsync(charUuid);
        if (chars.Characteristics.Count == 0) return null;
        var read = await chars.Characteristics[0].ReadValueAsync();
        if (read.Status != GattCommunicationStatus.Success) return null;
        CryptographicBuffer.CopyToByteArray(read.Value, out var bytes);
        if (bytes.Length == 0) return null;
        var text = Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }
}
