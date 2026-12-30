using System.Text;
using Paelyx.Revi.Application;
using Paelyx.Revi.FileSystem;
using Xunit;

namespace Paelyx.Revi.IntegrationTests;

public sealed class ReadingSessionIntegrationTests
{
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
