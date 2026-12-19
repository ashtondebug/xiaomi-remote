using System.Text;
using System.Text.Json;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Security.Cryptography;

namespace AtvvProbe;

/// <summary>
/// ATVV handshake experiment (Route A probe): connect WinRT GATT to the Xiaomi
/// BLE voice remote, subscribe RX/CTL notifications, write GET_CAPS + MIC_OPEN,
/// then record every CTL opcode and every audio notification (sizes + raw bytes)
/// while the user holds the voice key. Responses are observed directly through
/// GATT ValueChanged (no ETW needed, no admin needed).
///
/// Protocol facts from QL-4/RemoteMapper (MIT): service ab5e0001-...,
/// TX ab5e0002 Write (0A.. GET_CAPS / 0C 00 MIC_OPEN / 0D MIC_CLOSE),
/// RX ab5e0003 Notify (audio), CTL ab5e0004 Notify (control opcodes).
/// </summary>
internal static class Program
{
    private static readonly Guid ServiceUuid = new("ab5e0001-5a21-4f05-bc7d-af01f617b664");
    private static readonly Guid TxUuid = new("ab5e0002-5a21-4f05-bc7d-af01f617b664");
    private static readonly Guid RxUuid = new("ab5e0003-5a21-4f05-bc7d-af01f617b664");
    private static readonly Guid CtlUuid = new("ab5e0004-5a21-4f05-bc7d-af01f617b664");

    private const ulong Address = 0xA842A7A0B0A0;
    private const int WaitVoiceSeconds = 180;

    private static readonly object Gate = new();
    private static readonly StreamWriter Log = new(
        Path.Combine("logs", "atvv-probe.log"), append: true, new UTF8Encoding(false)) { AutoFlush = true };
    private static readonly List<(double T, string Hex)> AudioFrames = new();
    private static readonly List<(double T, string Hex)> CtlEvents = new();
    private static readonly DateTime T0 = DateTime.Now;

    private static volatile bool _audioStarted;
    private static volatile bool _audioStopped;
    private static volatile bool _gotAudio;

    private static void L(string msg)
    {
        var line = $"[{DateTime.Now:HH:mm:ss.fff}] {msg}";
        Console.WriteLine(line);
        lock (Gate) Log.WriteLine(line);
    }

    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Directory.CreateDirectory("logs");
        L($"atvv-probe start; address=0x{Address:X} waitVoice={WaitVoiceSeconds}s");

