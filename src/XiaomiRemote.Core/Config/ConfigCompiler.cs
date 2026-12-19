using System.Globalization;
using XiaomiRemote.Core.Input;

namespace XiaomiRemote.Core.Config;

public sealed class ResolvedBinding
{
    public required RemoteButton Button { get; init; }
    public required ushort Usage { get; init; }
    public required IReadOnlyList<KeySpec> Tap { get; init; }
    public required IReadOnlyList<KeySpec> Hold { get; init; }
    public required int HoldThresholdMs { get; init; }
    public required IReadOnlyList<KeySpec> Double { get; init; }
    public required int DoubleThresholdMs { get; init; }
    public bool HasHold => Hold.Count > 0;
    public bool HasDouble => Double.Count > 0;

    public string Describe()
    {
        var parts = new List<string>
        {
            "tap=" + (Tap.Count == 0 ? "(无)" : string.Join("+", Tap.Select(k => k.Name))),
        };
        if (HasDouble)
            parts.Add($"double={string.Join("+", Double.Select(k => k.Name))} @{DoubleThresholdMs}ms");
        if (HasHold)
            parts.Add($"hold={string.Join("+", Hold.Select(k => k.Name))} @{HoldThresholdMs}ms");
        return string.Join(" / ", parts);
    }
}

public sealed class CompiledConfig
{
    public required AppConfig Raw { get; init; }
    public ulong? TargetAddress { get; init; }
    public required ushort ReportAttribute { get; init; }
    public required IReadOnlyDictionary<ushort, ResolvedBinding> BindingsByUsage { get; init; }
    public required IReadOnlyList<ResolvedBinding> Bindings { get; init; }
    public bool RebindOnStart => Raw.Options.RebindOnStart;
    public bool RestoreOnExit => Raw.Options.RestoreOnExit;
    public int TapHoldMs => Raw.Options.TapHoldMs;
    public int EtwDeliveryGraceMs => Raw.Options.EtwDeliveryGraceMs;
    public bool Verbose => string.Equals(Raw.Options.LogLevel, "debug", StringComparison.OrdinalIgnoreCase);
}

