using XiaomiRemote.Core.Config;
using XiaomiRemote.Core.Input;
using XiaomiRemote.Core.Interop;
using Xunit;

namespace XiaomiRemote.Tests;

public class ConfigTests
{
    [Fact]
    public void DefaultConfigCompilesWithExpectedVoiceSemantics()
    {
        var raw = AppConfig.CreateDefault();
        var (compiled, errors) = ConfigCompiler.Compile(raw);
        Assert.Empty(errors);
        Assert.NotNull(compiled);
        Assert.Equal(0xA842A7A0B0A0UL, compiled!.TargetAddress);
        Assert.Equal((ushort)0x002E, compiled.ReportAttribute);

        var voice = compiled.BindingsByUsage[ButtonCatalog.UsageVoice];
        Assert.Equal(new[] { "LeftCtrl", "LeftWin", "Tab" }, voice.Tap.Select(k => k.Name));
        Assert.Equal(new[] { "RightAlt" }, voice.Hold.Select(k => k.Name));
        Assert.Equal(400, voice.HoldThresholdMs);
        Assert.True(voice.HasHold);
        Assert.True(compiled.BindingsByUsage[ButtonCatalog.UsageOk].Tap[0].Name == "Enter");
        Assert.Equal(new[] { "Esc" }, compiled.BindingsByUsage[ButtonCatalog.UsagePower].Tap.Select(k => k.Name));
        Assert.False(compiled.BindingsByUsage[ButtonCatalog.UsagePower].HasHold);
        Assert.Equal(12, compiled.Bindings.Count);
        Assert.Equal(150, compiled.EtwDeliveryGraceMs);
    }

    [Fact]
    public void DefaultConfigRoundTripsThroughJson()
    {
        var json = ConfigLoader.Serialize(AppConfig.CreateDefault());
        Assert.Contains("\"holdThresholdMs\": 400", json);
        Assert.Contains("\"voice\"", json);
        Assert.Contains("\"LeftWin\"", json);

        var cfg = ConfigLoader.Deserialize(json);
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Empty(errors);
        Assert.Equal(400, compiled!.BindingsByUsage[ButtonCatalog.UsageVoice].HoldThresholdMs);
        Assert.Equal("A842A7A0B0A0", cfg.Device.BluetoothAddress);
    }

