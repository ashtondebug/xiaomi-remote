using XiaomiRemote.Core.Config;
using XiaomiRemote.Core.Diagnostics;
using XiaomiRemote.Core.Input;
using Xunit;

namespace XiaomiRemote.Tests;

public class MappingEngineTests
{
    private const int GraceMs = 150;
    private const long T0 = 1_000_000;

    private sealed class FakeInjector : IInputInjector
    {
        public List<string> Events { get; } = new();
        public bool KeyDown(KeySpec key) { Events.Add("+" + key.Name); return true; }
        public bool KeyUp(KeySpec key) { Events.Add("-" + key.Name); return true; }
    }

    private sealed class Harness
    {
        public FakeInjector Injector { get; } = new();
        public long WallMs { get; set; } = T0;
        public MappingEngine Engine { get; }

        public Harness(Action<AppConfig>? configure = null, int tapHoldMs = 0)
        {
            var raw = AppConfig.CreateDefault();
            configure?.Invoke(raw);
            var (compiled, errors) = ConfigCompiler.Compile(raw);
            Assert.Empty(errors);
            var wall = this;
            Engine = new MappingEngine(compiled!.BindingsByUsage, Injector, tapHoldMs, GraceMs, NullLog.Instance,
                () => wall.WallMs, repeatDelayMs: 500, repeatIntervalMs: 35);
        }
    }

    private static KeyEdge Down(ushort usage) => new(usage, true);
    private static KeyEdge Up(ushort usage) => new(usage, false);

    [Fact]
    public void BindingWithoutHoldMirrorsRemoteKeyState()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        Assert.Equal(new[] { "+Up" }, h.Injector.Events);
        Assert.Equal(1, h.Engine.ActivePressCount);

