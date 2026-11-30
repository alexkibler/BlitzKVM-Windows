using BlitzKvm.Core;
using Xunit;

namespace BlitzKvm.Core.Tests;

public sealed class SerialTests
{
    [Fact] public void StripsSplitAnsiAndOscRatherThanDisplayingTerminalCommands()
    {
        var filter = new SerialText();
        Assert.Equal("hello ", filter.Feed("hello \u001b[3"));
        Assert.Equal("red", filter.Feed("1mred\u001b[0m\u001b]0;window title"));
        Assert.Equal(" done", filter.Feed("\u001b\\ done\a"));
    }
    [Fact] public void NormalizesLineEndingsAcrossChunksAndBoundsMalformedSequences()
    {
        var filter = new SerialText();
        Assert.Equal("a", filter.Feed("a\r")); Assert.Equal("\nb\nc", filter.Feed("\nb\rc\b"));
        Assert.Contains("visible", filter.Feed("\u001b]" + new string('x', 300) + "visible"));
    }
}
