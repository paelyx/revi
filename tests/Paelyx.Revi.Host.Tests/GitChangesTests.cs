using Paelyx.Revi.Application;
using Paelyx.Revi.Git;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class GitChangesTests
{
    private const string Headers = "# branch.oid (initial)\0# branch.head main\0";

    [Fact]
    public void Parse_PreservesPathsAndBothStatuses()
    {
        var result = Porcelain.Parse("repo", 4, Headers +
            "1 MM N... a b c d e  text.txt \0" +
            "2 RM N... a b c d e R100 to/new name\0from/старое имя\0" +
            "u UU N... a b c d e f g src/c\0? src/sub/new\0! cache/\0");

        var snapshot = Assert.IsType<GitSnapshot>(result.Snapshot);
        Assert.Equal("main", snapshot.Branch);
        Assert.Null(snapshot.Head);
        Assert.Equal(4, snapshot.Count);
        Assert.Equal([new GitChange(" text.txt ", 'M', 'M'), new("to/new name", 'R', 'M', "from/старое имя")],
            snapshot.Files(GitGroup.Changes).Select(item => item.Change));
        Assert.Equal("from/старое имя → to/new name", snapshot.Files(GitGroup.Changes)[1].Label);
        Assert.Equal("src/c", Assert.Single(snapshot.Files(GitGroup.Conflicts)).Change.Path);
        Assert.Equal('!', snapshot.Marker(Path.Combine("repo", "src")));
        Assert.Equal('.', snapshot.Marker(Path.Combine("repo", "src2")));
        Assert.Equal('I', snapshot.Marker(Path.Combine("repo", "cache", "deep", "x")));
        Assert.Equal('R', snapshot.Marker(Path.Combine("repo", "from")));
        Assert.Equal('R', snapshot.Marker(Path.Combine("repo", "to")));
    }

    [Theory]
    [InlineData("")]
    [InlineData("# branch.head main\0")]
    [InlineData(Headers + "1 M. truncated\0")]
    [InlineData(Headers + "2 R. N... a b c d e R100 new\0")]
    [InlineData(Headers + "? file")]
    [InlineData(Headers + "? ../file\0")]
    public void Parse_IncompleteOrInvalid_RejectsSnapshot(string output) =>
        Assert.Throws<InvalidDataException>(() => Porcelain.Parse("repo", 1, output));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Parse_StagedDeletionAndNewFile_CountOnce(bool trackedFirst)
    {
        const string deleted = "1 D. N... a b c d e same\0";
        const string untracked = "? same\0";
        var snapshot = Porcelain.Parse("repo", 1, Headers + (trackedFirst ? deleted + untracked : untracked + deleted)).Snapshot!;
        Assert.Equal(1, snapshot.Count);
        Assert.Equal(new GitChange("same", 'D', '?'), Assert.Single(snapshot.Files(GitGroup.Changes)).Change);
    }

    [Fact]
    public void Parse_PreservesDistinctPathsInCaseSensitiveDirectories()
    {
        var snapshot = Porcelain.Parse("repo", 1, Headers + "1 .M N... a b c d e Src/a.txt\0? src/a.txt\0").Snapshot!;
        Assert.Equal(2, snapshot.Count);
        Assert.Equal('M', snapshot.Marker(Path.Combine("repo", "Src", "a.txt")));
        Assert.Equal('?', snapshot.Marker(Path.Combine("repo", "src", "a.txt")));
    }

    [Fact]
    public void Apply_TracksMovedFileAndKeepsCollapsedGroups()
    {
        var list = new GitChanges();
        list.Apply(Status(new("a/src/x", '.', 'M'), new("b/src/x", '.', 'M'), new("c/x", '.', 'M'), new("d", '.', '?')));
        Assert.Equal(["a/src/x", "b/src/x", "c/x"], list.Snapshot!.Files(GitGroup.Changes).Select(file => file.Label));
        Assert.True(list.Move(1));
        list.Apply(Status(new("0", '.', 'M'), new("b/src/x", '.', '?')));
        Assert.Equal("b/src/x", list.Selected!.Change.Path);
        list.Apply(Status(new("new", 'R', '.', "b/src/x"), new("other", '.', '?')));
        Assert.Equal("new", list.Selected!.Change.Path);
        Assert.True(list.Navigate(false));
        Assert.Null(list.Selected);
        Assert.True(list.Navigate(false));
        list.Apply(Status(new("new", '.', 'M'), new("other", '.', '?')));
        Assert.Equal(3, list.RowCount);
        Assert.Equal(0, list.SelectedIndex);
        Assert.True(list.Navigate(true));
        Assert.True(list.Navigate(true));
        Assert.Equal("new", list.Selected!.Change.Path);
        list.Apply(Status(new GitChange("remaining", '.', '?')));
        Assert.Equal("remaining", list.Selected!.Change.Path);
    }

    [Fact]
    public void Parse_UsesPathResolverForWorkingPathsAndMarkersWhileKeepingGitKey()
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["repo"] = "Repo",
            [Path.Combine("Repo", "src", "readme.txt")] = Path.Combine("Repo", "Src", "Readme.txt"),
            [Path.Combine("Repo", "cache")] = Path.Combine("Repo", "Cache")
        };
        var snapshot = Porcelain.Parse("repo", 1, Headers + "1 .M N... a b c d e src/readme.txt\0! cache/\0",
            path => map.GetValueOrDefault(path, path)).Snapshot!;

        var file = Assert.Single(snapshot.Files(GitGroup.Changes));
        Assert.Equal("Repo", snapshot.Root);
        Assert.Equal("Repo", file.Root);
        Assert.Equal("src/readme.txt", file.Change.Path);
        Assert.Equal(Path.Combine("Repo", "Src", "Readme.txt"), file.FullPath);
        Assert.Equal('M', snapshot.Marker(Path.Combine("Repo", "Src", "Readme.txt")));
        Assert.Equal('M', snapshot.Marker(Path.Combine("Repo", "Src")));
        Assert.Equal('I', snapshot.Marker(Path.Combine("Repo", "Cache", "nested")));
    }

    [Fact]
    public void Apply_FailureInDifferentRepository_ClearsStaleSnapshotAndSelection()
    {
        var list = new GitChanges();
        list.Apply(new(GitState.Ready, new("parent", 1, "parent", null, [new("other.txt", '.', 'M')]), "parent"));
        Assert.Equal("other.txt", list.Selected!.Change.Path);

        list.Apply(new(GitState.Failed, Root: "parent"));
        Assert.True(list.IsStale);
        Assert.Equal("other.txt", list.Selected!.Change.Path);

        list.Apply(new(GitState.Failed, Root: "child"));
        Assert.Equal(GitState.Failed, list.State);
        Assert.False(list.IsStale);
        Assert.Null(list.Snapshot);
        Assert.Null(list.Selected);
        Assert.Equal(0, list.RowCount);

        list.Apply(new(GitState.Ready, new("child", 2, "child", null, [new("a.txt", 'A', '.')]), "child"));
        Assert.Equal("a.txt", list.Selected!.Change.Path);
    }

    [Fact]
    public void Parse_UntrackedFilesResolveOnlyParentDirectoryWhileTrackedAndCombinedResolveLeaf()
    {
        var calls = new List<string>();
        var map = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["repo"] = "Repo",
            [Path.Combine("Repo", "src")] = Path.Combine("Repo", "Src"),
            [Path.Combine("Repo", "src", "tracked.txt")] = Path.Combine("Repo", "Src", "Tracked.txt"),
            [Path.Combine("Repo", "src", "same.txt")] = Path.Combine("Repo", "Src", "Same.txt"),
            [Path.Combine("Repo", "src", "to.txt")] = Path.Combine("Repo", "Src", "To.txt"),
            [Path.Combine("Repo", "src", "from.txt")] = Path.Combine("Repo", "Src", "From.txt")
        };
        string Resolve(string path)
        {
            calls.Add(path);
            return map.GetValueOrDefault(path, path);
        }

        var snapshot = Porcelain.Parse("repo", 1, Headers +
            "? top.txt\0" +
            "? src/NewFile.TXT\0" +
            "1 .M N... a b c d e src/tracked.txt\0" +
            "1 D. N... a b c d e src/same.txt\0? src/same.txt\0" +
            "2 R. N... a b c d e R100 src/to.txt\0src/from.txt\0",
            Resolve).Snapshot!;

        Assert.DoesNotContain(Path.Combine("Repo", "top.txt"), calls);
        Assert.DoesNotContain(Path.Combine("Repo", "src", "NewFile.TXT"), calls);
        Assert.Contains(Path.Combine("Repo", "src"), calls);
        Assert.Contains(Path.Combine("Repo", "src", "tracked.txt"), calls);
        Assert.Contains(Path.Combine("Repo", "src", "same.txt"), calls);
        Assert.Contains(Path.Combine("Repo", "src", "to.txt"), calls);
        Assert.Contains(Path.Combine("Repo", "src", "from.txt"), calls);
        Assert.Equal([Path.Combine("Repo", "Src", "NewFile.TXT"), Path.Combine("Repo", "top.txt")],
            snapshot.Files(GitGroup.Unversioned).Select(file => file.FullPath));
        Assert.Equal([Path.Combine("Repo", "Src", "Same.txt"), Path.Combine("Repo", "Src", "To.txt"), Path.Combine("Repo", "Src", "Tracked.txt")],
            snapshot.Files(GitGroup.Changes).Select(file => file.FullPath));
        Assert.Equal('?', snapshot.Marker(Path.Combine("Repo", "Src", "NewFile.TXT")));
    }

    private static GitStatus Status(params GitChange[] changes) => new(GitState.Ready, new("repo", 1, "main", null, changes));
}
