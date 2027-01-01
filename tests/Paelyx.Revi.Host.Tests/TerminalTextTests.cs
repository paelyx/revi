using Paelyx.Revi.Application;
using Paelyx.Revi.Terminal;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class TerminalTextTests
{
    [Theory]
    [InlineData("abcabc", "abc", 1, 4, "bc", "ab")]
    [InlineData("\t界\t界", "\t界", 2, 6, "  界", "  ")]
    [InlineData("a\u0301 a\u0301", "\u0301", 0, 3, "a\u0301", "a\u0301")]
    public void Slice_HighlightsVisiblePartsAndResetsColors(string text, string query, int offset, int width,
        string first, string second)
    {
        var tab = new DocumentTab("a", "a", "a", () => { });
        tab.ApplyRead(new([text]));
        var search = new DocumentSearch(tab);
        search.Replace(0, 0, query);
        search.Complete(SearchMatches.Find(tab.Snapshot!.Value, query, default));
        Assert.Equal(default, tab.Caret);
        var actual = TerminalText.Slice(text, width, offset, out _, editor: true,
            spans: [new(0, text.Length, HighlightKind.Comment)], baseColor: TerminalTheme.Code, search: search);

        Assert.Contains(TerminalTheme.CurrentMatch + first, actual);
        Assert.Contains(TerminalTheme.Match + second, actual);
        Assert.StartsWith(TerminalTheme.Foreground(HighlightKind.Comment), actual);
        Assert.EndsWith(TerminalTheme.Code + TerminalTheme.Background, actual);
    }

    [Theory]

    [InlineData(0, 9, true)]
    [InlineData(3, 10, true)]
    [InlineData(5, 6, false)]
    [InlineData(6, 8, true)]
    [InlineData(8, 8, false)]
    public void Slice_ClipsByCellsInsideStyledGraphemesAndRestoresBothColors(int offset, int width, bool editor)
    {
        const string text = "Я\t界👩‍💻e\u0301 word";
        var expected = TerminalText.Slice(text, width, offset, out var clipped, editor: editor);
        var result = TerminalText.Slice(text, width, offset, out var actual, 1, text.Length, editor,
            spans: [new(0, text.Length, HighlightKind.Comment)], baseColor: TerminalTheme.Code);

        Assert.Equal(clipped, actual);
        Assert.StartsWith(TerminalTheme.Foreground(HighlightKind.Comment), result);
        Assert.EndsWith(TerminalTheme.Code + TerminalTheme.Background + (expected.EndsWith('…') ? "…" : ""), result);
        Assert.Equal(expected, System.Text.RegularExpressions.Regex.Replace(result, @"\x1b\[[\d;]*m", ""));
    }

    [Fact]
    public void Slice_ResetsBeforeEllipsisWhenLastVisibleCharacterWouldChangeColor()
    {
        var result = TerminalText.Slice("12345", 4, 0, out _, spans: [new(0, 3, HighlightKind.Number), new(3, 5, HighlightKind.Keyword)]);
        Assert.Equal(TerminalTheme.Foreground(HighlightKind.Number) + "123" + TerminalTheme.Text + "…", result);
    }

    [Fact]
    public void LineMap_KeepsLongLinesForClippingAndIgnoresReplacedText()
    {
        var map = new TerminalText.LineMap();
        var first = new string('я', 5000) + "hit";
        var second = new string('界', 5000) + "hit";
        var third = new string('ж', 5000) + "hit";
        Assert.Equal(5000, map.Cell(first, 5000));
        Assert.Equal(10000, map.Cell(second, 5000));
        Assert.Equal(5000, map.Cell(third, 5000));

        Assert.InRange(map.Start(first, 4999).Column, 4744, 4999);
        Assert.Equal("яhit", TerminalText.Slice(first, 4, 4999, out _, editor: true, map: map));
        Assert.Equal(5000, map.Cell(first, 5000));
        Assert.InRange(map.Start(second, 9998).Column, 4744, 4999);
        Assert.Equal("界hit", TerminalText.Slice(second, 5, 9998, out _, editor: true, map: map));
        var edited = "界" + first[1..];
        Assert.Equal(default, map.Start(edited, 4999));
        Assert.Equal(5001, map.Cell(edited, 5000));
        Assert.InRange(map.Start(third, 4999).Column, 4744, 4999);
        Assert.InRange(map.Start(second, 9998).Column, 4744, 4999);
    }

    [Fact]
    public void LineMap_ReleasesEarlierLinesWhenTheirCombinedLengthExceedsOneDocument()
    {
        var map = new TerminalText.LineMap();
        var first = new string('я', FilePreview.MaxBytes / 2);
        var second = new string('ю', FilePreview.MaxBytes / 2);
        var third = new string('ж', 5000);
        map.Cell(first, 4096);
        map.Cell(second, 4096);
        Assert.Equal((4096, 4096), map.Start(first, 4096));
        map.Cell(third, 4096);

        Assert.Equal(default, map.Start(first, 4096));
        Assert.Equal((4096, 4096), map.Start(third, 4096));
    }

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
