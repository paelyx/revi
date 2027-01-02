using System.Diagnostics;
using System.Text;
using Paelyx.Revi.Application;
using Paelyx.Revi.FileSystem;
using Paelyx.Revi.Git;
using Paelyx.Revi.Highlighting;
using Paelyx.Revi.Host;
using Xunit;

namespace Paelyx.Revi.IntegrationTests;

public sealed class ReadingSessionIntegrationTests
{
    [Theory]
    [InlineData("a\rb\nc\nd", 0, "\n", "a\r\r\nb\nc\nd", 2)]
    [InlineData("a\rb\nc\rd", 1, "\n", "a\rb\r\n\nc\rd", 2)]
    [InlineData("a\rb\nc\nd", 0, "\r\n\n", "a\r\r\n\nb\nc\nd", 3)]
    [InlineData("a\rb\nc\rd", 1, "\n\n", "a\rb\r\r\n\nc\rd", 3)]
    public async Task Insert_BreakNextToLoneSeparator_SurvivesUndoRedoSaveAndReopen(
        string original, int column, string inserted, string expected, int caretLine)
    {
        using var fixture = new Fixture().WithFile("a.txt", original);
        var path = fixture.PathOf("a.txt");
        using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter(), new(false));
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        var tab = session.Editor!;
        var start = new TextPosition(1, column);
        var expectedLines = expected.ReplaceLineEndings("\n").Split('\n');
        session.MoveCaret(start, false);

        Assert.True(session.Insert(inserted));
        Assert.Equal(expectedLines, tab.Content!.Lines);
        Assert.Equal(new TextPosition(caretLine, 0), tab.Caret);
        Assert.True(session.Undo());
        Assert.Equal(start, tab.Caret);
        Assert.Equal(["a", "b", "c", "d"], tab.Content.Lines);
        Assert.False(tab.IsModified);
        Assert.True(session.Undo(redo: true));
        Assert.Equal(expectedLines, tab.Content.Lines);
        Assert.Equal(new TextPosition(caretLine, 0), tab.Caret);
        Assert.True(session.SaveActive());
        await WaitForPendingReadsAsync(session);
        Assert.Equal(Encoding.UTF8.GetBytes(expected), await File.ReadAllBytesAsync(path));