public static class ConfigCompiler
{
    public static (CompiledConfig? Config, List<string> Errors) Compile(AppConfig raw)
    {
        var errors = new List<string>();

        if (raw.Version != 1)
            errors.Add($"version={raw.Version} 不受支持（当前只支持 version=1）。");

        ulong? targetAddress = null;
        if (!string.IsNullOrWhiteSpace(raw.Device.BluetoothAddress))
        {
            if (TryParseBluetoothAddress(raw.Device.BluetoothAddress, out var addr))
                targetAddress = addr;
            else
                errors.Add($"device.bluetoothAddress=\"{raw.Device.BluetoothAddress}\" 不是 12 位十六进制蓝牙地址。");
        }

        ushort reportAttribute = 0;
        if (!TryParseHexUInt16(raw.Device.ReportAttribute, out reportAttribute))
            errors.Add($"device.reportAttribute=\"{raw.Device.ReportAttribute}\" 不是 16 位十六进制数（例如 0x002E）。");

        if (raw.Options.RebindOnStart)
        {
            var hwid = raw.Device.HardwareIdContains ?? string.Empty;
            if (string.IsNullOrWhiteSpace(hwid))
                errors.Add("options.rebindOnStart=true 时必须配置 device.hardwareIdContains（型号专属的 VID/PID 串）。");
            else if (!(hwid.Contains("VID&", StringComparison.OrdinalIgnoreCase) &&
                       hwid.Contains("PID&", StringComparison.OrdinalIgnoreCase)))
                errors.Add("device.hardwareIdContains 必须包含 VID& 与 PID&，拒绝用过于宽泛的标识改绑设备。");
        }

        if (raw.Options.TapHoldMs < 0 || raw.Options.TapHoldMs > 1000)
            errors.Add("options.tapHoldMs 必须在 0..1000 之间。");

        if (raw.Options.EtwDeliveryGraceMs < 0 || raw.Options.EtwDeliveryGraceMs > 1000)
            errors.Add("options.etwDeliveryGraceMs 必须在 0..1000 之间。");

        if (!string.Equals(raw.Options.LogLevel, "info", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(raw.Options.LogLevel, "debug", StringComparison.OrdinalIgnoreCase))
            errors.Add("options.logLevel 只能是 \"info\" 或 \"debug\"。");

        var byUsage = new SortedDictionary<ushort, ResolvedBinding>();
        var list = new List<ResolvedBinding>();
        var seenButtons = new HashSet<RemoteButton>();

        foreach (var (name, binding) in raw.Bindings)
        {
            if (!ButtonCatalog.TryFromName(name, out var button))
            {
                errors.Add($"bindings.{name}: 未知的遥控器按键名。可用: voice, up, down, left, right, ok, home, back, menu, volume_up, volume_down, power。");
                continue;
            }
            if (!seenButtons.Add(button))
            {
                errors.Add($"bindings.{name}: 与另一个配置项指向同一个按键「{ButtonCatalog.DisplayName(button)}」。");
                continue;
            }
            if (binding is null)
            {
                errors.Add($"bindings.{name}: 配置不能为 null。");
                continue;
            }

            var tap = ResolveKeyList(binding.Tap, $"bindings.{name}.tap", errors);
            var hold = binding.Hold is null
                ? new List<KeySpec>()
                : ResolveKeyList(binding.Hold, $"bindings.{name}.hold", errors);
            var dbl = binding.Double is null
                ? new List<KeySpec>()
                : ResolveKeyList(binding.Double, $"bindings.{name}.double", errors);

            if (binding.HoldThresholdMs < 0 || binding.HoldThresholdMs > 60000)
            {
                errors.Add($"bindings.{name}.holdThresholdMs={binding.HoldThresholdMs} 超出范围（0..60000）。");
            }
            if (binding.Double is { Count: > 0 } &&
                (binding.DoubleThresholdMs < 1 || binding.DoubleThresholdMs > 60000))
            {
                errors.Add($"bindings.{name}.doubleThresholdMs={binding.DoubleThresholdMs} 超出范围（1..60000，启用 double 时必须为正数）。");
            }
            if (binding.Hold is { Count: > 0 } && binding.HoldThresholdMs == 0)
            {
                // 允许：阈值 0 表示立刻进入长按（不产生点按）。
            }

            var usage = ButtonCatalog.UsageOf(button);
            var resolved = new ResolvedBinding
            {
                Button = button,
                Usage = usage,
                Tap = tap,
                Hold = hold,
                HoldThresholdMs = binding.HoldThresholdMs,
                Double = dbl,
                DoubleThresholdMs = binding.DoubleThresholdMs,
            };
            byUsage[usage] = resolved;
            list.Add(resolved);
        }

        if (errors.Count > 0)
            return (null, errors);

        return (new CompiledConfig
        {
            Raw = raw,
            TargetAddress = targetAddress,
            ReportAttribute = reportAttribute,
            BindingsByUsage = byUsage,
            Bindings = list,
        }, errors);
    }

    private static List<KeySpec> ResolveKeyList(List<string>? names, string field, List<string> errors)
    {
        var result = new List<KeySpec>();
        if (names is null) return result;
        if (names.Count > 6)
        {
            errors.Add($"{field}: 一次最多 6 个键（HID 键盘限制）。");
            return result;
        }
        foreach (var name in names)
        {
            if (!KeyCatalog.TryResolve(name, out var spec))
            {
                errors.Add($"{field}: 无法识别的按键名 \"{name}\"。支持: {KeyCatalog.SupportedNamesSummary()}");
                continue;
            }
            result.Add(spec);
        }
        return result;
    }

    public static bool TryParseBluetoothAddress(string text, out ulong address)
    {
        address = 0;
        var cleaned = new string((text ?? string.Empty).Where(c => c != ':' && c != '-' && !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length != 12) return false;
        if (!ulong.TryParse(cleaned, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value)) return false;
        // 12 位十六进制蓝牙地址恰好落在 48 位内。
        address = value;
        return true;
    }

    public static bool TryParseHexUInt16(string? text, out ushort value)
    {
        value = 0;
        var s = (text ?? string.Empty).Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        if (s.Length == 0 || s.Length > 4) return false;
        return ushort.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
    }
}
