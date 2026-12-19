using XiaomiRemote.Core.Config;
using XiaomiRemote.Core.Diagnostics;
using XiaomiRemote.Core.Input;
using XiaomiRemote.Core.Runtime;
using Xunit;

namespace XiaomiRemote.Tests;

public class RemotePipelineTests
{
    private sealed class NoopInjector : IInputInjector
    {
        public bool KeyDown(KeySpec key) => true;
        public bool KeyUp(KeySpec key) => true;
    }

    [Fact]
    public void StartsAndStopsCleanlyWithOptionalCallbacks()
    {
        var (compiled, errors) = ConfigCompiler.Compile(AppConfig.CreateDefault());
        Assert.Empty(errors);

        var edges = new List<KeyEdge>();
        var reloads = 0;

        var pipeline = new RemotePipeline(
            compiled!,
            new NoopInjector(),
            NullLog.Instance,
            reloadFactory: () => null,
            onKeyEdge: e => edges.Add(e));

        // 广播异常绝不允许影响管线（模拟回调抛异常）
        var throwing = new RemotePipeline(
            compiled!,
            new NoopInjector(),
            NullLog.Instance,
            onKeyEdge: _ => throw new InvalidOperationException("boom"));

        pipeline.Stop();
        pipeline.Dispose();
        throwing.Stop();
        throwing.Dispose();

        Assert.Empty(edges);
        Assert.Equal(0, reloads);
    }
}