        try
        {
            BluetoothLEDevice? device = null;
            for (var i = 0; i < 40 && device is null; i++)
            {
                device = await BluetoothLEDevice.FromBluetoothAddressAsync(Address);
                if (device is null)
                {
                    L($"device not found (attempt {i + 1}); 按一下遥控器任意键唤醒后重试...");
                    await Task.Delay(1000);
                }
            }
            if (device is null) { L("ERROR: device not found after retries"); return 1; }
            using (device)
            {
                L($"device: {device.Name}  connection={device.ConnectionStatus}");

                // Full discovery with BypassCache: the UUID-filtered query can
                // return 0 when Windows serves a stale GATT cache (RemoteMapper
                // troubleshooting note). BypassCache forces over-the-air rediscovery.
                GattDeviceServicesResult? allResult = null;
                for (var i = 0; i < 5; i++)
                {
                    allResult = await device.GetGattServicesAsync(GattCacheingOption.BypassCache);
                    L($"full discovery (bypass cache): {allResult.Status}, services={allResult.Services.Count}");
                    if (allResult.Services.Count > 0) break;
                    L("no services yet, retrying (wake the remote)...");
                    await Task.Delay(1500);
                }
                if (allResult is null || allResult.Services.Count == 0)
                { L("ERROR: service discovery returned nothing"); return 1; }
                foreach (var s in allResult.Services) L($"  service {s.Uuid}");
                var service = allResult.Services.FirstOrDefault(s => s.Uuid == ServiceUuid);
                if (service is null)
                { L("ERROR: ATVV service ab5e0001 not present on this unit"); return 1; }

                async Task<GattCharacteristic?> FindCharAsync(Guid uuid)
                {
                    var r = await service.GetCharacteristicsForUuidAsync(uuid);
                    L($"  char {uuid}: {r.Status}, count={r.Characteristics.Count}");
                    return r.Characteristics.Count > 0 ? r.Characteristics[0] : null;
                }

                var tx = await FindCharAsync(TxUuid);
                var rx = await FindCharAsync(RxUuid);
                var ctl = await FindCharAsync(CtlUuid);
                if (tx is null || rx is null || ctl is null) { L("ERROR: characteristic missing"); return 1; }
                L($"chars: tx={tx.CharacteristicProperties} rx={rx.CharacteristicProperties} ctl={ctl.CharacteristicProperties}");

                rx.ValueChanged += OnAudio;
                ctl.ValueChanged += OnCtl;

                var s1 = await rx.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
                var s2 = await ctl.WriteClientCharacteristicConfigurationDescriptorAsync(
                    GattClientCharacteristicConfigurationDescriptorValue.Notify);
                L($"CCCD notify: rx={s1} ctl={s2}");

                var caps = await Write(tx, new byte[] { 0x0A, 0x01, 0x00, 0x00, 0x03, 0x03 });
                L($"GET_CAPS write: {caps}");
                await Task.Delay(700);

                var mic = await Write(tx, new byte[] { 0x0C, 0x00 });
                L($"MIC_OPEN write: {mic}");
                if (caps != GattCommunicationStatus.Success || mic != GattCommunicationStatus.Success)
                {
                    L($"ERROR: handshake write failed caps={caps} mic={mic}");
                    return 1;
                }
                L("HANDSHAKE_READY - 按住语音键说话（松开结束），等待中...");

                var deadline = DateTime.Now.AddSeconds(WaitVoiceSeconds);
                while (DateTime.Now < deadline && !_audioStopped)
                {
                    await Task.Delay(200);
                    if (!_audioStarted && AudioFrames.Count > 0) { _audioStarted = true; L("first audio frame"); }
                }
                if (!_gotAudio)
                {
                    L(_audioStarted ? "timeout after frames" : $"timeout: no voice press within {WaitVoiceSeconds}s");
                }

                await Task.Delay(300);
                var close = await Write(tx, new byte[] { 0x0D });
                L($"MIC_CLOSE write: {close}");

                rx.ValueChanged -= OnAudio;
                ctl.ValueChanged -= OnCtl;
            }
        }
        catch (Exception ex)
        {
            L($"ERROR: {ex}");
            return 1;
        }
        finally
        {
            SaveResults();
            lock (Gate) Log.Dispose();
        }
        return _gotAudio ? 0 : 3;
    }

    private static async Task<GattCommunicationStatus> Write(GattCharacteristic tx, byte[] bytes)
    {
        var buffer = CryptographicBuffer.CreateFromByteArray(bytes);
        return await tx.WriteValueAsync(buffer);
    }

    private static void OnAudio(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = ToBytes(args.CharacteristicValue);
        var t = (DateTime.Now - T0).TotalSeconds;
        lock (Gate)
        {
            AudioFrames.Add((t, Convert.ToHexString(bytes)));
            _gotAudio = true;
        }
        if (AudioFrames.Count <= 3 || AudioFrames.Count % 50 == 0)
            L($"RX frame #{AudioFrames.Count} len={bytes.Length} t={t:F3}s");
    }

    private static void OnCtl(GattCharacteristic sender, GattValueChangedEventArgs args)
    {
        var bytes = ToBytes(args.CharacteristicValue);
        var t = (DateTime.Now - T0).TotalSeconds;
        var hex = Convert.ToHexString(bytes);
        lock (Gate) CtlEvents.Add((t, hex));
        L($"CTL: {hex} t={t:F3}s");
        if (bytes.Length > 0 && bytes[0] == 0x04) _audioStarted = true;
        if (bytes.Length > 0 && bytes[0] == 0x00 && AudioFrames.Count > 0) _audioStopped = true;
    }

    private static byte[] ToBytes(Windows.Storage.Streams.IBuffer buffer)
    {
        var data = new byte[buffer.Length];
        CryptographicBuffer.CopyToByteArray(buffer, out data);
        return data;
    }

    private static void SaveResults()
    {
        lock (Gate)
        {
            try
            {
                var meta = new
                {
                    frames = AudioFrames.Count,
                    ctl = CtlEvents.Select(e => new { t = e.T, hex = e.Hex }).ToList(),
                    sizes = AudioFrames.GroupBy(f => f.Hex.Length / 2).ToDictionary(g => g.Key, g => g.Count()),
                };
                File.WriteAllText("logs/atvv-probe-meta.json",
                    JsonSerializer.Serialize(meta, new JsonSerializerOptions { WriteIndented = true }));
                using var bin = File.Create("logs/atvv-probe-audio.bin");
                foreach (var (_, hex) in AudioFrames)
                    bin.Write(Convert.FromHexString(hex));
                var sb = new StringBuilder();
                foreach (var (t, hex) in AudioFrames)
                    sb.Append(t.ToString("F3")).Append(' ').Append(hex.Length / 2).Append(' ').Append(hex).Append('\n');
                File.WriteAllText("logs/atvv-probe-frames.txt", sb.ToString());
                L($"saved: {AudioFrames.Count} frames -> logs/atvv-probe-audio.bin (+ meta/frames)");
            }
            catch (Exception ex)
            {
                L($"save failed: {ex.Message}");
            }
        }
    }
}
