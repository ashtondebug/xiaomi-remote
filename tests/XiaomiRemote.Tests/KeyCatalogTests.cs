using XiaomiRemote.Core.Input;
using Xunit;

namespace XiaomiRemote.Tests;

public class KeyCatalogTests
{
    [Theory]
    [InlineData((ushort)0x41, "A")]
    [InlineData((ushort)0x1B, "Esc")]
    [InlineData((ushort)0x25, "Left")]
    [InlineData((ushort)0x28, "Down")]
    [InlineData((ushort)0xAF, "VolumeUp")]
    [InlineData((ushort)0x74, "F5")]
    [InlineData((ushort)0x5B, "LeftWin")]
    [InlineData((ushort)0x0D, "Enter")]
    public void TryResolveVirtualKeyFindsCanonicalName(ushort virtualKey, string expected)
    {
        Assert.True(KeyCatalog.TryResolveVirtualKey(virtualKey, out var spec));
        Assert.Equal(expected, spec.Name);
    }

    [Fact]
    public void TryResolveVirtualKeyRejectsUnknownCode()
    {
        Assert.False(KeyCatalog.TryResolveVirtualKey(0xE8, out _));
    }

    [Fact]
    public void EveryCatalogKeyRoundTripsThroughVirtualKeyLookup()
    {
        // 录制器路径：名称 → TryResolve → VK → TryResolveVirtualKey → 同一个规范名
        foreach (var name in new[] { "LeftCtrl", "RightAlt", "Tab", "Space", "Backspace", "Home", "Apps", "NumPad5", "MediaPlayPause" })
        {
            Assert.True(KeyCatalog.TryResolve(name, out var spec));
            Assert.True(KeyCatalog.TryResolveVirtualKey(spec.VirtualKey, out var back));
            Assert.Equal(spec.Name, back.Name);
        }
    }
}
