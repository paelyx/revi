using Paelyx.Revi.Application;
using Paelyx.Revi.Terminal;
using Xunit;

namespace Paelyx.Revi.Host.Tests;

public sealed class MainWindowTests
{
    [Fact]
    public void Render_OnlyRewritesChangedRowsAndErasesThePreviousPreview()
    {
        var data = new Builder().WithFile("A.txt", "first", "obsolete").WithFile("B.txt", "second").WithFile("C.txt");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 10);
        Assert.Empty(window.Render(80, 10));

        window.Handle(ConsoleKey.DownArrow);
        session.UpdateReads();
        var changes = window.Render(80, 10);

        Assert.Contains(TerminalTheme.Cursor + "   B.txt", changes);
        Assert.Contains("second", changes);
        Assert.Contains("\e[3;20H\e[59X", changes);
        Assert.DoesNotContain("C.txt", changes);
        Assert.DoesNotContain("\e[2J", changes);
        Assert.Empty(window.Render(80, 10));
    }

    [Fact]
    public void Render_ResizeFromNarrowWindow_RestoresBothPanesAndClampsScroll()
    {
        var data = new Builder().WithFile("A.txt", "one", "two", "three", "four");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(50, 5);
        window.Handle(ConsoleKey.PageDown);
        Assert.Contains("three", window.Render(50, 5));
        Assert.Contains("Ctrl+Q Quit", window.Render(20, 5));

        var restored = window.Render(80, 10);

        Assert.Equal(0, session.FirstLine);
        Assert.Contains(TerminalTheme.Cursor + "   A.txt", restored);
        Assert.Contains("one", restored);
        Assert.Contains("four", restored);
    }

    [Fact]
    public void Handle_MovingDuringSlowRead_RendersLatestFileWithoutWaitingForPreviousResult()
    {
        var data = new Builder().WithFile("A.txt", new string('a', 100)).WithPendingFile("B.txt").WithFile("C.txt", "ready");
        using var session = Prepare(data);
        var window = new MainWindow(session);
        window.Render(80, 10);
        window.Handle(ConsoleKey.DownArrow);
        window.Handle(ConsoleKey.RightArrow);
        session.UpdateReads();
        var loading = window.Render(80, 10);
        Assert.Contains(TerminalTheme.Cursor + "   B.txt", loading);
        Assert.Contains("Loading…", loading);
        Assert.Equal(0, session.FirstColumn);

        window.Handle(ConsoleKey.DownArrow);
        session.UpdateReads();
        var latest = window.Render(80, 10);

        Assert.Contains("ready", latest);
        data.Pending.SetResult(new([], ReadError.AccessDenied));
        session.UpdateReads();
        Assert.Empty(window.Render(80, 10));
    }

    private static ReadingSession Prepare(Builder data)
    {
        var session = new ReadingSession(".", data);
        session.UpdateReads();
        return session;
    }

    private sealed class Builder : IProjectReader
    {
        private readonly Dictionary<string, Task<FilePreview>> _files = [];

        public TaskCompletionSource<FilePreview> Pending { get; } = new();

        public Builder WithFile(string name, params string[] lines)
        {
            _files.Add(name, Task.FromResult(new FilePreview(lines)));
            return this;
        }

        public Builder WithPendingFile(string name)
        {
            _files.Add(name, Pending.Task);
            return this;
        }

        public Task<DirectoryListing> ReadDirectoryAsync(string startPath, CancellationToken token) =>
            Task.FromResult(new DirectoryListing(startPath, _files.Keys.Select(name => new ProjectEntry(name, name, false)).ToArray()));

        public Task<FilePreview> ReadFileAsync(string path, CancellationToken token) => _files[path];
    }
}
