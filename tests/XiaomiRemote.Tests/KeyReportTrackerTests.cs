using XiaomiRemote.Core.Input;
using Xunit;

namespace XiaomiRemote.Tests;

public class KeyReportTrackerTests
{
    [Fact]
    public void DecodesUsagesFromEightByteReport()
    {
        var ok = KeyReportTracker.TryDecodeUsages(new byte[] { 0x00, 0x00, 0x3E, 0x00, 0x52, 0x00, 0x00, 0x00 }, out var usages);
        Assert.True(ok);
        Assert.Equal(new ushort[] { 0x3E, 0x52 }, usages);
    }

    [Fact]
    public void RejectsWrongLengthOrNonZeroReservedByte()
    {
        Assert.False(KeyReportTracker.TryDecodeUsages(new byte[] { 0x00, 0x00, 0x3E, 0x00, 0x00, 0x00 }, out _));
        Assert.False(KeyReportTracker.TryDecodeUsages(new byte[] { 0x00, 0x01, 0x3E, 0x00, 0x00, 0x00, 0x00, 0x00 }, out _));
    }

    [Fact]
    public void EmitsDownAndUpEdges()
    {
        var tracker = new KeyReportTracker();

        var e1 = tracker.Apply(new ushort[] { 0x3E });
        Assert.Equal(new[] { new KeyEdge(0x3E, true) }, e1);

        var e2 = tracker.Apply(new ushort[] { 0x3E });
        Assert.Empty(e2);

        var e3 = tracker.Apply(Array.Empty<ushort>());
        Assert.Equal(new[] { new KeyEdge(0x3E, false) }, e3);
    }

    [Fact]
    public void EmitsEdgesForSimultaneousKeys()
    {
        var tracker = new KeyReportTracker();
        tracker.Apply(new ushort[] { 0x52 });

        var e = tracker.Apply(new ushort[] { 0x52, 0x4F });
        Assert.Equal(new[] { new KeyEdge(0x4F, true) }, e);

        var up = tracker.Apply(new ushort[] { 0x52 });
        Assert.Equal(new[] { new KeyEdge(0x4F, false) }, up);
    }

    [Fact]
    public void BaselineSuppressesKeysAlreadyHeld()
    {
        var tracker = new KeyReportTracker();
        tracker.Apply(new ushort[] { 0x3E });
        tracker.BaselineNextReport();

        var e1 = tracker.Apply(new ushort[] { 0x3E, 0x52 });
        Assert.Equal(new[] { new KeyEdge(0x52, true) }, e1);

        var e2 = tracker.Apply(Array.Empty<ushort>());
        Assert.Equal(new[] { new KeyEdge(0x52, false) }, e2);
    }

    [Fact]
    public void ReleaseAllDropsSuppressedKeys()
    {
        var tracker = new KeyReportTracker();
        tracker.Apply(new ushort[] { 0x3E });
        tracker.BaselineNextReport();
        tracker.Apply(new ushort[] { 0x3E });

        Assert.Empty(tracker.ReleaseAll());
        Assert.Empty(tracker.Down);

        var e = tracker.Apply(new ushort[] { 0x3E });
        Assert.Equal(new[] { new KeyEdge(0x3E, true) }, e);
    }

    [Fact]
    public void ReleaseAllEmitsUpForReportedKeys()
    {
        var tracker = new KeyReportTracker();
        tracker.Apply(new ushort[] { 0x3E, 0x28 });

        var edges = tracker.ReleaseAll();
        Assert.Equal(new[] { new KeyEdge(0x28, false), new KeyEdge(0x3E, false) }, edges);
        Assert.Empty(tracker.Down);
    }
}
