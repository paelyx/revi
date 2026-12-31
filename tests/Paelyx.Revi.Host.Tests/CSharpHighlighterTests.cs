using Paelyx.Revi.Application;
using Paelyx.Revi.Highlighting;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class CSharpHighlighterTests
{
    [Theory]
    [InlineData("class C { void M() {} }", "M", HighlightKind.Method)]
    [InlineData("static int RunInteractive() => 0;", "RunInteractive", HighlightKind.Method)]
    [InlineData("Console.Error.WriteLine(\"error\");", "WriteLine", HighlightKind.Method)]
    [InlineData("a?.Run<int>();", "Run", HighlightKind.Method)]
    [InlineData("@nameof(x);", "@nameof", HighlightKind.Method)]
    [InlineData("obj.nameof(x);", "nameof", HighlightKind.Method)]
    [InlineData("nameof(x, y);", "nameof", HighlightKind.Method)]
    [InlineData("int z = nameof(n: 1);", "nameof", HighlightKind.Method)]
    [InlineData("nameof(ref x);", "nameof", HighlightKind.Method)]
    [InlineData("nameof(out x);", "nameof", HighlightKind.Method)]
    [InlineData("nameof(in x);", "nameof", HighlightKind.Method)]
    [InlineData("var local = 1;", "local", HighlightKind.Local)]
    [InlineData("int var = 1;", "var", HighlightKind.Local)]
    [InlineData("class C { int Count { get; set; } }", "Count", HighlightKind.Member)]
    [InlineData("class C { int x, other; }", "other", HighlightKind.Member)]
    [InlineData("var local = 1;", "var", HighlightKind.Keyword)]
    [InlineData("public class C", "public", HighlightKind.Keyword)]
    [InlineData("int n = 0xffUL;", "0xffUL", HighlightKind.Number)]
    [InlineData("char c = '\\n';", "'\\n'", HighlightKind.Character)]
    [InlineData("var s = \"unfinished", "\"unfinished", HighlightKind.StringLiteral)]
    [InlineData("var s = @\"a\"\"b\";", "@\"a\"\"b\"", HighlightKind.StringLiteral)]
    [InlineData("var s = \"\"\"raw\"\"\"u8;", "\"\"\"raw\"\"\"u8", HighlightKind.StringLiteral)]
    [InlineData("var s = $@\"prefix {1}\";", "$@\"prefix ", HighlightKind.StringLiteral)]
    [InlineData("var s = $$\"\"\"x {{3 + 4}} end\"\"\";", " end\"\"\"", HighlightKind.StringLiteral)]
    [InlineData("var s = $\"{$\"{42}\"}\";", "42", HighlightKind.Number)]
    [InlineData("var s = $$\"\"\"x {{true}} end\"\"\";", "true", HighlightKind.Keyword)]
    [InlineData("/* open", "/* open", HighlightKind.Comment)]
    [InlineData("/// hello", "/// hello", HighlightKind.Comment)]
    [InlineData("  #if DEBUG", "#if DEBUG", HighlightKind.Directive)]
    [InlineData("var я = \"👩‍💻\"; // 注", "// 注", HighlightKind.LineComment)]
    public async Task Highlight_UsesOriginalUtf16Offsets(string code, string token, HighlightKind kind)
    {
        var request = new Builder().WithLines(code).Prepare();
        var result = await new CSharpHighlighter().HighlightAsync(request, default);

        var start = code.IndexOf(token, StringComparison.Ordinal);
        Assert.Contains(new HighlightSpan(start, start + token.Length, kind), result[0]);
        AssertOrdered(request, result);
    }

    [Theory]
    [InlineData("/*", "*/", HighlightKind.Comment)]
    [InlineData("string x = \"\"\"", "\"\"\";", HighlightKind.StringLiteral)]
    [InlineData("string x = @\"", "\";", HighlightKind.StringLiteral)]
    [InlineData("string x = $$\"\"\"", "\"\"\";", HighlightKind.StringLiteral)]
    [InlineData("#if false", "#endif", HighlightKind.Comment)]
    public async Task Scroll_UsesContextAboveWindowAndReusesOverlappingRows(string open, string close, HighlightKind kind)
    {
        var data = new Builder().WithLines(open, "int", "void", close, "return;", "");
        var request = data.Prepare() with { FirstLine = 1, LineCount = 2 };
        using var parser = new RecordingParser();
        var highlighter = new CSharpHighlighter(parser);
        var first = await highlighter.HighlightAsync(request, default);
        var second = await highlighter.HighlightAsync(request with { FirstLine = 2, LineCount = 4 }, default);

        Assert.Equal(new HighlightSpan(0, 3, kind), Assert.Single(first[1]));
        Assert.Equal(new HighlightSpan(0, 4, kind), Assert.Single(second[2]));
        Assert.True(first[2] == second[2]);
        Assert.Equal(HighlightKind.Keyword, Assert.Single(second[4]).Kind);
        Assert.Empty(second[5]);
        Assert.Equal((1, 1, 0), (parser.Started, parser.Completed, parser.Canceled));
    }

    [Theory]
    [InlineData("Console.Error.WriteLine();", "Error")]
    [InlineData("var d = nameof(Example);", "nameof")]
    [InlineData("@var name = value;", "@var")]
    [InlineData("var y = x.Value;", "Value")]
    [InlineData("WriteLine.Other();", "WriteLine")]
    public async Task AmbiguousIdentifiers_KeepBaseColor(string code, string name)
    {
        var request = new Builder().WithLines(code).Prepare();
        var result = await new CSharpHighlighter().HighlightAsync(request, default);
        var index = code.IndexOf(name, StringComparison.Ordinal);
        Assert.DoesNotContain(result[0], span => span.Start <= index && index < span.End);
    }

    [Fact]
    public async Task Edit_IncrementalAndFreshResultsAgreeAfterCoalescedChangesUndoRedoAndEviction()
    {
        var data = new Builder().WithLines("// first", "int n = 2;", "return;", "");
        var original = data.Prepare();
        using var parser = new RecordingParser();
        var highlighter = new CSharpHighlighter(parser);
        await highlighter.HighlightAsync(original, default);
        var edited = original with
        {
            Snapshot = new(original.Snapshot.DocumentId, 3, new(["// first", "/*", "int n = 2;", "return;", "*/"])),
            LineCount = 5,
            Changes = [new(1, 2, new(1, 0), new(1, 0), "/*\n", 1), new(2, 3, new(4, 0), new(4, 0), "*/", 0)]
        };
        var undo = original with
        {
            Changes = [new(3, 2, new(4, 0), new(4, 2), "", 0), new(2, 1, new(1, 0), new(2, 0), "", -1)]
        };

        foreach (var request in new[] { edited, undo, edited })
        {
            var actual = await highlighter.HighlightAsync(request, default);
            var expected = await new CSharpHighlighter().HighlightAsync(request, default);
            AssertOrdered(request, actual);
            for (var i = 0; i < request.LineCount; i++)
                Assert.Equal(expected[i].ToArray(), actual[i].ToArray());
        }
        Assert.Equal(1, parser.Completed);
        await highlighter.HighlightAsync(new Builder().WithLines("return;").Prepare(), default);
        await highlighter.HighlightAsync(undo, default);
        await highlighter.HighlightAsync(edited with { Changes = [] }, default);
        Assert.Equal((4, 4, 0), (parser.Started, parser.Completed, parser.Canceled));
    }

    [Theory]
    [InlineData("#if DEBUG ")]
    [InlineData("#nullable enable ")]
    [InlineData("#line 12 \"a//b.cs\" ")]
    public async Task Directive_SeparatesOnlyCommentTrivia(string directive)
    {
        var code = directive + "// test";
        var request = new Builder().WithLines(code).Prepare();
        var colors = await new CSharpHighlighter().HighlightAsync(request, default);

        Assert.Equal([new HighlightSpan(0, directive.Length, HighlightKind.Directive),
            new HighlightSpan(directive.Length, code.Length, HighlightKind.LineComment)], colors[0].ToArray());
    }

    [Theory]
    [InlineData("int item0000 = 5; // end", 8, "x")]
    [InlineData("int item0000 = 5; // end", 16, "2")]
    [InlineData("class C { int Count; }", 18, "x")]
    [InlineData("obj.Run();", 6, "x")]
    public async Task Edit_SafeTokenResizeMatchesFreshParseAndReusesFollowingRows(string line, int column, string inserted)
    {
        var request = new Builder().WithLines(line, "return 1;").Prepare();
        var highlighter = new CSharpHighlighter();
        var original = await highlighter.HighlightAsync(request, default);
        var text = line.Insert(column, inserted);
        var fresh = await highlighter.HighlightAsync(new Builder().WithLines(text, "return 1;").Prepare(), default);

        var actual = highlighter.TryEdit(original, new(1, 2, new(0, column), new(0, column), inserted, 0), text);

        Assert.NotNull(actual);
        Assert.Equal(fresh[0].ToArray(), actual[0].ToArray());
        Assert.True(original[1] == actual[1]);
    }

    [Theory]
    [InlineData("\"s\"u();")]
    [InlineData("\"s\"U();")]
    public async Task Edit_Utf8SuffixRequiresParsingAndMatchesFreshLiteral(string line)
    {
        var request = new Builder().WithLines(line).Prepare();
        var highlighter = new CSharpHighlighter();
        var original = await highlighter.HighlightAsync(request, default);
        var change = new DocumentChange(1, 2, new(0, 4), new(0, 4), "8", 0);
        var text = line.Insert(4, "8");
        var edited = request with { Snapshot = new(request.Snapshot.DocumentId, 2, new([text])), Changes = [change] };

        Assert.Null(highlighter.TryEdit(original, change, text));
        var actual = await highlighter.HighlightAsync(edited, default);
        var fresh = await new CSharpHighlighter().HighlightAsync(edited, default);
        Assert.Equal(new HighlightSpan(0, 5, HighlightKind.StringLiteral), Assert.Single(fresh[0]));
        Assert.Equal(fresh[0].ToArray(), actual[0].ToArray());
    }

    [Theory]
    [InlineData("int clas = 0;", 8, "s")]
    [InlineData("int item = 1;", 6, "/*")]
    [InlineData("int item = 1;", 12, "e")]
    [InlineData("nameo(x);", 5, "f")]
    [InlineData("// note", 2, "/")]
    [InlineData("// note", 5, "\u2028")]
    public async Task Edit_PotentialContextChangesRequireParsing(string line, int column, string inserted)
    {
        var highlighter = new CSharpHighlighter();
        var original = await highlighter.HighlightAsync(new Builder().WithLines(line).Prepare(), default);
        var change = new DocumentChange(1, 2, new(0, column), new(0, column), inserted, 0);

        Assert.Null(highlighter.TryEdit(original, change, line.Insert(column, inserted)));
    }

    [Fact]
    public async Task Release_CompletedWorkerCannotRestoreAnEvictedTree()
    {
        var request = new Builder().WithLines("int x;").Prepare();
        using var parser = new RecordingParser(paused: true);
        var highlighter = new CSharpHighlighter(parser);
        var pending = highlighter.HighlightAsync(request, default);
        await parser.WaitForStartAsync();
        highlighter.Release(request.Snapshot.DocumentId);
        parser.Resume();
        await pending.WaitAsync(RecordingParser.Timeout);

        await highlighter.HighlightAsync(request, default);

        Assert.Equal((2, 2, 0), (parser.Started, parser.Completed, parser.Canceled));
    }

    [Fact]
    public async Task Edit_LongDenseLineFallsBackToWorker()
    {
        var line = "int[] items = [" + string.Concat(Enumerable.Repeat("1,", 1000)) + "]; // note";
        var highlighter = new CSharpHighlighter();
        var original = await highlighter.HighlightAsync(new Builder().WithLines(line).Prepare(), default);
        var end = new TextPosition(0, line.Length);
        Assert.True(original[0].Length > 1000);
        Assert.Null(highlighter.TryEdit(original, new(1, 2, end, end, "x", 0), line + "x"));
    }

    private static void AssertOrdered(HighlightRequest request, HighlightLines result)
    {
        for (var i = result.FirstLine; i < result.FirstLine + result.Lines.Length; i++)
        {
            var end = 0;
            foreach (var span in result[i])
            {
                Assert.InRange(span.Start, end, span.End - 1);
                Assert.InRange(span.End, span.Start + 1, request.Snapshot.Content.Lines[i].Length);
                end = span.End;
            }
        }
    }

    private sealed class Builder
    {
        private string[] _lines = [];

        public Builder WithLines(params string[] lines)
        {
            _lines = lines;
            return this;
        }

        public HighlightRequest Prepare() => new(new(Guid.NewGuid(), 1, new(_lines)), 0, _lines.Length, []);
    }
}
