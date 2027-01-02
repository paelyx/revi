using Paelyx.Revi.Application;
using Paelyx.Revi.Highlighting;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class ReadingSessionTests
{
    [Theory]
    [InlineData(null, "readme.MD")]
    [InlineData("A.cs", "A.cs")]
    [InlineData("a.cs", "A.cs")]
    public void Start_SelectsRequestedFileOrReadmeOpensTabAndKeepsTreeFocus(string? requested, string expected)
    {
        var data = new Builder().WithDirectory("src").WithFiles("A.cs", "readme.MD").WithRequestedFile(requested);
        using var session = Prepare(data);

        Assert.Equal(expected, session.Selected?.Name);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Single(session.Tabs);
        Assert.Equal(expected, session.ActiveTab?.Name);
        Assert.Equal([data.PathOf(expected)], data.FileReads.Select(read => read.Path));
    }

    [Theory]
    [InlineData("foo.cs", "foo.cs")]
    [InlineData("Foo.cs", "Foo.cs")]
    public void Start_WhenNamesDifferOnlyByCase_PrefersExactMatch(string requested, string expected)
    {
        var data = new Builder().WithFiles("Foo.cs", "foo.cs").WithRequestedFile(requested);
        using var session = Prepare(data);

        Assert.Equal(expected, session.Selected?.Name);
        Assert.Equal(expected, session.ActiveTab?.Name);
    }

    [Fact]
    public void Start_WithoutReadme_SelectsFirstFile()
    {
        var data = new Builder().WithDirectory("src").WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);

        Assert.Equal("A.cs", session.Selected?.Name);
        Assert.Equal("A.cs", session.ActiveTab?.Name);
        Assert.Equal(SessionFocus.Tree, session.Focus);
    }

    [Fact]
    public void Start_WithOnlyDirectories_SelectsFirstDirectoryWithoutOpeningTab()
    {
        var data = new Builder().WithDirectory("alpha").WithDirectory("beta");
        using var session = Prepare(data);

        Assert.Equal("alpha", session.Selected?.Name);
        Assert.True(session.Selected?.IsDirectory);
        Assert.Empty(session.Tabs);
        Assert.Null(session.ActiveTab);
        Assert.Empty(data.FileReads);
        Assert.Equal(SessionFocus.Tree, session.Focus);
    }

    [Fact]
    public void Start_EmptyDirectory_LeavesSelectionAndReadingAreaEmpty()
    {
        var data = new Builder();
        using var session = Prepare(data);

        Assert.Equal(-1, session.SelectedIndex);
        Assert.Null(session.Selected);
        Assert.Empty(session.Tabs);
        Assert.Null(session.ActiveTab);
        Assert.Null(session.Preview);
        Assert.Empty(data.FileReads);
    }

    [Fact]
    public void Start_MissingRequestedFile_SetsNotFoundDirectoryError()
    {
        var data = new Builder().WithFiles("A.cs").WithRequestedFile("missing.cs");
        using var session = Prepare(data);

        Assert.Equal(ReadError.NotFound, session.DirectoryError);
        Assert.Null(session.Selected);
        Assert.Empty(session.Tabs);
    }

    [Theory]
    [InlineData(1, "A.cs")]
    [InlineData(-1, "README.md")]
    public void Start_RequestedFileMissingFromNonEmptyListing_RecoversNavigationAndClearsErrorOnFirstMove(int direction, string expected)
    {
        var data = new Builder().WithFiles("A.cs", "README.md").WithRequestedFile("B.cs");
        using var session = Prepare(data);

        Assert.Equal(ReadError.NotFound, session.DirectoryError);
        Assert.Equal(-1, session.SelectedIndex);
        var contentVersionBefore = session.ContentVersion;

        Assert.True(session.MoveSelection(direction));
        Assert.Null(session.DirectoryError);
        Assert.Equal(expected, session.Selected?.Name);
        Assert.True(session.ContentVersion > contentVersionBefore);

        Assert.True(session.OpenSelected());
        data.CompleteFileRead(0, ["recovered"]);
        session.UpdateReads();
        Assert.Equal(["recovered"], session.DisplayedContent?.Lines);
        Assert.Null(session.DirectoryError);
    }

    [Fact]
    public void TreeNavigation_ExampleTree_JumpsSymmetricallyAcrossExpandedBranchesWithoutReadingFiles()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithDirectory("tests")
            .WithChildren("src", children => children.WithDirectory("Core").WithDirectory("Ui").WithFiles("Program.cs"))
            .WithChildren("src/Core", children => children.WithFiles("A.cs"))
            .WithChildren("tests", children => children.WithFiles("B.cs"));

        using var session = Prepare(data);
        Assert.Equal("src", session.Selected?.Name);

        // Expand src -> Core -> tests
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();
        Assert.True(session.ExpandOrEnterSelected()); // enters first child: Core
        Assert.Equal("Core", session.Selected?.Name);
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();

        // Move to tests and expand it
        MoveTo(session, "tests", 1);
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();

        // Move back up to Program.cs
        Assert.True(session.MoveSelection(-1));
        Assert.Equal("Program.cs", session.Selected?.Name);

        var versionBefore = session.ContentVersion;

        // From Program.cs: Ctrl+Up -> Core -> src -> stays on src
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("Core", session.Selected?.Name);
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("src", session.Selected?.Name);
        Assert.False(session.MoveExpandedDirectory(-1));
        Assert.Equal("src", session.Selected?.Name);

        // From Core: Ctrl+Down -> tests -> stays on tests
        Assert.True(session.MoveExpandedDirectory(1));
        Assert.Equal("Core", session.Selected?.Name);
        Assert.True(session.MoveExpandedDirectory(1));
        Assert.Equal("tests", session.Selected?.Name);
        Assert.False(session.MoveExpandedDirectory(1));
        Assert.Equal("tests", session.Selected?.Name);

        // From Program.cs: Ctrl+Down -> tests
        Assert.True(session.MoveSelection(-1));
        Assert.Equal("Program.cs", session.Selected?.Name);
        Assert.True(session.MoveExpandedDirectory(1));
        Assert.Equal("tests", session.Selected?.Name);

        // From B.cs: Ctrl+Down -> no wrap, Ctrl+Up -> tests
        Assert.True(session.MoveSelection(1));
        Assert.Equal("B.cs", session.Selected?.Name);
        Assert.False(session.MoveExpandedDirectory(1));
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("tests", session.Selected?.Name);

        Assert.Empty(data.FileReads);
        Assert.Equal(versionBefore, session.ContentVersion);
    }

    [Fact]
    public void TreeNavigation_WithoutExpandedBranches_CtrlArrowsLeaveSelectionUnchanged()
    {
        var data = new Builder().WithDirectory("src").WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);
        Assert.Equal("A.cs", session.Selected?.Name);

        Assert.False(session.MoveExpandedDirectory(-1));
        Assert.False(session.MoveExpandedDirectory(1));
        Assert.Equal("A.cs", session.Selected?.Name);
    }

    [Fact]
    public void TreeNavigation_CtrlArrowsAtExpandedEdges_StepOnceOntoAdjacentCollapsedDirectoryAndStop()
    {
        var data = new Builder()
            .WithDirectory("alpha")
            .WithDirectory("beta")
            .WithDirectory("src")
            .WithDirectory("tests")
            .WithDirectory("zzz")
            .WithChildren("src", children => children.WithDirectory("Core").WithDirectory("Ui").WithFiles("Program.cs"))
            .WithChildren("src/Core", children => children.WithFiles("A.cs"));

        using var session = Prepare(data);
        // Move to src and expand src and src/Core (leaving alpha, beta above and Ui, tests, zzz below collapsed)
        MoveTo(session, "src", 1);
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();
        Assert.True(session.ExpandOrEnterSelected()); // Core
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();

        // Ctrl+Down from Core (last expanded) -> steps once onto Ui (first collapsed dir after last expanded), then stops
        Assert.True(session.MoveExpandedDirectory(1));
        Assert.Equal("Ui", session.Selected?.Name);
        Assert.False(session.MoveExpandedDirectory(1));
        Assert.Equal("Ui", session.Selected?.Name);

        // Ctrl+Up from Ui -> Core -> src -> steps once onto beta (nearest collapsed dir before first expanded), then stops
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("Core", session.Selected?.Name);
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("src", session.Selected?.Name);
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("beta", session.Selected?.Name);
        Assert.False(session.MoveExpandedDirectory(-1));
        Assert.Equal("beta", session.Selected?.Name);

        // Ctrl+Down from beta returns to src
        Assert.True(session.MoveExpandedDirectory(1));
        Assert.Equal("src", session.Selected?.Name);
    }

    [Fact]
    public void TreeNavigation_MoveSelectionBy_PagesTreeAndClampsAtBoundsWithoutTouchingContent()
    {
        var data = new Builder().WithFiles("1.cs", "2.cs", "3.cs", "4.cs", "5.cs");
        using var session = Prepare(data);
        var contentVersion = session.ContentVersion;

        Assert.True(session.MoveSelectionBy(3));
        Assert.Equal("4.cs", session.Selected?.Name);
        Assert.True(session.MoveSelectionBy(3));
        Assert.Equal("5.cs", session.Selected?.Name);
        Assert.False(session.MoveSelectionBy(3));

        Assert.True(session.MoveSelectionBy(-3));
        Assert.Equal("2.cs", session.Selected?.Name);
        Assert.True(session.MoveSelectionBy(-3));
        Assert.Equal("1.cs", session.Selected?.Name);
        Assert.False(session.MoveSelectionBy(-3));
        Assert.Equal(contentVersion, session.ContentVersion);
    }

    [Fact]
    public void TreeNavigation_EmptyAndLoadingBranchesAreIndexed_ErrorCollapsesAndRetries()
    {
        var data = new Builder()
            .WithDirectory("empty")
            .WithDirectory("flaky")
            .WithDirectory("slow")
            .WithFiles("root.cs")
            .WithChildren("empty", _ => { })
            .WithDirectoryError("flaky", ReadError.AccessDenied)
            .WithPendingDirectory("slow");

        using var session = Prepare(data);
        // Move to empty (index 0) and expand
        MoveTo(session, "empty", -1);

        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();
        Assert.True(session.SelectedNode!.IsExpanded);
        Assert.True(session.SelectedNode.IsEmpty);
        Assert.False(session.ExpandOrEnterSelected()); // no children to enter

        // Move to flaky and expand -> error collapses and removes from expanded index
        Assert.True(session.MoveSelection(1));
        Assert.Equal("flaky", session.Selected?.Name);
        Assert.True(session.ExpandOrEnterSelected());
        Assert.Equal(TreeNodeState.Loading, session.SelectedNode.State);
        session.UpdateReads();
        Assert.Equal(TreeNodeState.Collapsed, session.SelectedNode.State);
        Assert.Equal(ReadError.AccessDenied, session.SelectedNode.Error);

        // Move to slow and expand -> stays Loading and indexed as expanded
        Assert.True(session.MoveSelection(1));
        Assert.Equal("slow", session.Selected?.Name);
        Assert.True(session.ExpandOrEnterSelected());
        Assert.Equal(TreeNodeState.Loading, session.SelectedNode.State);
        Assert.False(session.ExpandOrEnterSelected()); // already loading

        // From root.cs: Ctrl+Up jumps to slow (loading), then empty (empty expanded), skipping failed flaky
        Assert.True(session.MoveSelection(1));
        Assert.Equal("root.cs", session.Selected?.Name);
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("slow", session.Selected?.Name);
        Assert.True(session.MoveExpandedDirectory(-1));
        Assert.Equal("empty", session.Selected?.Name);

        // Retry flaky after clearing the failure
        data.WithChildren("flaky", children => children.WithFiles("ok.cs"));
        Assert.True(session.MoveSelection(1));
        Assert.Equal("flaky", session.Selected?.Name);
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();
        Assert.Equal(TreeNodeState.Expanded, session.SelectedNode.State);
        Assert.Null(session.SelectedNode.Error);
        Assert.Equal(["empty", "flaky", "ok.cs", "slow", "root.cs"], session.TreeRows.Select(row => row.Entry.Name));
    }

    [Fact]
    public void TreeNavigation_DirectoryReplacedByFile_FailsAndCollapsesInsteadOfInsertingParentEntries()
    {
        var data = new Builder()
            .WithDirectory("becameFile")
            .WithFiles("root.cs")
            .WithDirectoryReplacedByFile("becameFile");

        using var session = Prepare(data);
        session.MoveSelection(-1);
        Assert.Equal("becameFile", session.Selected?.Name);

        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();

        Assert.Equal(TreeNodeState.Collapsed, session.SelectedNode!.State);
        Assert.Equal(ReadError.ReadFailed, session.SelectedNode.Error);
        Assert.Equal(["becameFile", "root.cs"], session.TreeRows.Select(row => row.Entry.Name));
    }

    [Fact]
    public void TreeNavigation_LeftArrowCollapsesExpandedOrMovesToParent_AndPreservesSelectionWhenChildrenArriveAbove()
    {
        var data = new Builder()
            .WithDirectory("top")
            .WithDirectory("nested")
            .WithFiles("after.cs")
            .WithPendingDirectory("top")
            .WithChildren("nested", children => children.WithFiles("inner.cs"));

        using var session = Prepare(data);
        // Move to top and start loading it
        MoveTo(session, "top", -1);
        Assert.True(session.ExpandOrEnterSelected());

        // Move to after.cs while top is still loading
        MoveTo(session, "after.cs", 1);
        var selectedNode = session.SelectedNode!;
        Assert.Equal(2, session.SelectedIndex);

        // Complete top with two children -> after.cs stays selected at shifted index
        data.CompletePendingDirectory("top", children => children.WithFiles("a.cs", "b.cs"));
        session.UpdateReads();
        Assert.Same(selectedNode, session.SelectedNode);
        Assert.Equal(4, session.SelectedIndex);

        // Top-level file Left is a no-op
        Assert.False(session.CollapseOrMoveToParent());

        // Move into top/b.cs -> Left moves to parent top -> Left collapses top
        MoveTo(session, "b.cs", -1);
        Assert.True(session.CollapseOrMoveToParent());
        Assert.Equal("top", session.Selected?.Name);
        Assert.True(session.CollapseOrMoveToParent());
        Assert.Equal(TreeNodeState.Collapsed, session.SelectedNode!.State);
        Assert.Equal(["top", "nested", "after.cs"], session.TreeRows.Select(row => row.Entry.Name));
        Assert.False(session.MoveExpandedDirectory(1));
    }

    [Fact]
    public void PreviewAndTabs_ModifiedTabStateSurvivesPreviewsAndSpaceOnOpenTabUsesBufferWithoutDiskRead()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs", "D.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["a1", "a2", "a3", "a4", "a5"]);
        session.UpdateReads();

        // Open B.cs then re-activate A.cs
        session.MoveSelection(1);
        Assert.True(session.OpenSelected());
        data.CompleteFileRead(1, ["b1"]);
        session.UpdateReads();

        Assert.True(session.FocusTree());
        session.MoveSelection(-1);
        Assert.True(session.OpenSelected());
        Assert.Equal(["A.cs", "B.cs"], session.Tabs.Select(tab => tab.Name));

        var tabA = session.ActiveTab!;
        Assert.Equal("A.cs", tabA.Name);
        tabA.ApplyRead(new FilePreview([""], Version: "original"));
        Assert.True(session.Insert("edited1\nedited2\nedited3\nedited4\nedited5"));
        var caret = new TextPosition(3, 5);
        var selection = new TextSelection(new TextPosition(2, 1), caret);
        tabA.Caret = caret;
        tabA.Selection = selection;
        tabA.FollowCaret(2, 3, caret.Column);
        Assert.Equal((2, 3), (tabA.FirstLine, tabA.FirstColumn));

        // Return to tree, preview C.cs and D.cs with Space
        Assert.True(session.FocusTree());
        session.MoveSelection(1); // B.cs
        session.MoveSelection(1); // C.cs
        Assert.True(session.PreviewSelected());
        Assert.Equal(SessionFocus.Tree, session.Focus);
        data.CompleteFileRead(2, ["c1", "c2", "c3", "c4"]);
        session.UpdateReads();
        Assert.Equal("C.cs", session.Preview?.RelativePath);
        Assert.True(session.Preview!.Scroll(1, 2));
        Assert.Equal(1, session.Preview?.FirstLine);
        Assert.Equal((2, 3), (tabA.FirstLine, tabA.FirstColumn));

        session.MoveSelection(1); // D.cs
        Assert.True(session.PreviewSelected());
        data.CompleteFileRead(3, ["d1"]);
        session.UpdateReads();
        Assert.Equal("D.cs", session.Preview?.RelativePath);
        Assert.Equal(["A.cs", "B.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Same(tabA, session.ActiveTab);
        Assert.True(tabA.IsModified);

        // Esc returns focus to A.cs with all modified buffer & cursor state intact
        Assert.True(session.EscapeTree());
        Assert.Null(session.Preview);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Same(tabA, session.ActiveTab);
        Assert.True(tabA.IsModified);
        Assert.Equal(["edited1", "edited2", "edited3", "edited4", "edited5"], tabA.Content!.Lines);
        Assert.Equal(caret, tabA.Caret);
        Assert.Equal(selection, tabA.Selection);
        Assert.Equal((2, 3), (tabA.FirstLine, tabA.FirstColumn));

        // Space on open A.cs uses in-memory modified buffer with zero new disk reads and independent scroll
        Assert.True(session.FocusTree());
        MoveTo(session, "A.cs", -1);
        var readsBefore = data.FileReads.Count;
        Assert.True(session.PreviewSelected());
        Assert.Equal(readsBefore, data.FileReads.Count);
        Assert.Equal(["edited1", "edited2", "edited3", "edited4", "edited5"], session.Preview!.Content!.Lines);
        Assert.Equal((0, 0), (session.FirstLine, session.FirstColumn));
        Assert.Equal((2, 3), (tabA.FirstLine, tabA.FirstColumn));
    }

    [Fact]
    public void NavigationAndOpenFlow_MatchesModeASpecification()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A content"]);
        session.UpdateReads();

        // Enter A to focus document, then Alt+1 to tree and move rapidly
        Assert.True(session.OpenSelected());
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.True(session.FocusTree());
        Assert.Equal(SessionFocus.Tree, session.Focus);

        var readsAfterStart = data.FileReads.Count;
        Assert.True(session.MoveSelection(1));
        Assert.True(session.MoveSelection(1));
        Assert.True(session.MoveSelection(-1));
        Assert.Equal(readsAfterStart, data.FileReads.Count);
        Assert.Equal("A content", session.DisplayedContent!.Lines[0]);

        // Space on B, move to C -> B stays visible until Esc returns A
        Assert.True(session.PreviewSelected());
        data.CompleteFileRead(1, ["B content"]);
        session.UpdateReads();
        Assert.True(session.MoveSelection(1));
        Assert.Equal("C.cs", session.Selected?.Name);
        Assert.Equal("B.cs", session.Preview?.RelativePath);
        Assert.Equal(["B content"], session.DisplayedContent!.Lines);

        Assert.True(session.EscapeTree());
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Null(session.Preview);
        Assert.Equal(["A content"], session.DisplayedContent!.Lines);

        // Repeat: Alt+1, Space on B, select C, Enter -> opens C with Document focus, tabs are only A and C
        Assert.True(session.FocusTree());
        session.MoveSelection(-1); // B.cs
        Assert.True(session.PreviewSelected());
        data.CompleteFileRead(2, ["B content 2"]);
        session.UpdateReads();
        session.MoveSelection(1); // C.cs
        Assert.True(session.OpenSelected());
        data.CompleteFileRead(3, ["C content"]);
        session.UpdateReads();

        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Null(session.Preview);
        Assert.Equal(["A.cs", "C.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Equal("C.cs", session.ActiveTab?.Name);

        // Enter without Space and repeated Enter without duplicate or reordering
        Assert.True(session.FocusTree());
        session.MoveSelection(-1); // B.cs
        session.MoveSelection(-1); // A.cs
        Assert.True(session.OpenSelected());
        Assert.Equal(["A.cs", "C.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Equal("A.cs", session.ActiveTab?.Name);
    }

    [Fact]
    public void OpenSelected_SameNameInDifferentDirectoriesAndCaseDifferences_CreatesDistinctTabs()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithDirectory("tests")
            .WithFiles("Foo.cs", "foo.cs")
            .WithChildren("src", children => children.WithFiles("A.cs"))
            .WithChildren("tests", children => children.WithFiles("A.cs"))
            .WithRequestedFile("Foo.cs");

        using var session = Prepare(data);
        data.CompleteFileRead(0, ["upper"]);
        session.UpdateReads();

        // Open foo.cs (same dir, different case)
        MoveTo(session, "foo.cs", 1);
        Assert.True(session.OpenSelected());
        data.CompleteFileRead(1, ["lower"]);
        session.UpdateReads();

        // Expand src and open src/A.cs
        Assert.True(session.FocusTree());
        MoveTo(session, "src", -1);
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        session.ExpandOrEnterSelected(); // src/A.cs
        Assert.True(session.OpenSelected());
        data.CompleteFileRead(2, ["src A"]);
        session.UpdateReads();

        // Expand tests and open tests/A.cs
        Assert.True(session.FocusTree());
        MoveTo(session, "tests", 1);
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        session.ExpandOrEnterSelected(); // tests/A.cs
        Assert.True(session.OpenSelected());
        data.CompleteFileRead(3, ["tests A"]);
        session.UpdateReads();

        Assert.Equal(4, session.Tabs.Count);
        Assert.Equal(
            [data.PathOf("Foo.cs"), data.PathOf("foo.cs"), data.PathOf("src/A.cs"), data.PathOf("tests/A.cs")],
            session.Tabs.Select(tab => tab.Path));
    }

    [Fact]
    public void EnterOnDirectory_TogglesExpandAndCollapseWhileKeepingTreeFocusAndPreview()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithDirectory("empty")
            .WithFiles("A.cs")
            .WithChildren("src", children => children.WithFiles("Program.cs"))
            .WithChildren("empty", _ => { });
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        // Preview A.cs, then select src
        Assert.True(session.PreviewSelected());
        MoveTo(session, "src", -1);

        // Space on directory is still a no-op
        Assert.False(session.PreviewSelected());

        // Enter on collapsed directory expands it like Right arrow, keeping Tree focus and preview intact
        Assert.True(session.OpenSelected());
        session.UpdateReads();
        Assert.Equal(TreeNodeState.Expanded, session.SelectedNode!.State);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Equal("A.cs", session.Preview?.RelativePath);
        Assert.Contains(session.TreeRows, row => row.Entry.Name == "Program.cs");

        // Second Enter on expanded directory collapses it like Left arrow, keeping Tree focus and preview intact
        Assert.True(session.OpenSelected());
        Assert.Equal(TreeNodeState.Collapsed, session.SelectedNode.State);
        Assert.Equal("src", session.Selected?.Name);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Equal("A.cs", session.Preview?.RelativePath);
        Assert.DoesNotContain(session.TreeRows, row => row.Entry.Name == "Program.cs");

        // Enter on empty expanded directory also collapses it
        MoveTo(session, "empty", 1);
        Assert.True(session.OpenSelected());
        session.UpdateReads();
        Assert.True(session.SelectedNode.IsEmpty);
        Assert.True(session.OpenSelected());
        Assert.Equal(TreeNodeState.Collapsed, session.SelectedNode.State);
    }

    [Fact]
    public void SpaceAndEscWithoutDocument_LeaveFocusInTree()
    {
        var data = new Builder().WithDirectory("src");
        using var session = Prepare(data);

        Assert.False(session.PreviewSelected());
        Assert.False(session.EscapeTree());
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Empty(session.Tabs);
    }

    [Fact]
    public void PreviewSelected_MoveBeforeCompletion_AppliesCompletedPreviewWhileSelectionMoved()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        session.MoveSelection(1); // B.cs
        Assert.True(session.PreviewSelected());
        session.MoveSelection(1); // C.cs

        data.CompleteFileRead(1, ["B ready"]);
        session.UpdateReads();

        Assert.Equal("C.cs", session.Selected?.Name);
        Assert.Equal("B.cs", session.Preview?.RelativePath);
        Assert.Equal(["B ready"], session.Preview?.Content?.Lines);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.AccessDenied)]
    public void PreviewSelected_SpaceB_SpaceC_SpaceB_IgnoresLateTextAndErrors(ReadError? lateError)
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        session.MoveSelection(1); // B
        session.PreviewSelected(); // read 1
        session.MoveSelection(1); // C
        session.PreviewSelected(); // read 2
        session.MoveSelection(-1); // B
        session.PreviewSelected(); // read 3

        var expected = new FilePreview(["current B"]);
        data.FileReads[3].Source.SetResult(expected);
        session.UpdateReads();
        data.FileReads[2].Source.SetResult(new(["stale C"], lateError));
        data.FileReads[1].Source.SetResult(new(["stale B"], lateError));
        session.UpdateReads();

        Assert.True(data.FileReads[1].Token.IsCancellationRequested);
        Assert.True(data.FileReads[2].Token.IsCancellationRequested);
        Assert.Same(expected, session.Preview?.Content);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.ReadFailed)]
    public void EscapeAndEnterBeforePreviewCompletes_InvalidatePreviewAndIgnoreLateResults(ReadError? lateError)
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        // Esc before Space(B) finishes
        session.MoveSelection(1); // B
        session.PreviewSelected(); // read 1
        Assert.True(session.EscapeTree());
        Assert.True(data.FileReads[1].Token.IsCancellationRequested);
        data.FileReads[1].Source.SetResult(new(["late B"], lateError));
        session.UpdateReads();
        Assert.Null(session.Preview);
        Assert.Equal(["A"], session.ActiveTab?.Content?.Lines);

        // Enter(B) before Space(B) finishes -> separate tab read, stale preview ignored
        session.FocusTree();
        session.PreviewSelected(); // read 2
        Assert.True(session.OpenSelected()); // read 3 (tab B)
        Assert.True(data.FileReads[2].Token.IsCancellationRequested);
        var tabResult = new FilePreview(["tab B"]);
        data.FileReads[3].Source.SetResult(tabResult);
        session.UpdateReads();
        data.FileReads[2].Source.SetResult(new(["stale preview B"], lateError));
        session.UpdateReads();

        Assert.Null(session.Preview);
        Assert.Same(tabResult, session.ActiveTab?.Content);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.AccessDenied)]
    public void DirectoryReads_CollapseAndReexpandBeforeCompletion_IgnoresStaleListingAndError(ReadError? lateError)
    {
        var data = new Builder().WithDirectory("src").WithPendingDirectory("src");
        using var session = Prepare(data);

        // First expand -> request 0
        Assert.True(session.ExpandOrEnterSelected());
        var firstRead = data.DirectoryReads[1];

        // Collapse before completion -> cancels first read
        Assert.True(session.CollapseOrMoveToParent());
        Assert.True(firstRead.Token.IsCancellationRequested);

        // Re-expand -> request 1
        Assert.True(session.ExpandOrEnterSelected());
        var secondRead = data.DirectoryReads[2];

        // Complete second read cleanly, then complete first read late (data or error)
        secondRead.Source.SetResult(new DirectoryListing(data.PathOf("src"), [new ProjectEntry("fresh.cs", data.PathOf("src/fresh.cs"), false)]));
        session.UpdateReads();

        firstRead.Source.SetResult(lateError is { } error
            ? new DirectoryListing(data.PathOf("src"), [], Error: error)
            : new DirectoryListing(data.PathOf("src"), [new ProjectEntry("stale.cs", data.PathOf("src/stale.cs"), false)]));
        session.UpdateReads();

        Assert.Equal(TreeNodeState.Expanded, session.SelectedNode!.State);
        Assert.Null(session.SelectedNode.Error);
        Assert.Equal(["src", "fresh.cs"], session.TreeRows.Select(row => row.Entry.Name));
    }

    [Fact]
    public void DirectoryReads_CollapsingParentCancelsPendingChildReadAndIgnoresLateResult()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", children => children.WithDirectory("Core"))
            .WithPendingDirectory("src/Core");

        using var session = Prepare(data);
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();
        Assert.True(session.ExpandOrEnterSelected()); // enters Core
        Assert.True(session.ExpandOrEnterSelected()); // starts loading Core
        var childRead = data.DirectoryReads[^1];

        // Move back to src and collapse it while Core is still loading
        Assert.True(session.CollapseOrMoveToParent()); // cancels Core loading first
        Assert.True(session.ExpandOrEnterSelected()); // start loading Core again
        var childRead2 = data.DirectoryReads[^1];
        Assert.True(session.MoveSelection(-1)); // src
        Assert.True(session.CollapseOrMoveToParent()); // collapse src -> cancels Core read

        Assert.True(childRead.Token.IsCancellationRequested);
        Assert.True(childRead2.Token.IsCancellationRequested);
        childRead2.Source.SetResult(new DirectoryListing(data.PathOf("src/Core"), [new ProjectEntry("late.cs", data.PathOf("src/Core/late.cs"), false)]));
        session.UpdateReads();

        Assert.Equal(["src"], session.TreeRows.Select(row => row.Entry.Name));
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void EscapeTree_WithoutActiveDocument_DismissesPreviewAndStaysInTree()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", children => children.WithFiles("A.cs"));

        using var session = Prepare(data);
        Assert.Null(session.ActiveTab);
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        session.ExpandOrEnterSelected(); // A.cs

        Assert.True(session.PreviewSelected());
        data.CompleteFileRead(0, ["preview"]);
        session.UpdateReads();
        Assert.NotNull(session.Preview);

        Assert.True(session.EscapeTree());
        Assert.Null(session.Preview);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Null(session.ActiveTab);
    }

    [Fact]
    public void SwitchTab_CyclesCircularlyPreservingStateAndTreeSelectionWithoutRereading()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs", "D.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["a1", "a2", "a3", "a4"]);
        session.UpdateReads();

        // With 1 tab, switching does nothing (even with preview open)
        session.MoveSelection(1); // B.cs
        session.PreviewSelected();
        Assert.False(session.SwitchTab(1));
        Assert.False(session.SwitchTab(-1));
        Assert.NotNull(session.Preview);
        Assert.Equal(SessionFocus.Tree, session.Focus);

        // Open B.cs and C.cs -> Tabs: [A, B, C]
        Assert.True(session.OpenSelected()); // B.cs
        data.CompleteFileRead(2, ["b1", "b2", "b3", "b4"]);
        session.UpdateReads();

        session.FocusTree();
        session.MoveSelection(1); // C.cs
        Assert.True(session.OpenSelected()); // C.cs
        data.CompleteFileRead(3, ["c1", "c2", "c3", "c4"]);
        session.UpdateReads();

        // Give each tab distinct buffer/caret/selection/scroll state
        var tabA = session.Tabs[0];
        var tabB = session.Tabs[1];
        var tabC = session.Tabs[2];
        tabA.ApplyRead(new FilePreview([""], Version: "original"));
        Assert.True(tabA.Replace("a edited 1\na edited 2\na edited 3"));
        tabA.Caret = new TextPosition(2, 4);
        tabA.Selection = new TextSelection(new TextPosition(1, 0), new TextPosition(2, 4));
        tabA.FollowCaret(2, 3, tabA.Caret.Column);
        tabB.Caret = new TextPosition(3, 2);
        tabB.FollowCaret(2, 3, tabB.Caret.Column);
        tabC.Caret = new TextPosition(3, 1);
        tabC.FollowCaret(3, 3, tabC.Caret.Column);

        // Return to tree, move selection to D.cs, activate A.cs
        session.FocusTree();
        session.MoveSelection(1); // D.cs
        Assert.Equal("D.cs", session.Selected?.Name);
        var readsBefore = data.FileReads.Count;

        // Forward cycle from C -> A -> B -> C -> A
        Assert.True(session.SwitchTab(1));
        Assert.Same(tabA, session.ActiveTab);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Equal("D.cs", session.Selected?.Name);

        Assert.True(session.SwitchTab(1));
        Assert.Same(tabB, session.ActiveTab);

        Assert.True(session.SwitchTab(1));
        Assert.Same(tabC, session.ActiveTab);

        Assert.True(session.SwitchTab(1));
        Assert.Same(tabA, session.ActiveTab);

        // Reverse cycle A -> C -> B -> A
        Assert.True(session.SwitchTab(-1));
        Assert.Same(tabC, session.ActiveTab);
        Assert.True(session.SwitchTab(-1));
        Assert.Same(tabB, session.ActiveTab);
        Assert.True(session.SwitchTab(-1));
        Assert.Same(tabA, session.ActiveTab);

        // Verify order, buffers, positions and zero extra reads
        Assert.Equal(["A.cs", "B.cs", "C.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Equal(readsBefore, data.FileReads.Count);
        Assert.True(tabA.IsModified);
        Assert.Equal(["a edited 1", "a edited 2", "a edited 3"], tabA.Content!.Lines);
        Assert.Equal(new TextPosition(2, 4), tabA.Caret);
        Assert.Equal(new TextSelection(new TextPosition(1, 0), new TextPosition(2, 4)), tabA.Selection);
        Assert.Equal((1, 2), (tabA.FirstLine, tabA.FirstColumn));
        Assert.Equal((2, 0), (tabB.FirstLine, tabB.FirstColumn));
        Assert.Equal((1, 0), (tabC.FirstLine, tabC.FirstColumn));
    }

    [Fact]
    public void SwitchTab_WithActivePreview_DismissesPreviewAndSkipsPreviewInCycle()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs", "D.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        session.MoveSelection(1); // B
        session.OpenSelected();
        data.CompleteFileRead(1, ["B"]);
        session.UpdateReads();

        session.FocusTree();
        session.MoveSelection(1); // C
        session.OpenSelected();
        data.CompleteFileRead(2, ["C"]);
        session.UpdateReads();

        // Activate B, return to tree, preview D with Space
        Assert.True(session.SwitchTab(-1));
        Assert.Equal("B.cs", session.ActiveTab?.Name);
        session.FocusTree();
        session.MoveSelection(1); // D
        Assert.True(session.PreviewSelected());
        data.CompleteFileRead(3, ["D"]);
        session.UpdateReads();
        Assert.Equal("D.cs", session.Preview?.RelativePath);

        // Ctrl+Alt+Right from B while previewing D -> dismisses preview D, shows C with Document focus
        Assert.True(session.SwitchTab(1));
        Assert.Null(session.Preview);
        Assert.Equal("C.cs", session.ActiveTab?.Name);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Equal(["A.cs", "B.cs", "C.cs"], session.Tabs.Select(tab => tab.Name));
    }

    [Fact]
    public void SwitchTab_WithZeroTabs_DoesNothing()
    {
        var data = new Builder().WithDirectory("src");
        using var session = Prepare(data);

        Assert.False(session.SwitchTab(1));
        Assert.False(session.SwitchTab(-1));
        Assert.False(session.CloseActiveTab());
        Assert.Equal(SessionFocus.Tree, session.Focus);
    }

    [Fact]
    public void CloseActiveTab_ProtectsPreviewThenClosesActiveTabSelectsNeighborAndReturnsToTreeWhenEmpty()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs", "D.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        session.MoveSelection(1); // B
        session.OpenSelected();
        data.CompleteFileRead(1, ["B"]);
        session.UpdateReads();

        session.FocusTree();
        session.MoveSelection(1); // C
        session.OpenSelected();
        data.CompleteFileRead(2, ["C"]);
        session.UpdateReads();

        // Activate B, return to tree, select D and preview D
        Assert.True(session.SwitchTab(-1));
        Assert.Equal("B.cs", session.ActiveTab?.Name);
        session.FocusTree();
        session.MoveSelection(1); // D
        session.PreviewSelected();
        data.CompleteFileRead(3, ["D"]);
        session.UpdateReads();

        Assert.False(session.CloseActiveTab());
        Assert.False(session.CloseOthers());
        session.EscapeTree();
        session.FocusTree();
        // Alt+W closes active B after preview, activates C and keeps tree focus.
        Assert.True(session.CloseActiveTab());
        Assert.Null(session.Preview);
        Assert.Equal(["A.cs", "C.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Equal("C.cs", session.ActiveTab?.Name);
        Assert.Equal(SessionFocus.Tree, session.Focus);

        // Move focus to Document (by switching to A then back to C), close C -> activates left neighbor A, stays in Document focus
        Assert.True(session.SwitchTab(-1)); // A (focus Document)
        Assert.True(session.SwitchTab(1));  // C (focus Document)
        Assert.True(session.CloseActiveTab());
        Assert.Equal(["A.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Equal("A.cs", session.ActiveTab?.Name);
        Assert.Equal(SessionFocus.Document, session.Focus);

        // Close last tab A -> clears reading area and returns focus to Tree; Enter re-opens selected file D
        Assert.True(session.CloseActiveTab());
        Assert.Empty(session.Tabs);
        Assert.Null(session.ActiveTab);
        Assert.Null(session.DisplayedContent);
        Assert.Equal(SessionFocus.Tree, session.Focus);

        Assert.True(session.OpenSelected());
        Assert.Equal(["D.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Equal(SessionFocus.Document, session.Focus);
    }

    [Fact]
    public void CloseActiveTab_ModifiedTab_IsProtectedAndLeavesPreviewAndStateUnchanged()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        session.ActiveTab!.ApplyRead(new FilePreview(["A"], Version: "original"));
        Assert.True(session.ActiveTab.Replace("dirty "));
        session.MoveSelection(1); // B
        session.PreviewSelected();
        data.CompleteFileRead(1, ["B"]);
        session.UpdateReads();

        Assert.False(session.CloseActiveTab());
        Assert.Single(session.Tabs);
        Assert.Equal("A.cs", session.ActiveTab.Name);
        Assert.Equal("B.cs", session.Preview?.RelativePath);
        Assert.Equal(SessionFocus.Tree, session.Focus);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.AccessDenied)]
    public void CloseActiveTab_WhileLoadingAndReopen_CancelsOnlyClosedTabReadAndIgnoresLateResults(ReadError? lateError)
    {
        var data = new Builder().WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);
        var readA = data.FileReads[0]; // A still loading

        session.MoveSelection(1); // B
        Assert.True(session.OpenSelected()); // B starts loading (read 1)
        var readB1 = data.FileReads[1];
        Assert.NotNull(session.PendingRead);

        // Close B while both A and B are loading -> cancels ONLY B's read, keeps A's read alive
        Assert.True(session.CloseActiveTab());
        Assert.True(readB1.Token.IsCancellationRequested);
        Assert.False(readA.Token.IsCancellationRequested);
        Assert.Same(readA.Source.Task, session.PendingRead);

        // Reopen B -> starts a new read (read 2)
        session.FocusTree();
        Assert.True(session.OpenSelected());
        var readB2 = data.FileReads[2];

        // Complete fresh read B2, then complete stale read B1 late (data or error) -> ignored!
        var expectedB = new FilePreview(["fresh B"]);
        readB2.Source.SetResult(expectedB);
        session.UpdateReads();
        readB1.Source.SetResult(new(["stale B"], lateError));
        session.UpdateReads();

        Assert.Same(expectedB, session.ActiveTab?.Content);

        // A's background read still finishes cleanly while B is active
        var expectedA = new FilePreview(["ready A"]);
        readA.Source.SetResult(expectedA);
        session.UpdateReads();
        Assert.Same(expectedA, session.Tabs[0].Content);
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void PendingRead_WakesOnFastFileReadWithoutWaitingForSlowDirectory()
    {
        var data = new Builder()
            .WithDirectory("slowDir")
            .WithFiles("A.cs", "B.cs")
            .WithPendingDirectory("slowDir");

        using var session = Prepare(data);
        data.CompleteFileRead(0, ["A"]);
        session.UpdateReads();

        // Start slow directory expand
        session.MoveSelection(-1); // slowDir
        session.ExpandOrEnterSelected();
        var dirPending = session.PendingRead;
        Assert.NotNull(dirPending);

        // Start fast preview on B.cs while slowDir is still loading
        session.MoveSelection(1); // A.cs
        session.MoveSelection(1); // B.cs
        session.PreviewSelected();
        var combinedPending = session.PendingRead;
        Assert.NotNull(combinedPending);
        Assert.NotSame(dirPending, combinedPending);
        Assert.Same(combinedPending, session.PendingRead); // cached while task set unchanged

        // Complete B.cs -> combined PendingRead completes immediately even though slowDir is pending
        data.CompleteFileRead(1, ["fast B"]);
        Assert.True(combinedPending.IsCompleted);
        Assert.True(session.UpdateReads());
        Assert.Equal(["fast B"], session.Preview?.Content?.Lines);
        Assert.Same(dirPending, session.PendingRead);
        Assert.False(dirPending.IsCompleted);
    }

    [Fact]
    public void RevealActiveFile_ReopensOnlyMissingAncestorsAndKeepsTheEditedTabAfterPreviewingASibling()
    {
        var data = new Builder()
            .WithDirectory("src").WithDirectory("tests").WithFiles("README.md")
            .WithChildren("src", c => c.WithDirectory("Billing"))
            .WithChildren("src/Billing", c => c.WithFiles("report.cs", "Report.cs", "Sibling.cs"))
            .WithChildren("tests", c => c.WithFiles("Report.cs", "Other.cs"));
        using var session = Prepare(data);
        MoveTo(session, "src", -1);
        ExpandAndEnter(session);
        ExpandAndEnter(session);
        session.MoveSelection(1);
        session.OpenSelected();
        data.CompleteFileRead(0, "root");
        data.CompleteFileRead(1, "one", "two", "three", "four");
        session.UpdateReads();
        var tabs = session.Tabs.ToArray();
        var active = session.ActiveTab!;
        active.ApplyRead(active.Content! with { Version = "original" });
        Assert.True(session.Insert("edited "));
        var buffer = active.Content;
        active.Caret = new TextPosition(2, 4);
        var selection = new TextSelection(new TextPosition(1, 0), active.Caret);
        active.Selection = selection;
        active.FollowCaret(1, 3, active.Caret.Column);

        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        session.MoveSelection(1);
        var tests = session.SelectedNode!;
        ExpandAndEnter(session);
        session.PreviewSelected();
        data.CompleteFileRead(2, "test preview");
        session.UpdateReads();
        session.MoveSelection(1);
        var selected = session.SelectedNode;
        var before = data.DirectoryReads.Count;

        Assert.True(session.RevealActiveFile());
        session.UpdateReads();
        session.UpdateReads();
        Assert.Same(selected, session.SelectedNode);
        Assert.Equal(data.PathOf("tests/Report.cs"), session.Preview?.Path);
        Assert.Equal(data.PathOf("src/Billing/Report.cs"), Assert.Single(data.Checks).Path);
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();

        Assert.Equal(active.Path, session.Selected?.Path);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Null(session.Preview);
        Assert.True(tests.IsExpanded);
        Assert.True(session.RevealActiveFile());
        data.Checks[1].Source.SetResult(null);
        session.UpdateReads();
        Assert.Equal(active.Path, session.Selected?.Path);
        Assert.Equal([data.PathOf("src"), data.PathOf("src/Billing")], data.DirectoryReads.Skip(before).Select(r => r.Path));
        Assert.Equal(3, data.FileReads.Count);

        Assert.True(session.MoveSelection(1));
        Assert.True(session.PreviewSelected());
        Assert.Equal(data.PathOf("src/Billing/Sibling.cs"), session.Preview?.Path);
        Assert.True(session.EscapeTree());
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Equal(tabs, session.Tabs);
        Assert.Same(active, session.ActiveTab);
        Assert.Same(buffer, session.DisplayedContent);
        Assert.True(active.IsModified);
        Assert.Equal(selection.Active, active.Caret);
        Assert.Equal(selection, active.Selection);
        Assert.Equal((2, 2), (session.FirstLine, session.FirstColumn));
    }

    [Fact]
    public void RevealActiveFile_NoTabsLeavesPreviewAndVersionsUntouched()
    {
        var data = new Builder().WithFiles("A");
        using var session = Prepare(data);
        session.CloseActiveTab();
        session.PreviewSelected();
        var preview = session.Preview;
        var versions = (session.TreeVersion, session.ContentVersion);

        Assert.False(session.RevealActiveFile());
        Assert.Same(preview, session.Preview);
        Assert.Equal(versions, (session.TreeVersion, session.ContentVersion));
        Assert.Empty(data.Checks);
    }

    [Theory]
    [InlineData("repo-other/A")]
    [InlineData("repo/../A")]
    [InlineData("Z:/A")]
    public void RevealActiveFile_RejectsOutsidePathsBeforeAnyLookup(string path)
    {
        var data = new Builder().WithFilePath("A", path).WithFiles("B");
        using var session = Prepare(data);
        session.MoveSelection(1);
        session.EscapeTree();

        Assert.True(session.RevealActiveFile());
        Assert.Equal(ReadError.OutsideRoot, session.RevealError);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Equal("B", session.Selected?.Name);
        Assert.Empty(data.Checks);
        Assert.Single(data.DirectoryReads);
        Assert.Single(data.FileReads);
    }

    [Theory]
    [InlineData(ReadError.NotFound)]
    [InlineData(ReadError.AccessDenied)]
    [InlineData(ReadError.ReadFailed)]
    public void RevealActiveFile_FileCheckFailurePreservesPreviewAndClearsStatusOnNavigation(ReadError error)
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = Prepare(data);
        session.MoveSelection(1);
        session.PreviewSelected();
        var preview = session.Preview;
        var version = session.ContentVersion;

        session.RevealActiveFile();
        data.Checks[0].Source.SetResult(error);
        session.UpdateReads();

        Assert.Equal(error, session.RevealError);
        Assert.Null(session.DirectoryError);
        Assert.Equal(version, session.ContentVersion);
        Assert.Same(preview, session.Preview);
        Assert.Equal("B", session.Selected?.Name);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        session.MoveSelection(-1);
        Assert.Null(session.RevealError);
        Assert.Equal(2, data.FileReads.Count);
    }

    [Fact]
    public void RevealActiveFile_AwaitsManualExpansionAndRetriesFailedDirectoryOnNextCommand()
    {
        var data = new Builder().WithDirectory("src").WithChildren("src", c => c.WithFiles("A"));
        using var session = PrepareCollapsed(data);
        data.WithPendingDirectory("src");
        session.ExpandOrEnterSelected();
        var pending = session.PendingRead;
        session.RevealActiveFile();
        session.RevealActiveFile();
        Assert.Same(pending, session.PendingRead);
        Assert.Equal(3, data.DirectoryReads.Count);
        var read = data.DirectoryReads[^1];
        Assert.False(read.Token.IsCancellationRequested);
        read.Source.SetResult(new DirectoryListing(read.Path, [], Error: ReadError.AccessDenied));
        session.UpdateReads();
        Assert.Equal("src", session.Selected?.Name);
        Assert.Equal(ReadError.AccessDenied, session.RevealError);
        Assert.Empty(data.Checks);

        session.RevealActiveFile();
        Assert.Null(session.RevealError);
        data.CompletePendingDirectory("src", c => c.WithFiles("A"));
        session.UpdateReads();
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();
        Assert.Equal("A", session.Selected?.Name);
        Assert.Single(data.FileReads);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RevealActiveFile_MovingDuringExpansionOnlyCancelsOwnedReads(bool manual)
    {
        var data = new Builder().WithDirectory("src").WithDirectory("tests").WithChildren("src", c => c.WithFiles("A"));
        using var session = PrepareCollapsed(data);
        data.WithPendingDirectory("src");
        if (manual)
            session.ExpandOrEnterSelected();
        session.RevealActiveFile();
        var read = data.DirectoryReads[^1];
        session.RevealActiveFile();
        Assert.Equal(3, data.DirectoryReads.Count);
        Assert.True(session.MoveSelection(1));
        Assert.Equal(!manual, read.Token.IsCancellationRequested);
        data.CompletePendingDirectory("src", c => c.WithFiles("A"));
        session.UpdateReads();
        Assert.Equal(manual, session.TreeRows[0].IsExpanded);
        Assert.Equal("tests", session.Selected?.Name);
        Assert.Empty(data.Checks);
        Assert.Null(session.RevealError);
        Assert.Null(session.PendingRead);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.AccessDenied)]
    public void RevealActiveFile_RepeatedCheckWakesBeforePreviewAndIgnoresLateResults(ReadError? lateError)
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = Prepare(data);
        data.CompleteFileRead(0, "active");
        session.UpdateReads();
        session.MoveSelection(1);
        session.PreviewSelected();
        session.RevealActiveFile();
        var previous = session.PendingRead;
        session.RevealActiveFile();
        var pending = session.PendingRead!;
        Assert.NotSame(previous, pending);
        Assert.True(data.Checks[0].Token.IsCancellationRequested);
        data.Checks[1].Source.SetResult(null);
        Assert.True(pending.IsCompleted);
        session.UpdateReads();
        Assert.Equal("A", session.Selected?.Name);
        Assert.Null(session.Preview);
        Assert.True(data.FileReads[1].Token.IsCancellationRequested);
        Assert.Null(session.PendingRead);

        session.MoveSelection(1);
        data.Checks[0].Source.SetResult(lateError);
        data.FileReads[1].Source.SetResult(new FilePreview(["late"], lateError));
        Assert.False(session.UpdateReads());
        Assert.Null(session.RevealError);
        Assert.Equal("B", session.Selected?.Name);
        Assert.Equal(["active"], session.DisplayedContent?.Lines);
        Assert.Single(data.DirectoryReads);
        Assert.Equal(2, data.FileReads.Count);
    }

    [Theory]
    [InlineData(true, null)]
    [InlineData(true, ReadError.NotFound)]
    [InlineData(false, null)]
    [InlineData(false, ReadError.NotFound)]
    public void RevealActiveFile_ReturnToSamePathDoesNotReviveRequest(bool reopen, ReadError? lateError)
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = Prepare(data);
        session.MoveSelection(1);
        session.OpenSelected();
        session.RevealActiveFile();
        if (reopen)
        {
            session.CloseActiveTab();
            session.FocusTree();
            session.OpenSelected();
        }
        else
        {
            session.SwitchTab(-1);
            session.SwitchTab(1);
        }

        Assert.True(data.Checks[0].Token.IsCancellationRequested);
        data.Checks[0].Source.SetResult(lateError);
        session.UpdateReads();
        Assert.Equal("B", session.ActiveTab?.Name);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Null(session.RevealError);
    }

    [Fact]
    public void RevealActiveFile_UsesCurrentRowIndexAfterUnrelatedDirectoryFinishes()
    {
        var data = new Builder().WithDirectory("top").WithPendingDirectory("top").WithFiles("A", "B");
        using var session = Prepare(data);
        session.MoveSelection(-1);
        session.ExpandOrEnterSelected();
        session.EscapeTree();
        session.RevealActiveFile();
        data.Checks[0].Source.SetResult(null);
        data.CompletePendingDirectory("top", c => c.WithFiles("A", "B"));
        session.UpdateReads();

        Assert.Equal(data.PathOf("A"), session.Selected?.Path);
        Assert.Equal(3, session.SelectedIndex);
        Assert.Equal(SessionFocus.Tree, session.Focus);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.AccessDenied)]
    public void RevealActiveFile_OldDirectoryCannotReplaceNewChildrenOrReportErrors(ReadError? error)
    {
        var data = new Builder().WithDirectory("src").WithChildren("src", c => c.WithFiles("A"));
        using var session = PrepareCollapsed(data);
        data.WithPendingDirectory("src");
        session.RevealActiveFile();
        var stale = data.DirectoryReads[^1];
        session.EscapeTree();
        Assert.True(stale.Token.IsCancellationRequested);

        session.RevealActiveFile();
        data.CompletePendingDirectory("src", c => c.WithFiles("A", "B"));
        session.UpdateReads();
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();
        Assert.Equal("A", session.Selected?.Name);
        session.MoveSelection(1);
        session.EscapeTree();
        stale.Source.SetResult(new DirectoryListing(stale.Path, [], Error: error));

        Assert.False(session.UpdateReads());
        Assert.Equal("B", session.Selected?.Name);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Null(session.RevealError);
        Assert.Null(session.PendingRead);
    }

    [Theory]
    [InlineData("a", false)]
    [InlineData("A", true)]
    public void RevealActiveFile_StopsWhenTheReloadedLeafHasDifferentCaseOrType(string name, bool directory)
    {
        var data = new Builder().WithDirectory("src").WithChildren("src", c => c.WithFiles("A"));
        using var session = PrepareCollapsed(data);
        data.WithChildren("src", c =>
        {
            if (directory)
                c.WithDirectory(name);
            else
                c.WithFiles(name);
        });
        session.EscapeTree();
        session.RevealActiveFile();
        session.UpdateReads();

        Assert.Equal(ReadError.NotFound, session.RevealError);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Equal("src", session.Selected?.Name);
        Assert.Empty(data.Checks);
        Assert.Single(data.FileReads);
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void RevealActiveFile_DisposeCancelsFileCheck()
    {
        var data = new Builder().WithFiles("A");
        var session = Prepare(data);
        session.RevealActiveFile();
        session.Dispose();

        Assert.True(data.Checks[0].Token.IsCancellationRequested);
        data.Checks[0].Source.SetResult(ReadError.NotFound);
        Assert.False(session.UpdateReads());
        Assert.Null(session.PendingRead);
        Assert.Null(session.RevealError);
    }

    [Theory]
    [InlineData("enter")]
    [InlineData("left")]
    [InlineData("right")]
    public void RevealActiveFile_ManualCommandOnLoadingDirectoryDoesNotRestartRead(string command)
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c => c.WithDirectory("Core"))
            .WithChildren("src/Core", c => c.WithFiles("A"));
        using var session = Prepare(data);
        ExpandAndEnter(session); // enters Core
        ExpandAndEnter(session); // enters A
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();
        session.FocusTree();
        session.CollapseOrMoveToParent(); // Core
        session.CollapseOrMoveToParent(); // collapses Core, cursor stays on Core
        Assert.Equal("Core", session.Selected?.Name);

        data.WithPendingDirectory("src/Core");
        Assert.True(session.RevealActiveFile());
        var readCount = data.DirectoryReads.Count;
        var revealRead = data.DirectoryReads[^1];
        Assert.Equal(TreeNodeState.Loading, session.SelectedNode!.State);

        var handled = command switch
        {
            "enter" => session.OpenSelected(),
            "left" => session.CollapseOrMoveToParent(),
            _ => session.ExpandOrEnterSelected()
        };

        var shouldCollapse = command != "right";
        Assert.Equal(shouldCollapse, handled);
        Assert.Equal(readCount, data.DirectoryReads.Count);
        Assert.Equal("Core", session.Selected?.Name);
        Assert.Equal(shouldCollapse, revealRead.Token.IsCancellationRequested);
        Assert.Equal(shouldCollapse ? TreeNodeState.Collapsed : TreeNodeState.Loading, session.SelectedNode.State);

        data.CompletePendingDirectory("src/Core", c => c.WithFiles("A"));
        session.UpdateReads();

        Assert.Equal("Core", session.Selected?.Name);
        Assert.Equal(shouldCollapse ? TreeNodeState.Collapsed : TreeNodeState.Expanded, session.SelectedNode.State);
        Assert.Empty(data.Checks);
        Assert.Null(session.RevealError);
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void RevealActiveFile_RestoredFileInExpandedDirectoryRefreshesOnceAndPreservesExistingNodes()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c => c.WithDirectory("Core").WithFiles("A", "B"))
            .WithChildren("src/Core", c => c.WithFiles("c.cs"));
        using var session = Prepare(data);
        ExpandAndEnter(session); // Core
        session.ExpandOrEnterSelected();
        session.UpdateReads(); // expands Core
        MoveTo(session, "A", 1);
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();

        // Simulate stale expanded listing where A disappeared, leaving B selected and Core expanded.
        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        data.WithChildren("src", c => c.WithDirectory("Core").WithFiles("B"));
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        MoveTo(session, "Core", 1);
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        var coreNode = session.SelectedNode!;
        MoveTo(session, "B", 1);
        var bNode = session.SelectedNode!;
        var dirReadsBefore = data.DirectoryReads.Count;

        // While file is still missing, no directory refresh happens.
        session.RevealActiveFile();
        data.Checks[0].Source.SetResult(ReadError.NotFound);
        session.UpdateReads();
        Assert.Equal(ReadError.NotFound, session.RevealError);
        Assert.Equal(dirReadsBefore, data.DirectoryReads.Count);

        // Once restored, Alt+F1 checks once, refreshes only src once, preserves nodes and selects A.
        data.WithPendingDirectory("src");
        Assert.True(session.RevealActiveFile());
        Assert.Null(session.RevealError);
        data.Checks[1].Source.SetResult(null);
        session.UpdateReads();
        var pendingRefresh = session.PendingRead!;
        Assert.NotNull(pendingRefresh);
        Assert.Equal(dirReadsBefore + 1, data.DirectoryReads.Count);
        Assert.Equal(data.PathOf("src"), data.DirectoryReads[^1].Path);

        data.CompletePendingDirectory("src", c => c.WithDirectory("Core").WithFiles("A", "B"));
        Assert.True(pendingRefresh.IsCompleted);
        session.UpdateReads();

        Assert.Equal(data.PathOf("src/A"), session.Selected?.Path);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Null(session.RevealError);
        Assert.Null(session.PendingRead);
        Assert.Equal(2, data.Checks.Count);
        Assert.Equal(dirReadsBefore + 1, data.DirectoryReads.Count);
        Assert.Same(coreNode, session.TreeRows.Single(row => row.Entry.Name == "Core"));
        Assert.True(coreNode.IsExpanded);
        Assert.Same(bNode, session.TreeRows.Single(row => row.Entry.Name == "B"));
    }

    [Fact]
    public void RevealActiveFile_RestoredMissingSubdirectoryRefreshesParentThenExpandsSubdirectory()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c => c.WithDirectory("Core").WithFiles("B"))
            .WithChildren("src/Core", c => c.WithFiles("A"));
        using var session = Prepare(data);
        ExpandAndEnter(session); // Core
        ExpandAndEnter(session); // A
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();

        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        data.WithChildren("src", c => c.WithFiles("B"));
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        MoveTo(session, "B", 1);
        var bNode = session.SelectedNode!;
        var dirReadsBefore = data.DirectoryReads.Count;

        data.WithChildren("src", c => c.WithDirectory("Core").WithFiles("B"));
        session.RevealActiveFile();
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads(); // completes check, refreshes src, starts Core expansion
        session.UpdateReads(); // completes Core expansion and selects A

        Assert.Equal(data.PathOf("src/Core/A"), session.Selected?.Path);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Single(data.Checks);
        Assert.Equal(
            [data.PathOf("src"), data.PathOf("src/Core")],
            data.DirectoryReads.Skip(dirReadsBefore).Select(read => read.Path));
        Assert.Same(bNode, session.TreeRows.Single(row => row.Entry.Name == "B"));
    }

    [Fact]
    public void RevealActiveFile_RepeatedCommandDuringRestoredSubdirectoryLoadRechecksFileAvailability()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c => c.WithDirectory("Core").WithFiles("B"))
            .WithChildren("src/Core", c => c.WithFiles("A"));
        using var session = Prepare(data);
        ExpandAndEnter(session); // Core
        ExpandAndEnter(session); // A
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();

        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        data.WithChildren("src", c => c.WithFiles("B"));
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        MoveTo(session, "B", 1);
        var bNode = session.SelectedNode!;
        session.EscapeTree();
        var dirReadsBefore = data.DirectoryReads.Count;

        data.WithChildren("src", c => c.WithDirectory("Core").WithFiles("B"));
        data.WithPendingDirectory("src/Core");
        Assert.True(session.RevealActiveFile());
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads(); // refreshes src, starts pending read for src/Core

        var coreRead = data.DirectoryReads[^1];
        Assert.Equal(data.PathOf("src/Core"), coreRead.Path);
        Assert.Equal(dirReadsBefore + 2, data.DirectoryReads.Count);

        // Repeat Alt+F1 while waiting for src/Core: reuses directory read, drops old verification.
        Assert.True(session.RevealActiveFile());
        Assert.Equal(dirReadsBefore + 2, data.DirectoryReads.Count);
        Assert.False(coreRead.Token.IsCancellationRequested);

        data.CompletePendingDirectory("src/Core", c => c.WithFiles("A"));
        session.UpdateReads();

        Assert.Equal(2, data.Checks.Count);
        Assert.Same(bNode, session.SelectedNode);
        Assert.Equal(SessionFocus.Document, session.Focus);

        data.Checks[1].Source.SetResult(ReadError.ReadFailed);
        session.UpdateReads();

        Assert.Equal(ReadError.ReadFailed, session.RevealError);
        Assert.Same(bNode, session.SelectedNode);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Equal(["src", "B"], session.TreeRows.Select(row => row.Entry.Name));
        Assert.Null(session.PendingRead);
    }

    [Theory]
    [InlineData(ReadError.ReadFailed)]
    [InlineData(null)]
    public void RevealActiveFile_RepeatedCommandDuringRecoveryRefreshReusesListingAndRechecksFile(ReadError? secondCheckError)
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c => c.WithFiles("A", "B"));
        using var session = Prepare(data);
        ExpandAndEnter(session); // A
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();

        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        data.WithChildren("src", c => c.WithFiles("B"));
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        MoveTo(session, "B", 1);
        var bNode = session.SelectedNode!;
        session.EscapeTree();
        var dirReadsBefore = data.DirectoryReads.Count;

        data.WithPendingDirectory("src");
        Assert.True(session.RevealActiveFile());
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();

        var refreshRead = data.DirectoryReads[^1];
        Assert.Equal(dirReadsBefore + 1, data.DirectoryReads.Count);
        Assert.Equal(data.PathOf("src"), refreshRead.Path);

        // Repeated command while refresh is pending keeps the same read and forces a new file check.
        Assert.True(session.RevealActiveFile());
        Assert.Equal(dirReadsBefore + 1, data.DirectoryReads.Count);
        Assert.False(refreshRead.Token.IsCancellationRequested);

        data.CompletePendingDirectory("src", c => c.WithFiles("A", "B"));
        session.UpdateReads();

        Assert.Equal(2, data.Checks.Count);
        Assert.Same(bNode, session.SelectedNode);
        Assert.Equal(SessionFocus.Document, session.Focus);

        data.Checks[1].Source.SetResult(secondCheckError);
        session.UpdateReads();

        Assert.Equal(secondCheckError, session.RevealError);
        Assert.Equal(dirReadsBefore + 1, data.DirectoryReads.Count);
        if (secondCheckError is null)
        {
            Assert.Equal(data.PathOf("src/A"), session.Selected?.Path);
            Assert.Equal(SessionFocus.Tree, session.Focus);
            Assert.Same(bNode, session.TreeRows.Single(row => row.Entry.Name == "B"));
        }
        else
        {
            Assert.Same(bNode, session.SelectedNode);
            Assert.Equal(SessionFocus.Document, session.Focus);
            Assert.Equal(["src", "B"], session.TreeRows.Select(row => row.Entry.Name));
        }
        Assert.Null(session.PendingRead);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RevealActiveFile_IncompleteRecoveryRefreshPreservesSelectionFocusAndPreview(bool nested)
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c =>
            {
                if (nested)
                    c.WithDirectory("Core");
                else
                    c.WithFiles("A");
                c.WithFiles("B", "C");
            });
        if (nested)
            data.WithChildren("src/Core", c => c.WithFiles("A"));

        using var session = Prepare(data);
        ExpandAndEnter(session);
        if (nested)
            ExpandAndEnter(session);
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();

        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        data.WithChildren("src", c => c.WithFiles("B", "C"));
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        MoveTo(session, "C", 1);
        Assert.True(session.PreviewSelected());
        data.CompleteFileRead(1, "preview");
        session.UpdateReads();
        var preview = session.Preview;
        MoveTo(session, "B", -1);
        var bNode = session.SelectedNode!;

        if (nested)
        {
            data.WithChildren("src", c => c.WithDirectory("Core").WithFiles("C"));
            data.WithChildren("src/Core", c => c.WithFiles("Other"));
        }
        else
        {
            data.WithChildren("src", c => c.WithFiles("C"));
        }

        Assert.True(session.RevealActiveFile());
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();
        if (nested)
            session.UpdateReads();

        Assert.Equal(ReadError.NotFound, session.RevealError);
        Assert.Same(bNode, session.SelectedNode);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Same(preview, session.Preview);
        Assert.Equal(["src", "B", "C"], session.TreeRows.Select(row => row.Entry.Name));
        Assert.Null(session.PendingRead);
    }

    [Theory]
    [InlineData(null, ReadError.NotFound)]
    [InlineData(ReadError.AccessDenied, ReadError.AccessDenied)]
    public void RevealActiveFile_FailedOrIncompleteRecoveryRefreshPreservesExpandedTreeAndSelection(
        ReadError? refreshError,
        ReadError expectedError)
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c => c.WithFiles("A", "B"));
        using var session = Prepare(data);
        ExpandAndEnter(session); // A
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();

        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        data.WithChildren("src", c => c.WithFiles("B"));
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        MoveTo(session, "B", 1);
        var bNode = session.SelectedNode!;
        var dirReadsBefore = data.DirectoryReads.Count;

        if (refreshError is { } error)
            data.WithDirectoryError("src", error);

        session.RevealActiveFile();
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();

        Assert.Equal(expectedError, session.RevealError);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Same(bNode, session.SelectedNode);
        Assert.Equal(dirReadsBefore + 1, data.DirectoryReads.Count);
        Assert.Equal(["src", "B"], session.TreeRows.Select(row => row.Entry.Name));
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void RevealActiveFile_CancelDuringRecoveryRefreshCancelsRequestAndIgnoresLateListing()
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithChildren("src", c => c.WithFiles("A", "B"));
        using var session = Prepare(data);
        ExpandAndEnter(session); // A
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();

        session.FocusTree();
        MoveTo(session, "src", -1);
        session.CollapseOrMoveToParent();
        data.WithChildren("src", c => c.WithFiles("B"));
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        MoveTo(session, "B", 1);
        session.EscapeTree();

        data.WithPendingDirectory("src");
        session.RevealActiveFile();
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();
        var refreshRead = data.DirectoryReads[^1];

        session.FocusTree();
        Assert.True(refreshRead.Token.IsCancellationRequested);
        data.CompletePendingDirectory("src", c => c.WithFiles("A", "B"));
        session.UpdateReads();

        Assert.Equal(["src", "B"], session.TreeRows.Select(row => row.Entry.Name));
        Assert.Equal("B", session.Selected?.Name);
        Assert.Null(session.RevealError);
        Assert.Null(session.PendingRead);
    }

    private static ReadingSession PrepareCollapsed(Builder data)
    {
        var session = Prepare(data);
        ExpandAndEnter(session);
        session.OpenSelected();
        data.CompleteFileRead(0, "active");
        session.UpdateReads();
        session.FocusTree();
        session.CollapseOrMoveToParent();
        session.CollapseOrMoveToParent();
        return session;
    }

    private static void ExpandAndEnter(ReadingSession session)
    {
        Assert.True(session.ExpandOrEnterSelected());
        session.UpdateReads();
        Assert.True(session.ExpandOrEnterSelected());
    }

    private static void MoveTo(ReadingSession session, string name, int direction)
    {
        for (var steps = 0; steps < session.TreeRows.Count; steps++)
        {
            if (session.Selected?.Name == name)
                return;

            Assert.True(session.MoveSelection(direction));
        }

        Assert.Equal(name, session.Selected?.Name);
    }

    [Theory]
    [InlineData("user_id2", 4)]
    [InlineData("camelCase", 5)]
    [InlineData("слово", 2)]
    [InlineData("e\u0301cole", 2)]
    [InlineData("𐐀x", 2)]
    public void MoveWord_FromInsideIdentifier_StopsAtEitherEdge(string word, int offset)
    {
        using var session = PrepareEditor(new Builder().WithFiles("A"));
        session.Insert("." + word + "!");
        var inside = new TextPosition(0, 1 + offset);
        session.MoveCaret(inside, false);
        Assert.True(session.MoveWord(true, false));
        Assert.Equal(new TextPosition(0, 1 + word.Length), session.Editor!.Caret);
        session.MoveCaret(inside, false);
        Assert.True(session.MoveWord(false, false));
        Assert.Equal(new TextPosition(0, 1), session.Editor.Caret);
    }

    [Fact]
    public void MoveWord_ReversingSelection_KeepsAnchorUntilCaretReturns()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, lines: ["один два"]);
        var tab = session.Editor!;
        Assert.False(session.MoveWord(false, true));
        Assert.True(session.MoveWord(true, true));
        Assert.Equal("один", tab.SelectedText);
        Assert.True(session.MoveWord(true, true));
        Assert.Equal("один два", tab.SelectedText);
        Assert.False(session.MoveWord(true, true));
        Assert.True(session.MoveWord(false, true));
        Assert.Equal(new TextSelection(new(0, 0), new(0, 5)), tab.Selection);
        Assert.True(session.MoveWord(false, true));
        Assert.Null(tab.Selection);
        Assert.Equal(new TextPosition(0, 0), tab.Caret);
        Assert.False(tab.IsModified);
        Assert.False(session.Undo());
        Assert.Equal(Timeout.Infinite, session.NextSaveDelay);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public void MoveWord_SkipsWhitespaceAcrossLinesAndStopsAtPunctuationAndWholeEmoji()
    {
        const string prefix = "  \t👩🏽‍💻.";
        const string line = prefix + "e\u0301";
        using var session = PrepareEditor(new Builder().WithFiles("A"), lines: ["a \t", "", line, ""]);
        var tab = session.Editor!;
        session.MoveWord(true, false);
        Assert.Equal(new TextPosition(0, 1), tab.Caret);
        session.MoveWord(true, true);
        Assert.Equal(" \t\n\n  \t👩🏽‍💻", tab.SelectedText);
        session.MoveWord(true, false);
        Assert.Equal(new TextPosition(2, prefix.Length), tab.Caret);
        Assert.Null(tab.Selection);
        session.MoveWord(true, false);
        Assert.Equal(new TextPosition(2, line.Length), tab.Caret);
        session.MoveWord(true, false);
        Assert.Equal(new TextPosition(3, 0), tab.Caret);
        Assert.False(session.MoveWord(true, false));
        session.MoveWord(false, false);
        session.MoveWord(false, true);
        Assert.Equal(".", tab.SelectedText);
        session.MoveWord(false, true);
        Assert.Equal("👩🏽‍💻.", tab.SelectedText);
        session.MoveWord(false, false);
        Assert.Equal(new TextPosition(0, 0), tab.Caret);
    }

    [Fact]
    public void MoveWord_PreservesPendingSaveAndRedoHistory()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, lines: ["one"]);
        session.MoveWord(true, false);
        session.Insert(" two");
        data.Advance(700);
        session.MoveWord(false, true);
        Assert.Equal("two", session.Editor!.SelectedText);
        Assert.Equal(300, session.NextSaveDelay);
        Assert.True(session.Undo());
        Assert.True(session.MoveWord(false, true));
        Assert.Equal("one", session.Editor.SelectedText);
        Assert.True(session.Undo(redo: true));
        Assert.Equal(["one two"], session.Editor.Content!.Lines);
        Assert.Empty(data.Writes);
    }

    [Theory]
    [InlineData("1\uFE0F\u20E3")]
    [InlineData("1\u20E3")]
    public void MoveWord_KeycapBetweenIdentifiers_IsOneSeparateStepInBothDirections(string keycap)
    {
        using var session = PrepareEditor(new Builder().WithFiles("A"), lines: ["foo" + keycap + "bar2"]);
        session.MoveWord(true, true);
        Assert.Equal("foo", session.Editor!.SelectedText);
        session.MoveWord(true, true);
        Assert.Equal("foo" + keycap, session.Editor.SelectedText);
        session.MoveWord(true, false);
        session.MoveWord(false, true);
        Assert.Equal("bar2", session.Editor.SelectedText);
        session.MoveWord(false, true);
        Assert.Equal(keycap + "bar2", session.Editor.SelectedText);
    }

    [Fact]
    public void MoveWord_LongLine_UsesCurrentTextAcrossEditsAndReverseSteps()
    {
        var prefix = new string('x', 5000) + " ";
        using var session = PrepareEditor(new Builder().WithFiles("A"), lines: [prefix + "one two"]);
        session.MoveCaret(new(0, prefix.Length + 7), false);
        session.MoveWord(false, true);
        Assert.Equal("two", session.Editor!.SelectedText);
        session.Insert("three four");
        session.MoveWord(false, true);
        Assert.Equal("four", session.Editor.SelectedText);
        session.MoveWord(false, true);
        Assert.Equal("three four", session.Editor.SelectedText);
        session.MoveWord(false, false);
        Assert.Equal(new TextPosition(0, prefix.Length), session.Editor.Caret);
        session.MoveWord(false, false);
        Assert.Equal(default, session.Editor.Caret);
    }

    [Fact]
    public void LargePaste_SplittingAndJoiningNearTheStartPreservesPendingSnapshotAndTail()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, false);
        var lines = Enumerable.Range(0, 100_000).Select(i => $"line {i}").ToArray();
        session.Insert(string.Join('\n', lines));
        session.SaveActive();
        var snapshot = Assert.Single(data.Writes).Content;
        session.MoveCaret(new(1, 0), false);
        session.Insert("\n");
        Assert.Equal("line 1", session.Editor!.Content!.Lines[2]);
        session.Delete(false);
        Assert.Equal("line 1", session.Editor.Content.Lines[1]);
        Assert.True(session.Undo());
        Assert.Equal("", session.Editor.Content.Lines[1]);
        Assert.True(session.Undo());
        Assert.Equal(lines, session.Editor.Content.Lines);
        Assert.Equal(lines, snapshot.Lines);
        Assert.Equal("\n", snapshot.Ending(1));
        Assert.Equal("", snapshot.Ending(lines.Length - 1));
    }

    [Fact]
    public void AutoSave_DebouncesBurstCoalescesTriggersAndSkipsCleanOrUndoneChanges()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data);
        Assert.False(session.SaveActive());
        session.LostFocus();
        session.Insert("x");
        session.Undo();
        data.Advance(2000);
        session.UpdateReads();
        Assert.Empty(data.Writes);

        foreach (var ch in "abc")
        {
            session.Insert(ch.ToString());
            data.Advance(900);
            session.UpdateReads();
            Assert.Equal(100, session.NextSaveDelay);
        }
        Assert.Empty(data.Writes);
        data.Advance(100);
        session.UpdateReads();
        session.SaveActive();
        session.LostFocus();
        Assert.Equal("abc", Assert.Single(data.Writes).Content.Lines[0]);
        data.FinishSave(0);
        session.UpdateReads();
        Assert.False(session.Editor!.IsModified);
        Assert.Equal(Timeout.Infinite, session.NextSaveDelay);
        Assert.Single(data.Writes);
        Assert.Single(data.FileReads);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AutoSave_TypingAfterTimerExpiresDuringWrite_RestartsOnlyTheTimedRequest(bool force)
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data);
        session.Insert("A");
        data.Advance(1000);
        session.UpdateReads();
        session.Insert("B");
        data.Advance(1000);
        session.UpdateReads();
        Assert.Equal(Timeout.Infinite, session.NextSaveDelay);
        if (force)
            Assert.True(session.SaveActive());
        session.Insert("C");
        data.FinishSave(0);
        session.UpdateReads();
        if (!force)
        {
            Assert.Equal(1000, session.NextSaveDelay);
            data.Advance(999);
            session.UpdateReads();
            Assert.Single(data.Writes);
            data.Advance(1);
            session.UpdateReads();
        }
        Assert.Equal("ABC", data.Writes[1].Content.Lines[0]);
        Assert.Equal(Timeout.Infinite, session.NextSaveDelay);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Save_ContinuedTypingOrUndoDuringWrite_PersistsLatestAndWaitsForQuit(bool undo)
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data);
        session.Insert("one");
        session.SaveActive();
        if (undo)
            session.Undo();
        else
            session.Insert("two");
        session.Quit();
        Assert.False(session.Quit());
        Assert.False(session.ShouldQuit);
        Assert.Equal("one", Assert.Single(data.Writes).Content.Lines[0]);
        data.FinishSave(0);
        session.UpdateReads();
        Assert.Equal("saved0", data.Writes[1].Version);
        Assert.Equal(undo ? "" : "onetwo", data.Writes[1].Content.Lines[0]);
        session.Insert("!");
        data.FinishSave(1);
        session.UpdateReads();
        Assert.False(session.ShouldQuit);
        Assert.Equal(undo ? "!" : "onetwo!", data.Writes[2].Content.Lines[0]);
        data.FinishSave(2);
        session.UpdateReads();
        Assert.True(session.ShouldQuit);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Preview_DuringPendingSave_PreservesIndependentHistoryAndViewport(bool auto)
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data, auto);
        session.Insert("one\ntwo\nthree");
        var a = session.Editor!;
        session.MoveHorizontal(false, true);
        a.FollowCaret(2, 3, a.Caret.Column);
        var state = (a.Caret, a.Selection, a.FirstLine, a.FirstColumn);
        session.FocusTree();
        session.MoveSelection(1);
        session.OpenSelected();
        data.FileReads[1].Source.SetResult(new FilePreview([""], Version: "B"));
        session.UpdateReads();
        session.Insert("other");
        session.FocusTree();
        session.MoveSelection(-1);
        session.PreviewSelected();
        Assert.Same(a.Content, session.DisplayedContent);
        Assert.False(session.Insert("ignored"));
        Assert.Equal(0, session.FirstLine);
        session.EscapeTree();
        Assert.Equal("other", session.DisplayedContent!.Lines[0]);
        session.SwitchTab(-1);
        Assert.Equal(state, (a.Caret, a.Selection, a.FirstLine, a.FirstColumn));
        session.Insert("E");
        Assert.Equal("threE", a.Content!.Lines[2]);
        if (auto)
        {
            Assert.Equal(2, data.Writes.Count);
            Assert.Equal("three", data.Writes[0].Content.Lines[2]);
            data.FinishSave(0);
            data.FinishSave(1);
            session.UpdateReads();
        }
        else
            Assert.Empty(data.Writes);
        Assert.True(a.IsModified);
        session.Undo();
        Assert.Equal("three", a.Content.Lines[2]);
        Assert.Equal(!auto, a.IsModified);
        session.SwitchTab(1);
        session.Undo();
        Assert.Equal("", session.DisplayedContent!.Lines[0]);
        Assert.Equal(2, data.FileReads.Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Quit_BatchFailureKeepsBothBuffersAndSuccessfulSave(bool auto)
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data, auto);
        session.Insert("a");
        OpenNext(data, session);
        session.Insert("b");
        session.Quit();
        if (!auto)
        {
            Assert.Equal(["A", "B"], session.ClosePrompt!.Select(tab => tab.Name));
            session.CancelClose();
            Assert.Empty(data.Writes);
            Assert.Equal(2, session.Tabs.Count);
            session.Quit();
            session.ResolveClose(true);
        }
        Assert.Equal(2, data.Writes.Count);
        data.FinishSave(0);
        data.FinishSave(1, SaveError.Conflict);
        session.UpdateReads();
        Assert.False(session.ShouldQuit);
        Assert.False(session.Tabs[0].IsModified);
        Assert.True(session.Tabs[1].IsModified);
        Assert.Equal(SaveError.Conflict, session.Tabs[1].SaveError);
        session.Insert("!");
        session.LostFocus();
        data.Advance(5000);
        session.UpdateReads();
        Assert.Equal(2, data.Writes.Count);
        Assert.True(session.SaveActive());
        Assert.Equal("original", data.Writes[2].Version);
        data.FinishSave(2);
        session.UpdateReads();
        Assert.Null(session.Editor!.SaveError);
        Assert.False(session.Editor.IsModified);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Close_PreviewOpenedDuringWrite_CannotRestoreDiscardedTextOrOldVersion(bool auto)
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, auto);
        session.Insert("saved");
        session.SaveActive();
        if (!auto)
            session.Insert("-discard");
        session.CloseActiveTab();
        if (!auto)
            session.ResolveClose(false);
        session.FocusTree();
        session.PreviewSelected();
        Assert.NotNull(session.Preview);
        data.FinishSave(0);
        session.UpdateReads();
        Assert.Empty(session.Tabs);
        Assert.Null(session.Preview);

        session.OpenSelected();
        Assert.Equal(2, data.FileReads.Count);
        data.FileReads[1].Source.SetResult(new FilePreview(["saved"], Version: "saved0"));
        session.UpdateReads();
        Assert.Equal(["saved"], session.Editor!.Content!.Lines);
        session.Insert("!");
        session.SaveActive();
        Assert.Equal("saved0", data.Writes[1].Version);
    }

    [Fact]
    public void Close_PreviewOfAnotherFileSurvivesCompletion()
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data);
        session.Insert("saved");
        session.CloseActiveTab();
        session.FocusTree();
        session.MoveSelection(1);
        session.PreviewSelected();
        var preview = session.Preview;
        data.FinishSave(0);
        session.UpdateReads();
        Assert.Same(preview, session.Preview);
        data.CompleteFileRead(1, "other");
        session.UpdateReads();
        Assert.Equal(["other"], session.DisplayedContent!.Lines);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Close_AfterUndoAndSaveFailure_OnlyConflictRequiresExplicitClose(bool auto, bool undoFirst)
    {
        foreach (var error in new[] { SaveError.Conflict, SaveError.AccessDenied, SaveError.WriteFailed })
        {
            var data = new Builder().WithFiles("A");
            using var session = PrepareEditor(data, auto);
            session.Insert("temporary");
            session.SaveActive();
            if (undoFirst)
                session.Undo();
            data.FinishSave(0, error);
            session.UpdateReads();
            if (!undoFirst)
                session.Undo();
            Assert.False(session.Editor!.IsModified);
            Assert.False(session.SaveActive());
            session.Quit();
            if (error == SaveError.Conflict)
            {
                Assert.True(session.ConfirmCloseConflict);
                Assert.False(session.ShouldQuit);
                Assert.True(session.CancelClose());
                Assert.Single(session.Tabs);
                session.Quit();
                Assert.True(session.CloseWithoutSaving());
            }
            Assert.True(session.ShouldQuit);
            Assert.Single(data.Writes);
        }
    }

    [Fact]
    public void Quit_MissingFileAfterConflictAndUndo_RequiresConfirmationWithoutWritingAgain()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data);
        session.Insert("local");
        session.SaveActive();
        data.FinishSave(0, SaveError.Conflict);
        session.UpdateReads();
        session.RequestReload();
        session.ResolveReload(true);
        data.FileReads[1].Source.SetResult(new FilePreview([], ReadError.NotFound));
        session.UpdateReads();
        Assert.Equal(SaveError.ReloadFailed, session.Editor!.SaveError);

        session.Quit();
        Assert.False(session.ShouldQuit);
        Assert.False(session.CloseWithoutSaving());
        Assert.True(session.Undo());
        session.Quit();
        Assert.True(session.ConfirmCloseConflict);
        Assert.False(session.ResolveClose(true));
        Assert.True(session.CloseWithoutSaving());
        Assert.True(session.ShouldQuit);
        Assert.Single(data.Writes);
    }

    [Fact]
    public void ManualQuit_WaitsForCurrentAndQueuedSavesAndOnlyListsRemainingChanges()
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data, false);
        session.Insert("a");
        session.SaveActive();
        session.Insert("b");
        session.SaveActive();
        OpenNext(data, session);
        session.Insert("other");
        session.Quit();
        Assert.Null(session.ClosePrompt);
        data.FinishSave(0);
        session.UpdateReads();
        Assert.Null(session.ClosePrompt);
        data.FinishSave(1);
        session.UpdateReads();
        Assert.Equal("B", Assert.Single(session.ClosePrompt!).Name);
        Assert.True(session.ResolveClose(false));
        Assert.True(session.ShouldQuit);
        Assert.Equal(2, data.Writes.Count);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void ManualQuit_PendingSaveRechecksCurrentRevisionAndFailure(bool keepTyping, bool fail)
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, false);
        session.Insert("a");
        session.SaveActive();
        session.Quit();
        Assert.Null(session.ClosePrompt);
        Assert.False(session.ShouldQuit);
        if (keepTyping)
            Assert.True(session.Insert("b"));
        data.FinishSave(0, fail ? SaveError.WriteFailed : null);
        session.UpdateReads();
        Assert.Equal(!keepTyping && !fail, session.ShouldQuit);
        if (keepTyping)
            Assert.Equal("ab", Assert.Single(session.ClosePrompt!).Content!.Lines[0]);
        else
            Assert.Null(session.ClosePrompt);
        if (fail)
            Assert.Same(Assert.Single(session.Tabs), session.CloseBlockedBy);
        Assert.Single(data.Writes);
    }

    [Fact]
    public void ManualSave_OnlyActiveTabAndCloseWaitsForPendingWriteEvenOnDiscard()
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data, false);
        session.Insert("a");
        OpenNext(data, session);
        session.Insert("b");
        session.SwitchTab(-1);
        session.LostFocus();
        Assert.Empty(data.Writes);
        session.SaveActive();
        session.Insert("new");
        session.CloseActiveTab();
        Assert.Equal("A", Assert.Single(session.ClosePrompt!).Name);
        session.ResolveClose(false);
        Assert.Equal(2, session.Tabs.Count);
        Assert.Equal("a", Assert.Single(data.Writes).Content.Lines[0]);
        data.FinishSave(0);
        session.UpdateReads();
        Assert.True(Assert.Single(session.Tabs).IsModified);
        Assert.Equal("B", session.Editor!.Name);
        Assert.Single(data.Writes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CloseOthers_OnlyUnpinnedInactiveDirtyTargetsRequireConfirmation(bool pinActive)
    {
        var data = new Builder().WithFiles("A", "B", "C", "D");
        using var session = PrepareEditor(data, false);
        session.Insert("a");
        session.TogglePin();
        OpenNext(data, session);
        session.Insert("b");
        if (pinActive)
            session.TogglePin();
        var active = session.Editor;
        OpenNext(data, session);
        session.Insert("c");
        OpenNext(data, session);
        session.TogglePin();
        session.SwitchTab(-1);
        session.SwitchTab(-1);
        session.CloseOthers();
        Assert.Equal("C", Assert.Single(session.ClosePrompt!).Name);
        session.ResolveClose(false);
        Assert.Same(active, session.Editor);
        Assert.Equal(["A", "B", "D"], session.Tabs.Select(t => t.Name));
        Assert.True(session.Undo());
        Assert.True(session.Tabs[0].IsModified);
        session.CloseActiveTab();
        Assert.Equal("D", session.Editor!.Name);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public void Conflict_BlocksImplicitRetryAndReloadRequiresCurrentConfirmation()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data);
        session.Insert("local");
        session.SaveActive();
        data.FinishSave(0, SaveError.Conflict);
        session.UpdateReads();
        session.FocusTree();
        session.Quit();
        Assert.False(session.ShouldQuit);
        session.EscapeTree();
        Assert.True(session.RequestReload());
        session.ResolveReload(false);
        Assert.Single(data.FileReads);
        session.RequestReload();
        session.ResolveReload(true);
        session.Insert("!");
        data.FileReads[1].Source.SetResult(new FilePreview(["stale"], Version: "old"));
        session.UpdateReads();
        Assert.Equal(["local!"], session.DisplayedContent!.Lines);
        session.RequestReload();
        session.ResolveReload(true);
        data.FileReads[2].Source.SetResult(new FilePreview(["fresh"], Version: "new"));
        session.UpdateReads();
        Assert.Equal(["fresh"], session.DisplayedContent.Lines);
        Assert.False(session.Editor!.IsModified);
        Assert.False(session.Undo());
        Assert.Single(data.Writes);
    }

    [Fact]
    public void ManualQuit_SuccessfulReloadClosesTheLastDirtyTabWithoutAnotherWrite()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, false);
        StartConflictedReload(data, session);
        var tab = session.Editor!;
        session.Quit();
        Assert.Same(tab, Assert.Single(session.ClosePrompt!));
        data.FileReads[^1].Source.SetResult(new FilePreview(["fresh"], Version: "new"));
        session.UpdateReads();

        Assert.Equal(["fresh"], tab.Content!.Lines);
        Assert.True(session.ShouldQuit);
        Assert.Null(session.ClosePrompt);
        Assert.Empty(session.Tabs);
        Assert.Single(data.Writes);
    }

    [Fact]
    public void ManualQuit_ReloadOfLastDirtyTabStillRequiresConfirmationOfOtherConflicts()
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data, false);
        session.Insert("first");
        session.SaveActive();
        data.FinishSave(0, SaveError.Conflict);
        session.UpdateReads();
        session.Undo();
        OpenNext(data, session);
        StartConflictedReload(data, session);
        session.Quit();
        Assert.Equal("B", Assert.Single(session.ClosePrompt!).Name);
        data.FileReads[^1].Source.SetResult(new FilePreview(["fresh"], Version: "new"));
        session.UpdateReads();

        Assert.True(session.ConfirmCloseConflict);
        Assert.Equal("A", Assert.Single(session.ClosePrompt!).Name);
        Assert.False(session.ShouldQuit);
        Assert.True(session.CloseWithoutSaving());
        Assert.True(session.ShouldQuit);
        Assert.Equal(2, data.Writes.Count);
    }

    [Fact]
    public void Reload_EditImmediatelyReleasesPendingReadAndAllowsSavingTheNewRevision()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, false);
        StartConflictedReload(data, session);
        var delayed = data.FileReads[^1];
        Assert.Same(delayed.Source.Task, session.PendingRead);
        Assert.True(session.Insert("!"));
        Assert.True(delayed.Token.IsCancellationRequested);
        Assert.Null(session.PendingRead);
        Assert.True(session.SaveActive());
        delayed.Source.SetResult(new FilePreview(["stale"], Version: "stale"));
        data.FinishSave(1);
        session.UpdateReads();
        Assert.Equal(["local!"], session.DisplayedContent!.Lines);
        Assert.False(session.Editor!.IsModified);
        Assert.Null(session.Editor.SaveError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Reload_AnotherFileCanRecoverWhileTheFirstReadIsStillOutstanding(bool closeFirst)
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data, false);
        StartConflictedReload(data, session);
        var delayed = data.FileReads[^1];
        if (closeFirst)
        {
            session.CloseActiveTab();
            session.ResolveClose(false);
            Assert.Null(session.PendingRead);
        }
        Assert.Equal(closeFirst, delayed.Token.IsCancellationRequested);
        OpenNext(data, session);
        StartConflictedReload(data, session);
        var second = data.FileReads[^1];
        var pending = session.PendingRead!;
        second.Source.SetResult(new FilePreview(["fresh"], Version: "new"));
        Assert.True(pending.IsCompleted);
        session.UpdateReads();
        Assert.Equal(["fresh"], session.DisplayedContent!.Lines);
        Assert.False(session.Editor!.IsModified);
        delayed.Source.SetResult(new FilePreview([], ReadError.NotFound));
        session.UpdateReads();
        Assert.Null(session.Editor.SaveError);
        Assert.Null(session.PendingRead);
        if (!closeFirst)
            Assert.Equal(SaveError.ReloadFailed, session.Tabs[0].SaveError);
    }

    private static void StartConflictedReload(Builder data, ReadingSession session)
    {
        session.Insert("local");
        session.SaveActive();
        data.FinishSave(data.Writes.Count - 1, SaveError.Conflict);
        session.UpdateReads();
        Assert.True(session.RequestReload());
        Assert.True(session.ResolveReload(true));
    }

    [Fact]
    public void SuccessfulRevealFlushesButFailedRevealAndLoadingDoNotWrite()
    {
        var data = new Builder().WithFiles("A");
        using var session = new ReadingSession(data.Root, data, data, clock: data);
        session.UpdateReads();
        session.OpenSelected();
        Assert.False(session.Insert("ignored"));
        data.FileReads[0].Source.SetResult(new FilePreview(["a"], Version: "original"));
        session.UpdateReads();
        session.Insert("ok");
        session.RevealActiveFile();
        data.Checks[0].Source.SetResult(ReadError.NotFound);
        session.UpdateReads();
        Assert.Empty(data.Writes);
        session.RevealActiveFile();
        data.Checks[1].Source.SetResult(null);
        session.UpdateReads();
        Assert.Single(data.Writes);
    }

    [Fact]
    public void OpenReadyPreview_NoVersionOrIncompleteDataCannotBecomeWritable()
    {
        var data = new Builder().WithFiles("A", "B");
        using var session = PrepareEditor(data);
        session.FocusTree();
        session.MoveSelection(1);
        session.PreviewSelected();
        data.CompleteFileRead(1, "readable");
        session.UpdateReads();
        var preview = session.DisplayedContent;
        session.OpenSelected();
        Assert.Same(preview, session.DisplayedContent);
        Assert.False(session.Insert("unsafe"));
        session.Editor!.ApplyRead(new(["partial"], ReadError.Incomplete, Version: "incomplete"));
        Assert.False(session.Insert("unsafe"));
        Assert.False(session.SaveActive());
        Assert.Empty(data.Writes);
    }

    [Fact]
    public void ManualSave_QueuedExplicitSnapshotExcludesLaterTyping()
    {
        var data = new Builder().WithFiles("A");
        using var session = PrepareEditor(data, false);
        session.Insert("a");
        session.SaveActive();
        session.Insert("b");
        session.SaveActive();
        session.Insert("c");
        data.FinishSave(0);
        session.UpdateReads();
        Assert.Equal("ab", data.Writes[1].Content.Lines[0]);
        Assert.Equal("saved0", data.Writes[1].Version);
        data.FinishSave(1);
        session.UpdateReads();
        Assert.Equal(["abc"], session.DisplayedContent!.Lines);
        Assert.True(session.Editor!.IsModified);
        Assert.True(session.Undo());
        Assert.False(session.Editor.IsModified);
        Assert.Equal(2, data.Writes.Count);
    }

    [Fact]
    public void CloseOthers_AutoSaveWaitsOnlyForTargetAndKeepsPinnedWriterAlive()
    {
        var data = new Builder().WithFiles("A", "B", "C");
        using var session = PrepareEditor(data);
        session.TogglePin();
        session.Insert("pinned");
        OpenNext(data, session);
        session.Insert("other");
        OpenNext(data, session);
        session.Insert("active");
        Assert.True(session.CloseOthers());
        Assert.Equal(3, session.Tabs.Count);
        Assert.Equal(2, data.Writes.Count);
        data.FinishSave(1);
        session.UpdateReads();
        Assert.Equal(["A", "C"], session.Tabs.Select(t => t.Name));
        Assert.Equal("C", session.Editor!.Name);
        Assert.True(session.Editor.IsModified);
        Assert.True(session.SaveActive());
        Assert.Equal(data.PathOf("C"), data.Writes[2].Path);
        data.FinishSave(0);
        data.FinishSave(2);
        session.UpdateReads();
        Assert.All(session.Tabs, tab => Assert.False(tab.IsModified));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Highlights_IgnoreSupersededPreviewEvenWhenReturningToSameSnapshot(bool fail)
    {
        var data = new Builder().WithFiles("A.cs", "B.cs");
        using var session = PrepareEditor(data, lines: ["int a;"], highlighter: data);
        session.FocusTree();
        session.PreviewSelected();
        Assert.Null(session.HighlightVisibleLines(5));
        var first = Assert.Single(data.Highlights);
        var pending = session.PendingRead;
        session.MoveSelection(1);
        Assert.False(first.Token.IsCancellationRequested);
        session.PreviewSelected();
        Assert.True(first.Token.IsCancellationRequested);
        data.CompleteFileRead(1, "int b;");
        session.UpdateReads();
        session.HighlightVisibleLines(5);
        session.MoveSelection(-1);
        session.PreviewSelected();
        session.HighlightVisibleLines(5);
        Assert.Single(data.Highlights);

        if (fail)
            first.Source.SetException(new InvalidOperationException());
        else
            first.Source.SetResult(new(0, [[new(0, 3, HighlightKind.Comment)]]));
        Assert.False(session.UpdateReads());
        Assert.NotSame(pending, session.PendingRead);
        Assert.Null(session.HighlightVisibleLines(5));
        Assert.Equal(2, data.Highlights.Count);
        Assert.Equal(first.Request.Snapshot, data.Highlights[1].Request.Snapshot);
        var latest = new HighlightLines(0, [[new(0, 3, HighlightKind.Keyword)]]);
        data.Highlights[1].Source.SetResult(latest);
        Assert.True(session.UpdateReads());
        Assert.Same(latest, session.HighlightVisibleLines(5));
        Assert.Null(session.PendingRead);
        session.MoveSelection(1);
        Assert.Same(latest, session.HighlightVisibleLines(5));
        session.EscapeTree();
        Assert.Same(latest, session.HighlightVisibleLines(5));
        Assert.Equal(2, data.FileReads.Count);
        Assert.Empty(data.Writes);
    }

    [Fact]
    public void Highlights_ReusesUnopenedPreviewAndRejectsLateTabResultsAfterSwitchAndReopen()
    {
        var data = new Builder().WithFiles("A.cs", "B.CS");
        using var session = PrepareEditor(data, lines: ["int a;"], highlighter: data);
        session.FocusTree();
        session.MoveSelection(1);
        session.PreviewSelected();
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.Empty(data.Highlights);
        data.CompleteFileRead(1, "int b;");
        session.UpdateReads();
        session.HighlightVisibleLines(2);
        var colors = new HighlightLines(0, [[new(0, 3, HighlightKind.Keyword)]]);
        data.Highlights[0].Source.SetResult(colors);
        session.UpdateReads();
        session.OpenSelected();
        Assert.Same(colors, session.HighlightVisibleLines(2));
        Assert.Equal(2, data.FileReads.Count);

        session.SwitchTab(-1);
        session.HighlightVisibleLines(2);
        session.SwitchTab(1);
        Assert.True(data.Highlights[1].Token.IsCancellationRequested);
        session.CloseActiveTab();
        session.OpenSelected();
        data.CompleteFileRead(2, "int c;");
        session.UpdateReads();
        Assert.Null(session.HighlightVisibleLines(2));
        data.Highlights[1].Source.SetResult(colors);
        session.UpdateReads();
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.NotEqual(data.Highlights[0].Request.Snapshot.DocumentId, data.Highlights[2].Request.Snapshot.DocumentId);
        session.Dispose();
        Assert.True(data.Highlights[2].Token.IsCancellationRequested);
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void Highlights_CoalesceEditsUndoAndRedoAndRecoverFromFailureWithoutRetrying()
    {
        var data = new Builder().WithFiles("A.cs");
        using var session = PrepareEditor(data, lines: ["int x;"], highlighter: data);
        session.HighlightVisibleLines(2);
        var original = Assert.Single(data.Highlights);
        session.Insert("//");
        session.HighlightVisibleLines(2);
        session.Undo();
        session.Undo(redo: true);
        session.HighlightVisibleLines(2);
        Assert.True(original.Token.IsCancellationRequested);
        original.Source.SetResult(new(0, [[new(0, 3, HighlightKind.Keyword)]]));
        session.UpdateReads();
        Assert.Null(session.HighlightVisibleLines(2));
        var latest = data.Highlights[1];
        Assert.Equal([(1L, 2L), (2L, 1L), (1L, 2L)], latest.Request.Changes.Select(c => (c.Before, c.After)));
        Assert.Same(session.DisplayedContent, latest.Request.Snapshot.Content);
        latest.Source.SetException(new InvalidOperationException());
        session.UpdateReads();
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.Null(session.PendingRead);
        Assert.Equal(2, data.Highlights.Count);
        Assert.True(session.Insert(" "));
        session.HighlightVisibleLines(2);
        Assert.True(session.SaveActive());
        Assert.Equal("// int x;", Assert.Single(data.Writes).Content.Lines[0]);
        data.FinishSave(0, SaveError.Conflict);
        session.UpdateReads();
        Assert.True(session.RequestReload());
        Assert.True(session.ResolveReload(true));
        session.FocusTree();
        session.PreviewSelected();
        data.FileReads[1].Source.SetResult(new(["return;"], Version: "new"));
        session.UpdateReads();
        session.HighlightVisibleLines(2);
        data.Highlights[2].Source.SetResult(new(0, [[new(0, 9, HighlightKind.Comment)]]));
        session.UpdateReads();
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.Equal("return;", data.Highlights[3].Request.Snapshot.Content.Lines[0]);
        Assert.Equal(session.ActiveTab!.Revision, data.Highlights[3].Request.Snapshot.Revision);
        session.Quit();
        Assert.True(session.ShouldQuit);
        Assert.True(data.Highlights[3].Token.IsCancellationRequested);
    }

    [Fact]
    public void Highlights_DeferredTabReadAndScrollingKeepOnlyTheLatestWindow()
    {
        var data = new Builder().WithFiles("A.cs");
        using var session = new ReadingSession(data.Root, data, highlighter: data);
        session.UpdateReads();
        session.PreviewSelected();
        session.HighlightVisibleLines(2);
        Assert.Empty(data.Highlights);
        data.CompleteFileRead(0, Enumerable.Repeat("int x;", 100).ToArray());
        session.UpdateReads();
        session.HighlightVisibleLines(2);
        var first = Assert.Single(data.Highlights);
        session.Preview!.Scroll(50, 2);
        session.HighlightVisibleLines(2);
        first.Source.SetResult(new(0, [[], [], [], [], [], []]));
        session.UpdateReads();
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.Equal(46, data.Highlights[1].Request.FirstLine);
        session.EscapeTree();
        session.HighlightVisibleLines(2);
        Assert.True(data.Highlights[1].Token.IsCancellationRequested);
        data.Highlights[1].Source.SetCanceled();
        session.UpdateReads();
        Assert.Equal(first.Request.Snapshot, data.Highlights[2].Request.Snapshot);
        Assert.Equal(0, session.FirstLine);
        Assert.Single(data.FileReads);
    }

    [Fact]
    public async Task Highlights_ScrollingDuringFirstParsePublishesOnlyTheLastWindow()
    {
        using var parser = new RecordingParser(paused: true);
        var data = new Builder().WithFiles("A.cs");
        using var session = PrepareEditor(data, lines: Enumerable.Repeat("int x;", 100).ToArray(),
            highlighter: new CSharpHighlighter(parser));
        session.HighlightVisibleLines(2);
        await parser.WaitForStartAsync();
        foreach (var delta in new[] { 20, 50, -10 })
        {
            session.ActiveTab!.Scroll(delta, 2);
            Assert.Null(session.HighlightVisibleLines(2));
        }
        parser.Resume();
        var obsolete = session.PendingRead!;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => obsolete.WaitAsync(RecordingParser.Timeout));
        Assert.False(session.UpdateReads());
        Assert.Null(session.HighlightVisibleLines(2));
        await session.PendingRead!.WaitAsync(RecordingParser.Timeout);
        Assert.True(session.UpdateReads());
        var latest = session.HighlightVisibleLines(2)!;
        Assert.Equal(56, latest.FirstLine);
        Assert.Equal(HighlightKind.Keyword, latest[60][0].Kind);
        Assert.Equal((1, 1, 0), (parser.Started, parser.Completed, parser.Canceled));
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public async Task Highlights_ClosingDuringParseCancelsWorkBeforeOpeningTextFile()
    {
        using var parser = new RecordingParser(paused: true);
        var highlighter = new CSharpHighlighter(parser);
        var data = new Builder().WithFiles("A.cs", "B.txt");
        using var session = PrepareEditor(data, lines: ["int x;"], highlighter: highlighter);
        session.HighlightVisibleLines(2);
        await parser.WaitForStartAsync();
        var pending = session.PendingRead!;
        session.CloseActiveTab();
        OpenNext(data, session);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(RecordingParser.Timeout));
        session.UpdateReads();
        Assert.Equal("B.txt", session.ActiveTab!.Name);
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.Null(session.PendingRead);
        Assert.Equal((1, 0, 1), (parser.Started, parser.Completed, parser.Canceled));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Highlights_ClosingOrDismissingUnopenedPreviewReleasesTheCachedTree(bool open)
    {
        using var parser = new RecordingParser();
        var highlighter = new CSharpHighlighter(parser);
        var data = new Builder().WithFiles("A.txt", "B.cs");
        using var session = PrepareEditor(data, highlighter: highlighter);
        session.FocusTree();
        session.MoveSelection(1);
        session.PreviewSelected();
        data.CompleteFileRead(1, ["int x;"]);
        session.UpdateReads();
        var snapshot = session.Preview!.Snapshot!.Value;
        session.HighlightVisibleLines(2);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var colors = session.HighlightVisibleLines(2);
        if (open)
        {
            session.OpenSelected();
            Assert.Same(colors, session.HighlightVisibleLines(2));
            session.CloseActiveTab();
        }
        else
        {
            session.EscapeTree();
        }

        Assert.Equal("A.txt", session.ActiveTab!.Name);
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.Null(session.PendingRead);
        await highlighter.HighlightAsync(new(snapshot, 0, 1, []), default);
        Assert.Equal((2, 2, 0), (parser.Started, parser.Completed, parser.Canceled));
    }

    [Fact]
    public void Highlights_TypingInLineCommentKeepsFollowingRowsAndLimitsPendingChanges()
    {
        var data = new Builder().WithFiles("A.cs");
        using var session = PrepareEditor(data, lines: ["// note", "return 1;"], highlighter: data);
        session.HighlightVisibleLines(2);
        var original = new HighlightLines(0, [[new(0, 7, HighlightKind.LineComment)], [new(0, 6, HighlightKind.Keyword)]]);
        data.Highlights[0].Source.SetResult(original);
        session.UpdateReads();
        session.MoveCaret(new(0, 7), false);
        for (var i = 0; i < 200; i++)
        {
            session.Insert("x");
            var current = session.HighlightVisibleLines(2)!;
            Assert.Equal(8 + i, Assert.Single(current[0]).End);
            Assert.True(original[1] == current[1]);
            Assert.Null(session.PendingRead);
        }

        session.Insert("\u2028int y;");
        Assert.Null(session.HighlightVisibleLines(2));
        Assert.Equal(2, data.Highlights.Count);
        Assert.InRange(data.Highlights[1].Request.Changes.Length, 1, 64);
        Assert.Empty(data.Writes);
        Assert.Single(data.FileReads);
    }

    [Fact]
    public void Highlights_SynchronousFailureDoesNotInterruptSavingAndAnEditCanRetry()
    {
        var data = new Builder().WithFiles("A.cs");
        using var session = PrepareEditor(data, lines: ["int x;"], highlighter: new ThrowingHighlighter());
        session.HighlightVisibleLines(4);
        session.UpdateReads();
        Assert.Null(session.HighlightVisibleLines(4));
        Assert.Null(session.PendingRead);
        Assert.True(session.Insert("//"));
        Assert.Null(session.HighlightVisibleLines(4));
        Assert.NotNull(session.PendingRead);
        session.UpdateReads();
        session.SaveActive();
        data.FinishSave(0);
        session.UpdateReads();
        Assert.False(session.ActiveTab!.IsModified);
        Assert.Equal("//int x;", session.DisplayedContent!.Lines[0]);
    }

    [Fact]
    public void Highlights_FailedQuickEditFallsBackToParsingAndPreservesAutoSaveAndManualSave()
    {
        var data = new Builder().WithFiles("A.cs");
        using var session = PrepareEditor(data, lines: ["int item;"], highlighter: new ThrowingEditHighlighter(data));
        session.HighlightVisibleLines(1);
        data.Highlights[0].Source.SetResult(new(0, [[new(4, 8, HighlightKind.Local)]]));
        session.UpdateReads();
        session.MoveCaret(new(0, 8), false);

        Assert.True(session.Insert("x"));
        Assert.Equal(session.Settings.AutoSaveDelayMs, session.NextSaveDelay);
        Assert.Null(session.HighlightVisibleLines(1));
        var updated = new HighlightLines(0, [[new(4, 9, HighlightKind.Local)]]);
        data.Highlights[1].Source.SetResult(updated);
        data.Advance(session.Settings.AutoSaveDelayMs);
        session.UpdateReads();
        Assert.Same(updated, session.HighlightVisibleLines(1));
        Assert.Equal("int itemx;", Assert.Single(data.Writes).Content.Lines[0]);
        data.FinishSave(0);
        session.UpdateReads();

        Assert.True(session.Insert("y"));
        Assert.True(session.SaveActive());
        Assert.Equal("int itemxy;", data.Writes[1].Content.Lines[0]);
        data.FinishSave(1);
        session.UpdateReads();
        Assert.False(session.ActiveTab!.IsModified);
    }

    private sealed class ThrowingEditHighlighter(Builder data) : ISyntaxHighlighter
    {
        public Task<HighlightLines> HighlightAsync(HighlightRequest request, CancellationToken token) =>
            data.HighlightAsync(request, token);

        public HighlightLines? TryEdit(HighlightLines colors, DocumentChange change, string updatedLine) =>
            throw new InvalidOperationException();
    }

    private sealed class ThrowingHighlighter : ISyntaxHighlighter
    {
        public Task<HighlightLines> HighlightAsync(HighlightRequest request, CancellationToken token) =>
            throw new InvalidOperationException();
    }

    [Theory]
    [InlineData("кот КОТ котик", "кот", 0, 4, 8)]
    [InlineData("ab.*.*", ".*", 2, 4)]
    [InlineData("     ", "  ", 0, 2)]
    [InlineData("aaaaa", "aa", 0, 2)]
    [InlineData("😄aA", "A", 2, 3)]
    [InlineData("a", "")]
    [InlineData("", "a")]
    [InlineData("ab", "abc")]
    public void Find_ReturnsNonOverlappingLiteralUtf16Offsets(string line, string query, params int[] columns)
    {
        var snapshot = new DocumentSnapshot(Guid.NewGuid(), 1, new([line]));

        var matches = SearchMatches.Find(snapshot, query, default);

        Assert.Equal(columns, matches.OnLine(0, 0).ToArray().Select(p => p.Column));
    }

    [Fact]
    public void Find_HandlesMatchesAcrossScanBlocksAndCancellation()
    {
        var snapshot = new DocumentSnapshot(Guid.NewGuid(), 1, new([new string('x', 8191) + "abcABC"]));
        var result = SearchMatches.Find(snapshot, "abc", default);
        Assert.Equal(new TextPosition(0, 8191), result[0]);
        Assert.Equal(new TextPosition(0, 8194), result[1]);
        Assert.Throws<OperationCanceledException>(() => SearchMatches.Find(snapshot, "a", new(true)));
    }

    [Fact]
    public void GraphemeCheckpoints_ReuseEachLongLineAcrossForwardAndReverseJumps()
    {
        var checkpoints = new LineCheckpoints();
        var lines = new[]
        {
            new string('я', 5000) + "hit",
            string.Concat(Enumerable.Repeat("e\u0301", 2500)) + "hit",
            string.Concat(Enumerable.Repeat("👩‍💻", 1000)) + "hit"
        };
        foreach (var line in lines)
            Assert.Equal(5000, TextElements.Start(line, 5000, checkpoints));

        foreach (var index in new[] { 0, 1, 2, 1, 0 })
        {
            var line = lines[index];
            var start = checkpoints.Before(line, 5000);
            Assert.InRange(start, 4700, 4999);
            Assert.Equal(start, TextElements.Start(line, start));
        }
        Assert.Equal(0, checkpoints.Before("界" + lines[0], 5000));
    }

    [Fact]
    public async Task Search_WrapsAndRestartsEachQueryAtOriginalCaret()
    {
        var data = new Builder().WithFiles("a");
        using var session = PrepareEditor(data, lines: ["кот КОТ котик"]);
        session.MoveCaret(new(0, 4), false);
        session.OpenSearch();
        session.InsertSearchText("кот");
        await FinishSearchAsync(session);
        var search = session.Search!;
        Assert.Equal((2, 3, 4), (search.Number, search.Count, session.Editor!.Caret.Column));
        session.MoveMatch(true);
        Assert.Equal((3, 8), (search.Number, session.Editor.Caret.Column));
        session.MoveMatch(true);
        Assert.Equal((1, 0), (search.Number, session.Editor.Caret.Column));
        session.MoveMatch(false);
        Assert.Equal((3, 8), (search.Number, session.Editor.Caret.Column));
        session.InsertSearchText("и");
        await FinishSearchAsync(session);
        Assert.Equal((1, 1), (search.Number, search.Count));
        Assert.False(session.MoveMatch(false));
        session.DeleteSearchText(false);
        await FinishSearchAsync(session);
        Assert.Equal((2, 3, 4), (search.Number, search.Count, session.Editor.Caret.Column));
    }

    [Fact]
    public async Task Search_UsesOneUnsavedPasteAndPreservesHistoryAndSaveDeadline()
    {
        var data = new Builder().WithFiles("a");
        using var session = PrepareEditor(data);
        session.Insert("newId" + new string('\n', 100) + "NEWID");
        data.Advance(700);
        session.OpenSearch();
        session.InsertSearchText("newId");
        await FinishSearchAsync(session);
        Assert.Equal(2, session.Search!.Count);
        session.MoveMatch(true);
        Assert.Equal(new TextPosition(100, 0), session.Editor!.Caret);
        session.MoveMatch(false);
        session.CloseSearch();
        Assert.Null(session.Editor.Selection);
        Assert.Equal(default, session.Editor.Caret);
        Assert.Equal(300, session.NextSaveDelay);
        Assert.True(session.Undo());
        session.OpenSearch();
        session.InsertSearchText("newId");
        await FinishSearchAsync(session);
        Assert.Equal((0, 0), (session.Search!.Number, session.Search.Count));
        session.CloseSearch();
        Assert.True(session.Undo(redo: true));
        session.OpenSearch();
        session.InsertSearchText("newId");
        await FinishSearchAsync(session);
        Assert.Equal(2, session.Search!.Count);
        Assert.Single(data.FileReads);
        Assert.Empty(data.Writes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(SaveError.WriteFailed)]
    public async Task Search_UsesUnsavedDeletionDuringAndAfterWriteWithoutRescanning(SaveError? error)
    {
        var data = new Builder().WithFiles("a");
        using var session = PrepareEditor(data, lines: ["aa aa aa"]);
        session.Delete(true);
        data.Advance(1000);
        session.UpdateReads();
        session.OpenSearch();
        session.InsertSearchText("aa");
        await FinishSearchAsync(session);
        var result = session.Search!.Matches;
        Assert.Equal(2, result!.Count);
        session.MoveMatch(true);
        data.FinishSave(0, error);
        session.UpdateReads();
        Assert.Equal(error, session.Editor!.SaveError);
        Assert.Same(result, session.Search.Matches);
        Assert.Equal(2, session.Search.Number);
        Assert.Single(data.Writes);
        Assert.Single(data.FileReads);
        Assert.Null(session.PendingRead);
    }

    [Theory]
    [InlineData("query", true)]
    [InlineData("query", false)]
    [InlineData("tabs", false)]
    [InlineData("tabs", true)]
    [InlineData("reopen", true)]
    [InlineData("reopen", false)]
    [InlineData("undo", false)]
    [InlineData("undo", true)]
    [InlineData("escape", false)]
    [InlineData("escape", true)]
    [InlineData("quit", true)]
    [InlineData("quit", false)]
    public void Search_RejectsLateCompletionEvenWhenQueryDocumentAndRevisionRepeat(string action, bool fail)
    {
        var data = new Builder().WithFiles("a", "b");
        using var session = new ReadingSession(data.Root, data, settings: new(false)) { FindAsync = data.FindAsync };
        session.UpdateReads();
        data.FileReads[0].Source.SetResult(new FilePreview(["xx", "a a a"], Version: "original"));
        session.UpdateReads();
        session.OpenSelected();
        var original = session.Editor!;
        session.MoveCaret(new(1, 1), true, 5);
        original.FollowCaret(1, 1, 1);
        var view = original.CaptureView();
        session.OpenSearch();
        session.InsertSearchText("a");
        var first = Assert.Single(data.Searches);
        Assert.Same(first.Source.Task, session.PendingRead);
        switch (action)
        {
            case "query":
                session.InsertSearchText("b");
                session.DeleteSearchText(false);
                break;
            case "tabs":
                OpenNext(data, session);
                session.SwitchTab(-1);
                break;
            case "reopen":
                session.CloseActiveTab();
                session.OpenSelected();
                data.CompleteFileRead(1, "xx", "a a a");
                session.UpdateReads();
                Assert.NotSame(original, session.Editor);
                break;
            case "undo":
                session.Insert("x");
                Assert.Null(session.Search);
                session.Undo();
                break;
            case "escape":
                session.CloseSearch();
                Assert.Equal(view, original.CaptureView());
                break;
            case "quit":
                session.Quit();
                break;
        }

        Assert.True(first.Token.IsCancellationRequested);
        if (action != "query" && action != "quit")
        {
            Assert.Null(session.Search);
            session.OpenSearch();
            session.InsertSearchText("a");
        }
        var views = session.Tabs.Select(t => t.CaptureView()).ToArray();
        var version = session.ContentVersion;
        if (fail)
            first.Source.SetException(new InvalidOperationException());
        else
            first.Source.SetResult(SearchMatches.Find(first.Snapshot, "a", default));
        session.UpdateReads();
        Assert.Equal(version, session.ContentVersion);
        Assert.Equal(views, session.Tabs.Select(t => t.CaptureView()));
        if (action == "quit")
        {
            Assert.Null(session.Search);
            Assert.Null(session.PendingRead);
            return;
        }

        Assert.True(session.Search!.Pending);
        Assert.Null(session.Search.Matches);
        Assert.False(session.Search.Failed);
        Assert.Equal(2, data.Searches.Count);
        var last = data.Searches[^1];
        Assert.Equal("a", last.Query);
        session.MoveMatch(true);
        session.MoveMatch(true);
        session.MoveMatch(false);
        last.Source.SetResult(SearchMatches.Find(last.Snapshot, last.Query, default));
        session.UpdateReads();
        Assert.Equal(3, session.Search.Count);
        Assert.Equal(action == "reopen" ? 2 : 3, session.Search.Number);
        Assert.Null(session.PendingRead);
        Assert.Equal(2, data.Searches.Count);
    }

    [Fact]
    public void Search_CancelsRevealAndRestoresSelectionAndBothOffsetsAfterFailureAndClear()
    {
        var data = new Builder().WithFiles("a");
        using var session = new ReadingSession(data.Root, data) { FindAsync = data.FindAsync };
        session.UpdateReads();
        data.CompleteFileRead(0, "aa", "xx x");
        session.UpdateReads();
        session.OpenSelected();
        var tab = session.Editor!;
        session.MoveCaret(new(1, 3), true, 8);
        tab.FollowCaret(1, 2, 3);
        var view = tab.CaptureView();
        session.RevealActiveFile();
        session.OpenSearch();
        Assert.True(data.Checks.Single().Token.IsCancellationRequested);
        Assert.Empty(session.Search!.Query);
        session.InsertSearchText("a");
        data.Searches[0].Source.SetResult(SearchMatches.Find(tab.Snapshot!.Value, "a", default));
        session.UpdateReads();
        tab.FollowCaret(1, 2, 0);
        Assert.Null(tab.Selection);
        session.InsertSearchText("b");
        Assert.Null(session.Search.Current);
        Assert.Equal(0, session.Search.Count);
        data.Searches[1].Source.SetException(new InvalidOperationException());
        session.UpdateReads();
        Assert.True(session.Search.Failed);
        Assert.Equal(view, tab.CaptureView());
        session.DeleteSearchText(false);
        data.Searches[2].Source.SetResult(SearchMatches.Find(tab.Snapshot!.Value, "a", default));
        session.UpdateReads();
        session.DeleteSearchText(false);
        Assert.Equal(view, tab.CaptureView());
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void Search_CompletesAlongsideHighlightingAndIgnoresResultsAfterReload()
    {
        var data = new Builder().WithFiles("a.cs");
        using var session = new ReadingSession(data.Root, data, data, new(false), highlighter: data) { FindAsync = data.FindAsync };
        session.UpdateReads();
        session.OpenSelected();
        Assert.False(session.OpenSearch());
        data.FileReads[0].Source.SetResult(new FilePreview(["int a;"], Version: "original"));
        session.UpdateReads();
        session.OpenSearch();
        session.InsertSearchText("a");
        session.HighlightVisibleLines(1);
        var pending = session.PendingRead!;
        var colors = new HighlightLines(0, [[new(0, 3, HighlightKind.Keyword)]]);
        var first = data.Searches.Single();
        data.Highlights.Single().Source.SetResult(colors);
        first.Source.SetResult(SearchMatches.Find(first.Snapshot, first.Query, default));
        Assert.True(pending.IsCompleted);
        session.UpdateReads();
        Assert.Same(colors, session.HighlightVisibleLines(1));
        Assert.Equal(1, session.Search!.Count);
        Assert.Null(session.PendingRead);

        StartConflictedReload(data, session);
        Assert.Null(session.Search);
        session.OpenSearch();
        session.InsertSearchText("local");
        var late = data.Searches[^1];
        data.FileReads[^1].Source.SetResult(new FilePreview(["external"], Version: "new"));
        session.UpdateReads();
        Assert.True(late.Token.IsCancellationRequested);
        late.Source.SetResult(SearchMatches.Find(late.Snapshot, late.Query, default));
        session.UpdateReads();
        Assert.True(session.Search!.Pending);
        Assert.Null(session.Search.Current);
        var restarted = data.Searches[^1];
        Assert.Equal("local", restarted.Query);
        Assert.Equal(session.Editor!.Revision, restarted.Snapshot.Revision);
        restarted.Source.SetResult(SearchMatches.Find(restarted.Snapshot, restarted.Query, default));
        session.UpdateReads();
        Assert.False(session.Search.Pending);
        Assert.Equal(0, session.Search.Count);
        Assert.Equal(default, session.Editor!.Caret);
        Assert.Equal("external", session.Editor.Content!.Lines[0]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Search_DeferredClosePromptCancelsTheScanAndTakesFocus(bool conflict)
    {
        var data = new Builder().WithFiles("a", "b", "c");
        using var session = new ReadingSession(data.Root, data, data, new(false)) { FindAsync = data.FindAsync };
        session.UpdateReads();
        data.FileReads[0].Source.SetResult(new FilePreview(["text"], Version: "original"));
        session.UpdateReads();
        session.OpenSelected();
        if (conflict)
            session.Editor!.SaveError = SaveError.Conflict;
        else
            session.Insert("change");
        OpenNext(data, session);
        session.Insert("pending");
        session.SaveActive();
        OpenNext(data, session);

        Assert.True(session.CloseOthers());
        Assert.Null(session.ClosePrompt);
        Assert.True(session.OpenSearch());
        session.InsertSearchText("text");
        var scan = Assert.Single(data.Searches);
        data.FinishSave(0);
        session.UpdateReads();

        Assert.Equal("a", Assert.Single(session.ClosePrompt!).Name);
        Assert.Equal(conflict, session.ConfirmCloseConflict);
        Assert.True(scan.Token.IsCancellationRequested);
        Assert.Null(session.Search);
        Assert.False(session.OpenSearch());
    }

    [Fact]
    public void Search_RedoAndDisposeCancelTheirOwnPendingWork()
    {
        var data = new Builder().WithFiles("a");
        using var session = new ReadingSession(data.Root, data, settings: new(false)) { FindAsync = data.FindAsync };
        session.UpdateReads();
        data.FileReads[0].Source.SetResult(new FilePreview(["x"], Version: "original"));
        session.UpdateReads();
        session.OpenSelected();
        session.Insert("new");
        session.Undo();
        session.OpenSearch();
        session.InsertSearchText("x");
        var first = data.Searches.Single();
        session.Undo(redo: true);
        Assert.True(first.Token.IsCancellationRequested);
        Assert.Null(session.Search);
        first.Source.SetException(new InvalidOperationException());
        session.UpdateReads();
        Assert.Equal(new TextPosition(0, 3), session.Editor!.Caret);
        session.OpenSearch();
        session.InsertSearchText("new");
        session.Dispose();
        Assert.True(data.Searches[^1].Token.IsCancellationRequested);
        Assert.Null(session.PendingRead);
        Assert.Null(session.Search);
    }

    private static async Task FinishSearchAsync(ReadingSession session)
    {
        while (session.Search!.Pending)
        {
            await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
            session.UpdateReads();
        }
    }

    private static void OpenNext(Builder data, ReadingSession session)
    {
        session.FocusTree();
        session.MoveSelection(1);
        session.OpenSelected();
        data.FileReads[^1].Source.SetResult(new FilePreview([""], Version: "original"));
        session.UpdateReads();
    }

    private static ReadingSession PrepareEditor(Builder data, bool auto = true, string[]? lines = null,
        ISyntaxHighlighter? highlighter = null)
    {
        var session = new ReadingSession(data.Root, data, data, new(auto), data, highlighter);
        session.UpdateReads();
        data.FileReads[0].Source.SetResult(new FilePreview(lines ?? [""], Version: "original"));
        session.UpdateReads();
        session.OpenSelected();
        return session;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Git_BurstDuringRead_DropsStaleResultAndUsesLatestSelection(bool failure)
    {
        var data = new Builder();
        var git = new ControlledGit();
        using var session = new ReadingSession(data.Root, data, clock: data, git: git);
        session.UpdateReads();
        git.Finish(data.Root, new("a", '.', 'M'), new("b", '.', 'M'));
        session.UpdateReads();
        session.FocusChanges();
        for (var i = 0; i < 100; i++)
            git.Signal();
        Assert.True(session.GitSignal!.IsCompleted);
        session.UpdateReads();
        session.MoveChange(1);
        Assert.Equal(2, git.Count);
        if (failure)
            git.Fail();
        else
            git.Finish(data.Root, new GitChange("wrong", 'A', '.'));
        session.UpdateReads();
        Assert.Equal(GitState.Ready, session.Changes.State);
        Assert.Equal("branch-1", session.Changes.Snapshot!.Branch);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        Assert.Equal(3, git.Count);
        git.Finish(data.Root, new("0", '.', 'M'), new("a", '.', 'M'), new("b", '.', 'M'));
        session.UpdateReads();
        Assert.Equal("b", session.Changes.Selected!.Change.Path);
        Assert.Equal(3, session.Changes.SelectedIndex);
        Assert.Equal("branch-3", session.Changes.Snapshot!.Branch);
        Assert.Null(session.PendingRead);
        session.FocusChanges();
        session.Dispose();
        Assert.True(git.LastToken.IsCancellationRequested);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Git_ContinuousWrites_ShowProgressButDiscardOldContext(bool failure)
    {
        var data = new Builder();
        var git = new ControlledGit();
        using var session = new ReadingSession(data.Root, data, clock: data, git: git);
        session.UpdateReads();
        for (var i = 1; i <= 3; i++)
        {
            Assert.Equal(i, git.Count);
            data.Advance(250);
            git.Signal();
            git.Finish(data.Root, new GitChange($"file-{i}", '.', 'M'));
            session.UpdateReads();
            if (i == 1)
                Assert.Equal(GitState.Loading, session.Changes.State);
            else
            {
                Assert.Equal(GitState.Ready, session.Changes.State);
                Assert.True(session.Changes.IsRefreshing);
                Assert.Equal($"file-{i}", session.Changes.Selected!.Change.Path);
            }
            await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
            session.UpdateReads();
        }

        git.Signal(GitSignalKind.Context);
        git.Signal();
        data.Advance(1000);
        if (failure)
            git.Fail();
        else
            git.Finish(data.Root, new GitChange("wrong", '.', 'M'));
        session.UpdateReads();
        Assert.Equal(GitState.Ready, session.Changes.State);
        Assert.Equal("file-3", session.Changes.Selected!.Change.Path);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        Assert.Equal(5, git.Count);
        git.Finish(data.Root, new GitChange("latest", '.', 'M'));
        session.UpdateReads();
        Assert.False(session.Changes.IsRefreshing);
        Assert.Equal("latest", session.Changes.Selected!.Change.Path);
        Assert.Null(session.PendingRead);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.NotFound)]
    public void OpenChange_ReturningToSamePathOrEscaping_DiscardsOldCheck(ReadError? result)
    {
        var data = new Builder().WithFiles("readme");
        var git = new ControlledGit();
        using var session = new ReadingSession(data.Root, data, git: git);
        session.UpdateReads();
        data.CompleteFileRead(0, "original");
        git.Finish(data.Root, new("a", '.', 'M'), new("b", '.', 'M'));
        session.UpdateReads();
        session.PreviewSelected();
        var preview = session.Preview;
        session.RevealActiveFile();
        session.FocusChanges();
        Assert.True(data.Checks[0].Token.IsCancellationRequested);
        data.Checks[0].Source.SetResult(null);
        session.OpenChange();
        session.MoveChange(1);
        session.MoveChange(-1);
        data.Checks[1].Source.SetResult(result);
        session.UpdateReads();
        Assert.Null(session.OpenError);
        Assert.Equal(SessionFocus.Changes, session.Focus);
        session.OpenChange();
        session.OpenChange();
        Assert.True(data.Checks[2].Token.IsCancellationRequested);
        session.EscapeChanges();
        data.Checks[2].Source.SetResult(result);
        data.Checks[3].Source.SetResult(result);
        session.UpdateReads();
        Assert.Same(preview, session.Preview);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Null(session.OpenError);
        Assert.Single(session.Tabs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FocusChanges_KeepsEditorStateAndRefreshesAfterSuccessfulSave(bool auto)
    {
        var data = new Builder().WithFilePath("file", Path.Combine("repo", "file"));
        var git = new ControlledGit();
        using var session = new ReadingSession(data.Root, data, data, new(auto), git: git);
        session.UpdateReads();
        data.FileReads[0].Source.SetResult(new FilePreview(["base"], Version: "original"));
        git.Finish(data.Root, new GitChange("file", '.', 'M'));
        session.UpdateReads();
        session.OpenSelected();
        session.TogglePin();
        session.Insert("edit");
        session.MoveCaret(default, true);
        var tab = session.Editor!;
        session.FocusChanges();
        git.Finish(data.Root, new GitChange("file", '.', 'M'));
        session.UpdateReads();
        Assert.Equal(auto ? 1 : 0, data.Writes.Count);
        if (auto)
        {
            data.FinishSave(0);
            session.UpdateReads();
            await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
            session.UpdateReads();
            Assert.Equal(3, git.Count);
            git.Finish(data.Root, new GitChange("file", '.', 'M'));
            session.UpdateReads();
        }
        Assert.Equal(!auto, session.IsModified(tab.Path));
        session.OpenChange();
        data.Checks.Single().Source.SetResult(null);
        session.UpdateReads();
        Assert.Same(tab, session.Editor);
        Assert.True(session.ShowingChanges);
        Assert.Equal("edit", tab.SelectedText);
        Assert.True(tab.IsPinned);
        Assert.True(session.Undo());
        Assert.Equal("base", tab.Content!.Lines[0]);
    }

    [Fact]
    public void Git_FailureInDifferentRepository_ClearsSelectionAndCancelsPendingOpen()
    {
        var data = new Builder().WithFiles("a.txt");
        var git = new ControlledGit();
        using var session = new ReadingSession(data.Root, data, git: git);
        session.UpdateReads();
        git.Finish("parent", new GitChange("other.txt", '.', 'M'));
        session.UpdateReads();
        session.FocusChanges();
        session.OpenChange();
        Assert.Single(data.Checks);

        git.Fail("child");
        session.UpdateReads();

        Assert.True(data.Checks[0].Token.IsCancellationRequested);
        Assert.Equal(GitState.Failed, session.Changes.State);
        Assert.False(session.Changes.IsStale);
        Assert.Null(session.Changes.Snapshot);
        Assert.Null(session.Changes.Selected);
        Assert.False(session.OpenChange());
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();
        Assert.Equal(SessionFocus.Changes, session.Focus);
        Assert.Single(session.Tabs);
    }

    [Fact]
    public void Git_PathCasingChanges_PreserveDistinctRootEntriesWhenTargetsCollide()
    {
        var data = new Builder();
        foreach (var name in new[] { "a.txt", "A.txt", "b.txt", "B.TXT" })
            data.WithFilePath(name, Path.Combine(data.Root, name));
        data.ResolvePath = path => Path.GetFileName(path) switch
        {
            "a.txt" => Path.Combine(data.Root, "A.txt"),
            "b.txt" or "B.TXT" => Path.Combine(data.Root, "B.txt"),
            _ => path
        };
        var git = new ControlledGit();
        using var session = new ReadingSession(data.Root, data, git: git);
        session.UpdateReads();
        git.Finish(data.Root, new GitChange("A.txt", '.', '?'), new GitChange("B.txt", '.', '?'));
        session.UpdateReads();

        Assert.Equal(["a.txt", "A.txt", "B.txt", "B.TXT"], session.TreeRows.Select(node => node.Entry.Name));
    }

    [Fact]
    public async Task Git_BoundarySignal_BlocksOldOpenCancelsPendingAndResetsSnapshotOnFailure()
    {
        var data = new Builder().WithFiles("a.txt");
        var git = new ControlledGit();
        using var session = new ReadingSession(data.Root, data, git: git);
        session.UpdateReads();
        git.Finish("parent", new GitChange("other.txt", '.', 'M'));
        session.UpdateReads();
        session.FocusChanges();
        git.Finish("parent", new GitChange("other.txt", '.', 'M'));
        session.UpdateReads();
        session.OpenChange();
        Assert.Single(data.Checks);

        git.Signal(GitSignalKind.Boundary);
        session.UpdateReads();
        Assert.True(data.Checks[0].Token.IsCancellationRequested);
        Assert.False(session.OpenChange());
        data.Checks[0].Source.SetResult(null);
        session.UpdateReads();
        Assert.Equal(SessionFocus.Changes, session.Focus);
        Assert.Single(session.Tabs);

        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        git.Fail();
        session.UpdateReads();
        Assert.Equal(GitState.Failed, session.Changes.State);
        Assert.False(session.Changes.IsStale);
        Assert.Null(session.Changes.Snapshot);
        Assert.Null(session.Changes.Selected);
        Assert.False(session.OpenChange());

        session.FocusChanges();
        git.Finish("child", new GitChange("a.txt", 'A', '.'));
        session.UpdateReads();
        Assert.Equal(GitState.Ready, session.Changes.State);
        Assert.Equal("a.txt", session.Changes.Selected!.Change.Path);
        Assert.True(session.OpenChange());
    }

    private static ReadingSession Prepare(Builder data)
    {
        var session = new ReadingSession(data.Root, data);
        session.UpdateReads();
        return session;
    }

    private sealed class Builder : TimeProvider, IProjectReader, IFileWriter, ISyntaxHighlighter
    {
        private readonly CSharpHighlighter _highlighter = new();

        public List<(DocumentSnapshot Snapshot, string Query, CancellationToken Token, TaskCompletionSource<SearchMatches> Source)>
            Searches { get; } = [];

        public Task<SearchMatches> FindAsync(DocumentSnapshot snapshot, string query, CancellationToken token)
        {
            var source = new TaskCompletionSource<SearchMatches>();
            Searches.Add((snapshot, query, token, source));
            return source.Task;
        }

        public HighlightLines? TryEdit(HighlightLines colors, DocumentChange change, string updatedLine) =>
            _highlighter.TryEdit(colors, change, updatedLine);

        public List<(HighlightRequest Request, CancellationToken Token, TaskCompletionSource<HighlightLines> Source)>
            Highlights { get; } = [];

        public Task<HighlightLines> HighlightAsync(HighlightRequest request, CancellationToken token)
        {
            var source = new TaskCompletionSource<HighlightLines>();
            Highlights.Add((request, token, source));
            return source.Task;
        }

        private long _time;
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => _time;
        public void Advance(long milliseconds) => _time += milliseconds;

        public List<(string Path, FilePreview Content, string Version, TaskCompletionSource<SaveResult> Source)> Writes { get; } = [];

        public Task<SaveResult> SaveAsync(string path, FilePreview snapshot, string expectedVersion)
        {
            var source = new TaskCompletionSource<SaveResult>();
            Writes.Add((path, snapshot, expectedVersion, source));
            return source.Task;
        }

        public void FinishSave(int index, SaveError? error = null) =>
            Writes[index].Source.SetResult(error is null ? new($"saved{index}") : new(Error: error));

        private readonly List<ProjectEntry> _rootEntries = [];
        private readonly Dictionary<string, DirectoryResponse> _directories = new(StringComparer.Ordinal);
        private string? _requested;

        public string Root { get; } = "repo";
        public Func<string, string>? ResolvePath { get; set; }
        public Func<string, string>? CreatePathResolver(CancellationToken token) => ResolvePath;
        public List<(string Path, CancellationToken Token, TaskCompletionSource<ReadError?> Source)> Checks { get; } = [];
        public List<(string Path, CancellationToken Token, TaskCompletionSource<FilePreview> Source)> FileReads { get; } = [];
        public List<(string Path, CancellationToken Token, TaskCompletionSource<DirectoryListing> Source)> DirectoryReads { get; } = [];

        public string PathOf(string relative) => $"{Root}/{relative}";

        public Builder WithDirectory(string name)
        {
            _rootEntries.Add(new ProjectEntry(name, PathOf(name), true));
            return this;
        }

        public Builder WithFiles(params string[] names)
        {
            _rootEntries.AddRange(names.Select(name => new ProjectEntry(name, PathOf(name), false)));
            return this;
        }

        public Builder WithFilePath(string name, string path)
        {
            _rootEntries.Add(new ProjectEntry(name, path, false));
            return this;
        }

        public Builder WithRequestedFile(string? name)
        {
            _requested = name;
            return this;
        }

        public Builder WithChildren(string relativeDir, Action<ChildBuilder> configure)
        {
            var childBuilder = new ChildBuilder(PathOf(relativeDir));
            configure(childBuilder);
            _directories[PathOf(relativeDir)] = DirectoryResponse.Ready(childBuilder.Entries);
            return this;
        }

        public Builder WithDirectoryError(string relativeDir, ReadError error)
        {
            _directories[PathOf(relativeDir)] = DirectoryResponse.Failed(error);
            return this;
        }

        public Builder WithDirectoryReplacedByFile(string relativeDir)
        {
            _directories[PathOf(relativeDir)] = DirectoryResponse.ReplacedByFile(Path.GetFileName(relativeDir));
            return this;
        }

        public Builder WithPendingDirectory(string relativeDir)
        {
            _directories[PathOf(relativeDir)] = DirectoryResponse.Pending();
            return this;
        }

        public void CompletePendingDirectory(string relativeDir, Action<ChildBuilder> configure)
        {
            var fullPath = PathOf(relativeDir);
            var childBuilder = new ChildBuilder(fullPath);
            configure(childBuilder);
            var pending = DirectoryReads.Last(read => read.Path == fullPath);
            pending.Source.SetResult(new DirectoryListing(fullPath, childBuilder.Entries));
        }

        public void CompleteFileRead(int index, params string[] lines) =>
            FileReads[index].Source.SetResult(new FilePreview(lines));

        public Task<DirectoryListing> ReadDirectoryAsync(string startPath, CancellationToken token)
        {
            var source = new TaskCompletionSource<DirectoryListing>();
            DirectoryReads.Add((startPath, token, source));

            if (startPath == Root)
            {
                source.SetResult(new DirectoryListing(Root, _rootEntries, _requested));
                return source.Task;
            }

            if (_directories.TryGetValue(startPath, out var response))
            {
                if (response.Error is { } error)
                    source.SetResult(new DirectoryListing(startPath, [], Error: error));
                else if (response.ReplacedByFileName is { } fileName)
                    source.SetResult(new DirectoryListing(Root, _rootEntries, RequestedFile: fileName));
                else if (response.Entries is { } entries)
                    source.SetResult(new DirectoryListing(startPath, entries));
                return source.Task;
            }

            source.SetResult(new DirectoryListing(startPath, []));
            return source.Task;
        }

        public Task<ReadError?> CheckFileAsync(string path, CancellationToken token)
        {
            var source = new TaskCompletionSource<ReadError?>();
            Checks.Add((path, token, source));
            return source.Task;
        }

        public Task<FilePreview> ReadFileAsync(string path, CancellationToken token)
        {
            var source = new TaskCompletionSource<FilePreview>();
            FileReads.Add((path, token, source));
            return source.Task;
        }

        public sealed class ChildBuilder(string parentPath)
        {
            public List<ProjectEntry> Entries { get; } = [];

            public ChildBuilder WithDirectory(string name)
            {
                Entries.Add(new ProjectEntry(name, $"{parentPath}/{name}", true));
                return this;
            }

            public ChildBuilder WithFiles(params string[] names)
            {
                Entries.AddRange(names.Select(name => new ProjectEntry(name, $"{parentPath}/{name}", false)));
                return this;
            }
        }

        private sealed record DirectoryResponse(
            IReadOnlyList<ProjectEntry>? Entries,
            ReadError? Error,
            string? ReplacedByFileName)
        {
            public static DirectoryResponse Ready(IReadOnlyList<ProjectEntry> entries) => new(entries, null, null);
            public static DirectoryResponse Failed(ReadError error) => new(null, error, null);
            public static DirectoryResponse ReplacedByFile(string name) => new(null, null, name);
            public static DirectoryResponse Pending() => new(null, null, null);
        }
    }
}
