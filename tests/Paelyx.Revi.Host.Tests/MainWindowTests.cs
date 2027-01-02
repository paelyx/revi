using System.Collections;
using System.Text;
using System.Text.RegularExpressions;
using Paelyx.Revi.Application;
using Paelyx.Revi.Highlighting;
using Paelyx.Revi.Terminal;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void Render_MovingInTreeDoesNotRedrawRightPaneAndSpaceRendersPreviewBannerAndErasesOldRows()
    {
        var data = new Builder().WithFile("A.txt", "first", "middle", "obsolete").WithFile("B.txt", "second").WithFile("C.txt");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 10);
        Assert.Empty(window.Render(80, 10));

        // Moving in tree updates only tree + status, leaving right pane untouched
        Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        session.UpdateReads();
        var moveOnly = window.Render(80, 10);

        Assert.Contains(TerminalTheme.Cursor.Start + "  B.txt       " + TerminalTheme.Cursor.End, moveOnly);
        Assert.DoesNotContain("second", moveOnly);
        Assert.DoesNotContain("\e[2;20H", moveOnly);
        Assert.DoesNotContain("C.txt", moveOnly);
        Assert.DoesNotContain("\e[2J", moveOnly);
        Assert.Empty(window.Render(80, 10));

        // Pressing Space renders Preview · B.txt below tabs and erases obsolete row from A.txt
        Assert.True(window.Handle(Key(ConsoleKey.Spacebar)));
        session.UpdateReads();
        var previewFrame = window.Render(80, 10);

        Assert.Contains("Preview · B.txt", previewFrame);
        Assert.Contains("second", previewFrame);
        Assert.Contains("\e[4;20H\e[59X", previewFrame);
        Assert.Empty(window.Render(80, 10));
    }

    [Fact]
    public void Render_TabsStayVisibleWithModifiedMarkerAndPreviewBannerPersistsAcrossTreeMoves()
    {
        var data = new Builder().WithFile("A.cs", "a1").WithFile("B.cs", "b1").WithFile("C.cs", "c1");
        using var session = Prepare(data);
        session.OpenSelected();
        Assert.True(session.Insert("a edited"));
        session.FocusTree();
        var window = new MainWindow(session);
        var modifiedFrame = window.Render(80, 10);
        Assert.Contains(TerminalTheme.InactiveCursor.Start + "A.cs*" + TerminalTheme.InactiveCursor.End, modifiedFrame);

        window.Handle(Key(ConsoleKey.DownArrow)); // B.cs
        window.Handle(Key(ConsoleKey.Spacebar));
        session.UpdateReads();
        var previewB = window.Render(80, 10);
        Assert.Contains("Preview · B.cs", previewB);
        Assert.Contains("b1", previewB);
        Assert.Single(session.Tabs);
        Assert.DoesNotContain("\e[1;19H", previewB); // tab bar unchanged, no temporary tab created

        // Move to C.cs -> right pane not redrawn; Preview · B.cs remains on screen
        window.Handle(Key(ConsoleKey.DownArrow)); // C.cs
        session.UpdateReads();
        var moveToC = window.Render(80, 10);
        Assert.Contains(TerminalTheme.Cursor.Start + "  C.cs", moveToC);
        Assert.DoesNotContain("Preview · C.cs", moveToC);
        Assert.DoesNotContain("c1", moveToC);

        // Esc returns focus to Document showing modified A.cs
        Assert.True(window.Handle(Key(ConsoleKey.Escape)));
        var backToA = window.Render(80, 10);
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.Contains("a edited", backToA);
        Assert.Contains(TerminalTheme.Cursor.Start + "A.cs*" + TerminalTheme.Cursor.End, backToA);
        Assert.Contains(TerminalTheme.InactiveCursor.Start + "  C.cs", backToA);
    }

    [Fact]
    public void Render_RoundedEdgesFitNarrowTreeAndBothTabsWithWideNames()
    {
        var data = new Builder().WithFile("A.cs").WithFile("界界界.txt");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Enter));
        session.UpdateReads();

        var frame = window.Render(33, 8);

        var visible = Regex.Replace(frame, @"\e\[[\d;]+m", "");
        visible = Regex.Replace(visible, @" \e\[D\e\]1337;File=inline=1;width=1;height=1;[^\a]+\a|[\uE0B6\uE0B4]", "|");
        Assert.Contains("\e[3;2H|  界界… |", visible);
        Assert.Contains("─|A.cs||界界界.txt|─┐", visible);
        Assert.Contains(TerminalTheme.InactiveTab.Start + "A.cs" + TerminalTheme.InactiveTab.End, frame);
    }

    [Fact]
    public void Render_ResizeFromNarrowWindow_RestoresBothPanesAndClampsScroll()
    {
        var data = new Builder().WithFile("A.txt", "one", "two", "three", "four");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(50, 5);
        window.Handle(Key(ConsoleKey.Enter)); // focus document
        window.Handle(Key(ConsoleKey.PageDown));
        Assert.Contains("three", window.Render(50, 5));
        Assert.Contains("Ctrl+Q Quit", window.Render(20, 5));

        var restored = window.Render(80, 10);

        Assert.Equal(0, session.FirstLine);
        Assert.Contains("A.txt", restored);
        Assert.Contains("one", restored);
        Assert.Contains("four", restored);
    }

    [Fact]
    public void Handle_SlowSpacePreview_KeepsPreviousContentFor40MsThenShowsLoadingAndUpdatesOnCompletion()
    {
        var data = new Builder()
            .WithFile("A.txt", new string('a', 100))
            .WithPendingFile("B.txt")
            .WithFile("C.txt", "ready");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 10);

        window.Handle(Key(ConsoleKey.DownArrow)); // B.txt
        window.Handle(Key(ConsoleKey.Spacebar));
        session.UpdateReads();

        var immediate = window.Render(80, 10, now: 100);
        Assert.Contains(TerminalTheme.Cursor.Start + "  B.txt", immediate);
        Assert.DoesNotContain("Loading…", immediate);
        Assert.DoesNotContain("Preview · B.txt", immediate);
        Assert.Equal(40, window.NextRefresh(100));
        Assert.Empty(window.Render(80, 10, now: 139, changed: false));

        var loading = window.Render(80, 10, now: 140, changed: false);
        Assert.Contains("Preview · B.txt", loading);
        Assert.Contains("Loading…", loading);
        Assert.Equal(Timeout.Infinite, window.NextRefresh(140));

        window.Handle(Key(ConsoleKey.DownArrow)); // C.txt
        window.Handle(Key(ConsoleKey.Spacebar));
        session.UpdateReads();
        var latest = window.Render(80, 10);

        Assert.Contains("Preview · C.txt", latest);
        Assert.Contains("ready", latest);
        data.Pending.SetResult(new([], ReadError.AccessDenied));
        session.UpdateReads();
        Assert.Empty(window.Render(80, 10));
    }

    [Fact]
    public void Render_FastPreviewRead_UpdatesBannerAndTextTogetherWithoutLoadingFrame()
    {
        var data = new Builder().WithFile("A.txt", "before").WithPendingFile("B.txt");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 10);

        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Spacebar));
        session.UpdateReads();
        var waiting = window.Render(80, 10, now: 20);
        Assert.DoesNotContain("Preview · B.txt", waiting);
        Assert.DoesNotContain("Loading…", waiting);

        data.Pending.SetResult(new(["after"]));
        session.UpdateReads();
        var ready = window.Render(80, 10, now: 21);

        Assert.Contains("Preview · B.txt", ready);
        Assert.Contains("after", ready);
        Assert.Equal(Timeout.Infinite, window.NextRefresh(21));
        Assert.Empty(window.Render(80, 10, now: 60, changed: false));
    }

    [Fact]
    public void Handle_CtrlArrowsJumpOutsideViewport_ScrollsTreeJustEnoughToRevealTarget()
    {
        var data = new Builder()
            .WithDirectory("d1")
            .WithDirectory("d2")
            .WithDirectory("d3")
            .WithChildren("d1", ["f1.cs", "f2.cs", "f3.cs", "f4.cs"])
            .WithChildren("d3", ["g1.cs"]);

        using var session = Prepare(data);
        var window = new MainWindow(session);
        // Height 6 => Rows = 3
        window.Render(80, 6);

        // Expand d1 (row 0) via Enter just like Right arrow
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        session.UpdateReads();
        window.Render(80, 6);

        // Move down to d3 (row 6) and expand it
        while (session.Selected?.Name != "d3")
            Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        session.UpdateReads();
        window.Render(80, 6);

        // Ctrl+Up jumps to d1 (row 0, outside viewport) -> scrolls d1 into row 0
        Assert.True(window.Handle(Key(ConsoleKey.UpArrow, ConsoleModifiers.Control)));
        var jumpUp = window.Render(80, 6);
        Assert.Equal("d1", session.Selected?.Name);
        Assert.Contains(TerminalTheme.Cursor.Start + "▾ d1", jumpUp);

        // Ctrl+Down jumps to d3 (row 6, outside viewport) -> scrolls d3 to bottom row
        Assert.True(window.Handle(Key(ConsoleKey.DownArrow, ConsoleModifiers.Control)));
        var jumpDown = window.Render(80, 6);
        Assert.Equal("d3", session.Selected?.Name);
        Assert.Contains(TerminalTheme.Cursor.Start + "▾ d3", jumpDown);
    }

    [Fact]
    public void Render_TreeStatesShowLoadingEmptyAndErrorAtCorrespondingNodes()
    {
        var data = new Builder()
            .WithDirectory("emptyDir")
            .WithDirectory("errDir")
            .WithChildren("emptyDir", [])
            .WithDirectoryError("errDir", ReadError.AccessDenied);

        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(140, 10);

        // Expand emptyDir
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        session.UpdateReads();
        var emptyFrame = window.Render(140, 10);
        Assert.Contains("▾ emptyDir (empty)", emptyFrame);

        // Move to errDir and expand -> fails with access denied
        Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        session.UpdateReads();
        var errorFrame = window.Render(140, 10);
        Assert.Contains("▸ errDir (access denied)", errorFrame);
    }

    [Fact]
    public void Handle_DocumentMovesCaretAndAlt1ReturnsToTree()
    {
        var data = new Builder().WithFile("A.txt", new string('a', 100), "two", "three", "four");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(50, 6);

        // Enter focuses Document
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        Assert.Equal(SessionFocus.Document, session.Focus);
        window.Render(50, 6);

        // Horizontal movement within the viewport keeps the same origin.
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.Equal(1, session.ActiveTab!.Caret.Column);
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow)));
        Assert.Equal(0, session.FirstColumn);

        // Down moves by one line.
        Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        Assert.Equal(1, session.ActiveTab!.Caret.Line);

        // Alt+1 returns focus to Tree keeping document scroll
        Assert.True(window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt)));
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Equal(1, session.ActiveTab!.Caret.Line);
    }

    [Fact]
    public void Handle_MovingUpAfterScrolling_KeepsTheVisibleRowsUntilTheTopEdge()
    {
        var data = new Builder().WithFile("A").WithFile("B").WithFile("C").WithFile("D");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 6);
        for (var i = 0; i < 3; i++)
            window.Handle(Key(ConsoleKey.DownArrow));
        session.UpdateReads();
        window.Render(80, 6);

        window.Handle(Key(ConsoleKey.UpArrow));
        session.UpdateReads();
        var changes = window.Render(80, 6);

        Assert.Contains(TerminalTheme.Cursor.Start + "  C", changes);
        Assert.DoesNotContain("\e[2;2H", changes);
        Assert.False(window.Handle(Key(ConsoleKey.F12)));
        Assert.Contains("\e[2J", window.Render(90, 8, changed: false));
    }

    [Fact]
    public void Handle_PageUpAndPageDownInTree_PageTreeWithoutScrollingDocument()
    {
        var data = new Builder()
            .WithFile("1.txt", "l1", "l2", "l3", "l4", "l5", "l6")
            .WithFile("2.txt", "b")
            .WithFile("3.txt", "c")
            .WithFile("4.txt", "d")
            .WithFile("5.txt", "e");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        // Height 6 => Rows = 3
        window.Render(60, 6);

        // Focus document and scroll down, then Alt+1 back to tree
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        Assert.True(window.Handle(Key(ConsoleKey.PageDown)));
        Assert.Equal(3, session.ActiveTab!.FirstLine);

        Assert.True(window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt)));
        Assert.Equal(SessionFocus.Tree, session.Focus);

        // PageDown / PageUp in Tree moves tree selection by Rows (3), leaving document scroll untouched
        Assert.True(window.Handle(Key(ConsoleKey.PageDown)));
        Assert.Equal("4.txt", session.Selected?.Name);
        Assert.Equal(3, session.ActiveTab.FirstLine);

        Assert.True(window.Handle(Key(ConsoleKey.PageUp)));
        Assert.Equal("1.txt", session.Selected?.Name);
        Assert.Equal(3, session.ActiveTab.FirstLine);
    }

    [Fact]
    public void Render_PreviewBannerAndWideCharactersFitWithoutOverflow()
    {
        var data = new Builder()
            .WithFile("A.txt", "a1")
            .WithFile("界_тест_👩‍💻.txt", "l1", "l2", "l3", "l4", "l5");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        // Height 6 => Rows = 3, with preview banner ContentRows = 2
        window.Render(60, 6);

        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Spacebar));
        session.UpdateReads();
        var previewFrame = window.Render(60, 6);
        Assert.Contains("Preview · 界_тест_👩‍💻.txt", previewFrame);
        Assert.Contains("l1", previewFrame);
        Assert.Contains("l2", previewFrame);
        Assert.DoesNotContain("l3", previewFrame);

        Assert.True(session.Preview!.Scroll(2, 2));
        Assert.Equal(2, session.FirstLine);
        var paged = window.Render(60, 6);
        Assert.Contains("l3", paged);
        Assert.Contains("l4", paged);

        // Enter opens wide-character tab cleanly
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        var tabFrame = window.Render(60, 6);
        Assert.Contains("界_тест_👩‍💻.txt", tabFrame);
        Assert.Contains("┐", tabFrame);
    }

    [Fact]
    public void Handle_TabSwitchAndCloseShortcutsWorkInBothPanesEnRuAndNarrowWindow()
    {
        var data = new Builder()
            .WithFile("alpha.cs", "alpha body")
            .WithFile("beta.cs", "beta body")
            .WithFile("gamma.cs", "gamma body")
            .WithFile("delta.cs", "delta body");
        using var session = Prepare(data);
        var window = new MainWindow(session);

        // Open all 4 tabs in order
        for (var i = 0; i < 3; i++)
        {
            window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
            window.Handle(Key(ConsoleKey.DownArrow));
            window.Handle(Key(ConsoleKey.Enter));
            session.UpdateReads();
        }

        // Render in a narrow window where not all 4 tabs fit simultaneously
        var initialNarrow = window.Render(38, 8);
        Assert.Contains("delta.cs", initialNarrow);
        Assert.Contains("…", initialNarrow);

        Assert.True(window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Control)));
        Assert.Equal("delta.cs", session.Editor!.Name);
        Assert.Equal(new TextPosition(0, 5), session.Editor.Caret);

        // Non-matching modifier combinations are ignored
        Assert.False(window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Alt)));
        Assert.False(window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt | ConsoleModifiers.Shift)));
        Assert.False(window.Handle(Key(ConsoleKey.X, ConsoleModifiers.Control | ConsoleModifiers.Alt)));

        // Ctrl+Alt+Right wraps delta -> alpha and reveals alpha.cs in narrow tab bar
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt)));
        var switchedToAlpha = window.Render(38, 8);
        Assert.Equal("alpha.cs", session.ActiveTab?.Name);
        Assert.Contains("alpha.cs", switchedToAlpha);
        Assert.Contains("alpha body", switchedToAlpha);

        // Ctrl+Alt+Left from Tree wraps alpha -> delta and focuses Document
        Assert.True(window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt)));
        Assert.Equal("delta.cs", session.ActiveTab?.Name);
        Assert.Equal(SessionFocus.Document, session.Focus);

        // Alt+W with Russian KeyChar ('ц') still closes active tab via ConsoleKey.W + Alt
        var altWRu = new ConsoleKeyInfo('ц', ConsoleKey.W, shift: false, alt: true, control: false);
        Assert.True(window.Handle(altWRu));
        var afterClose = window.Render(38, 8);
        Assert.Equal(["alpha.cs", "beta.cs", "gamma.cs"], session.Tabs.Select(tab => tab.Name));
        Assert.Equal("gamma.cs", session.ActiveTab?.Name);
        Assert.Contains("gamma body", afterClose);

        // Close remaining 3 tabs -> clears content area and restores Tree focus
        Assert.True(window.Handle(Key(ConsoleKey.W, ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.W, ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.W, ConsoleModifiers.Alt)));
        var emptyFrame = window.Render(38, 8);
        Assert.Empty(session.Tabs);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Contains(TerminalTheme.Cursor.Start, emptyFrame);
        Assert.Contains("\e[2;14H\e[23X", emptyFrame);
    }

    [Fact]
    public void Handle_QueuedRightArrowsWithoutRender_MatchIndividualRendersAndDoNotOvershoot()
    {
        var line = new string('x', 14);
        using var batchedSession = Prepare(new Builder().WithFile("A.txt", line));
        using var steppedSession = Prepare(new Builder().WithFile("A.txt", line));
        var batchedWindow = new MainWindow(batchedSession);
        var steppedWindow = new MainWindow(steppedSession);

        batchedWindow.Render(32, 4);
        steppedWindow.Render(32, 4);
        Assert.True(batchedWindow.Handle(Key(ConsoleKey.Enter)));
        Assert.True(steppedWindow.Handle(Key(ConsoleKey.Enter)));
        batchedWindow.Render(32, 4);
        steppedWindow.Render(32, 4);

        var batchedMoves = 0;
        var steppedMoves = 0;
        for (var i = 0; i < 8; i++)
        {
            if (batchedWindow.Handle(Key(ConsoleKey.RightArrow)))
                batchedMoves++;

            if (steppedWindow.Handle(Key(ConsoleKey.RightArrow)))
                steppedMoves++;
            steppedWindow.Render(32, 4);
        }

        Assert.Equal(8, batchedMoves);
        Assert.Equal(steppedMoves, batchedMoves);
        Assert.Equal(8, batchedSession.ActiveTab!.Caret.Column);
        Assert.Equal(steppedSession.FirstColumn, batchedSession.FirstColumn);
        Assert.True(batchedWindow.Handle(Key(ConsoleKey.LeftArrow)));
        Assert.Equal(0, batchedSession.FirstColumn);
    }

    [Fact]
    public void Handle_RightArrowAfterVerticalScrollWithoutRender_UsesTargetLines()
    {
        var data = new Builder().WithFile("A.txt", new string('x', 100), "short");
        using var session = Prepare(data);
        var window = new MainWindow(session);

        window.Render(40, 4); // height 4 => 1 content row
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        window.Render(40, 4);

        Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.Equal(new TextPosition(1, 1), session.ActiveTab!.Caret);
        Assert.Equal(0, session.FirstColumn);
    }

    [Theory]
    [InlineData("界", false)]
    [InlineData("界", true)]
    [InlineData("👩‍💻", false)]
    [InlineData("👩‍💻", true)]
    public void Handle_DeleteAtRightEdge_ShowsTheWholeTargetBeforeRemoval(string grapheme, bool fromRight)
    {
        const string prefix = "123456789012";
        using var session = Prepare(new Builder().WithFile("A", prefix + grapheme + "Z"));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        if (fromRight)
        {
            window.Handle(Key(ConsoleKey.End));
            window.HandleRepeated(Key(ConsoleKey.LeftArrow), 2);
        }
        else
            window.HandleRepeated(Key(ConsoleKey.RightArrow), prefix.Length);

        var frame = window.Render(32, 6);
        Assert.Contains(prefix[1..] + grapheme, frame);
        Assert.Contains("\e[2;29H\e[?25h", frame);
        Assert.True(window.Handle(Key(ConsoleKey.Delete)));
        Assert.Equal([prefix + "Z"], session.DisplayedContent!.Lines);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Handle_RepeatedLeftCrossesGraphemeCheckpointsAndUsesTheEditedLine(bool extend)
    {
        var prefix = new string('Я', 5120);
        const string tail = "👩‍💻e\u0301";
        using var session = Prepare(new Builder().WithFile("A", prefix + tail));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        window.Handle(Key(ConsoleKey.End));
        var key = Key(ConsoleKey.LeftArrow, extend ? ConsoleModifiers.Shift : 0);
        Assert.True(window.HandleRepeated(key, 3));
        Assert.Equal(prefix.Length - 1, session.Editor!.Caret.Column);
        Assert.Equal(extend ? "Я" + tail : "", session.Editor.SelectedText);
        Assert.True(session.Insert("👩‍💻"));
        Assert.True(window.HandleRepeated(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Shift), 2));
        Assert.Equal("Я👩‍💻", session.Editor.SelectedText);
        Assert.True(session.Undo());
        window.Handle(Key(ConsoleKey.End));
        window.HandleRepeated(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Shift), 2);
        Assert.Equal(tail, session.Editor.SelectedText);
    }

    [Fact]
    public void Handle_RejectedCharacterRemainsVisibleThroughTheFirstFrameOfBatchedInput()
    {
        var line = new string('x', FilePreview.MaxBytes - 1);
        using var session = Prepare(new Builder().WithFile("A", line));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        window.Render(32, 6);

        window.Handle(new('Я', ConsoleKey.Z, true, false, false));
        window.Handle(new('a', ConsoleKey.A, false, false, false));
        var frame = window.Render(32, 6);
        Assert.Contains("Edit exceeds 2 MiB limit.", frame);
        Assert.StartsWith("axx", session.DisplayedContent!.Lines[0]);
        Assert.True(window.Handle(Key(ConsoleKey.Home)));
        Assert.Contains("Ctrl+Q Quit", window.Render(32, 6));
    }

    [Fact]
    public void Handle_DialogDoesNotConsumeAnUnseenEditWarning()
    {
        using var session = Prepare(new Builder().WithFile("A", "x"));
        var window = new MainWindow(session, new Clipboard { Text = new string('x', FilePreview.MaxBytes) });
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local");
        window.Handle(Key(ConsoleKey.V, ConsoleModifiers.Control));
        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Contains("Unsaved changes", window.Render(32, 6));
        window.Handle(Key(ConsoleKey.Escape));
        window.Handle(Key(ConsoleKey.Home));
        Assert.Contains("Edit exceeds 2 MiB limit.", window.Render(32, 6));
    }

    [Fact]
    public void Handle_OversizedPasteKeepsSelectionAndShowsReasonInNarrowWindow()
    {
        using var session = Prepare(new Builder().WithFile("A", "abc"));
        var window = new MainWindow(session, new Clipboard { Text = new string('Я', 1024 * 1024) });
        window.Handle(Key(ConsoleKey.Enter));
        window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Shift));
        window.Handle(Key(ConsoleKey.V, ConsoleModifiers.Control));
        Assert.Contains("Edit exceeds 2 MiB limit.", window.Render(32, 6));
        Assert.Equal("a", session.Editor!.SelectedText);
        Assert.False(session.Editor.IsModified);
        Assert.False(session.Undo());
    }

    [Theory]
    [InlineData(1_000_000, "ABCDEFGHIX", 8)]
    [InlineData(100_000, "abcdefg界hiJK", 9)]
    public void Handle_NarrowWindowHorizontalPan_ShowsEveryCharacterAtLeastOnce(int lineCount, string firstLine, int visibleWidth)
    {
        var data = new Builder().WithLines("A.txt", new SparseLines(lineCount, firstLine));
        using var session = Prepare(data);
        var window = new MainWindow(session);

        window.Render(32, 4);
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        window.Render(32, 4);

        var seen = new HashSet<Rune>();
        var positions = new List<int>();
        while (true)
        {
            window.Render(32, 4);
            positions.Add(session.FirstColumn);
            var slice = TerminalText.Slice(firstLine, visibleWidth, session.FirstColumn, out _);
            foreach (var rune in slice.EnumerateRunes())
            {
                if (rune.Value != '…')
                    seen.Add(rune);
            }

            if (session.ActiveTab!.Caret.Column == firstLine.Length || !window.Handle(Key(ConsoleKey.RightArrow)))
                break;

            Assert.True(positions.Count <= firstLine.Length + 2);
        }

        foreach (var rune in firstLine.EnumerateRunes())
            Assert.Contains(rune, seen);

        while (session.FirstColumn > 0)
        {
            Assert.True(window.Handle(Key(ConsoleKey.LeftArrow)));
            window.Render(32, 4);
        }

        Assert.Equal(0, session.FirstColumn);
    }

    [Fact]
    public void Handle_TabSwitchAndCloseFollowedByRightArrowWithoutRender_UsesActiveDocumentBounds()
    {
        var data = new Builder()
            .WithFile("long.txt", new string('x', 100))
            .WithFile("short.json", "{}");
        using var session = Prepare(data);
        var window = new MainWindow(session);

        // Open short.json as second tab, then switch back to long.txt and render
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Enter));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt)));
        window.Render(80, 24);
        Assert.Equal("long.txt", session.ActiveTab?.Name);

        // Ctrl+Alt+Right -> short.json, immediately followed by RightArrow without Render
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.Equal("short.json", session.ActiveTab?.Name);
        Assert.Equal(0, session.FirstColumn);
        window.Render(80, 24);

        // Ctrl+Alt+Left -> long.txt, immediately followed by RightArrow without Render
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.Equal("long.txt", session.ActiveTab?.Name);
        Assert.Equal(1, session.ActiveTab!.Caret.Column);

        // Return to short.json, render, then Alt+W close and immediately press RightArrow without Render
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt)));
        window.Render(80, 24);
        Assert.True(window.Handle(Key(ConsoleKey.W, ConsoleModifiers.Alt)));
        Assert.Equal("long.txt", session.ActiveTab?.Name);
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.Equal(2, session.ActiveTab!.Caret.Column);
    }

    [Theory]
    [InlineData(80)]
    [InlineData(40)]
    public void Render_DeeplyNestedTreeInNarrowWindow_PreservesMarkersAndFileNamePrefixes(int width)
    {
        var chain = new Builder().WithDirectory("d0");
        for (var level = 0; level < 8; level++)
        {
            var dir = $"d{level}";
            if (level == 5)
                chain.WithDirectoryChildren(dir, ["d6"], ["alpha.cs", "beta.cs"]);
            else if (level == 7)
                chain.WithDirectoryChildren(dir, ["d8a", "d8b"], []);
            else
                chain.WithDirectoryChildren(dir, [$"d{level + 1}"], []);
        }

        chain.WithDirectoryChildren("d8a", [], ["leaf.cs"]);
        using var session = Prepare(chain);
        var window = new MainWindow(session);
        window.Render(width, 20);

        for (var level = 0; level <= 7; level++)
        {
            Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
            session.UpdateReads();
            Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        }

        var frame = window.Render(width, 20);
        Assert.Contains("alph", frame);
        Assert.Contains("beta", frame);
        Assert.Contains("▸ d8a", frame);
        Assert.Contains("▸ d8b", frame);
    }

    [Fact]
    public void Render_GitRefreshUpdatesUnselectedFileNameAndColorIndependently()
    {
        var git = new ControlledGit();
        var data = new Builder().WithFile("a.txt").WithFile("b.txt");
        using var session = new ReadingSession(".", data, git: git);
        session.UpdateReads();
        var window = new MainWindow(session);
        Assert.Contains(TerminalTheme.Text + "   b.txt", window.Render(140, 12));

        git.Finish("", new GitChange("b.txt", '.', 'M'));
        session.UpdateReads();
        Assert.Contains(TerminalTheme.GitColor('M') + "   b.txt", window.Render(140, 12));

        data.ResolvePath = path => path == "b.txt" ? "B.txt" : path;
        session.FocusChanges();
        session.EscapeChanges();
        git.Finish("", new GitChange("b.txt", '.', 'M'));
        session.UpdateReads();
        Assert.Contains(TerminalTheme.GitColor('M') + "   B.txt", window.Render(140, 12));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Render_GitRefreshChangesTabCasing_RedrawsModifiedLabelWithoutResize(bool duplicate)
    {
        var git = new ControlledGit();
        var data = new Builder().WithFile("readme.txt", "text");
        if (duplicate)
            data.WithDirectory("src").WithChildren("src", "readme.txt");
        using var session = new ReadingSession(".", data, settings: new(false), git: git);
        session.UpdateReads();
        git.Finish("");
        session.UpdateReads();
        if (duplicate)
        {
            session.MoveSelection(1);
            session.ExpandOrEnterSelected();
            session.UpdateReads();
            session.ExpandOrEnterSelected();
        }
        session.OpenSelected();
        session.UpdateReads();
        Assert.True(session.Insert("edit"));
        var tab = session.Editor!;
        var before = duplicate ? Path.Combine("src", "readme.txt") : "readme.txt";
        var after = duplicate ? Path.Combine("Src", "readme.txt") : "Readme.txt";
        var path = tab.Path;
        data.ResolvePath = value => value == path ? after : value;
        session.FocusChanges();
        session.EscapeChanges();
        var window = new MainWindow(session);
        Assert.Contains(TerminalTheme.Cursor.Start + before + "*" + TerminalTheme.Cursor.End, window.Render(140, 12));

        git.Finish("");
        session.UpdateReads();

        Assert.Same(tab, session.Editor);
        Assert.Contains(TerminalTheme.Cursor.Start + after + "*" + TerminalTheme.Cursor.End, window.Render(140, 12));
        Assert.Empty(window.Render(140, 12));
    }

    [Fact]
    public void Render_TruncatedModifiedDuplicateTab_KeepsStarDuringPreviewAndAfterEsc()
    {
        var data = new Builder()
            .WithDirectory("very-long-first-folder")
            .WithDirectory("very-long-second-folder")
            .WithDirectoryChildren("very-long-first-folder", [], ["Program.cs"])
            .WithDirectoryChildren("very-long-second-folder", [], ["Program.cs"])
            .WithFile("preview.txt", "preview body");

        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(40, 10);

        // Open both duplicate-named Program.cs tabs
        while (session.Selected?.Name != "very-long-first-folder")
            Assert.True(window.Handle(Key(ConsoleKey.UpArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        session.UpdateReads();

        Assert.True(window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        session.UpdateReads();

        Assert.True(session.Insert("edited"));

        // Open preview.txt from tree while modified long tab is active
        Assert.True(window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt)));
        while (session.Selected?.Name != "preview.txt")
            Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.Spacebar)));
        session.UpdateReads();

        var withPreview = window.Render(40, 10);
        Assert.Contains("…*", withPreview);

        // Dismiss preview with Esc -> modified marker stays visible
        Assert.True(window.Handle(Key(ConsoleKey.Escape)));
        var afterEsc = window.Render(40, 10);
        Assert.Contains("…*", afterEsc);
    }

    [Fact]
    public void Render_RequestedFileMissingFromNonEmptyListing_ClearsErrorMessageOnFirstTreeMove()
    {
        var data = new Builder().WithFile("A.cs", "content").WithRequestedFile("B.cs");
        using var session = Prepare(data);
        var window = new MainWindow(session);

        var initial = window.Render(80, 10);
        Assert.Contains("Path not found.", initial);

        Assert.True(window.Handle(Key(ConsoleKey.DownArrow)));
        var afterMove = window.Render(80, 10);
        Assert.DoesNotContain("Path not found.", afterMove);
        Assert.Contains(TerminalTheme.Cursor.Start + "  A.cs", afterMove);
        Assert.Null(session.DirectoryError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Handle_OnlyAltF1RevealsFromEitherPaneAndRemovesPreview(bool fromDocument)
    {
        var data = new Builder().WithFile("A", "active").WithFile("B", "preview");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Escape));
        window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
        Assert.Equal("B", session.Selected?.Name);
        window.Handle(Key(fromDocument ? ConsoleKey.Escape : ConsoleKey.Spacebar));
        session.UpdateReads();
        var before = window.Render(160, 8);
        Assert.Contains("Alt+F1 Reveal", before);
        if (!fromDocument)
            Assert.Contains("Preview · B", before);

        Assert.False(window.Handle(Key(ConsoleKey.F1)));
        Assert.False(window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt | ConsoleModifiers.Control)));
        Assert.False(window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt | ConsoleModifiers.Shift)));
        Assert.Null(session.PendingRead);
        Assert.True(window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt)));
        session.UpdateReads();
        var frame = window.Render(160, 8);

        Assert.Contains(TerminalTheme.Cursor.Start + "  A", frame);
        if (fromDocument)
            Assert.Contains(TerminalTheme.InactiveCursor.Start + "A" + TerminalTheme.InactiveCursor.End, frame);
        else
            Assert.Contains("active", frame);
        Assert.DoesNotContain("Preview ·", frame);
        Assert.Null(session.Preview);
        Assert.Equal(SessionFocus.Tree, session.Focus);
    }

    [Theory]
    [InlineData("A", 4, 2)]
    [InlineData("E", -4, 4)]
    [InlineData("B", 1, 3)]
    public void Handle_RevealScrollsOnlyToNearestEdge(string active, int delta, int row)
    {
        var data = new Builder().WithFile("A").WithFile("B").WithFile("C").WithFile("D").WithFile("E")
            .WithRequestedFile(active);
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 6);
        session.MoveSelectionBy(delta);
        session.EscapeTree();
        window.Render(80, 6);

        window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt));
        session.UpdateReads();
        var frame = window.Render(80, 6);

        Assert.Contains($"\e[{row};2H\e[16X" + TerminalTheme.Cursor.Start + "  " + active, frame);
    }

    [Theory]
    [InlineData(ReadError.AccessDenied, "Access denied.")]
    [InlineData(ReadError.NotFound, "File not found.")]
    [InlineData(ReadError.ReadFailed, "Reveal failed.")]
    public void Render_RevealErrorReplacesOnlyThePathAndClearsAtNavigationBoundary(ReadError error, string message)
    {
        var data = new Builder().WithFile("A", "active");
        data.CheckError = error;
        using var session = Prepare(data);
        var window = new MainWindow(session);
        session.EscapeTree();
        window.Render(32, 6);
        window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt));
        session.UpdateReads();

        var frame = window.Render(32, 6);
        Assert.Contains(TerminalTheme.Error + message, frame);
        Assert.DoesNotContain("active", frame);
        Assert.Equal(SessionFocus.Document, session.Focus);
        var changed = window.Handle(Key(ConsoleKey.UpArrow));
        Assert.Contains("\e[6;2H\e[17X" + TerminalTheme.Text + "A", window.Render(32, 6, changed: changed));
        Assert.Null(session.RevealError);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Handle_RevealWithIntermediateFrameBeforeFileCheck_KeepsParentVisible(bool renderDuringCheck)
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithDirectory("tests")
            .WithChildren("src", "A", "B", "C", "D", "E");
        var pendingCheck = new TaskCompletionSource<ReadError?>();
        data.PendingCheck = pendingCheck;

        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 6);

        // Open src/A, then collapse src and select tests at row 1.
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow))); // A
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow))); // src
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow))); // collapses src
        Assert.True(window.Handle(Key(ConsoleKey.DownArrow))); // tests
        Assert.True(window.Handle(Key(ConsoleKey.Escape))); // focus Document
        window.Render(80, 6);

        Assert.True(window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt)));
        session.UpdateReads();
        Assert.True(session.IsRevealing);
        Assert.Equal("tests", session.Selected?.Name);

        if (renderDuringCheck)
        {
            var waiting = window.Render(80, 6);
            Assert.Contains("▾", waiting);
            Assert.Contains("    A", waiting);
            Assert.Contains("    B", waiting);
            Assert.DoesNotContain("    D", waiting);
            Assert.DoesNotContain("tests", waiting);
        }

        pendingCheck.SetResult(null);
        session.UpdateReads();
        var frame = window.Render(80, 6);

        Assert.Equal("A", session.Selected?.Name);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Contains("\e[3;2H\e[16X" + TerminalTheme.Cursor.Start + "    A", frame);
        Assert.DoesNotContain("\e[2;2H" + TerminalTheme.Cursor.Start, frame);
        Assert.DoesNotContain("    D", frame);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Handle_RevealErrorOrCancelAfterIntermediateFrame_ShowsCurrentSelection(bool fail)
    {
        var data = new Builder()
            .WithDirectory("src")
            .WithDirectory("tests")
            .WithChildren("src", "A", "B", "C", "D", "E");
        var pendingCheck = new TaskCompletionSource<ReadError?>();
        data.PendingCheck = pendingCheck;

        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 6);

        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt)));
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow)));
        Assert.True(window.Handle(Key(ConsoleKey.DownArrow))); // tests
        Assert.True(window.Handle(Key(ConsoleKey.Escape)));
        window.Render(80, 6);

        Assert.True(window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt)));
        session.UpdateReads();
        window.Render(80, 6); // intermediate frame while check is pending

        bool changed;
        if (fail)
        {
            pendingCheck.SetResult(ReadError.AccessDenied);
            changed = session.UpdateReads();
        }
        else
        {
            // Canceling from document via boundary arrow does not move selection or document.
            changed = window.Handle(Key(ConsoleKey.LeftArrow));
        }

        var frame = window.Render(80, 6, changed: changed);
        Assert.False(session.IsRevealing);
        Assert.Equal("tests", session.Selected?.Name);
        Assert.Contains(TerminalTheme.InactiveCursor.Start + "▸ tests", frame);
    }

    [Theory]
    [InlineData(ConsoleKey.LeftArrow, true)]
    [InlineData(ConsoleKey.RightArrow, true)]
    [InlineData(ConsoleKey.LeftArrow, false)]
    [InlineData(ConsoleKey.RightArrow, false)]
    public void Handle_DocumentHorizontalArrowsAtBoundaries_CancelPendingRevealAndClearError(
        ConsoleKey key,
        bool pending)
    {
        var data = new Builder().WithFile("A", "ok");
        var pendingCheck = new TaskCompletionSource<ReadError?>();
        data.PendingCheck = pendingCheck;

        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Escape));
        if (key == ConsoleKey.RightArrow)
            window.Handle(Key(ConsoleKey.End));
        window.Render(40, 6);

        Assert.True(window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt)));
        if (!pending)
        {
            pendingCheck.SetResult(ReadError.NotFound);
            session.UpdateReads();
            var errorFrame = window.Render(40, 6);
            Assert.Contains(TerminalTheme.Error + "File not found.", errorFrame);
        }

        Assert.False(window.Handle(Key(key)));
        Assert.Equal(0, session.FirstColumn);
        Assert.False(session.IsRevealing);
        Assert.Null(session.RevealError);

        if (pending)
        {
            pendingCheck.SetResult(null);
            session.UpdateReads();
            Assert.Equal(SessionFocus.Document, session.Focus);
        }
        else
        {
            var cleared = window.Render(40, 6, changed: false);
            Assert.DoesNotContain("File not found.", cleared);
            Assert.Contains(TerminalTheme.Text + "A", cleared);
        }
    }

    private static ConsoleKeyInfo Key(ConsoleKey key, ConsoleModifiers modifiers = 0) =>
        new('\0', key, modifiers.HasFlag(ConsoleModifiers.Shift), modifiers.HasFlag(ConsoleModifiers.Alt), modifiers.HasFlag(ConsoleModifiers.Control));


    [Fact]
    public void Handle_WordShortcutsOnlyMoveInTheEditorAndScrollWithTheActiveEnd()
    {
        var word = new string('w', 60);
        using var session = Prepare(new Builder().WithFile("a.txt", word + " last"));
        var window = new MainWindow(session);
        const ConsoleModifiers select = ConsoleModifiers.Control | ConsoleModifiers.Shift;

        Assert.False(window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Control)));
        window.Handle(Key(ConsoleKey.Spacebar));
        Assert.NotNull(session.Preview);
        Assert.False(window.Handle(Key(ConsoleKey.RightArrow, select)));
        window.Handle(Key(ConsoleKey.Escape));
        window.Render(40, 6);

        Assert.True(window.Handle(Key(ConsoleKey.RightArrow, select)));
        Assert.Equal(word, session.Editor!.SelectedText);
        Assert.Contains(TerminalTheme.Selection, window.Render(40, 6));
        Assert.True(session.FirstColumn > 0);
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow, select)));
        Assert.Null(session.Editor.Selection);
        window.Render(40, 6);
        Assert.Equal(0, session.FirstColumn);

        window.Handle(Key(ConsoleKey.End));
        Assert.True(window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Control)));
        Assert.Equal(new TextPosition(0, word.Length + 1), session.Editor.Caret);
        Assert.Null(session.Editor.Selection);
    }

    [Fact]
    public void Handle_MultilinePasteReplacesReverseSelectionAsOneEditAndRestoresGraphemes()
    {
        var data = new Builder().WithFile("a.txt", "a👩‍💻e\u0301", "last");
        using var session = Prepare(data);
        var clipboard = new Clipboard { Text = "Привет\r\n\t界" };
        var window = new MainWindow(session, clipboard);
        window.Handle(Key(ConsoleKey.Enter));
        window.Handle(Key(ConsoleKey.End));
        window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Shift));
        window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Shift));
        var selection = session.Editor!.Selection;
        Assert.Equal("👩‍💻e\u0301", session.Editor.SelectedText);
        Assert.Contains(TerminalTheme.Selection, window.Render(50, 8));

        Assert.True(window.Handle(Key(ConsoleKey.V, ConsoleModifiers.Control)));
        Assert.Equal(["aПривет", "\t界", "last"], session.DisplayedContent!.Lines);
        Assert.True(window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control)));
        Assert.Equal(selection, session.Editor.Selection);
        Assert.False(session.Editor.IsModified);
        Assert.True(window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control | ConsoleModifiers.Shift)));
        Assert.Equal(new TextPosition(1, 2), session.Editor.Caret);
        Assert.True(window.Handle(Key(ConsoleKey.Backspace)));
        Assert.True(window.Handle(Key(ConsoleKey.Backspace)));
        Assert.True(window.Handle(Key(ConsoleKey.Backspace)));
        Assert.Equal(["aПривет", "last"], session.DisplayedContent.Lines);
        Assert.False(window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control | ConsoleModifiers.Shift)));
    }

    [Fact]
    public void Handle_TypingAltGrAndSurrogatesThenCutFailureKeepsSelection()
    {
        using var session = Prepare(new Builder().WithFile("a", ""));
        var clipboard = new Clipboard { Fail = true };
        var window = new MainWindow(session, clipboard);
        window.Render(80, 8);
        window.Handle(Key(ConsoleKey.Enter));
        window.Handle(new('€', ConsoleKey.E, false, true, true));
        window.Handle(new('ф', ConsoleKey.A, false, false, false));
        foreach (var ch in "😀")
            window.Handle(new(ch, ConsoleKey.None, false, false, false));
        window.Handle(Key(ConsoleKey.Home, ConsoleModifiers.Shift));
        window.Handle(Key(ConsoleKey.X, ConsoleModifiers.Control));
        Assert.Contains("Cannot copy", window.Render(80, 8));
        Assert.Equal("€ф😀", session.Editor!.SelectedText);

        clipboard.Fail = false;
        Assert.True(window.Handle(Key(ConsoleKey.X, ConsoleModifiers.Control)));
        Assert.Equal("€ф😀", clipboard.Text);
        Assert.Equal([""], session.DisplayedContent!.Lines);
        Assert.True(window.Handle(Key(ConsoleKey.V, ConsoleModifiers.Control)));
        Assert.Equal(["€ф😀"], session.DisplayedContent.Lines);
    }

    [Fact]
    public void Handle_VerticalMotionRetainsDesiredCellAndDialogRestoresFrameAndCursor()
    {
        using var session = Prepare(new Builder().WithFile("a", "\t界", "x", "abcdefg"));
        var window = new MainWindow(session);
        window.Render(80, 8);
        window.Handle(Key(ConsoleKey.Enter));
        window.Handle(Key(ConsoleKey.End));
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.DownArrow));
        Assert.Equal(new TextPosition(2, 6), session.Editor!.Caret);
        window.Handle(Key(ConsoleKey.Spacebar));
        Assert.Contains("\e[?25h", window.Render(80, 8));
        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        var dialog = window.Render(80, 8);
        Assert.Contains("Discard", dialog);
        Assert.Contains("\e[?25l", dialog);
        window.Handle(Key(ConsoleKey.Escape));
        var restored = window.Render(80, 8);
        Assert.Contains("abcdef g", restored);
        Assert.Contains("\e[?25h", restored);
        Assert.False(session.ShouldQuit);
        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Contains("Discard", window.Render(80, 8));
        window.Handle(Key(ConsoleKey.RightArrow));
        window.Handle(Key(ConsoleKey.Enter));
        Assert.True(session.ShouldQuit);
    }

    [Fact]
    public void Handle_RepeatedEnterCannotConfirmTheNextClosePromptUntilItHasBeenRendered()
    {
        using var session = Prepare(new Builder().WithFile("A.txt", "a").WithFile("B.txt", "b"));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local");
        session.Editor!.SaveError = SaveError.Conflict;
        session.Undo();
        window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Enter));
        session.UpdateReads();
        session.Insert("discard");
        window.Render(80, 8);

        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Contains("Unsaved changes", window.Render(80, 8));
        window.Handle(Key(ConsoleKey.RightArrow));
        Assert.True(window.HandleRepeated(Key(ConsoleKey.Enter), repeat: 2));
        Assert.False(window.Handle(Key(ConsoleKey.Enter)));
        Assert.False(session.ShouldQuit);
        Assert.Equal("A.txt", Assert.Single(session.ClosePrompt!).Name);
        Assert.Equal(2, session.Tabs.Count);
        Assert.Contains("Close without saving", window.Render(80, 8));
        Assert.True(window.Handle(Key(ConsoleKey.Enter)));
        Assert.True(session.ShouldQuit);
    }

    [Fact]
    public void Handle_ReloadChangesCloseTargets_ResetsChoiceAndPathScrollBeforeAcceptingEnter()
    {
        const string other = "longcommonprefix-longpath-B.txt";
        using var session = Prepare(new Builder().WithFile("A.txt", "disk").WithFile(other, "b"));
        var window = new MainWindow(session);
        session.OpenSelected();
        session.Insert("local");
        session.Editor!.SaveError = SaveError.Conflict;
        session.FocusTree();
        session.MoveSelection(1);
        session.OpenSelected();
        session.UpdateReads();
        session.Insert("other");
        session.SwitchTab(-1);
        session.RequestReload();
        session.ResolveReload(true);
        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Contains("Save All", window.Render(32, 6));
        window.Handle(Key(ConsoleKey.PageDown));
        window.Handle(Key(ConsoleKey.Home));
        window.Handle(Key(ConsoleKey.RightArrow));
        var oldDialog = window.Render(32, 6);
        Assert.Contains("longcommonprefix", oldDialog);
        Assert.Contains("Discard All", oldDialog);

        session.UpdateReads();
        Assert.False(window.Handle(Key(ConsoleKey.Enter)));
        Assert.Equal(other, Assert.Single(session.ClosePrompt!).Name);
        var newDialog = window.Render(32, 6);
        Assert.Contains("longpath-B.txt", newDialog);
        Assert.Contains(TerminalTheme.Cursor.Start + "Save" + TerminalTheme.Cursor.End, newDialog);
        Assert.True(window.Handle(Key(ConsoleKey.Escape)));
        Assert.False(session.ShouldQuit);
        Assert.True(session.Tabs[1].IsModified);
    }

    [Fact]
    public void Handle_ReloadRequiresAVisiblePromptAndConsumesTheEntireConfirmationKey()
    {
        using var session = Prepare(new Builder().WithFile("A.txt", "disk"));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local ");
        session.Editor!.SaveError = SaveError.Conflict;
        window.Render(80, 8);

        Assert.True(window.Handle(Key(ConsoleKey.R, ConsoleModifiers.Control)));
        Assert.False(window.Handle(Key(ConsoleKey.Enter)));
        session.UpdateReads();
        Assert.True(session.ConfirmReload);
        Assert.Equal(["local disk"], session.Editor.Content!.Lines);
        Assert.Contains("Discard edits and reload?", window.Render(80, 8));
        Assert.True(window.HandleRepeated(Key(ConsoleKey.Enter), repeat: 2));
        session.UpdateReads();
        Assert.Equal(["disk"], session.Editor.Content.Lines);
        Assert.False(session.Editor.IsModified);
    }

    [Fact]
    public void Render_HiddenCloseDialogCancelsPendingLoadingRefreshWithoutResizing()
    {
        var data = new Builder().WithFile("A.txt", "a").WithPendingFile("B.txt");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local");
        window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
        window.Render(80, 5);
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Spacebar));
        window.Render(80, 5, now: 100);
        Assert.Equal(40, window.NextRefresh(100));

        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Contains("Resize", window.Render(80, 5, now: 110));
        Assert.Equal(Timeout.Infinite, window.NextRefresh(110));
        data.Pending.SetResult(new(["ready"]));
        session.UpdateReads();
        window.Render(80, 5, now: 150);
        Assert.Null(session.PendingRead);
        Assert.Equal(Timeout.Infinite, session.NextSaveDelay);
        Assert.Equal(Timeout.Infinite, window.NextRefresh(6000));
        Assert.Contains("Unsaved changes", window.Render(80, 8, now: 6000));
    }

    [Theory]
    [InlineData(31, 8)]
    [InlineData(80, 3)]
    public void Handle_SmallWindowBlocksEditsEvenWithinResizeBatchButAllowsCleanQuit(int width, int height)
    {
        var data = new Builder().WithFile("a.txt", "original");
        using var session = new ReadingSession(".", data);
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        window.Render(80, 8);
        window.ObserveSize(width, height);
        var x = new ConsoleKeyInfo('x', ConsoleKey.X, false, false, false);
        Assert.False(window.Handle(x));
        Assert.Contains("Ctrl+Q Quit", window.Render(width, height));
        Assert.False(window.Handle(x));
        Assert.False(window.Handle(Key(ConsoleKey.Delete)));
        window.ObserveSize(80, 8);
        Assert.False(window.Handle(x));
        Assert.Equal(Timeout.Infinite, session.NextSaveDelay);
        Assert.Contains("original", window.Render(80, 8));
        Assert.True(window.Handle(x));
        Assert.True(window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control)));
        window.Render(width, height);
        Assert.True(window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control)));
        Assert.True(session.ShouldQuit);
    }

    [Fact]
    public void Handle_ResizeAndQuitInOneBatchCannotConfirmAnInvisibleDialog()
    {
        using var session = Prepare(new Builder().WithFile("a.txt", "original"));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local ");
        window.Render(80, 8);

        window.ObserveSize(80, 4);
        Assert.True(window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control)));
        window.ObserveSize(80, 8);
        Assert.False(window.Handle(Key(ConsoleKey.Enter)));
        Assert.Null(session.PendingRead);
        Assert.Contains("Unsaved changes", window.Render(80, 8));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Handle_HiddenDialogRequiresResizeBeforeConfirmation(bool reload)
    {
        using var session = Prepare(new Builder().WithFile("a.txt", "original"));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local ");
        window.Render(80, 8);
        if (reload)
        {
            session.Editor!.SaveError = SaveError.Conflict;
            window.Handle(Key(ConsoleKey.R, ConsoleModifiers.Control));
            Assert.Contains("Reload", window.Render(80, 8));
        }
        var small = window.Render(31, 8);
        if (!reload)
        {
            Assert.True(window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control)));
            small = window.Render(31, 8);
        }
        Assert.Contains("Resize", small);
        Assert.False(window.Handle(Key(ConsoleKey.RightArrow)));
        Assert.False(window.Handle(Key(ConsoleKey.Enter)));
        Assert.False(session.ShouldQuit);
        Assert.Null(session.PendingRead);
        Assert.Contains(reload ? "Reload" : "Unsaved changes", window.Render(80, 8));
        Assert.True(window.Handle(Key(ConsoleKey.Escape)));
        Assert.Contains("local original", window.Render(80, 8));
    }

    [Fact]
    public void Handle_HiddenSaveFailureMarksOverflowAndOffersShortcutWhenQuitIsBlocked()
    {
        var data = new Builder().WithFile("aaa.txt", "a").WithFile("bbb.txt", "b")
            .WithFile("ccc.txt", "c").WithFile("ddd.txt", "d");
        var writer = new DelayedWriter();
        using var session = new ReadingSession(".", data, writer);
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local");
        for (var i = 0; i < 3; i++)
        {
            window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
            window.Handle(Key(ConsoleKey.DownArrow));
            window.Handle(Key(ConsoleKey.Enter));
            session.UpdateReads();
        }
        Assert.Contains("…", window.Render(40, 8));
        writer.Pending.SetResult(new(Error: SaveError.Conflict));
        session.UpdateReads();
        Assert.Contains(TerminalTheme.Error + "!", window.Render(40, 8));
        Assert.True(window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control)));
        var blocked = window.Render(40, 8);
        Assert.Contains("Alt+E", blocked);
        Assert.Contains("File conflict", blocked);
        Assert.Contains("aaa.txt", blocked);
        Assert.False(session.ShouldQuit);
        Assert.True(window.Handle(Key(ConsoleKey.E, ConsoleModifiers.Alt)));
        Assert.Equal("aaa.txt", session.Editor!.Name);
        Assert.Contains("locala", window.Render(40, 8));
        Assert.True(session.Undo());
        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Contains("Close without saving", window.Render(80, 8));
        window.Handle(Key(ConsoleKey.Enter));
        Assert.True(session.ShouldQuit);
    }

    [Fact]
    public void Handle_NarrowGroupDialogShowsDistinctNamesAndScrollsFullPathsWithoutChangingChoice()
    {
        const string dir = "longcommonprefix-longpath";
        var data = new Builder().WithDirectory(dir).WithChildren(dir, "file1", "file2");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        session.ExpandOrEnterSelected();
        session.UpdateReads();
        for (var i = 0; i < 2; i++)
        {
            session.MoveSelection(1);
            session.OpenSelected();
            session.UpdateReads();
            session.Insert("local");
            session.FocusTree();
        }
        session.Quit();
        var dialog = window.Render(32, 7);
        Assert.Contains("file1", dialog);
        Assert.Contains("file2", dialog);
        window.Handle(Key(ConsoleKey.Home));
        Assert.Contains("longcommonprefix", window.Render(32, 7));
        window.Handle(Key(ConsoleKey.RightArrow, ConsoleModifiers.Shift));
        Assert.Contains("onprefix-longpat…", window.Render(32, 7));
        window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Shift));
        Assert.Contains("longcommonprefix", window.Render(32, 7));
        window.Handle(Key(ConsoleKey.End));
        Assert.Contains("file2", window.Render(32, 7));
        window.Handle(Key(ConsoleKey.Enter));
        Assert.False(session.ShouldQuit);
        Assert.NotNull(session.PendingRead);
    }

    [Fact]
    public void Render_NarrowGroupDialogDistinguishesTheSameNameInDifferentDirectories()
    {
        var data = new Builder().WithDirectory("longcommonprefix-one").WithDirectory("longcommonprefix-two")
            .WithChildren("longcommonprefix-one", "same.cs").WithChildren("longcommonprefix-two", "same.cs");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        for (var i = 0; i < 2; i++)
        {
            session.ExpandOrEnterSelected();
            session.UpdateReads();
            session.MoveSelection(1);
            session.OpenSelected();
            session.UpdateReads();
            session.Insert("local");
            session.FocusTree();
            session.MoveSelection(1);
        }
        session.Quit();
        var dialog = window.Render(32, 7);
        Assert.Contains(Path.Combine("one", "same.cs"), dialog);
        Assert.Contains(Path.Combine("two", "same.cs"), dialog);
    }

    [Fact]
    public void Render_LongConflictPathKeepsRecoveryActionsVisibleBeforeAndAfterAltE()
    {
        const string name = "CustomerOrderExpirationNotificationHandler.cs";
        const string notice = "File conflict  Ctrl+C copy  Ctrl+R reload  Ctrl+S retry  …tificationHandler.cs";
        var data = new Builder().WithDirectory("repo").WithChildren("repo", [name, "B.txt"]);
        using var session = new ReadingSession(".", data);
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.RightArrow));
        session.UpdateReads();
        window.Handle(Key(ConsoleKey.RightArrow));
        window.Handle(Key(ConsoleKey.Enter));
        session.UpdateReads();
        session.Insert("local ");
        session.Editor!.SaveError = SaveError.Conflict;

        Assert.Contains(notice, window.Render(80, 8));
        window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Enter));
        session.UpdateReads();
        window.Render(40, 8);
        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Contains("Alt+E  File conflict  …", window.Render(40, 8));
        window.Render(80, 8);
        Assert.True(window.Handle(Key(ConsoleKey.E, ConsoleModifiers.Alt)));
        Assert.Contains(notice, window.Render(80, 8));
        Assert.Contains("Ctrl+C Ctrl+R Ctrl+S", window.Render(40, 8));
        Assert.Contains("Ctrl+C Ctrl+R", window.Render(32, 8));
    }

    private sealed class DelayedWriter : TimeProvider, IFileWriter
    {
        public TaskCompletionSource<SaveResult> Pending { get; } = new();
        public List<string> Paths { get; } = [];
        public long Milliseconds { get; set; }
        public override long TimestampFrequency => 1000;
        public override long GetTimestamp() => Milliseconds;

        public Task<SaveResult> SaveAsync(string path, FilePreview snapshot, string expectedVersion)
        {
            Paths.Add(path);
            return Pending.Task;
        }
    }

    private sealed class Clipboard : IClipboard
    {
        public string? Text { get; set; }
        public bool Fail { get; set; }

        public bool Copy(string text)
        {
            if (Fail)
                return false;
            Text = text;
            return true;
        }

        public string? Paste() => Text;
    }

    [Fact]
    public async Task Render_TypingInLocalNameAndNumberKeepsOtherRowsAndColorsInTheFirstFrame()
    {
        var data = new Builder().WithFile("A.cs", "int item0000 = 5;", "int var = 1;", "return 2;");
        using var session = new ReadingSession(".", data, settings: new(false), highlighter: new CSharpHighlighter());
        session.UpdateReads();
        session.OpenSelected();
        var window = new MainWindow(session);
        window.Render(100, 8);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        var frame = window.Render(100, 8, changed: session.UpdateReads());
        Assert.Contains(TerminalTheme.Code + " var = ", frame);

        foreach (var (column, input, name, number) in new[] { (8, "x", "itemx0000", "5"), (17, "2", "itemx0000", "52") })
        {
            session.MoveCaret(new(0, column), false);
            Assert.True(session.Insert(input));
            var edit = window.Render(100, 8);
            Assert.Contains(TerminalTheme.Foreground(HighlightKind.Keyword) + "int" + TerminalTheme.Code + $" {name} = "
                + TerminalTheme.Foreground(HighlightKind.Number) + number, edit);
            Assert.DoesNotContain("var", edit);
            Assert.DoesNotContain("return", edit);
            Assert.Null(session.PendingRead);
            Assert.Empty(window.Render(100, 8));
        }

        Assert.True(session.Undo());
        Assert.Contains(TerminalTheme.Foreground(HighlightKind.Number) + "5" + TerminalTheme.Code + ";", window.Render(100, 8));
        Assert.Null(session.PendingRead);
        Assert.True(session.Undo(redo: true));
        Assert.Contains(TerminalTheme.Foreground(HighlightKind.Number) + "52", window.Render(100, 8));
        Assert.Null(session.PendingRead);

        session.MoveCaret(new(0, 0), false);
        session.Insert("/*");
        Assert.Contains(TerminalTheme.Code + "return 2;", window.Render(100, 8));
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        var reparsed = window.Render(100, 8, changed: session.UpdateReads());
        var comment = TerminalTheme.Foreground(HighlightKind.Comment);
        Assert.Contains(comment + "/*int itemx0000 = 52;", reparsed);
        Assert.Contains(comment + "return 2;", reparsed);
    }

    [Fact]
    public async Task Render_RecolorsUnchangedRowsAfterMultilineEditWithoutFurtherInput()
    {
        var data = new Builder().WithFile("A.cs", "//", "return 0;", "*/");
        using var session = new ReadingSession(".", data, settings: new(false), highlighter: new CSharpHighlighter());
        session.UpdateReads();
        session.OpenSelected();
        var window = new MainWindow(session);
        var plain = window.Render(80, 10);
        Assert.Contains(TerminalTheme.Code + "return 0;", plain);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        var colored = window.Render(80, 10, changed: session.UpdateReads());
        Assert.Contains("\e[38;2;207;142;109mreturn" + TerminalTheme.Code + " \e[38;2;42;172;184m0", colored);
        Assert.EndsWith("\e[2;24H\e[?25h\e[?2026l", colored);
        Assert.Empty(window.Render(80, 10));

        session.MoveCaret(new(0, 2), true);
        session.Insert("/*");
        Assert.Contains(TerminalTheme.Code + "return 0;", window.Render(80, 10));
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Contains("\e[38;2;122;126;133mreturn 0;" + TerminalTheme.Code, window.Render(80, 10, changed: session.UpdateReads()));
        Assert.Empty(window.Render(80, 10));
    }

    [Fact]
    public async Task Render_RiderColorsStayInCodeAcrossSelectionResizeAndPreview()
    {
        var data = new Builder().WithFile("A.cs", "static int RunInteractive()", "{", "Console.Error.WriteLine(\"error\");",
            "return 0;", "}").WithFile("B.txt", "return 0;");
        using var session = new ReadingSession(".", data, highlighter: new CSharpHighlighter());
        session.UpdateReads();
        session.OpenSelected();
        var window = new MainWindow(session);
        window.Render(100, 8);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        var frame = window.Render(100, 8, changed: session.UpdateReads());
        const string method = "\e[38;2;87;170;247m";
        const string code = "\e[38;2;188;190;196m";
        const string call = code + "Console.Error." + method + "WriteLine" + code + "(\e[38;2;106;171;115m\"error\"" + code + ");";
        Assert.Contains(call, frame);
        Assert.Contains(method + "RunInteractive" + code + "()", frame);
        session.MoveCaret(new(2, 14), false);
        session.MoveCaret(new(2, 23), true);
        Assert.Contains(method + TerminalTheme.Selection + "WriteLine" + code + TerminalTheme.Background, window.Render(100, 8));
        session.MoveHorizontal(true, false);
        Assert.Contains(call, window.Render(100, 8));
        session.FocusTree();
        session.PreviewSelected();
        Assert.Contains(call, window.Render(96, 10));
        Assert.Null(session.PendingRead);
        session.MoveSelection(1);
        session.OpenSelected();
        session.UpdateReads();
        var text = window.Render(96, 10);
        Assert.Contains(TerminalTheme.Text + "return 0;", text);
        Assert.DoesNotContain(code, text);
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void Render_DenseRowsCanKeepAnIdenticalSuffixOnlyWithMatchingStylesAndCellPositions()
    {
        var frame = new AnsiFrame();
        var tail = string.Concat(Enumerable.Repeat(TerminalTheme.Foreground(HighlightKind.Number) + "0" + TerminalTheme.Code + "+", 20));
        string Row(string prefix)
        {
            frame.Write(1, 1, 80, prefix + tail, code: true);
            return frame.Flush();
        }

        Assert.Contains(tail, Row(TerminalTheme.Code + "ABC"));
        var changed = Row(TerminalTheme.Code + "DEF");
        Assert.Contains("DEF", changed);
        Assert.DoesNotContain(tail, changed);
        Assert.Empty(Row(TerminalTheme.Code + "DEF"));
        Assert.Contains(tail, Row(TerminalTheme.Foreground(HighlightKind.Keyword) + "DEF"));
        Assert.Contains(tail, Row(TerminalTheme.Foreground(HighlightKind.Keyword) + "界EF"));
        Assert.Contains(tail, Row(TerminalTheme.Foreground(HighlightKind.Keyword) + "foo"));
        Assert.Contains(tail, Row(TerminalTheme.Foreground(HighlightKind.Keyword) + "fo"));
    }

    [Theory]
    [InlineData(ConsoleKey.F3)]
    [InlineData(ConsoleKey.Enter)]
    public async Task Find_RoutesExactShortcutsAndRefreshesBothMatchesOnOneLine(ConsoleKey next)
    {
        var data = new Builder().WithFile("a", "cat CAT Cat", "other");
        using var session = Prepare(data);
        var window = new MainWindow(session, new Clipboard { Text = "cat" });
        var open = Key(ConsoleKey.F, ConsoleModifiers.Control);
        Assert.False(window.Handle(open));
        window.Handle(Key(ConsoleKey.Spacebar));
        Assert.False(window.Handle(open));
        window.Handle(Key(ConsoleKey.Enter));
        window.Render(80, 8);
        Assert.False(window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control | ConsoleModifiers.Shift)));
        Assert.True(window.Handle(open));
        Assert.Contains("0/0", window.Render(80, 8));
        window.Handle(Key(ConsoleKey.V, ConsoleModifiers.Control));
        Assert.Contains("…", window.Render(80, 8));
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var first = window.Render(80, 8);
        Assert.Contains("1/3", first);
        Assert.Contains(TerminalTheme.CurrentMatch + "cat", first);
        Assert.Contains(TerminalTheme.Match + "CAT", first);
        Assert.False(window.Handle(Key(next, ConsoleModifiers.Control)));
        var matches = session.Search!.Matches;
        window.HandleRepeated(Key(next), 2);
        var third = window.Render(80, 8);
        Assert.Contains("3/3", third);
        Assert.Contains(TerminalTheme.Match + "cat", third);
        Assert.Contains(TerminalTheme.CurrentMatch + "Cat", third);
        Assert.DoesNotContain("other", third);
        Assert.Empty(window.Render(80, 8));
        window.Handle(Key(next, ConsoleModifiers.Shift));
        var second = window.Render(80, 8);
        Assert.Contains("2/3", second);
        var full = new MainWindow(session).Render(80, 8);
        foreach (var frame in new[] { second, full })
            Assert.Contains(TerminalTheme.Match + "cat" + TerminalTheme.Background + " " + TerminalTheme.CurrentMatch + "CAT", frame);
        Assert.Same(matches, session.Search.Matches);
        Assert.Null(session.PendingRead);
        window.Handle(Key(ConsoleKey.Escape));
        var closed = window.Render(80, 8);
        Assert.Contains("└", closed);
        Assert.Contains("cat CAT Cat", closed);
        Assert.DoesNotContain(TerminalTheme.Match, closed);
        Assert.Equal(new TextPosition(0, 4), session.Editor!.Caret);
        Assert.Null(session.Editor.Selection);
        Assert.False(session.Editor.IsModified);
    }

    [Theory]
    [InlineData(0, 3, "кот")]
    [InlineData(3, 0, "кот")]
    [InlineData(0, 4, "кот ")]
    public async Task Find_PrefillsBothSelectionDirectionsAndRestoresOnNoMatch(int anchor, int caret, string expected)
    {
        using var session = Prepare(new Builder().WithFile("a", "кот кот"));
        session.OpenSelected();
        session.MoveCaret(new(0, anchor), false);
        session.MoveCaret(new(0, caret), true, 6);
        var view = session.Editor!.CaptureView();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control));
        Assert.Equal(expected, session.Search!.Query);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        Assert.Null(session.Editor.Selection);
        window.Handle(new('x', ConsoleKey.X, false, false, false));
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        Assert.Contains("0/0", window.Render(32, 4));
        window.Handle(Key(ConsoleKey.Escape));
        Assert.Equal(view, session.Editor.CaptureView());
    }

    [Theory]
    [InlineData(ConsoleKey.W, ConsoleModifiers.Alt, true)]
    [InlineData(ConsoleKey.W, ConsoleModifiers.Alt, false)]
    [InlineData(ConsoleKey.Q, ConsoleModifiers.Control, true)]
    public void Find_WhileClosingActiveTab_KeepsTheQueryInThatTabWhenItsSaveFinishes(
        ConsoleKey close, ConsoleModifiers modifiers, bool autoSave)
    {
        var data = new Builder().WithFile("a", "old").WithFile("b", "");
        var writer = new DelayedWriter();
        using var session = new ReadingSession(".", data, writer, new(autoSave), writer);
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Enter));
        session.UpdateReads();
        var owner = session.Editor!;
        session.Insert("local");
        if (!autoSave)
            Assert.True(window.Handle(Key(ConsoleKey.S, ConsoleModifiers.Control)));
        Assert.True(window.Handle(Key(close, modifiers)));
        Assert.Equal(["b"], writer.Paths);

        Assert.True(window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control)));
        window.Handle(new('h', ConsoleKey.H, false, false, false));
        Assert.Contains(TerminalTheme.Text + "h", window.Render(80, 8));
        writer.Pending.SetResult(new("saved"));
        session.UpdateReads();
        window.Handle(new('i', ConsoleKey.I, false, false, false));
        window.Handle(new('t', ConsoleKey.T, false, false, false));
        writer.Milliseconds += 1000;
        session.UpdateReads();

        Assert.False(session.ShouldQuit);
        Assert.Same(owner, session.Editor);
        Assert.Equal("hit", session.Search!.Query);
        Assert.Equal("local", owner.Content!.Lines[0]);
        Assert.False(owner.IsModified);
        Assert.Equal("old", session.Tabs[0].Content!.Lines[0]);
        Assert.False(session.Tabs[0].IsModified);
        Assert.Equal(["b"], writer.Paths);
        Assert.True(window.Handle(Key(ConsoleKey.W, ConsoleModifiers.Alt)));
        Assert.Equal("a", Assert.Single(session.Tabs).Name);
    }

    [Fact]
    public void Find_WhileClosingOtherTabs_TypingNeverEditsOrSavesTheActiveFile()
    {
        var data = new Builder().WithFile("a", "first").WithFile("b", "second");
        var writer = new DelayedWriter();
        using var session = new ReadingSession(".", data, writer, clock: writer);
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local ");
        window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
        window.Handle(Key(ConsoleKey.DownArrow));
        window.Handle(Key(ConsoleKey.Enter));
        session.UpdateReads();
        Assert.True(window.Handle(Key(ConsoleKey.X, ConsoleModifiers.Alt)));
        Assert.Null(session.ClosePrompt);

        Assert.True(window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control)));
        foreach (var ch in "hit")
            window.Handle(new(ch, ConsoleKey.A, false, false, false));
        writer.Pending.SetResult(new("saved"));
        session.UpdateReads();
        writer.Milliseconds += 1000;
        session.UpdateReads();

        Assert.Equal("hit", session.Search!.Query);
        var tab = Assert.Single(session.Tabs);
        Assert.Equal("second", tab.Content!.Lines[0]);
        Assert.False(tab.IsModified);
        Assert.False(session.Undo());
        Assert.Equal(["a"], writer.Paths);
    }

    [Fact]
    public void Find_ReloadBetweenKeystrokes_KeepsTypingInTheQueryAndTheNewFileClean()
    {
        var data = new Builder().WithFile("a", "original");
        var writer = new DelayedWriter();
        using var session = new ReadingSession(".", data, writer, clock: writer);
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("local ");
        session.SaveActive();
        writer.Pending.SetResult(new(Error: SaveError.Conflict));
        session.UpdateReads();
        data.DelayReload("a");
        window.Handle(Key(ConsoleKey.R, ConsoleModifiers.Control));
        window.Render(80, 8);
        window.Handle(Key(ConsoleKey.Enter));
        window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control));
        window.Handle(new('h', ConsoleKey.H, false, false, false));
        window.Handle(new('t', ConsoleKey.T, false, false, false));
        window.Handle(Key(ConsoleKey.LeftArrow));
        Assert.Contains("ht", window.Render(80, 8));

        data.Pending.SetResult(new(["external"], Version: "new"));
        session.UpdateReads();
        window.Handle(new('i', ConsoleKey.I, false, false, false));
        writer.Milliseconds += 1000;
        session.UpdateReads();

        Assert.Equal("hit", session.Search!.Query);
        Assert.Equal(2, session.Search.Caret);
        window.Handle(Key(ConsoleKey.Escape));
        Assert.Equal("external", session.Editor!.Content!.Lines[0]);
        Assert.False(session.Editor.IsModified);
        Assert.False(session.Undo());
        Assert.False(session.Undo(redo: true));
        Assert.Equal(["a"], writer.Paths);
    }

    [Fact]
    public async Task Find_ConflictCopyShortcutCopiesTheVisibleSelectionWithoutClosingFind()
    {
        using var session = Prepare(new Builder().WithFile("a", "xyz"));
        session.OpenSelected();
        session.MoveCaret(new(0, 1), true);
        session.Editor!.SaveError = SaveError.Conflict;
        var clipboard = new Clipboard { Text = "old" };
        var window = new MainWindow(session, clipboard);
        window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control));
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        session.InsertSearchText("qq");
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var frame = window.Render(120, 12);
        Assert.Contains("Ctrl+C copy", frame);
        Assert.Contains(TerminalTheme.Selection + "x", frame);
        window.Handle(Key(ConsoleKey.C, ConsoleModifiers.Control));

        Assert.Equal("x", clipboard.Text);
        Assert.Equal("xqq", session.Search!.Query);
        Assert.Equal("x", session.Editor.SelectedText);
        Assert.False(session.Editor.IsModified);
    }

    [Theory]
    [InlineData(40, "a❤", "a❤️")]
    [InlineData(40, "a1", "a1️⃣")]
    [InlineData(5000, "a1", "a1️⃣")]
    public async Task Find_ShowsTheWholeFinalGraphemeAtTheRightEdge(int prefix, string query, string match)
    {
        using var session = Prepare(new Builder().WithFile("a", new string('x', prefix) + match + " tail"));
        session.OpenSelected();
        session.OpenSearch();
        session.InsertSearchText(query);
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var frame = new MainWindow(session).Render(32, 4);

        Assert.Contains(TerminalTheme.CurrentMatch + match + TerminalTheme.Background, frame);
        Assert.Equal(query, session.Search!.Query);
        Assert.Equal(new TextPosition(0, prefix), session.Search.Current);
    }

    [Fact]
    public async Task Find_LeadingCombiningMarkHasAVisibleBaseOnlyInTheField()
    {
        using var session = Prepare(new Builder().WithFile("a", "e\u0301"));
        session.OpenSelected();
        session.OpenSearch();
        session.InsertSearchText("\u0301");
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var window = new MainWindow(session);
        var frame = window.Render(32, 4);

        Assert.Contains(TerminalTheme.CurrentMatch + "e\u0301", frame);
        Assert.Contains(TerminalTheme.Text + "◌\u0301", frame);
        Assert.Contains("\e[3;8H\e[?25h", frame);
        Assert.Equal("\u0301", session.Search!.Query);
        Assert.Equal(new TextPosition(0, 1), session.Search.Current);
        window.Handle(Key(ConsoleKey.Home));
        Assert.Contains("\e[3;7H\e[?25h", window.Render(32, 4));
        window.Handle(Key(ConsoleKey.Delete));
        Assert.Empty(session.Search.Query);
        Assert.DoesNotContain("◌", window.Render(32, 4));
    }

    [Fact]
    public void Find_EditsGraphemesAndRejectsBadPasteWithoutEditingDocument()
    {
        var clipboard = new Clipboard();
        using var session = Prepare(new Builder().WithFile("a", "original"));
        session.OpenSelected();
        session.Insert("change");
        var window = new MainWindow(session, clipboard);
        var paste = Key(ConsoleKey.V, ConsoleModifiers.Control);
        window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control));
        window.Handle(paste);
        Assert.Contains("Cannot read text", window.Render(80, 6));
        clipboard.Text = "bad\r\npaste";
        window.Handle(paste);
        Assert.Contains("one line only", window.Render(80, 6));
        Assert.Empty(session.Search!.Query);
        foreach (var c in "Я👩‍💻e\u0301")
            window.Handle(new(c, ConsoleKey.A, false, false, false));
        window.Handle(Key(ConsoleKey.LeftArrow));
        window.Handle(Key(ConsoleKey.Backspace));
        window.Handle(Key(ConsoleKey.Home));
        window.Handle(Key(ConsoleKey.RightArrow));
        window.Handle(Key(ConsoleKey.Delete));
        window.Handle(Key(ConsoleKey.Spacebar));
        window.Handle(Key(ConsoleKey.Home));
        window.Handle(new('@', ConsoleKey.Q, false, true, true));
        window.Handle(Key(ConsoleKey.End));
        window.HandleRepeated(new('x', ConsoleKey.X, false, false, false), 3);
        window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control));
        window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control | ConsoleModifiers.Shift));
        Assert.Equal("@Я xxx", session.Search.Query);
        Assert.Equal(6, session.Search.Caret);
        Assert.Equal("changeoriginal", session.Editor!.Content!.Lines[0]);
        window.Handle(Key(ConsoleKey.Q, ConsoleModifiers.Control));
        Assert.Null(session.Search);
        Assert.NotNull(session.ClosePrompt);
        Assert.False(window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control)));
    }

    [Fact]
    public async Task Find_ScrollsBothAxesAndRestoresAfterResizeAndTabSwitch()
    {
        var query = new string('界', 10) + "xyz";
        using var session = Prepare(new Builder().WithFile("a", "first").WithFile("b", "first", "", "\t" + new string('a', 60) + query));
        session.MoveSelection(1);
        session.OpenSelected();
        session.UpdateReads();
        var window = new MainWindow(session, new Clipboard { Text = query });
        window.Render(31, 4);
        Assert.False(window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control)));
        window.Render(32, 4);
        window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control));
        window.Handle(Key(ConsoleKey.V, ConsoleModifiers.Control));
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var narrow = window.Render(32, 4);
        Assert.Contains("xyz", narrow);
        Assert.Contains("1/1", narrow);
        Assert.Equal((2, 64), (session.FirstLine, session.FirstColumn));
        Assert.Contains(TerminalTheme.CurrentMatch + query, window.Render(80, 8));
        Assert.Empty(window.Render(80, 8));
        window.Handle(Key(ConsoleKey.LeftArrow, ConsoleModifiers.Control | ConsoleModifiers.Alt));
        var switched = window.Render(80, 8);
        Assert.Null(session.Search);
        Assert.Contains("└", switched);
        Assert.DoesNotContain(TerminalTheme.CurrentMatch, switched);
        Assert.Equal(default, session.Editor!.Caret);
    }

    [Fact]
    public async Task Find_LateSyntaxColorsPreserveCurrentMatchAndDoNotRestartSearch()
    {
        var data = new Builder().WithFile("a.cs", "int x = 1;");
        using var session = new ReadingSession(".", data, highlighter: new CSharpHighlighter());
        session.UpdateReads();
        session.OpenSelected();
        session.OpenSearch();
        session.InsertSearchText("int");
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var matches = session.Search!.Matches;
        var window = new MainWindow(session);
        Assert.Contains(TerminalTheme.CurrentMatch + "int", window.Render(80, 5));
        await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
        session.UpdateReads();
        var colored = window.Render(80, 5);
        Assert.Contains(TerminalTheme.Foreground(HighlightKind.Keyword) + TerminalTheme.CurrentMatch + "int", colored);
        Assert.Same(matches, session.Search.Matches);
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public async Task Find_OnePasteRemainsOneUndoAfterNavigatingOffScreen()
    {
        using var session = Prepare(new Builder().WithFile("a", "base"));
        session.OpenSelected();
        var clipboard = new Clipboard { Text = "oneId" + new string('\n', 80) + "OneId" };
        var window = new MainWindow(session, clipboard);
        var paste = Key(ConsoleKey.V, ConsoleModifiers.Control);
        window.Render(64, 6);
        window.Handle(paste);
        clipboard.Text = "oneId";
        async Task<string> FindAsync()
        {
            window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control));
            window.Handle(paste);
            await session.PendingRead!.WaitAsync(TimeSpan.FromSeconds(5));
            session.UpdateReads();
            return window.Render(64, 6);
        }

        Assert.Contains("1/2", await FindAsync());
        window.Handle(Key(ConsoleKey.F3));
        Assert.Contains(TerminalTheme.CurrentMatch + "OneId", window.Render(64, 6));
        Assert.True(session.FirstLine > 0);
        window.Handle(Key(ConsoleKey.Enter, ConsoleModifiers.Shift));
        window.Handle(Key(ConsoleKey.Escape));
        Assert.Equal(default, session.Editor!.Caret);
        window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control));
        Assert.Contains("0/0", await FindAsync());
        Assert.Equal("base", Assert.Single(session.Editor.Content!.Lines));
        window.Handle(Key(ConsoleKey.Escape));
        window.Handle(Key(ConsoleKey.Z, ConsoleModifiers.Control | ConsoleModifiers.Shift));
        Assert.Contains("1/2", await FindAsync());
        Assert.True(session.Editor.IsModified);
    }

    [Fact]
    public void Changes_KeysFocusAndResize_PreservePreviewAndUpdateOnlyLeftPane()
    {
        var data = new Builder().WithDirectory("src").WithFile("a.txt", "document body");
        var git = new ControlledGit();
        using var session = new ReadingSession(".", data, git: git);
        session.UpdateReads();
        var window = new MainWindow(session);
        git.Finish("", new GitChange("src/a.txt", 'M', 'M'));
        session.UpdateReads();
        Assert.Contains(TerminalTheme.GitColor('M') + " ▸ src", window.Render(140, 10));
        window.Handle(Key(ConsoleKey.Spacebar));
        var preview = session.Preview;
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        var frame = window.Render(140, 10);
        Assert.Contains("Git Changes   Alt+2", frame);
        Assert.Contains("▾ Changes (1)", frame);
        Assert.Contains(TerminalTheme.Cursor.Start + "   a.txt", frame);
        Assert.Contains("F4 Edit", frame);
        Assert.Contains(TerminalTheme.GitColor('M') + "src/a.txt", frame);
        Assert.False(window.Handle(Key(ConsoleKey.Spacebar)));
        Assert.Same(preview, session.Preview);
        git.Fail();
        session.UpdateReads();
        var stale = window.Render(140, 10);
        Assert.Contains("Stale", stale);
        Assert.DoesNotContain("document body", stale);
        window.Handle(Key(ConsoleKey.LeftArrow));
        Assert.Contains(TerminalTheme.Cursor.Start + "▾ Changes", window.Render(140, 10));
        window.Handle(Key(ConsoleKey.LeftArrow));
        Assert.Contains("▸ Changes", window.Render(140, 10));
        window.Handle(Key(ConsoleKey.RightArrow));
        window.Handle(Key(ConsoleKey.RightArrow));
        Assert.Contains(TerminalTheme.Cursor.Start, window.Render(32, 4));
        window.Handle(Key(ConsoleKey.Escape));
        Assert.Same(preview, session.Preview);
        Assert.Equal(SessionFocus.Tree, session.Focus);
        Assert.Contains("Space Preview", window.Render(140, 10));
    }

    [Fact]
    public void Changes_OpenReuseAndReveal_RestoresTreeAndClearsHints()
    {
        var data = new Builder().WithFile("a.txt", "text");
        var git = new ControlledGit();
        using var session = new ReadingSession(".", data, settings: new(false), git: git);
        session.UpdateReads();
        git.Finish("", new GitChange("a.txt", '.', 'M'));
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        session.Insert("edited");
        window.Handle(Key(ConsoleKey.F, ConsoleModifiers.Control));
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        Assert.Null(session.Search);
        Assert.Contains(TerminalTheme.Cursor.Start + "  *a.txt", window.Render(140, 8));
        window.Handle(Key(ConsoleKey.F4));
        session.UpdateReads();
        Assert.Contains(TerminalTheme.InactiveCursor.Start + "  *a.txt", window.Render(140, 8));
        Assert.Same(Assert.Single(session.Tabs), session.Editor);
        window.Handle(Key(ConsoleKey.F1, ConsoleModifiers.Alt));
        session.UpdateReads();
        Assert.False(session.ShowingChanges);
        Assert.Contains("Space Preview", window.Render(140, 8));
    }

    [Fact]
    public void Changes_PageKeysMoveByVisibleRowsAndRespectCollapsedGroupsAndResize()
    {
        var git = new ControlledGit();
        using var session = new ReadingSession(".", new Builder().WithFile("doc", "body"), git: git);
        session.UpdateReads();
        git.Finish("", new("a", 'A', '.'), new("b", '.', 'M'), new("c", '.', '?'), new("d", '.', '?'), new("e", '.', '?'));
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Spacebar));
        var preview = session.Preview;
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        window.Render(140, 7);

        // Three list rows fit below the branch, including the Unversioned Files heading.
        Assert.True(window.Handle(Key(ConsoleKey.PageDown)));
        Assert.Equal("c", session.Changes.Selected!.Change.Path);
        Assert.DoesNotContain("body", window.Render(140, 7));
        Assert.True(window.Handle(Key(ConsoleKey.PageDown)));
        Assert.Equal("e", session.Changes.Selected!.Change.Path);
        Assert.False(window.Handle(Key(ConsoleKey.PageDown)));
        Assert.True(window.Handle(Key(ConsoleKey.PageUp)));
        Assert.Equal(GitGroup.Unversioned, session.Changes.Row(session.Changes.SelectedIndex).Group);
        Assert.Null(session.Changes.Selected);
        window.Handle(Key(ConsoleKey.LeftArrow));
        Assert.True(window.Handle(Key(ConsoleKey.PageUp)));
        Assert.Equal(0, session.Changes.SelectedIndex);
        Assert.False(window.Handle(Key(ConsoleKey.PageUp)));

        window.Render(140, 4);
        Assert.True(window.Handle(Key(ConsoleKey.PageDown)));
        Assert.Equal("a", session.Changes.Selected!.Change.Path);
        window.Render(140, 10);
        Assert.True(window.Handle(Key(ConsoleKey.PageDown)));
        Assert.Equal(3, session.Changes.SelectedIndex);
        Assert.Null(session.Changes.Selected);
        Assert.Same(preview, session.Preview);
        Assert.Equal("doc", session.Selected!.Name);
    }

    [Fact]
    public void Changes_HomeAndEnd_SkipCollapsedFilesAndCancelPendingOpen()
    {
        var data = new Builder { PendingCheck = new() };
        for (var i = 1; i <= 30; i++)
            data.WithFile($"file-{i:D2}", "text");
        var git = new ControlledGit();
        using var session = new ReadingSession(".", data, git: git);
        session.UpdateReads();
        git.Finish("", session.TreeRows.Select(row => new GitChange(row.Entry.Name, '.', 'M'))
            .Append(new("last", '.', '?')).ToArray());
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Render(140, 7);
        window.Handle(Key(ConsoleKey.Spacebar));
        var preview = session.Preview;
        Assert.True(window.Handle(Key(ConsoleKey.End)));
        Assert.Equal("file-30", session.Selected!.Name);
        Assert.Contains("file-30", window.Render(140, 7));
        Assert.False(window.Handle(Key(ConsoleKey.End)));
        Assert.True(window.Handle(Key(ConsoleKey.Home)));
        Assert.Equal("file-01", session.Selected!.Name);
        Assert.False(window.Handle(Key(ConsoleKey.Home)));

        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        window.Handle(Key(ConsoleKey.F4));
        Assert.True(window.Handle(Key(ConsoleKey.End)));
        Assert.True(data.LastCheckToken.IsCancellationRequested);
        Assert.Equal("last", session.Changes.Selected!.Change.Path);
        Assert.False(window.Handle(Key(ConsoleKey.End)));
        window.Handle(Key(ConsoleKey.F4));
        Assert.True(window.Handle(Key(ConsoleKey.Home)));
        Assert.True(data.LastCheckToken.IsCancellationRequested);
        window.Handle(Key(ConsoleKey.End));
        window.Handle(Key(ConsoleKey.LeftArrow));
        window.Handle(Key(ConsoleKey.LeftArrow));
        Assert.True(window.Handle(Key(ConsoleKey.Home)));
        Assert.Equal(0, session.Changes.SelectedIndex);
        Assert.Contains(TerminalTheme.Cursor.Start + "▾ Changes", window.Render(140, 7));
        Assert.False(window.Handle(Key(ConsoleKey.Home)));
        window.Handle(Key(ConsoleKey.DownArrow));
        data.PendingCheck.SetResult(null);
        session.UpdateReads();
        Assert.Equal(SessionFocus.Changes, session.Focus);
        Assert.True(window.Handle(Key(ConsoleKey.End)));
        Assert.Contains(TerminalTheme.Cursor.Start + "▸ Unversioned Files", window.Render(140, 7));
        Assert.Same(preview, session.Preview);
    }

    [Fact]
    public void HomeAndEnd_EmptyTreeAndList_KeepSelectionEmpty()
    {
        using var session = Prepare(new Builder());
        var window = new MainWindow(session);
        Assert.False(window.Handle(Key(ConsoleKey.Home)));
        Assert.False(window.Handle(Key(ConsoleKey.End)));
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        Assert.False(window.Handle(Key(ConsoleKey.Home)));
        Assert.False(window.Handle(Key(ConsoleKey.End)));
        Assert.Equal(-1, session.SelectedIndex);
        Assert.Equal(-1, session.Changes.SelectedIndex);
    }

    [Theory]
    [InlineData(32)]
    [InlineData(140)]
    public void Changes_MinimumHeight_TitleShowsStaleUntilRecovery(int width)
    {
        var git = new ControlledGit();
        using var session = new ReadingSession(".", new Builder(), git: git);
        session.UpdateReads();
        git.Finish("", new GitChange("x", '.', 'M'));
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        window.Render(width, 4);
        git.Fail();
        session.UpdateReads();
        Assert.Contains("Stale", window.Render(width, 4));
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        git.Finish("", new GitChange("x", '.', 'M'));
        session.UpdateReads();
        var recovered = window.Render(width, 4);
        Assert.Contains("Git", recovered);
        Assert.DoesNotContain("Stale", recovered);
    }

    [Theory]
    [InlineData(94)]
    [InlineData(95)]
    [InlineData(220)]
    public void Changes_FooterPreservesPathAndRedrawsBothSlotsOnFocusChange(int width)
    {
        const string path = "src/feature/invoices/MyOtherTestFile.cs";
        var git = new ControlledGit();
        using var session = new ReadingSession(".", new Builder().WithFile("a.txt", "text"), git: git);
        session.UpdateReads();
        git.Finish("", new GitChange(path, '.', 'M'));
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Render(width, 8);
        for (var i = 0; i < 2; i++)
        {
            window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
            var changes = window.Render(width, 8);
            Assert.Contains($"\e[8;2H\e[{width - 2}X", changes);
            Assert.Contains(TerminalTheme.GitColor('M') + path, changes);
            Assert.Contains("F4 Edit", changes);
            window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
            var tree = window.Render(width, 8);
            Assert.Contains($"\e[8;2H\e[{width - 2}X", tree);
            Assert.Contains("Ctrl+Q Quit", tree);
        }
    }

    [Fact]
    public void Changes_WiderFooter_NeverShowsLessOfThePath()
    {
        var git = new ControlledGit();
        using var session = new ReadingSession(".", new Builder(), git: git);
        session.UpdateReads();
        git.Finish("", new GitChange(new string('x', 120), '.', 'M'));
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        var previous = 0;
        for (var width = 32; width <= 180; width++)
        {
            var frame = window.Render(width, 8);
            var footer = frame[frame.LastIndexOf("\e[8;2H", StringComparison.Ordinal)..];
            var visible = footer.Count(c => c == 'x');
            Assert.True(visible >= previous, $"Path shortened at width {width}");
            previous = visible;
        }
        Assert.Equal(120, previous);
    }

    [Fact]
    public void Changes_UsesColorForAddedAndModifiedFilesAndKeepsOtherMarkers()
    {
        var git = new ControlledGit();
        using var session = new ReadingSession(".", new Builder(), git: git);
        session.UpdateReads();
        git.Finish("", new("added", 'A', '.'), new("changed", '.', 'M'), new("deleted", '.', 'D'),
            new("new", 'R', 'M', "old"), new("untracked", '.', '?'), new("conflict", 'A', 'A', Conflict: true));
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        var frame = window.Render(140, 16);
        Assert.Contains(TerminalTheme.Cursor.Start + "   added", frame);
        Assert.Contains(TerminalTheme.GitColor('A') + "added", frame);
        Assert.Contains(TerminalTheme.GitColor('M') + "    changed", frame);
        Assert.Contains(" D deleted", frame);
        Assert.Contains("R  old → new", frame);
        Assert.Contains("? untracked", frame);
        Assert.Contains("!  conflict", frame);
        window.Handle(Key(ConsoleKey.DownArrow));
        Assert.Contains(TerminalTheme.GitColor('A') + "    added", window.Render(140, 16));
    }

    [Fact]
    public void Changes_LongUnicodePath_ShowsEndInNarrowFooterAndRestoresListScroll()
    {
        var git = new ControlledGit();
        using var session = new ReadingSession(".", new Builder(), git: git);
        session.UpdateReads();
        git.Finish("", Enumerable.Range(1, 20).Select(i => new GitChange($"src/{new string('界', 30)}/файл-{i:D2}", '.', '?')).ToArray());
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        window.HandleRepeated(Key(ConsoleKey.DownArrow), 15);
        var frame = window.Render(48, 7);
        Assert.Contains("файл-16", frame);
        window.Render(90, 7);
        window.Handle(Key(ConsoleKey.D1, ConsoleModifiers.Alt));
        window.Render(90, 7);
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        Assert.Contains("файл-14", window.Render(90, 7));
    }

    [Fact]
    public void Changes_ReturnToEditorThenCloseLastTab_KeepsVisiblePaneFocused()
    {
        using var session = Prepare(new Builder().WithFile("a.txt", "text"));
        var window = new MainWindow(session);
        window.Handle(Key(ConsoleKey.Enter));
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        Assert.Contains("Git unavailable.", window.Render(140, 10));
        window.Handle(Key(ConsoleKey.Escape));
        Assert.Equal(SessionFocus.Document, session.Focus);
        Assert.False(session.ShowingChanges);
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        window.Handle(Key(ConsoleKey.W, ConsoleModifiers.Alt));
        Assert.Null(session.ActiveTab);
        Assert.Equal(SessionFocus.Changes, session.Focus);
        window.Handle(Key(ConsoleKey.Escape));
        Assert.Equal(SessionFocus.Tree, session.Focus);
    }

    [Fact]
    public async Task Changes_RefreshDoesNotRestartHighlightingOrRedrawCode()
    {
        using var parser = new RecordingParser();
        var git = new ControlledGit();
        var data = new Builder().WithFile("a.cs", "class Sample {}");
        using var session = new ReadingSession(".", data, highlighter: new CSharpHighlighter(parser), git: git);
        session.UpdateReads();
        git.Finish("", new GitChange("a.cs", '.', 'M'));
        session.UpdateReads();
        var window = new MainWindow(session);
        window.Render(140, 10);
        await session.PendingRead!.WaitAsync(RecordingParser.Timeout);
        session.UpdateReads();
        window.Handle(Key(ConsoleKey.D2, ConsoleModifiers.Alt));
        window.Render(140, 10);
        git.Finish("", new GitChange("new.cs", '.', '?'));
        session.UpdateReads();
        var frame = window.Render(140, 10);
        Assert.Contains("Unversioned Files", frame);
        Assert.DoesNotContain("Sample", frame);
        Assert.Equal(1, parser.Started);
        Assert.Null(session.PendingRead);
    }

    private static ReadingSession Prepare(Builder data)
    {
        var session = new ReadingSession(".", data, settings: new(false));
        session.UpdateReads();
        return session;
    }

    private sealed class Builder : IProjectReader
    {
        private readonly List<ProjectEntry> _rootEntries = [];
        private readonly Dictionary<string, Task<FilePreview>> _files = [];
        private readonly Dictionary<string, Task<DirectoryListing>> _directories = [];
        private string? _requestedFile;

        public TaskCompletionSource<FilePreview> Pending { get; } = new();
        public Func<string, string>? ResolvePath { get; set; }
        public Func<string, string>? CreatePathResolver(CancellationToken token) => ResolvePath;

        public Builder WithRequestedFile(string name)
        {
            _requestedFile = name;
            return this;
        }

        public Builder WithDirectory(string name)
        {
            _rootEntries.Add(new ProjectEntry(name, name, true));
            return this;
        }

        public Builder WithChildren(string dir, params string[] fileNames)
        {
            var entries = fileNames.Select(name => new ProjectEntry(name, $"{dir}/{name}", false)).ToArray();
            _directories[dir] = Task.FromResult(new DirectoryListing(dir, entries));
            foreach (var entry in entries)
                _files[entry.Path] = Task.FromResult(new FilePreview([entry.Name], Version: "loaded"));
            return this;
        }

        public Builder WithDirectoryChildren(string dir, string[] subDirectories, string[] fileNames)
        {
            var entries = subDirectories.Select(name => new ProjectEntry(name, name, true))
                .Concat(fileNames.Select(name => new ProjectEntry(name, $"{dir}/{name}", false)))
                .ToArray();
            _directories[dir] = Task.FromResult(new DirectoryListing(dir, entries));
            foreach (var name in fileNames)
                _files[$"{dir}/{name}"] = Task.FromResult(new FilePreview([name], Version: "loaded"));
            return this;
        }

        public Builder WithDirectoryError(string dir, ReadError error)
        {
            _directories[dir] = Task.FromResult(new DirectoryListing(dir, [], Error: error));
            return this;
        }

        public Builder WithFile(string name, params string[] lines)
        {
            _rootEntries.Add(new ProjectEntry(name, name, false));
            _files.Add(name, Task.FromResult(new FilePreview(lines, Version: "loaded")));
            return this;
        }

        public Builder WithLines(string name, IReadOnlyList<string> lines)
        {
            _rootEntries.Add(new ProjectEntry(name, name, false));
            _files.Add(name, Task.FromResult(new FilePreview(lines, Version: "loaded")));
            return this;
        }

        public Builder WithPendingFile(string name)
        {
            _rootEntries.Add(new ProjectEntry(name, name, false));
            _files.Add(name, Pending.Task);
            return this;
        }

        public void DelayReload(string name) => _files[name] = Pending.Task;

        public Task<DirectoryListing> ReadDirectoryAsync(string startPath, CancellationToken token)
        {
            if (startPath == ".")
                return Task.FromResult(new DirectoryListing(startPath, _rootEntries, _requestedFile));

            return _directories.TryGetValue(startPath, out var task)
                ? task
                : Task.FromResult(new DirectoryListing(startPath, []));
        }

        public ReadError? CheckError { get; set; }
        public TaskCompletionSource<ReadError?>? PendingCheck { get; set; }
        public CancellationToken LastCheckToken { get; private set; }

        public Task<ReadError?> CheckFileAsync(string path, CancellationToken token)
        {
            LastCheckToken = token;
            return PendingCheck?.Task ?? Task.FromResult(CheckError);
        }

        public Task<FilePreview> ReadFileAsync(string path, CancellationToken token) => _files[path];
    }

    private sealed class SparseLines(int count, string firstLine) : IReadOnlyList<string>
    {
        public int Count => count;
        public string this[int index] => index == 0 ? firstLine : "";

        public IEnumerator<string> GetEnumerator()
        {
            for (var i = 0; i < count; i++)
                yield return this[i];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