        using var reopened = new ReadingSession(path, new ProjectReader());
        await WaitForPendingReadsAsync(reopened);
        Assert.Equal(expectedLines, reopened.ActiveTab!.Content!.Lines);
    }

    [Fact]
    public async Task Undo_JoiningCrAndLf_RestoresBothEndingsAndSavesOnlyTheNextEdit()
    {
        using var fixture = new Fixture().WithFile("a.txt", "a\rb\nc");
        var path = fixture.PathOf("a.txt");
        using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter(), new(false));
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        var tab = session.Editor!;
        session.MoveCaret(new(1, 0), false);
        session.Delete(true);
        Assert.Equal(["a", "c"], tab.Content!.Lines);
        Assert.Equal("\r\n", tab.Content.Ending(0));
        Assert.Equal(new TextPosition(1, 0), tab.Caret);

        session.MoveCaret(default, false);
        session.MoveCaret(new(1, 0), true);
        session.Delete(true);
        Assert.Equal(["c"], tab.Content.Lines);
        for (var pass = 0; pass < 2; pass++)
        {
            if (pass > 0)
            {
                Assert.True(session.Undo(redo: true));
                Assert.Equal(["a", "c"], tab.Content.Lines);
                Assert.True(session.Undo(redo: true));
                Assert.Equal(["c"], tab.Content.Lines);
            }
            Assert.True(session.Undo());
            Assert.Equal(new TextPosition(1, 0), tab.Caret);
            Assert.Equal("a\r\n", tab.SelectedText);
            Assert.True(session.Undo());
            Assert.Equal(["a", "b", "c"], tab.Content.Lines);
            Assert.Equal(new TextPosition(1, 0), tab.Caret);
            Assert.False(tab.IsModified);
        }

        session.MoveCaret(new(1, 1), false);
        session.Insert("!");
        Assert.True(session.SaveActive());
        await WaitForPendingReadsAsync(session);
        Assert.Equal("a\rb!\nc"u8.ToArray(), await File.ReadAllBytesAsync(path));
    }

    [Fact]
    public async Task BrowseNestedDirectoriesAndPreviewFiles_KeepsDiskUnchangedAndHandlesDisappearedPaths()
    {
        using var fixture = new Fixture()
            .WithDirectory("src")
            .WithDirectory("src/Core")
            .WithDirectory("empty")
            .WithFile("README.md", "readme content")
            .WithFile("src/Program.cs", "Console.WriteLine(1);")
            .WithFile("src/Core/A.cs", "class A {}")
            .WithFile("src/vanishing.cs", "temporary");

        var readmeBytes = await File.ReadAllBytesAsync(fixture.PathOf("README.md"));
        var coreBytes = await File.ReadAllBytesAsync(fixture.PathOf("src/Core/A.cs"));

        using var session = new ReadingSession(fixture.Root, new ProjectReader());
        await WaitForPendingReadsAsync(session);

        Assert.Equal("README.md", session.Selected?.Name);
        Assert.Equal(["readme content"], session.ActiveTab?.Content?.Lines);

        // Move up to src and expand it
        while (session.Selected?.Name != "src")
            Assert.True(session.MoveSelection(-1));
        Assert.True(session.ExpandOrEnterSelected());
        await WaitForPendingReadsAsync(session);

        // Expand Core
        Assert.True(session.ExpandOrEnterSelected()); // enters Core
        Assert.Equal("Core", session.Selected?.Name);
        Assert.True(session.ExpandOrEnterSelected());
        await WaitForPendingReadsAsync(session);

        // Preview src/Core/A.cs with Space
        Assert.True(session.ExpandOrEnterSelected()); // enters A.cs
        Assert.Equal("A.cs", session.Selected?.Name);
        Assert.True(session.PreviewSelected());
        await WaitForPendingReadsAsync(session);
        Assert.Equal(Path.Combine("src", "Core", "A.cs"), session.Preview?.RelativePath);
        Assert.Equal(["class A {}"], session.Preview?.Content?.Lines);

        // Delete vanishing.cs on disk before previewing it -> typed NotFound error
        File.Delete(fixture.PathOf("src/vanishing.cs"));
        while (session.Selected?.Name != "vanishing.cs")
            Assert.True(session.MoveSelection(1));
        Assert.True(session.PreviewSelected());
        await WaitForPendingReadsAsync(session);
        Assert.Equal(ReadError.NotFound, session.Preview?.Content?.Error);

        // Replace empty directory with a file on disk before expanding it -> fails and collapses
        Directory.Delete(fixture.PathOf("empty"));
        await File.WriteAllTextAsync(fixture.PathOf("empty"), "now a file", new UTF8Encoding(false));
        while (session.Selected?.Name != "empty")
            Assert.True(session.MoveSelection(-1));
        Assert.True(session.ExpandOrEnterSelected());
        await WaitForPendingReadsAsync(session);
        Assert.Equal(TreeNodeState.Collapsed, session.SelectedNode!.State);
        Assert.Equal(ReadError.ReadFailed, session.SelectedNode.Error);

        // Verify untouched files on disk remain byte-for-byte identical
        Assert.Equal(readmeBytes, await File.ReadAllBytesAsync(fixture.PathOf("README.md")));
        Assert.Equal(coreBytes, await File.ReadAllBytesAsync(fixture.PathOf("src/Core/A.cs")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RevealActiveFile_RemovedVisibleFileOrDirectoryReplacementPreservesBufferAndOtherFiles(bool replace)
    {
        using var fixture = new Fixture().WithFile("A.txt", "original").WithFile("B.txt", "unchanged");
        using var session = new ReadingSession(fixture.Root, new ProjectReader());
        await WaitForPendingReadsAsync(session);
        var buffer = session.DisplayedContent;
        session.MoveSelection(1);
        session.EscapeTree();
        var selected = session.SelectedNode;
        var path = fixture.PathOf("A.txt");
        File.Delete(path);
        if (replace)
            Directory.CreateDirectory(path);

        session.RevealActiveFile();
        await WaitForPendingReadsAsync(session);

        Assert.Equal(ReadError.NotFound, session.RevealError);
        Assert.Same(selected, session.SelectedNode);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Same(buffer, session.DisplayedContent);
        Assert.Equal("unchanged", await File.ReadAllTextAsync(fixture.PathOf("B.txt")));
        Assert.False(File.Exists(path));
        Assert.Equal(replace, Directory.Exists(path));
    }

    [Fact]
    public async Task RevealActiveFile_DeepCollapsedPathUsesOriginalSnapshotAfterDiskContentChanges()
    {
        using var fixture = new Fixture().WithFile("src/Core/A.cs", "original").WithFile("README.md", "root");
        using var session = new ReadingSession(fixture.Root, new ProjectReader());
        await WaitForPendingReadsAsync(session);
        session.MoveSelection(-1);
        for (var i = 0; i < 2; i++)
        {
            Assert.True(session.ExpandOrEnterSelected());
            await WaitForPendingReadsAsync(session);
            Assert.True(session.ExpandOrEnterSelected());
        }
        session.OpenSelected();
        await WaitForPendingReadsAsync(session);
        var path = session.ActiveTab!.Path;
        await File.WriteAllTextAsync(path, "updated");
        session.FocusTree();
        session.MoveSelectionBy(-2);
        session.CollapseOrMoveToParent();
        session.MoveSelection(1);
        session.EscapeTree();

        session.RevealActiveFile();
        await WaitForPendingReadsAsync(session);

        Assert.Equal(path, session.Selected?.Path);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Equal(["original"], session.DisplayedContent?.Lines);
        Assert.Equal("updated", await File.ReadAllTextAsync(path));
        Assert.Equal("root", await File.ReadAllTextAsync(fixture.PathOf("README.md")));
    }

    [Fact]
    public async Task RevealActiveFile_RestoredFileInExpandedDirectory_RevealsFileAndPreservesSibling()
    {
        using var fixture = new Fixture()
            .WithFile("src/A.txt", "original")
            .WithFile("src/B.txt", "unchanged");
        using var session = new ReadingSession(fixture.Root, new ProjectReader());
        await WaitForPendingReadsAsync(session);

        Assert.True(session.ExpandOrEnterSelected()); // src
        await WaitForPendingReadsAsync(session);
        Assert.True(session.ExpandOrEnterSelected()); // src/A.txt
        session.OpenSelected();
        await WaitForPendingReadsAsync(session);
        var path = session.ActiveTab!.Path;

        // Remove A.txt and reload src so the expanded listing only contains B.txt.
        File.Delete(path);
        session.FocusTree();
        Assert.True(session.CollapseOrMoveToParent()); // src
        Assert.True(session.CollapseOrMoveToParent()); // collapse src
        Assert.True(session.ExpandOrEnterSelected());
        await WaitForPendingReadsAsync(session);
        Assert.Equal(["src", "B.txt"], session.TreeRows.Select(row => row.Entry.Name));
        Assert.True(session.ExpandOrEnterSelected()); // B.txt
        var bNode = session.SelectedNode!;

        session.RevealActiveFile();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(ReadError.NotFound, session.RevealError);

        await File.WriteAllTextAsync(path, "restored", new UTF8Encoding(false));
        session.RevealActiveFile();
        await WaitForPendingReadsAsync(session);

        Assert.Equal(path, session.Selected?.Path);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Null(session.RevealError);
        Assert.Same(bNode, session.TreeRows.Single(row => row.Entry.Name == "B.txt"));
        Assert.Equal("unchanged", await File.ReadAllTextAsync(fixture.PathOf("src/B.txt")));
    }

    [Theory]
    [InlineData("", false, "\n")]
    [InlineData("", true, "\n")]
    [InlineData("\r\n\r\n", true, "\r\n")]
    [InlineData("first\nsecond\n", false, "\n")]
    [InlineData("first\r\nsecond\nthird", true, "\r\n")]
    [InlineData("first\nsecond\r\nthird\r\nlast", false, "\r\n")]
    [InlineData("first\rsecond\rlast", true, "\r")]
    public async Task EditAndReopen_RetainsExactBytesAndUsesPreferredEnding(string original, bool bom, string ending)
    {
        using var fixture = new Fixture();
        var path = fixture.PathOf("a.txt");
        var encoding = new UTF8Encoding(bom);
        File.WriteAllText(path, original, encoding);
        using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter());
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        Assert.True(session.Insert("界\n"));
        Assert.True(session.Quit());
        Assert.False(session.ShouldQuit);
        await WaitForPendingReadsAsync(session);

        Assert.True(session.ShouldQuit);
        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes("界" + ending + original)];
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.Single(Directory.GetFiles(fixture.Root));
        using var reopened = new ReadingSession(path, new ProjectReader());
        await WaitForPendingReadsAsync(reopened);
        Assert.Equal("界", reopened.DisplayedContent!.Lines[0]);
        Assert.True(reopened.DisplayedContent.CanEdit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Edit_AtByteLimitCountsBomUtf8AndNormalizedBreaksBeforeChangingHistory(bool bom)
    {
        using var fixture = new Fixture();
        var path = fixture.PathOf("a.txt");
        var encoding = new UTF8Encoding(bom);
        const int limit = 2 * 1024 * 1024;
        var line = new string('x', limit - encoding.GetPreamble().Length - 5);
        File.WriteAllText(path, "abc\r\n" + line, encoding);
        using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter());
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        Assert.False(session.Insert("x"));
        Assert.False(session.SaveActive());
        Assert.False(session.Undo());
        session.MoveCaret(new(0, 3), true);
        Assert.False(session.Insert("Я\n"));
        Assert.Equal("abc", session.Editor!.SelectedText);
        Assert.True(session.Insert("界"));
        Assert.True(session.Undo());
        Assert.True(session.Insert("X\n"));
        Assert.False(session.Insert("x"));
        Assert.True(session.Undo());
        Assert.True(session.Undo(redo: true));
        Assert.False(session.Insert("x"));
        session.Quit();
        await WaitForPendingReadsAsync(session);
        Assert.True(session.ShouldQuit);
        Assert.Equal(limit, new FileInfo(path).Length);
        var reopened = await new ProjectReader().ReadFileAsync(path, CancellationToken.None);
        Assert.True(reopened.CanEdit);
        Assert.Equal(bom, reopened.HasBom);
        Assert.Equal(["X", "", line], reopened.Lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_LimitAndLongLines_PreservesMixedEndingsAndCanSaveAgain(bool bom)
    {
        using var fixture = new Fixture();
        var path = fixture.PathOf("a.txt");
        var encoding = new UTF8Encoding(bom);
        const string tail = "\r\nabc\n\r\n";
        var line = new string('x', 2 * 1024 * 1024 - tail.Length - encoding.GetPreamble().Length);
        File.WriteAllText(path, line + tail, encoding);
        using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter(), new(false));
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        session.MoveCaret(new(1, 0), false);
        Assert.True(session.Delete(true));
        Assert.True(session.SaveActive());
        await WaitForPendingReadsAsync(session);
        Assert.True(session.Insert("Z"));
        Assert.True(session.SaveActive());
        await WaitForPendingReadsAsync(session);

        byte[] expected = [.. encoding.GetPreamble(), .. encoding.GetBytes(line + "\r\nZbc\n\r\n")];
        Assert.Equal(expected, File.ReadAllBytes(path));
        Assert.False(session.ActiveTab!.IsModified);
    }

    [Theory]
    [InlineData("deleted", SaveError.Conflict)]
    [InlineData("same size and time", SaveError.Conflict)]
    [InlineData("read-only", SaveError.AccessDenied)]
    [InlineData("locked", SaveError.WriteFailed)]
    [InlineData("deny replacement", SaveError.WriteFailed)]
    public async Task FailedSave_RetainsBufferAndNeverRecreatesOrOverwritesTarget(string change, SaveError expected)
    {
        using var fixture = new Fixture().WithFile("a.txt", "old");
        var path = fixture.PathOf("a.txt");
        using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter());
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        Assert.True(session.Insert("my "));
        var time = File.GetLastWriteTimeUtc(path);
        if (change == "deleted")
            File.Delete(path);
        if (change == "same size and time")
        {
            File.WriteAllText(path, "new");
            File.SetLastWriteTimeUtc(path, time);
        }
        if (change == "read-only")
            File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var held = change switch
            {
                "locked" => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None),
                "deny replacement" => File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite),
                _ => null
            };
            session.Quit();
            await WaitForPendingReadsAsync(session);
            Assert.False(session.ShouldQuit);
            Assert.Equal(expected, session.ActiveTab!.SaveError);
            Assert.True(session.ActiveTab.IsModified);
            Assert.Equal(["my old"], session.DisplayedContent!.Lines);
        }
        finally
        {
            if (change == "read-only")
                File.SetAttributes(path, FileAttributes.Normal);
        }
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.tmp"));
        if (change == "deleted")
            Assert.False(File.Exists(path));
        else
            Assert.Equal(change == "same size and time" ? "new" : "old", File.ReadAllText(path));
    }

    [Fact]
    public async Task Save_InvalidUtf16InSnapshot_FailsDuringPreparationAndCleansUp()
    {
        using var fixture = new Fixture().WithFile("a", "initial");
        var path = fixture.PathOf("a");
        var preview = await new ProjectReader().ReadFileAsync(path, CancellationToken.None);
        var invalid = preview with { Lines = ["\uD800"] };

        var result = await new ProjectWriter().SaveAsync(path, invalid, preview.Version!);

        Assert.Equal(SaveError.WriteFailed, result.Error);
        Assert.Equal("initial", File.ReadAllText(path));
        Assert.Single(Directory.GetFiles(fixture.Root));
    }

    [Fact]
    public async Task PreviewReuse_ReadOnlyAndWideFilesCannotBeEdited()
    {
        using var fixture = new Fixture().WithFile("a", "original").WithFile("b", "readonly");
        var path = fixture.PathOf("b");
        File.WriteAllText(fixture.PathOf("a"), "wide", Encoding.Unicode);
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var session = new ReadingSession(fixture.Root, new ProjectReader(), new ProjectWriter());
            await WaitForPendingReadsAsync(session);
            session.OpenSelected();
            Assert.Equal(ReadError.UnsupportedEncoding, session.DisplayedContent!.ReadOnlyReason);
            Assert.False(session.Insert("abc"));
            session.FocusTree();
            session.MoveSelection(1);
            session.PreviewSelected();
            await WaitForPendingReadsAsync(session);
            var preview = session.DisplayedContent;
            session.OpenSelected();
            Assert.Same(preview, session.DisplayedContent);
            Assert.Equal(ReadError.AccessDenied, preview!.ReadOnlyReason);
            Assert.False(session.Insert("abc"));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void Settings_PortableTakesPrecedenceAndInvalidFileIsPreserved()
    {
        using var fixture = new Fixture().WithDirectory("exe").WithDirectory("custom");
        var exe = fixture.PathOf("exe");
        var custom = fixture.PathOf("custom");
        Assert.Equal(new EditorSettings(), SettingsLoader.Load(exe, null, fixture.Root));

        fixture.WithFile("Paelyx/Revi/settings.json", """{"editor":{"autoSaveDelayMs":300}}""")
            .WithFile("custom/settings.json", """{"editor":{"autoSave":false}}""")
            .WithFile("exe/settings.json", "{");
        Assert.Equal(new EditorSettings(true, 300), SettingsLoader.Load(exe, null, fixture.Root));
        Assert.Equal(new EditorSettings(false), SettingsLoader.Load(exe, custom, fixture.Root));

        fixture.WithFile("exe/portable", "");
        var settings = SettingsLoader.Load(exe, custom, fixture.Root);
        Assert.False(settings.AutoSave);
        Assert.NotNull(settings.Warning);
        Assert.Equal("{", File.ReadAllText(fixture.PathOf("exe/settings.json")));
        Assert.False(SettingsLoader.Load(exe, ".", fixture.Root).AutoSave);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EditAcrossTabs_PreviewDuringSaveAndReopenAfterExit(bool auto)
    {
        const string original = "first\r\nsecond\nthird\r\nlast";
        using var fixture = new Fixture().WithFile("a.txt", original).WithFile("b.txt", "other");
        var path = fixture.PathOf("a.txt");
        var writer = new DelayedWriter();
        using var session = new ReadingSession(path, new ProjectReader(), writer, new(auto, 60000));
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        session.MoveCaret(new(2, 5), false);
        session.Insert(" fragment");
        session.MoveHorizontal(false, true);
        session.Editor!.FollowCaret(2, 5, 13);
        var state = (session.Editor.Caret, session.Editor.Selection, session.FirstLine, session.FirstColumn);
        session.FocusTree();
        Assert.Equal(auto ? 1 : 0, writer.Count);
        session.MoveSelection(1);
        session.OpenSelected();
        while (session.DisplayedContent is null)
        {
            await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
            session.UpdateReads();
        }
        session.FocusTree();
        session.MoveSelection(-1);
        session.PreviewSelected();
        Assert.Equal("third fragment", session.DisplayedContent.Lines[2]);
        session.EscapeTree();
        Assert.Equal(["other"], session.DisplayedContent.Lines);
        session.SwitchTab(-1);
        Assert.Equal(state, (session.Editor.Caret, session.Editor.Selection, session.FirstLine, session.FirstColumn));
        session.Undo();
        Assert.True(session.Undo(redo: true));
        session.MoveHorizontal(false, true);
        session.Insert("T");
        Assert.Equal(original, File.ReadAllText(path));
        session.Quit();
        if (!auto)
        {
            Assert.Equal(0, writer.Count);
            session.ResolveClose(true);
        }

        Assert.False(session.ShouldQuit);
        writer.Release.SetResult();
        await WaitForPendingReadsAsync(session);
        Assert.True(session.ShouldQuit);
        Assert.Equal(auto ? 2 : 1, writer.Count);
        Assert.Equal("first\r\nsecond\nthird fragmenT\r\nlast"u8.ToArray(), File.ReadAllBytes(path));
        using var reopened = new ReadingSession(path, new ProjectReader());
        await WaitForPendingReadsAsync(reopened);
        Assert.Equal("third fragmenT", reopened.DisplayedContent!.Lines[2]);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Highlighting_PreviewUsesLiveEditsAcrossUndoRedoAndSave(bool auto, bool conflict)
    {
        const string original = "\"original\"\r\nreturn 0;\n// end\r";
        using var fixture = new Fixture().WithFile("a.cs", original).WithFile("b.cs", "int b;");
        var path = fixture.PathOf("a.cs");
        var writer = new DelayedWriter();
        using var session = new ReadingSession(path, new ProjectReader(), writer, new(auto, 60000),
            highlighter: new CSharpHighlighter());
        await WaitForPendingReadsAsync(session);
        session.OpenSelected();
        var tab = session.Editor!;
        var before = await HighlightAsync(session);
        Assert.Equal(HighlightKind.StringLiteral, Assert.Single(before[0]).Kind);
        session.MoveCaret(new(0, 10), true);
        session.Insert("// changed");
        Assert.True(session.Undo());
        Assert.Equal(HighlightKind.StringLiteral, Assert.Single((await HighlightAsync(session))[0]).Kind);
        Assert.True(session.Undo(redo: true));
        session.Insert(" pasted");
        session.MoveHorizontal(false, true);
        tab.FollowCaret(4, 6, 16);
        var state = (tab.Caret, tab.Selection, tab.FirstColumn);
        var colors = await HighlightAsync(session);
        Assert.Equal(new HighlightSpan(0, 17, HighlightKind.LineComment), Assert.Single(colors[0]));
        Assert.Equal(HighlightKind.Keyword, colors[1][0].Kind);
        session.FocusTree();
        Assert.Equal(auto ? 1 : 0, writer.Count);
        session.PreviewSelected();
        Assert.Same(colors, session.HighlightVisibleLines(4));
        Assert.Equal(0, session.FirstColumn);
        session.MoveSelection(1);
        Assert.Same(tab.Content, session.DisplayedContent);
        Assert.Equal("// changed pasted", session.DisplayedContent!.Lines[0]);
        Assert.Equal(Encoding.UTF8.GetBytes(original), File.ReadAllBytes(path));
        session.EscapeTree();
        Assert.Equal(state, (tab.Caret, tab.Selection, tab.FirstColumn));
        Assert.Same(colors, session.HighlightVisibleLines(4));

        if (conflict)
            File.WriteAllText(path, "external");
        writer.Release.SetResult();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(conflict ? SaveError.Conflict : null, tab.SaveError);
        session.FocusTree();
        session.OpenSelected();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(HighlightKind.Keyword, (await HighlightAsync(session))[0][0].Kind);
        session.FocusTree();
        session.MoveSelection(-1);
        session.PreviewSelected();
        Assert.Equal(HighlightKind.LineComment, Assert.Single((await HighlightAsync(session))[0]).Kind);
        session.EscapeTree();
        Assert.Equal("int b;", session.DisplayedContent!.Lines[0]);
        Assert.Equal(HighlightKind.Keyword, (await HighlightAsync(session))[0][0].Kind);
        var expected = conflict ? "external" : auto ? "// changed pasted\r\nreturn 0;\n// end\r" : original;
        Assert.Equal(Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(path));
        Assert.Equal(auto ? 1 : 0, writer.Count);
    }

    [Theory]
    [InlineData("a.CS", "near", true)]
    [InlineData("a.cs", "large", false)]
    [InlineData("a.cs", "empty", false)]
    [InlineData("a.cs", "binary", false)]
    [InlineData("a.cs", "invalid", false)]
    [InlineData("a.cs", "read-only", true)]
    [InlineData("a.cs", "broken", true)]
    [InlineData("a.txt", "plain", false)]
    public async Task Highlighting_RespectsReadLimitsAndPreservesOriginalBytes(string name, string kind, bool expected)
    {
        using var fixture = new Fixture().WithFile("00.md", "start").WithFile(name, "");
        var path = fixture.PathOf(name);
        var bytes = kind switch
        {
            "near" => Encoding.UTF8.GetBytes("int x;\r\n//" + new string('a', FilePreview.MaxBytes - 10)),
            "large" => new byte[FilePreview.MaxBytes + 1],
            "empty" => [],
            "binary" => [0, 1, 2],
            "invalid" => [255, 254, 255],
            "broken" => "int x = \"unfinished"u8.ToArray(),
            _ => "\uFEFFint x;\u2028int y;\r\nreturn;\n"u8.ToArray()
        };
        File.WriteAllBytes(path, bytes);
        if (kind == "read-only")
            File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var session = new ReadingSession(fixture.PathOf("00.md"), new ProjectReader(), new ProjectWriter(),
                highlighter: new CSharpHighlighter());
            await WaitForPendingReadsAsync(session);
            session.MoveSelection(1);
            Assert.Equal(name, session.Selected!.Name);
            session.PreviewSelected();
            await WaitForPendingReadsAsync(session);
            Assert.Null(session.HighlightVisibleLines(4));
            Assert.Equal(expected, session.PendingRead is not null);
            if (expected)
            {
                var colors = await HighlightAsync(session);
                Assert.Equal(new HighlightSpan(0, 3, HighlightKind.Keyword), colors[0][0]);
                session.OpenSelected();
                Assert.Same(colors, session.HighlightVisibleLines(4));
                if (kind == "read-only")
                {
                    Assert.Equal(HighlightKind.Keyword, colors[1][0].Kind);
                    Assert.False(session.Insert("change"));
                }
            }
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        finally
        {
            if (kind == "read-only")
                File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_UsesOpenUtf8TextAndLeavesOriginalBytesIntact(bool readOnly)
    {
        using var fixture = new Fixture().WithFile("a.txt", "\uFEFFкот\r\n猫\nКОТ");
        var path = fixture.PathOf("a.txt");
        var before = File.ReadAllBytes(path);
        if (readOnly)
            File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            using var session = new ReadingSession(path, new ProjectReader(), new ProjectWriter(), new(false));
            await WaitForPendingReadsAsync(session);
            session.OpenSelected();
            Assert.Equal(!readOnly, session.Insert("кот\n"));
            session.OpenSearch();
            session.InsertSearchText("Кот");
            await WaitForPendingReadsAsync(session);
            Assert.Equal(readOnly ? 2 : 3, session.Search!.Count);
            session.MoveMatch(true);
            Assert.Equal(new TextPosition(readOnly ? 2 : 3, 0), session.Editor!.Caret);
            session.CloseSearch();
            Assert.Equal(!readOnly, session.Editor.IsModified);
            Assert.Equal(before, File.ReadAllBytes(path));
            Assert.Single(Directory.GetFiles(fixture.Root));
        }
        finally
        {
            if (readOnly)
                File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Theory]
    [InlineData("src")]
    [InlineData("src/file.txt")]
    public async Task Changes_FromSubdirectory_UsesWholeWorktreeWithoutWriting(string start)
    {
        using var repo = new Fixture().WithFile("src/file.txt", "original").WithFile("a.txt", "base")
            .WithFile("z.txt", "base").WithFile(".gitignore", "ignored/\n");
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        Git(repo, "mv", "a.txt", "b файл.txt");
        repo.WithFile("b файл.txt", "rename edited").WithFile("src/file.txt", "staged");
        Git(repo, "add", "src/file.txt");
        repo.WithFile("src/file.txt", "unstaged").WithFile("ignored/deep/file", "hidden").WithFile("new file", "new");
        File.Delete(repo.PathOf("z.txt"));

        string[] paths = [".git/index", ".git/HEAD", ".git/refs/heads/main", "src/file.txt", "b файл.txt", "new file", "ignored/deep/file"];
        var before = paths.Select(path => (File.GetLastWriteTimeUtc(repo.PathOf(path)), File.ReadAllBytes(repo.PathOf(path)))).ToArray();
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.PathOf(start), new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal(repo.PathOf("src"), session.Root);
        var snapshot = Assert.IsType<GitSnapshot>(session.Changes.Snapshot);
        Assert.Equal(repo.Root, snapshot.Root);
        Assert.Equal('M', snapshot.Marker(repo.PathOf("src")));
        Assert.Equal('I', snapshot.Marker(repo.PathOf(Path.Combine("ignored", "deep", "file"))));
        Assert.Equal([new GitChange("b файл.txt", 'R', 'M', "a.txt"), new("src/file.txt", 'M', 'M'), new("z.txt", '.', 'D')],
            snapshot.Files(GitGroup.Changes).Select(file => file.Change));
        Assert.Equal("new file", Assert.Single(snapshot.Files(GitGroup.Unversioned)).Change.Path);

        session.FocusChanges();
        session.OpenChange();
        await WaitForPendingReadsAsync(session);
        Assert.Equal("rename edited", session.Editor!.Content!.Lines[0]);
        session.RevealActiveFile();
        Assert.Equal(ReadError.OutsideRoot, session.RevealError);
        Assert.True(session.ShowingChanges);
        session.FocusChanges();
        session.MoveChange(2);
        session.OpenChange();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(ReadError.NotFound, session.OpenError);
        Assert.False(File.Exists(repo.PathOf("z.txt")));
        Assert.Equal(SessionFocus.Changes, session.Focus);
        for (var i = 0; i < paths.Length; i++)
        {
            var path = repo.PathOf(paths[i]);
            Assert.Equal(before[i].Item1, File.GetLastWriteTimeUtc(path));
            Assert.Equal(before[i].Item2, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public async Task Changes_OpeningPreviewAfterExternalEdit_ReadsTheWorkingFile()
    {
        using var repo = new Fixture().WithFile("README.md", "doc").WithFile("a.txt", "before");
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.Root, new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        session.MoveSelectionBy(-1);
        Assert.Equal("a.txt", session.Selected!.Name);
        session.PreviewSelected();
        await WaitForPendingReadsAsync(session);
        Assert.Equal("before", session.Preview!.Content!.Lines[0]);
        repo.WithFile("a.txt", "after");
        await WaitForGitAsync(session, () => session.Changes.Selected?.Change.Path == "a.txt");
        session.FocusChanges();
        session.OpenChange();
        await WaitForPendingReadsAsync(session);
        Assert.Null(session.Preview);
        Assert.Equal("after", session.Editor!.Content!.Lines[0]);
    }

    [Theory]
    [InlineData("src")]
    [InlineData("src/A.txt")]
    public async Task Changes_DifferentStartupCasing_ReusesEditedTabAndMarker(string start)
    {
        using var repo = new Fixture().WithFile("Src/a.txt", "original");
        if (!Directory.Exists(repo.PathOf("src")))
            return;
        Git(repo, "init", "-b", "main");
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.PathOf(start), new ProjectReader(), settings: new(false), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal('?', session.Changes.Snapshot!.Marker(session.Selected!.Path));
        session.OpenSelected();
        Assert.True(session.Insert("local "));
        session.FocusChanges();
        Assert.Equal("Src/a.txt", session.Changes.Selected!.Change.Path);
        Assert.True(session.IsModified(session.Changes.Selected.FullPath));
        session.OpenChange();
        await WaitForPendingReadsAsync(session);
        Assert.Same(Assert.Single(session.Tabs), session.Editor);
        Assert.Equal("local original", session.Editor!.Content!.Lines[0]);
        Assert.Equal("original", File.ReadAllText(repo.PathOf("Src/a.txt")));
    }

    [Fact]
    public async Task Changes_NestedRepositoryAppearsAndMovesAway_ReplacesWatchers()
    {
        using var repo = new Fixture().WithFile("src/deep/a.txt", "original");
        Git(repo, "init", "-b", "parent");
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.PathOf("src/deep"), new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal("parent", session.Changes.Snapshot!.Branch);
        Git(repo, "-C", "src", "init", "-b", "child");
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Branch == "child");
        Assert.Equal("deep/a.txt", session.Changes.Selected!.Change.Path);
        Directory.Move(repo.PathOf("src/.git"), repo.PathOf("src/backup"));
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Branch == "parent");
        repo.WithFile("outside.txt", "new");
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Marker(repo.PathOf("outside.txt")) == '?');
        Directory.Move(repo.PathOf("src/backup"), repo.PathOf("src/.git"));
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Branch == "child");
        Assert.Single(session.Changes.Snapshot!.Files(GitGroup.Unversioned));
    }

    [Fact]
    public async Task Changes_ExternalFileIndexBranchAndBrokenIndex_WakeIdleSession()
    {
        using var repo = new Fixture().WithDirectory("src");
        Git(repo, "init", "-b", "main");
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.Root, new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal(GitState.Clean, session.Changes.State);
        Assert.Equal("main", session.Changes.Snapshot!.Branch);
        Assert.Null(session.Changes.Snapshot.Head);

        repo.WithFile("src/new.txt", "new");
        await WaitForGitAsync(session, () => session.Changes.Snapshot!.Marker(repo.PathOf("src")) == '?');
        Assert.False(session.ShowingChanges);
        Git(repo, "add", "src/new.txt");
        await WaitForGitAsync(session, () => session.Changes.Selected?.Change.Index == 'A');
        Git(repo, "commit", "-m", "first");
        await WaitForGitAsync(session, () => session.Changes.State == GitState.Clean);
        Git(repo, "switch", "-c", "second");
        await WaitForGitAsync(session, () => session.Changes.Snapshot!.Branch == "second");
        Git(repo, "switch", "--detach");
        await WaitForGitAsync(session, () => session.Changes.Snapshot!.Branch is null);
        Assert.NotNull(session.Changes.Snapshot.Head);

        var index = repo.PathOf(".git/index");
        var bytes = File.ReadAllBytes(index);
        File.WriteAllText(index, "bad");
        await WaitForGitAsync(session, () => session.Changes.IsStale);
        File.WriteAllBytes(index, bytes);
        await WaitForGitAsync(session, () => session.Changes.State == GitState.Clean);
    }

    [Fact]
    public async Task Changes_ConflictAppearsOnceAndWinsParentColor()
    {
        using var repo = new Fixture().WithFile("src/a", "base");
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "first");
        Git(repo, "switch", "-c", "other");
        repo.WithFile("src/a", "other");
        Git(repo, "commit", "-am", "second");
        Git(repo, "switch", "main");
        repo.WithFile("src/a", "main");
        Git(repo, "commit", "-am", "third");
        Git(repo, "merge", "other");
        repo.WithFile("src/b", "new");
        using var git = new GitStatusReader();
        var result = await git.ReadAsync(repo.Root, 1, null, default);
        var snapshot = Assert.IsType<GitSnapshot>(result.Snapshot);
        Assert.Equal(2, snapshot.Count);
        Assert.Empty(snapshot.Files(GitGroup.Changes));
        Assert.Equal(new GitChange("src/a", 'U', 'U', Conflict: true), Assert.Single(snapshot.Files(GitGroup.Conflicts)).Change);
        Assert.Equal('!', snapshot.Marker(repo.PathOf("src")));
    }

    [Fact]
    public async Task Changes_OutsideRepositoryAndMissingExecutable_AreDistinct()
    {
        using var repo = new Fixture().WithFile("file", "text");
        using var git = new GitStatusReader();
        using var missing = new GitStatusReader(repo.PathOf("nonexistent.exe"));
        Assert.Equal(GitState.OutsideRepository, (await git.ReadAsync(repo.Root, 1, null, default)).State);
        Assert.Equal(GitState.Unavailable, (await missing.ReadAsync(repo.Root, 1, null, default)).State);
    }

    [Fact]
    public async Task Changes_InheritedGitPaths_DoNotRedirectDiscoveryOrOpening()
    {
        using var repo = new Fixture().WithFile("local.txt", "local");
        using var other = new Fixture().WithFile("other.txt", "other");
        Git(repo, "init", "-b", "local");
        Git(other, "init", "-b", "other");
        Git(other, "add", ".");
        var overrides = new Dictionary<string, string>
        {
            ["GIT_DIR"] = other.PathOf(".git"),
            ["GIT_COMMON_DIR"] = other.PathOf(".git"),
            ["GIT_WORK_TREE"] = other.Root,
            ["GIT_INDEX_FILE"] = other.PathOf(".git/index")
        };
        var previous = overrides.Keys.ToDictionary(key => key, Environment.GetEnvironmentVariable);
        try
        {
            foreach (var (key, value) in overrides)
                Environment.SetEnvironmentVariable(key, value);
            using var git = new GitStatusReader();
            using var session = new ReadingSession(repo.Root, new ProjectReader(), git: git);
            await WaitForPendingReadsAsync(session);
            Assert.Equal("local", session.Changes.Snapshot!.Branch);
            Assert.Equal(repo.PathOf("local.txt"), session.Changes.Selected!.FullPath);
            session.FocusChanges();
            session.OpenChange();
            await WaitForPendingReadsAsync(session);
            Assert.Equal("local", session.Editor!.Content!.Lines[0]);
            Assert.Equal(other.Root, Environment.GetEnvironmentVariable("GIT_WORK_TREE"));
        }
        finally
        {
            foreach (var (key, value) in previous)
                Environment.SetEnvironmentVariable(key, value);
        }
    }

    [Fact]
    public async Task Changes_LinkedWorktree_SeesPrivateIndexAndSharedBranchRef()
    {
        using var repo = new Fixture().WithFile("a.txt", "original");
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        Git(repo, "worktree", "add", "-b", "linked", "other");
        repo.WithFile("a.txt", "second");
        Git(repo, "commit", "-am", "second");

        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.PathOf("other/a.txt"), new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal("linked", session.Changes.Snapshot!.Branch);
        var original = session.Changes.Snapshot.Head;
        Git(repo, "update-ref", "refs/heads/linked", "main");
        await WaitForGitAsync(session, () => session.Changes.Snapshot!.Head != original);
        Assert.Equal('M', session.Changes.Selected!.Change.Index);
        repo.WithFile("other/a.txt", "second");
        Git(repo, "-C", "other", "add", "a.txt");
        await WaitForGitAsync(session, () => session.Changes.State == GitState.Clean);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Equal("original", session.ActiveTab!.Content!.Lines[0]);
    }

    [Fact]
    public async Task Changes_DeletionAfterSnapshot_DoesNotOpenOrRecreateTheFile()
    {
        using var repo = new Fixture().WithFile("README.md", "original").WithFile("a.txt", "base");
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        repo.WithFile("a.txt", "edited");
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.Root, new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        session.FocusChanges();
        await WaitForPendingReadsAsync(session);
        var selected = session.Changes.Selected!;
        File.Delete(selected.FullPath);

        session.OpenChange();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(ReadError.NotFound, session.OpenError);
        Assert.False(File.Exists(selected.FullPath));
        Assert.Equal("README.md", Assert.Single(session.Tabs).Name);
        Assert.Equal(SessionFocus.Changes, session.Focus);
    }

    [Fact]
    public async Task Changes_TrackedFileCaseOnlyRename_ReusesTabPreservesEditsAndRevealsInTree()
    {
        using var repo = new Fixture().WithFile("readme.txt", "original").WithFile("z.txt", "other");
        if (!File.Exists(repo.PathOf("Readme.txt")))
            return;
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        File.Move(repo.PathOf("readme.txt"), repo.PathOf("readme.tmp"));
        File.Move(repo.PathOf("readme.tmp"), repo.PathOf("Readme.txt"));
        File.WriteAllText(repo.PathOf("Readme.txt"), "changed");

        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.Root, new ProjectReader(), settings: new(false), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal("Readme.txt", session.Selected!.Name);
        Assert.Equal('M', session.Changes.Snapshot!.Marker(session.Selected.Path));
        Assert.Equal("readme.txt", session.Changes.Selected!.Change.Path);
        Assert.Equal(repo.PathOf("Readme.txt"), session.Changes.Selected.FullPath);

        session.OpenSelected();
        Assert.True(session.Insert("local "));
        session.FocusChanges();
        Assert.True(session.IsModified(session.Changes.Selected.FullPath));
        session.OpenChange();
        await WaitForPendingReadsAsync(session);
        Assert.Same(Assert.Single(session.Tabs), session.Editor);
        Assert.Equal("local changed", session.Editor!.Content!.Lines[0]);
        Assert.Equal("changed", File.ReadAllText(repo.PathOf("Readme.txt")));

        Assert.True(session.RevealActiveFile());
        await WaitForPendingReadsAsync(session);
        Assert.Null(session.RevealError);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Equal("Readme.txt", session.Selected!.Name);

        using var gitFromF4 = new GitStatusReader();
        using var sessionFromF4 = new ReadingSession(repo.PathOf("z.txt"), new ProjectReader(), settings: new(false), git: gitFromF4);
        await WaitForPendingReadsAsync(sessionFromF4);
        sessionFromF4.FocusChanges();
        await WaitForPendingReadsAsync(sessionFromF4);
        sessionFromF4.OpenChange();
        await WaitForPendingReadsAsync(sessionFromF4);
        Assert.Equal("Readme.txt", sessionFromF4.ActiveTab!.Name);
        Assert.True(sessionFromF4.RevealActiveFile());
        await WaitForPendingReadsAsync(sessionFromF4);
        Assert.Null(sessionFromF4.RevealError);
        Assert.Equal(SessionFocus.Tree, sessionFromF4.Focus);
        Assert.Equal("Readme.txt", sessionFromF4.Selected!.Name);
    }

    [Fact]
    public async Task Changes_TrackedFileCaseRenamedWhileOpen_KeepsTabEditsUndoMarkerAndReveal()
    {
        using var repo = new Fixture().WithFile("src/readme.txt", "disk before");
        if (!File.Exists(repo.PathOf("Src/Readme.txt")))
            return;
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        File.WriteAllText(repo.PathOf("src/readme.txt"), "disk after");

        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.PathOf("src"), new ProjectReader(), settings: new(false), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal("readme.txt", session.Selected!.Name);
        Assert.Equal('M', session.Changes.Snapshot!.Marker(session.Selected.Path));
        session.OpenSelected();
        var tab = session.Editor!;
        Assert.True(session.Insert("edit"));
        Assert.Equal("editdisk after", tab.Content!.Lines[0]);

        var renamedPath = repo.PathOf(Path.Combine("src", "Readme.txt"));
        File.Move(repo.PathOf("src/readme.txt"), repo.PathOf("src/readme.tmp"));
        File.Move(repo.PathOf("src/readme.tmp"), renamedPath);
        await WaitForGitAsync(session, () => session.Changes.Selected?.FullPath == renamedPath);

        Assert.Equal(renamedPath, session.Selected.Path);
        Assert.Equal('M', session.Changes.Snapshot!.Marker(session.Selected.Path));
        Assert.True(session.IsModified(session.Changes.Selected!.FullPath));

        session.FocusChanges();
        await WaitForPendingReadsAsync(session);
        session.OpenChange();
        await WaitForPendingReadsAsync(session);
        Assert.Same(tab, Assert.Single(session.Tabs));
        Assert.Same(tab, session.Editor);
        Assert.Equal("editdisk after", tab.Content.Lines[0]);

        Assert.True(session.RevealActiveFile());
        await WaitForPendingReadsAsync(session);
        Assert.Null(session.RevealError);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Equal("Readme.txt", session.Selected.Name);

        session.OpenSelected();
        Assert.Same(tab, Assert.Single(session.Tabs));
        Assert.True(session.Undo());
        Assert.Equal("disk after", tab.Content.Lines[0]);
    }

    [Fact]
    public async Task Changes_RenamedExpandedDirectory_UpdatesTrackedAndUntrackedDescendants()
    {
        using var repo = new Fixture().WithFile("src/sub/tracked.txt", "base");
        if (!Directory.Exists(repo.PathOf("Src")))
            return;
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        repo.WithFile("src/sub/new.txt", "new").WithFile("src/other.txt", "other");

        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.Root, new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        session.MoveSelection(1);
        Assert.Equal("src", session.Selected!.Name);
        session.ExpandOrEnterSelected();
        await WaitForPendingReadsAsync(session);
        session.ExpandOrEnterSelected();
        Assert.Equal("sub", session.Selected.Name);
        session.ExpandOrEnterSelected();
        await WaitForPendingReadsAsync(session);

        Directory.Move(repo.PathOf("src"), repo.PathOf("temp"));
        Directory.Move(repo.PathOf("temp"), repo.PathOf("Src"));
        await WaitForGitAsync(session, () => session.Changes.Snapshot!.Marker(repo.PathOf("Src")) == '?');

        string[] paths = ["Src", Path.Combine("Src", "sub"), Path.Combine("Src", "sub", "new.txt"),
            Path.Combine("Src", "sub", "tracked.txt"), Path.Combine("Src", "other.txt")];
        Assert.Equal(paths, session.TreeRows.Skip(1).Select(node => node.RelativePath));
        Assert.Equal(paths.Select(repo.PathOf), session.TreeRows.Skip(1).Select(node => node.Entry.Path));
    }

    [Fact]
    public async Task Changes_CaseRenamedDirectoryWithUntrackedFile_MatchesDiskCasing()
    {
        using var repo = new Fixture().WithFile("src/tracked.txt", "base");
        if (!Directory.Exists(repo.PathOf("Src")))
            return;
        Git(repo, "init", "-b", "main");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "initial");
        Directory.Move(repo.PathOf("src"), repo.PathOf("src.tmp"));
        Directory.Move(repo.PathOf("src.tmp"), repo.PathOf("Src"));
        File.WriteAllText(repo.PathOf("Src/NewFile.TXT"), "new");

        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.Root, new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        var expectedPath = repo.PathOf(Path.Combine("Src", "NewFile.TXT"));
        var file = Assert.Single(session.Changes.Snapshot!.Files(GitGroup.Unversioned));
        Assert.Equal(expectedPath, file.FullPath);
        Assert.Equal('?', session.Changes.Snapshot.Marker(repo.PathOf("Src")));
        Assert.Equal('?', session.Changes.Snapshot.Marker(expectedPath));
    }

    [Theory]
    [InlineData("Src")]
    [InlineData("Src/sub")]
    public async Task Changes_InitializingEmptyNestedGitDirectory_SwitchesFromParentBeforeOpening(string start)
    {
        using var repo = new Fixture().WithFile("Other.txt", "parent").WithDirectory("Src/sub");
        Git(repo, "init", "-b", "parent");
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.PathOf(start), new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        session.FocusChanges();
        await WaitForPendingReadsAsync(session);
        var generation = session.Changes.Snapshot!.Generation;

        repo.WithDirectory("Src/.git");
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Generation > generation);
        Assert.Equal("parent", session.Changes.Snapshot.Branch);
        Assert.Equal("Other.txt", session.Changes.Selected!.Change.Path);

        Git(repo, "-C", "Src", "init", "-b", "child");
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Branch == "child");
        Assert.Equal(repo.PathOf("Src"), session.Changes.Snapshot.Root);
        Assert.Equal(GitState.Clean, session.Changes.State);
        Assert.Null(session.Changes.Selected);
        Assert.False(session.OpenChange());
        Assert.Empty(session.Tabs);
    }

    [Fact]
    public async Task Changes_BrokenNestedRepository_ClearsParentSnapshotBlocksOldF4AndRecovers()
    {
        using var repo = new Fixture().WithFile("Other.txt", "parent").WithFile("Src/a.txt", "child");
        Git(repo, "init", "-b", "parent");
        Git(repo, "add", ".");
        Git(repo, "commit", "-m", "parent");
        repo.WithFile("Other.txt", "parent-edited");

        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.PathOf("Src"), new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal("parent", session.Changes.Snapshot!.Branch);
        Assert.Equal("Other.txt", session.Changes.Selected!.Change.Path);
        session.FocusChanges();
        await WaitForPendingReadsAsync(session);

        Git(repo, "-C", "Src", "init", "-b", "child");
        Git(repo, "-C", "Src", "add", "a.txt");
        var index = repo.PathOf("Src/.git/index");
        var validIndex = File.ReadAllBytes(index);
        File.WriteAllText(index, "bad");

        session.FocusChanges();
        await WaitForGitAsync(session, () => session.Changes.State == GitState.Failed && session.Changes.Snapshot is null);
        Assert.False(session.Changes.IsStale);
        Assert.Null(session.Changes.Selected);
        Assert.False(session.OpenChange());
        Assert.Single(session.Tabs);
        Assert.Equal("a.txt", session.Tabs[0].Name);

        File.WriteAllBytes(index, validIndex);
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Branch == "child");
        Assert.Equal(GitState.Ready, session.Changes.State);
        Assert.Equal("a.txt", session.Changes.Selected!.Change.Path);
        Assert.Equal('A', session.Changes.Selected.Change.Index);

        Directory.Move(repo.PathOf("Src/.git"), repo.PathOf("Src/backup"));
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Branch == "parent");
        Assert.Equal("Other.txt", session.Changes.Selected!.Change.Path);

        var config = repo.PathOf("Src/backup/config");
        var validConfig = File.ReadAllBytes(config);
        File.WriteAllText(config, "[core\nbroken");
        Directory.Move(repo.PathOf("Src/backup"), repo.PathOf("Src/.git"));
        await WaitForGitAsync(session, () => session.Changes.State == GitState.Failed && session.Changes.Snapshot is null);
        Assert.False(session.Changes.IsStale);
        Assert.Null(session.Changes.Selected);
        Assert.False(session.OpenChange());
        Assert.Single(session.Tabs);

        File.WriteAllBytes(repo.PathOf("Src/.git/config"), validConfig);
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Branch == "child");
        Assert.Equal(GitState.Ready, session.Changes.State);
        Assert.Equal("a.txt", session.Changes.Selected!.Change.Path);
    }

    [Fact]
    public async Task Changes_OutsideRepository_DetectsInitialGitInitAndRenamedGitDirectory()
    {
        using var repo = new Fixture().WithFile("a.txt", "original");
        using var git = new GitStatusReader();
        using var session = new ReadingSession(repo.Root, new ProjectReader(), git: git);
        await WaitForPendingReadsAsync(session);
        Assert.Equal(GitState.OutsideRepository, session.Changes.State);
        session.FocusChanges();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(GitState.OutsideRepository, session.Changes.State);

        Directory.CreateDirectory(repo.PathOf(".git"));
        await Task.Delay(250);
        session.UpdateReads();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(GitState.OutsideRepository, session.Changes.State);

        Directory.Delete(repo.PathOf(".git"));
        await Task.Delay(250);
        session.UpdateReads();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(GitState.OutsideRepository, session.Changes.State);

        Directory.CreateDirectory(repo.PathOf(".git"));
        await Task.Delay(250);
        session.UpdateReads();
        await WaitForPendingReadsAsync(session);
        Assert.Equal(GitState.OutsideRepository, session.Changes.State);

        Git(repo, "init", "-b", "main");
        await WaitForGitAsync(session, () => session.Changes.State == GitState.Ready);
        Assert.Equal("main", session.Changes.Snapshot!.Branch);
        Assert.Equal("a.txt", session.Changes.Selected!.Change.Path);

        repo.WithFile("b.txt", "second");
        await WaitForGitAsync(session, () => session.Changes.Snapshot?.Count == 2);

        Directory.Move(repo.PathOf(".git"), repo.PathOf("backup"));
        await WaitForGitAsync(session, () => session.Changes.State == GitState.OutsideRepository);

        Directory.Move(repo.PathOf("backup"), repo.PathOf(".git"));
        await WaitForGitAsync(session, () => session.Changes.State == GitState.Ready);
        Assert.Equal("main", session.Changes.Snapshot!.Branch);
        Assert.Equal(2, session.Changes.Snapshot.Count);
    }

    private static async Task WaitForGitAsync(ReadingSession session, Func<bool> done)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!done())
        {
            await (session.PendingRead ?? session.GitSignal!).WaitAsync(timeout.Token);
            session.UpdateReads();
        }
    }

    private static void Git(Fixture repo, params string[] arguments)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = repo.Root,
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true
        };
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("GIT_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(key);
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = repo.PathOf("missing.config");
        foreach (var option in new[] { "-c", "user.name=Test", "-c", "user.email=test@example.com", "-c", "commit.gpgsign=false" })
            info.ArgumentList.Add(option);
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);
        using var process = Process.Start(info)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.True(process.ExitCode == (arguments[0] == "merge" ? 1 : 0), error + output.GetAwaiter().GetResult());
    }

    private static async Task<HighlightLines> HighlightAsync(ReadingSession session)
    {
        session.HighlightVisibleLines(4);
        await WaitForPendingReadsAsync(session);
        return Assert.IsType<HighlightLines>(session.HighlightVisibleLines(4));
    }

    private sealed class DelayedWriter : IFileWriter
    {
        private readonly ProjectWriter _writer = new();
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Count { get; private set; }

        public async Task<SaveResult> SaveAsync(string path, FilePreview snapshot, string expectedVersion)
        {
            Count++;
            await Release.Task;
            return await _writer.SaveAsync(path, snapshot, expectedVersion);
        }
    }

    private static async Task WaitForPendingReadsAsync(ReadingSession session)
    {
        for (var i = 0; i < 10; i++)
        {
            if (session.PendingRead is { } pending)
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
            session.UpdateReads();
            if (session.PendingRead is null)
                return;
        }

        Assert.Null(session.PendingRead);
    }

    private sealed class Fixture : IDisposable
    {
        private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory();

        public string Root => _root.FullName;
        public string PathOf(string relative) => Path.Combine(Root, relative);

        public Fixture WithDirectory(string relative)
        {
            Directory.CreateDirectory(PathOf(relative));
            return this;
        }

        public Fixture WithFile(string relative, string content)
        {
            var path = PathOf(relative);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content, new UTF8Encoding(false));
            return this;
        }

        public void Dispose() => DeleteDirectoryWithoutFollowingReparsePoints(_root);

        private static void DeleteDirectoryWithoutFollowingReparsePoints(DirectoryInfo directory)
        {
            if (!directory.Exists)
                return;

            foreach (var item in directory.EnumerateFileSystemInfos())
            {
                if (item.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    if (item is DirectoryInfo dirLink)
                        dirLink.Delete(recursive: false);
                    else
                        item.Delete();
                }
                else if (item is DirectoryInfo subDirectory)
                {
                    DeleteDirectoryWithoutFollowingReparsePoints(subDirectory);
                }
                else
                {
                    item.Attributes &= ~FileAttributes.ReadOnly;
                    item.Delete();
                }
            }

            directory.Delete(recursive: false);
        }
    }
}
