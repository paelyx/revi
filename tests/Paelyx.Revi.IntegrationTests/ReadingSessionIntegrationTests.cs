using System.Text;
using Paelyx.Revi.Application;
using Paelyx.Revi.FileSystem;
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
                    item.Delete();
                }
            }

            directory.Delete(recursive: false);
        }
    }
}