    [Fact]
    public void RejectsUnknownKeyName()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["voice"].Tap = new List<string> { "NoSuchKey" };
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("bindings.voice.tap") && e.Contains("NoSuchKey"));
    }

    [Fact]
    public void RejectsUnknownRemoteButton()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["mute"] = new BindingConfig { Tap = new List<string> { "A" } };
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("bindings.mute"));
    }

    [Fact]
    public void RejectsDuplicateButtonAlias()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["enter"] = new BindingConfig { Tap = new List<string> { "Enter" } };
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("确定"));
    }

    [Fact]
    public void RequiresVidPidMarkerWhenRebindOnStart()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Device.HardwareIdContains = "HID\\\\VID&012717";
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("hardwareIdContains"));

        cfg.Options.RebindOnStart = false;
        var (ok, okErrors) = ConfigCompiler.Compile(cfg);
        Assert.Empty(okErrors);
        Assert.NotNull(ok);
    }

    [Fact]
    public void RejectsOutOfRangeOptionsAndBadLogLevel()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Options.TapHoldMs = -1;
        cfg.Options.EtwDeliveryGraceMs = 1001;
        cfg.Options.LogLevel = "trace";
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("tapHoldMs"));
        Assert.Contains(errors, e => e.Contains("etwDeliveryGraceMs"));
        Assert.Contains(errors, e => e.Contains("logLevel"));
    }

    [Theory]
    [InlineData("A842A7A0B0A0", true, 0xA842A7A0B0A0UL)]
    [InlineData("A8:42:A7:A0:B0:A0", true, 0xA842A7A0B0A0UL)]
    [InlineData("a842-a7a0-b0a0", true, 0xA842A7A0B0A0UL)]
    [InlineData("A842A7A0B0A", false, 0UL)]
    [InlineData("ZZZZZZZZZZZZ", false, 0UL)]
    public void ParsesBluetoothAddress(string text, bool expectedOk, ulong expected)
    {
        var ok = ConfigCompiler.TryParseBluetoothAddress(text, out var address);
        Assert.Equal(expectedOk, ok);
        if (expectedOk) Assert.Equal(expected, address);
    }

    [Fact]
    public void EmptyBluetoothAddressMeansNoAddressFilter()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Device.BluetoothAddress = "";
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Empty(errors);
        Assert.Null(compiled!.TargetAddress);
    }

    [Theory]
    [InlineData("0x002E", true, (ushort)0x002E)]
    [InlineData("2e", true, (ushort)0x002E)]
    [InlineData("0x12345", false, (ushort)0)]
    [InlineData("xyz", false, (ushort)0)]
    public void ParsesReportAttribute(string text, bool expectedOk, ushort expected)
    {
        var ok = ConfigCompiler.TryParseHexUInt16(text, out var value);
        Assert.Equal(expectedOk, ok);
        if (expectedOk) Assert.Equal(expected, value);
    }

    [Fact]
    public void NullHoldMeansNoHoldAndEmptyHoldListAlsoMeansNoHold()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["voice"].Hold = null;
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Empty(errors);
        Assert.False(compiled!.BindingsByUsage[ButtonCatalog.UsageVoice].HasHold);

        cfg.Bindings["voice"].Hold = new List<string>();
        var (compiled2, errors2) = ConfigCompiler.Compile(cfg);
        Assert.Empty(errors2);
        Assert.False(compiled2!.BindingsByUsage[ButtonCatalog.UsageVoice].HasHold);
    }

    [Fact]
    public void DoubleCompilesWithDefaultThresholdAndDescribeShowsIt()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["up"].Double = new List<string> { "Space", "Enter" };
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Empty(errors);

        var up = compiled!.BindingsByUsage[ButtonCatalog.UsageUp];
        Assert.True(up.HasDouble);
        Assert.Equal(new[] { "Space", "Enter" }, up.Double.Select(k => k.Name));
        Assert.Equal(350, up.DoubleThresholdMs);
        Assert.Contains("double=Space+Enter @350ms", up.Describe());
        Assert.Contains("tap=Up", up.Describe());

        // 其余键默认未启用双击
        Assert.False(compiled.BindingsByUsage[ButtonCatalog.UsageDown].HasDouble);
        Assert.DoesNotContain("double=", compiled.BindingsByUsage[ButtonCatalog.UsageDown].Describe());
    }

    [Fact]
    public void NullOrEmptyDoubleMeansDoubleDisabledAndSkipsThresholdValidation()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["up"].Double = null;
        cfg.Bindings["up"].DoubleThresholdMs = 0; // 未启用 double 时不校验阈值
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Empty(errors);
        Assert.False(compiled!.BindingsByUsage[ButtonCatalog.UsageUp].HasDouble);

        cfg.Bindings["up"].Double = new List<string>();
        var (compiled2, errors2) = ConfigCompiler.Compile(cfg);
        Assert.Empty(errors2);
        Assert.False(compiled2!.BindingsByUsage[ButtonCatalog.UsageUp].HasDouble);
    }

    [Fact]
    public void RejectsUnknownKeyNameInDouble()
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["up"].Double = new List<string> { "NoSuchKey" };
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("bindings.up.double") && e.Contains("NoSuchKey"));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(60001)]
    public void RejectsOutOfRangeDoubleThresholdWhenDoubleEnabled(int threshold)
    {
        var cfg = AppConfig.CreateDefault();
        cfg.Bindings["up"].Double = new List<string> { "Space" };
        cfg.Bindings["up"].DoubleThresholdMs = threshold;
        var (compiled, errors) = ConfigCompiler.Compile(cfg);
        Assert.Null(compiled);
        Assert.Contains(errors, e => e.Contains("bindings.up.doubleThresholdMs"));
    }

    [Fact]
    public void KeyCatalogAliasesResolve()
    {
        Assert.True(KeyCatalog.TryResolve("Ctrl", out var ctrl));
        Assert.Equal((ushort)0xA2, ctrl.VirtualKey);
        Assert.True(KeyCatalog.TryResolve("RightAlt", out var ralt));
        Assert.Equal((ushort)0xA5, ralt.VirtualKey);
        Assert.True(ralt.Extended);
        Assert.True(KeyCatalog.TryResolve("Tab", out var tab));
        Assert.Equal((ushort)0x09, tab.VirtualKey);
        Assert.True(KeyCatalog.TryResolve("VolumeUp", out var volUp));
        Assert.Equal((ushort)0xAF, volUp.VirtualKey);
        Assert.True(KeyCatalog.TryResolve("VolumeDown", out var volDown));
        Assert.Equal((ushort)0xAE, volDown.VirtualKey);
        Assert.False(KeyCatalog.TryResolve("Volume+", out _));
    }
}

