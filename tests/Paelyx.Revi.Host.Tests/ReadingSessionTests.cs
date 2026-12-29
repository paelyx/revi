using Paelyx.Revi.Application;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class ReadingSessionTests
{
    [Theory]
    [InlineData(null, "readme.MD")]
    [InlineData("A.cs", "A.cs")]
    [InlineData("a.cs", "A.cs")]
    public void Start_SelectsRequestedFileOrReadme(string? requested, string expected)
    {
        var data = new Builder().WithDirectory("src").WithFiles("A.cs", "readme.MD").WithRequestedFile(requested);
        using var session = Prepare(data);

        Assert.Equal(expected, session.Selected?.Name);
    }

    [Theory]
    [InlineData("foo.cs", "foo.cs")]
    [InlineData("Foo.cs", "Foo.cs")]
    public void Start_WhenNamesDifferOnlyByCase_PrefersExactMatch(string requested, string expected)
    {
        var data = new Builder().WithFiles("Foo.cs", "foo.cs").WithRequestedFile(requested);
        using var session = Prepare(data);

        Assert.Equal(expected, session.Selected?.Name);
    }

    [Fact]
    public void Start_WithoutReadme_SelectsFirstFile()
    {
        var data = new Builder().WithDirectory("src").WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);

        Assert.Equal("A.cs", session.Selected?.Name);
    }

    [Fact]
    public void Start_WithoutFiles_SkipsPreview()
    {
        var data = new Builder().WithDirectory("src");
        using var session = Prepare(data);

        Assert.Null(session.Selected);
        Assert.Empty(data.Reads);
    }

    [Fact]
    public void PendingRead_FollowsOnlyTheCurrentRequestUntilItsResultIsApplied()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);
        Assert.Same(data.Reads[0].Source.Task, session.PendingRead);

        session.MoveFile(1);
        session.UpdateReads();
        data.Reads[0].Source.SetResult(new([], ReadError.NotFound));
        session.UpdateReads();

        Assert.Same(data.Reads[1].Source.Task, session.PendingRead);
        data.Reads[1].Source.SetResult(new(["current"]));
        session.UpdateReads();
        Assert.Null(session.PendingRead);
    }

    [Fact]
    public void MoveFile_MultipleMovesBeforeNextUpdate_SkipsIntermediateFiles()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs", "C.cs");
        using var session = Prepare(data);

        session.MoveFile(1);
        session.MoveFile(1);
        session.UpdateReads();

        Assert.Equal(["A.cs", "C.cs"], data.Reads.Select(read => read.Path));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(ReadError.AccessDenied)]
    public void MoveFile_BackToFirstFile_IgnoresLateTextAndErrors(ReadError? lateError)
    {
        var data = new Builder().WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);

        session.MoveFile(1);
        session.UpdateReads();
        session.MoveFile(-1);
        session.UpdateReads();
        var expected = new FilePreview(["current"]);
        data.Reads[2].Source.SetResult(expected);
        session.UpdateReads();
        data.Reads[1].Source.SetResult(new(["other"]));
        data.Reads[0].Source.SetResult(new(["stale"], lateError));
        session.UpdateReads();

        Assert.Equal(["A.cs", "B.cs", "A.cs"], data.Reads.Select(read => read.Path));
        Assert.True(data.Reads[0].Token.IsCancellationRequested);
        Assert.True(data.Reads[1].Token.IsCancellationRequested);
        Assert.Same(expected, session.Preview);
    }

    [Fact]
    public void Scroll_ClampsLastPageAndResetsPositionOnFileChange()
    {
        var data = new Builder().WithFiles("A.cs", "B.cs");
        using var session = Prepare(data);
        data.Reads[0].Source.SetResult(new(["one", "two", "three"]));
        session.UpdateReads();

        session.Scroll(2, 2);
        Assert.Equal(1, session.FirstLine);
        session.ScrollHorizontally(8);
        session.MoveFile(1);
        Assert.Equal((0, 0), (session.FirstLine, session.FirstColumn));
        Assert.Null(session.Preview);
    }

    private static ReadingSession Prepare(Builder data)
    {
        var session = new ReadingSession(".", data);
        session.UpdateReads();
        return session;
    }

    private sealed class Builder : IProjectReader
    {
        private readonly List<ProjectEntry> _entries = [];
        private string? _requested;

        public List<(string Path, CancellationToken Token, TaskCompletionSource<FilePreview> Source)> Reads { get; } = [];

        public Builder WithDirectory(string name)
        {
            _entries.Add(new(name, name, true));
            return this;
        }

        public Builder WithFiles(params string[] names)
        {
            _entries.AddRange(names.Select(name => new ProjectEntry(name, name, false)));
            return this;
        }

        public Builder WithRequestedFile(string? name)
        {
            _requested = name;
            return this;
        }

        public Task<DirectoryListing> ReadDirectoryAsync(string startPath, CancellationToken token) =>
            Task.FromResult(new DirectoryListing(startPath, _entries, _requested));

        public Task<FilePreview> ReadFileAsync(string path, CancellationToken token)
        {
            var source = new TaskCompletionSource<FilePreview>();
            Reads.Add((path, token, source));
            return source.Task;
        }
    }
}
