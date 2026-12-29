using Paelyx.Revi.Terminal;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class TerminalTextTests
{
    [Theory]
    [InlineData("abc", 3, 0, "abc")]
    [InlineData("abcdef", 3, 2, "cd…")]
    [InlineData("a\tb", 5, 0, "a   b")]
    [InlineData("a\tb", 3, 2, "  b")]
    [InlineData("A\u0301bc", 2, 0, "A\u0301…")]
    [InlineData("界abc", 3, 0, "界…")]
    [InlineData("界ab", 3, 1, " ab")]
    [InlineData("👩‍💻abc", 3, 0, "👩‍💻…")]
    [InlineData("🇫🇷abc", 3, 1, " a…")]
    [InlineData("ab\u009bc", 4, 0, "ab�c")]
    [InlineData("\e[2J", 4, 0, "�[2J")]
    public void Slice_FitsTerminalCellsWithoutExecutingControlSequences(string text, int width, int offset, string expected)
    {
        var result = TerminalText.Slice(text, width, offset, out _);

        Assert.Equal(expected, result);
    }
}