public class InteropLayoutTests
{
    [Fact]
    public void NativeStructLayoutsMatchX64Expectations()
    {
        SetupApiRebind.EnsureStructLayouts();
        Assert.Equal(32, System.Runtime.InteropServices.Marshal.SizeOf<SetupApiRebind.SP_DEVINFO_DATA>());
        Assert.Equal(1568, System.Runtime.InteropServices.Marshal.SizeOf<SetupApiRebind.SP_DRVINFO_DATA_V2_W>());
        Assert.Equal(1584, System.Runtime.InteropServices.Marshal.SizeOf<SetupApiRebind.SP_DRVINFO_DETAIL_DATA_W>());
        Assert.Equal(48, System.Runtime.InteropServices.Marshal.SizeOf<XiaomiRemote.Core.Etw.BthPortEtwSession.WNODE_HEADER>());
        Assert.Equal(120, System.Runtime.InteropServices.Marshal.SizeOf<XiaomiRemote.Core.Etw.BthPortEtwSession.EVENT_TRACE_PROPERTIES>());
        Assert.Equal(88, (int)System.Runtime.InteropServices.Marshal.OffsetOf<XiaomiRemote.Core.Etw.BthPortEtwSession.EVENT_TRACE_PROPERTIES>("EventsLost"));
        Assert.Equal(100, (int)System.Runtime.InteropServices.Marshal.OffsetOf<XiaomiRemote.Core.Etw.BthPortEtwSession.EVENT_TRACE_PROPERTIES>("RealTimeBuffersLost"));
        Assert.Equal(104, (int)System.Runtime.InteropServices.Marshal.OffsetOf<XiaomiRemote.Core.Etw.BthPortEtwSession.EVENT_TRACE_PROPERTIES>("LoggerThreadId"));
        Assert.Equal(112, (int)System.Runtime.InteropServices.Marshal.OffsetOf<XiaomiRemote.Core.Etw.BthPortEtwSession.EVENT_TRACE_PROPERTIES>("LogFileNameOffset"));
        Assert.Equal(116, (int)System.Runtime.InteropServices.Marshal.OffsetOf<XiaomiRemote.Core.Etw.BthPortEtwSession.EVENT_TRACE_PROPERTIES>("LoggerNameOffset"));
    }

    [Theory]
    [InlineData("input.inf", null, DriverBinding.Generic)]
    [InlineData("INPUT.INF", "HidUsb", DriverBinding.Generic)]
    [InlineData("keyboard.inf", "kbdhid", DriverBinding.Native)]
    [InlineData("C:\\Windows\\INF\\keyboard.inf", null, DriverBinding.Native)]
    [InlineData(null, "kbdhid", DriverBinding.Native)]
    [InlineData("oem12.inf", "HidUsb", DriverBinding.Unknown)]
    [InlineData("", null, DriverBinding.Unknown)]
    public void ClassifiesDriverBinding(string? infPath, string? service, DriverBinding expected)
    {
        Assert.Equal(expected, DeviceLocator.Classify(infPath, service));
    }
}