        // 松手才释放：长按遥控器键 = 长按键盘映射键（系统自动重复由 OS 产生）。
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 1500);
        Assert.Equal(new[] { "+Up", "-Up" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void QuickTapWithoutHoldStillProducesSinglePress()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageBack), T0);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageBack), T0 + 60);
        Assert.Equal(new[] { "+Backspace", "-Backspace" }, h.Injector.Events);
    }

    [Fact]
    public void HeldKeyRepeatsAtSystemRateUntilRelease()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageBack), T0);
        Assert.Equal(new[] { "+Backspace" }, h.Injector.Events);

        // 首次连发延迟 500ms（系统 KeyboardDelay）。
        h.WallMs = T0 + 499;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+Backspace" }, h.Injector.Events);

        h.WallMs = T0 + 500;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+Backspace", "+Backspace" }, h.Injector.Events);

        // 之后按 35ms 间隔连发。
        h.WallMs = T0 + 535;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+Backspace", "+Backspace", "+Backspace" }, h.Injector.Events);

        // 松手：释放一次，且不再连发。
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageBack), T0 + 600);
        h.WallMs = T0 + 700;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+Backspace", "+Backspace", "+Backspace", "-Backspace" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void RepeatDeadlineIsVisibleToWorkerWait()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        Assert.Equal(T0 + 500, h.Engine.NextDeadlineMs());

        h.WallMs = T0 + 500;
        h.Engine.PumpDueHolds(); // 连发后推迟到下一个间隔
        Assert.Equal(T0 + 535, h.Engine.NextDeadlineMs());
    }

    [Fact]
    public void UpdateBindingsSwapsMappingsLiveAndKeepsInFlightPress()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 50);
        Assert.Equal(new[] { "+Up", "-Up" }, h.Injector.Events);

        // 按住 left 不松手
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageLeft), T0 + 1000);
        Assert.Equal(new[] { "+Up", "-Up", "+Left" }, h.Injector.Events);

        // 热加载：up -> Down、left -> Right
        var raw = AppConfig.CreateDefault();
        raw.Bindings["up"] = new BindingConfig { Tap = new List<string> { "Down" } };
        raw.Bindings["left"] = new BindingConfig { Tap = new List<string> { "Right" } };
        var (compiled, errors) = ConfigCompiler.Compile(raw);
        Assert.Empty(errors);
        h.Engine.UpdateBindings(compiled!.BindingsByUsage);

        // 按住中的按键沿用按下时的旧映射：松手释放的是 Left
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageLeft), T0 + 1100);
        Assert.Equal(new[] { "+Up", "-Up", "+Left", "-Left" }, h.Injector.Events);

        // 新按下立即用新映射
        h.Injector.Events.Clear();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0 + 2000);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 2050);
        Assert.Equal(new[] { "+Down", "-Down" }, h.Injector.Events);
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageLeft), T0 + 3000);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageLeft), T0 + 3050);
        Assert.Equal(new[] { "+Down", "-Down", "+Right", "-Right" }, h.Injector.Events);
    }

    [Fact]
    public void VoiceShortPressFiresTapOnlyOnRelease()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0);
        Assert.Empty(h.Injector.Events);

        // 墙钟已超过阈值+宽限，但松手事件时间在阈值之前：仍按点按处理。
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageVoice), T0 + 390);
        h.WallMs = T0 + 600;
        h.Engine.PumpDueHolds();

        Assert.Equal(new[] { "+LeftCtrl", "+LeftWin", "+Tab", "-Tab", "-LeftWin", "-LeftCtrl" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void VoiceLongPressStartsHoldAfterThresholdPlusGraceAndReleasesOnUp()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0);

        h.WallMs = T0 + 400 + GraceMs - 1;
        h.Engine.PumpDueHolds();
        Assert.Empty(h.Injector.Events);
        Assert.Equal(T0 + 400 + GraceMs, h.Engine.NextDeadlineMs());

        h.WallMs = T0 + 400 + GraceMs;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+RightAlt" }, h.Injector.Events);

        h.Engine.PumpDueHolds(); // 幂等：不会重复按下
        Assert.Equal(new[] { "+RightAlt" }, h.Injector.Events);

        h.Engine.HandleEdge(Up(ButtonCatalog.UsageVoice), T0 + 1200);
        Assert.Equal(new[] { "+RightAlt", "-RightAlt" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void VoiceReleaseExactlyAtThresholdCountsAsHold()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageVoice), T0 + 400);

        Assert.Equal(new[] { "+RightAlt", "-RightAlt" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void VoiceReleaseOneMsBeforeThresholdCountsAsTap()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageVoice), T0 + 399);

        Assert.Equal(new[] { "+LeftCtrl", "+LeftWin", "+Tab", "-Tab", "-LeftWin", "-LeftCtrl" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void ReleaseAllCancelsWaitingTapAndReleasesActiveHold()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0);
        h.Engine.ReleaseAll("断开");
        Assert.Empty(h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);

        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0 + 100);
        h.WallMs = T0 + 100 + 400 + GraceMs;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+RightAlt" }, h.Injector.Events);

        h.Engine.ReleaseAll("程序退出");
        Assert.Equal(new[] { "+RightAlt", "-RightAlt" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void ZeroHoldThresholdStartsHoldImmediately()
    {
        var h = new Harness(cfg => cfg.Bindings["voice"].HoldThresholdMs = 0);
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0);
        Assert.Equal(new[] { "+RightAlt" }, h.Injector.Events);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageVoice), T0 + 10);
        Assert.Equal(new[] { "+RightAlt", "-RightAlt" }, h.Injector.Events);
    }

    [Fact]
    public void BindingWithEmptyTapAndNoHoldDoesNothing()
    {
        var h = new Harness(cfg => cfg.Bindings["power"].Tap = new List<string>());
        h.Engine.HandleEdge(Down(ButtonCatalog.UsagePower), T0);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsagePower), T0 + 100);
        Assert.Empty(h.Injector.Events);
    }

    [Fact]
    public void UpWithoutDownIsIgnored()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageVoice), T0);
        Assert.Empty(h.Injector.Events);
    }

    [Fact]
    public void DuplicateDownWhileHeldIsIgnored()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0 + 10);
        Assert.Equal(new[] { "+Up" }, h.Injector.Events);
    }

    [Fact]
    public void ReleaseAllReleasesHeldTapKeys()
    {
        var h = new Harness();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageBack), T0);
        Assert.Equal(new[] { "+Backspace" }, h.Injector.Events);

        h.Engine.ReleaseAll("断开");
        Assert.Equal(new[] { "+Backspace", "-Backspace" }, h.Injector.Events);
        Assert.Equal(0, h.Engine.ActivePressCount);
    }

    [Fact]
    public void MillisecondsUntilNextDeadlineTracksWallClock()
    {
        var h = new Harness();
        Assert.Equal(20, h.Engine.MillisecondsUntilNextDeadline(20));
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageVoice), T0);
        Assert.Equal(20, h.Engine.MillisecondsUntilNextDeadline(20)); // 到期还早，按上限返回

        h.WallMs = T0 + 400 + GraceMs - 5;
        Assert.Equal(5, h.Engine.MillisecondsUntilNextDeadline(20));

        h.WallMs = T0 + 400 + GraceMs;
        Assert.Equal(0, h.Engine.MillisecondsUntilNextDeadline(20));
    }

    [Fact]
    public void CustomComboWorksForTapAndHold()
    {
        var h = new Harness(cfg =>
        {
            cfg.Bindings["menu"] = new BindingConfig
            {
                Tap = new List<string> { "Alt", "F4" },
                Hold = new List<string> { "LeftWin", "D" },
                HoldThresholdMs = 500,
            };
        });

        h.Engine.HandleEdge(Down(ButtonCatalog.UsageMenu), T0);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageMenu), T0 + 200);
        Assert.Equal(new[] { "+LeftAlt", "+F4", "-F4", "-LeftAlt" }, h.Injector.Events);

        h.Injector.Events.Clear();
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageMenu), T0 + 1000);
        h.WallMs = T0 + 1000 + 500 + GraceMs;
        h.Engine.PumpDueHolds();
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageMenu), T0 + 2000);
        Assert.Equal(new[] { "+LeftWin", "+D", "-D", "-LeftWin" }, h.Injector.Events);
    }

    [Fact]
    public void SecondPressWithinWindowFiresDoubleNotTap()
    {
        var h = new Harness(cfg =>
        {
            cfg.Bindings["up"].Double = new List<string> { "Space" };
            cfg.Bindings["up"].DoubleThresholdMs = 350;
        });

        // 第一击：按下不镜像（离散点击模式），松手不立即动作，进入等待窗口。
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        Assert.Empty(h.Injector.Events);
        h.WallMs = T0 + 80;
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 80);
        Assert.Empty(h.Injector.Events);
        Assert.Equal(T0 + 80 + 350, h.Engine.NextDeadlineMs());

        // 窗口内第二击：触发 double。
        h.WallMs = T0 + 150;
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0 + 150);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 220);
        Assert.Equal(new[] { "+Space", "-Space" }, h.Injector.Events);

        // 双击已消费，之后 pump 不再补发单击。
        h.WallMs = T0 + 1000;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+Space", "-Space" }, h.Injector.Events);
        Assert.Null(h.Engine.NextDeadlineMs());
    }

    [Fact]
    public void SingleTapFiresOnlyAfterDoubleWindowExpires()
    {
        var h = new Harness(cfg =>
        {
            cfg.Bindings["up"].Double = new List<string> { "Space" };
            cfg.Bindings["up"].DoubleThresholdMs = 350;
        });

        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        h.WallMs = T0 + 80;
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 80);
        Assert.Empty(h.Injector.Events);

        // 窗口内：不补发。
        h.WallMs = T0 + 80 + 349;
        h.Engine.PumpDueHolds();
        Assert.Empty(h.Injector.Events);

        // 窗口到期：补发被延迟的单击。
        h.WallMs = T0 + 80 + 350;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+Up", "-Up" }, h.Injector.Events);
        Assert.Null(h.Engine.NextDeadlineMs());
    }

    [Fact]
    public void PressAfterWindowExpiryFiresDelayedTapThenStartsNewSequence()
    {
        var h = new Harness(cfg =>
        {
            cfg.Bindings["up"].Double = new List<string> { "Space" };
            cfg.Bindings["up"].DoubleThresholdMs = 350;
        });

        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        h.WallMs = T0 + 80;
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 80); // pending 至 T0+430

        // 窗口过期后（未 pump）再次按下：先补发延迟单击，本次按下作为新序列第一击。
        h.WallMs = T0 + 500;
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0 + 500);
        Assert.Equal(new[] { "+Up", "-Up" }, h.Injector.Events);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 560);
        Assert.Equal(new[] { "+Up", "-Up" }, h.Injector.Events); // 新 pending，仍无 double

        // 新序列窗口内的第二击正常触发双击。
        h.WallMs = T0 + 700;
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0 + 700);
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 760);
        Assert.Equal(new[] { "+Up", "-Up", "+Space", "-Space" }, h.Injector.Events);
    }

    [Fact]
    public void SecondPressCanGrowIntoHoldAndHoldWins()
    {
        var h = new Harness(cfg =>
        {
            cfg.Bindings["up"].Double = new List<string> { "Space" };
            cfg.Bindings["up"].Hold = new List<string> { "RightAlt" };
            cfg.Bindings["up"].HoldThresholdMs = 400;
        });

        // 第一击短按 → pending。
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        h.WallMs = T0 + 60;
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 60);

        // 第二击按住超过阈值 → 触发 hold，双击被放弃（长按优先）。
        h.WallMs = T0 + 150;
        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0 + 150);
        h.WallMs = T0 + 150 + 400 + GraceMs;
        h.Engine.PumpDueHolds();
        Assert.Equal(new[] { "+RightAlt" }, h.Injector.Events);

        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 900);
        Assert.Equal(new[] { "+RightAlt", "-RightAlt" }, h.Injector.Events);

        // 没有任何 Space（double 未触发）。
        Assert.DoesNotContain("+Space", h.Injector.Events);
        Assert.Null(h.Engine.NextDeadlineMs());
    }

    [Fact]
    public void ReleaseAllCancelsPendingDoubleWithoutFiringTap()
    {
        var h = new Harness(cfg =>
        {
            cfg.Bindings["up"].Double = new List<string> { "Space" };
            cfg.Bindings["up"].DoubleThresholdMs = 350;
        });

        h.Engine.HandleEdge(Down(ButtonCatalog.UsageUp), T0);
        h.WallMs = T0 + 60;
        h.Engine.HandleEdge(Up(ButtonCatalog.UsageUp), T0 + 60);
        Assert.Equal(T0 + 60 + 350, h.Engine.NextDeadlineMs());

        h.Engine.ReleaseAll("断开");
        Assert.Empty(h.Injector.Events);
        Assert.Null(h.Engine.NextDeadlineMs());

        // 窗口期已取消：之后 pump 不补发。
        h.WallMs = T0 + 2000;
        h.Engine.PumpDueHolds();
        Assert.Empty(h.Injector.Events);
    }
}
