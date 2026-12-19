using Microsoft.Win32;

namespace XiaomiRemote.Core.Etw;

/// <summary>
/// 读取 HKLM\SYSTEM\CurrentControlSet\Services\BthPort\Parameters 下 BthPort ETW 敏感日志三项配置。
/// 写入/恢复（含备份）由 tools\EtwProbe\bth-etw.ps1 负责；这里只做只读检测。
/// </summary>
public sealed record BthPortEtwRegistryStatus(uint? EtwLogSensitiveData, uint? MaxEtwBytes, uint? EtwDropLargeEvents)
{
    /// <summary>与 bth-etw.ps1 的 Test-Configured 一致：1 / &gt;=1024 / 0。</summary>
    public bool IsConfigured =>
        EtwLogSensitiveData == 1 && MaxEtwBytes is >= 1024 && EtwDropLargeEvents == 0;

    public string Describe()
    {
        static string F(uint? v) => v is null ? "<缺失>" : v.Value.ToString();
        return $"EtwLogSensitiveData={F(EtwLogSensitiveData)}, MaxEtwBytes={F(MaxEtwBytes)}, EtwDropLargeEvents={F(EtwDropLargeEvents)}";
    }
}

public static class BthPortRegistry
{
    public const string ParametersSubKey = @"SYSTEM\CurrentControlSet\Services\BthPort\Parameters";
    public const string ValueEtwLogSensitiveData = "EtwLogSensitiveData";
    public const string ValueMaxEtwBytes = "MaxEtwBytes";
    public const string ValueEtwDropLargeEvents = "EtwDropLargeEvents";

    public static BthPortEtwRegistryStatus Read()
    {
        using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var key = hklm.OpenSubKey(ParametersSubKey, writable: false);
        if (key is null) return new BthPortEtwRegistryStatus(null, null, null);
        return new BthPortEtwRegistryStatus(
            ReadDword(key, ValueEtwLogSensitiveData),
            ReadDword(key, ValueMaxEtwBytes),
            ReadDword(key, ValueEtwDropLargeEvents));
    }

    private static uint? ReadDword(RegistryKey key, string name)
    {
        var raw = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        return raw switch
        {
            int i => unchecked((uint)i),
            uint u => u,
            long l => unchecked((uint)l),
            _ => null,
        };
    }
}
