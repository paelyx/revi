using Paelyx.Revi.Terminal;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class TerminalTextTests
{
    [Fact]
    public void LineMap_ReusesGraphemeBoundariesAndResetsAfterAnEdit()
    {
        var map = new TerminalText.LineMap();
        var line = string.Concat(Enumerable.Repeat("я\t界👩‍💻e\u0301 ", 900));
        foreach (var text in new[] { line, "界" + line })
        {
            foreach (var column in new[] { text.Length, text.Length - 11, text.Length - 440 })
            {
                var cell = TerminalText.Cell(text, column);
                Assert.Equal(cell, map.Cell(text, column));
                var offset = cell - 47;
                var expected = TerminalText.Slice(text, 50, offset, out var clipped, 0, column, true);
                Assert.Equal(expected, TerminalText.Slice(text, 50, offset, out var actual, 0, column, true, map));
                Assert.Equal(clipped, actual);
            }
        }
    }

    [Theory]
    [InlineData("abc", 3, 0, "abc")]
    [InlineData("abcdef", 3, 2, "cd…")]
    [InlineData("a\tb", 5, 0, "a   b")]
    [InlineData("a\tb", 3, 2, "  b")]
    [InlineData("\tПривет\t界", 10, 4, "Привет  界")]
    [InlineData("a\t界", 4, 2, "  界")]
    [InlineData("abc\u0301", 3, 0, "abc\u0301")]
    [InlineData("abcde\t👩‍💻", 3, 0, "ab…")]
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

    [Theory]
    [InlineData("\t界", 2, 6)]
    [InlineData("👩‍💻", 5, 2)]
    [InlineData("e\u0301", 2, 1)]
    [InlineData("ф\tx", 3, 5)]
    public void CellAndColumn_RoundTripGraphemeBoundaries(string text, int column, int cell)
    {
        Assert.Equal(cell, TerminalText.Cell(text, column));
        Assert.Equal(column, TerminalText.Column(text, cell));
        Assert.True(TerminalText.Column(text, cell - 1) < column);
    }
}
