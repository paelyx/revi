using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Paelyx.Revi.Application;

namespace Paelyx.Revi.Git;

public sealed class GitStatusReader(string executable = "git") : IGitStatusReader, IDisposable
{
    private sealed record Repository(string Directory, string Root, string Index, string Head, string Common);
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Lock _gate = new();
    private volatile Repository? _repository;
    private bool _disposed;

    public event Action? Changed;

    public Task<GitStatus> ReadAsync(string projectRoot, long generation, CancellationToken token) =>
        Task.Run(() => ReadStatusAsync(projectRoot, generation, token), token);

    private async Task<GitStatus> ReadStatusAsync(string directory, long generation, CancellationToken token)
    {
        try
        {
            var repo = _repository;
            if (repo?.Directory != directory)
            {
                var discovery = await RunAsync(directory, token, "rev-parse", "--path-format=absolute", "--show-toplevel",
                    "--git-path", "index", "--git-path", "HEAD", "--git-common-dir").ConfigureAwait(false);
                if (discovery.Exit != 0)
                    return Failure(discovery.Error);

                var paths = discovery.Output.TrimEnd('\r', '\n').Split('\n');
                if (paths.Length != 4 || paths.Any(path => !Path.IsPathFullyQualified(path)))
                    return new(GitState.Failed);

                repo = new Repository(directory, Normalize(paths[0]), Normalize(paths[1]), Normalize(paths[2]), Normalize(paths[3]));
                Watch(repo, token);
            }
            var result = await RunAsync(repo.Root, token, "status", "--porcelain=v2", "-z", "--branch",
                "--untracked-files=all", "--ignored=matching", "--renames").ConfigureAwait(false);
            if (result.Exit == 0)
                return Porcelain.Parse(repo.Root, generation, result.Output);
            _repository = null;
            return Failure(result.Error);
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 2)
        {
            return new(GitState.Unavailable);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            return new(GitState.Failed);
        }
    }

    private static string Normalize(string path) => Path.GetFullPath(path.TrimEnd('\r'));

    private static GitStatus Failure(string error) => new(error.Contains("not a git repository", StringComparison.Ordinal)
        ? GitState.OutsideRepository : GitState.Failed);

    private async Task<(int Exit, string Output, string Error)> RunAsync(string directory, CancellationToken token, params string[] args)
    {
        var info = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        info.Environment["LC_ALL"] = "C";
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";
        info.ArgumentList.Add("--no-optional-locks");
        foreach (var arg in args)
            info.ArgumentList.Add(arg);

        token.ThrowIfCancellationRequested();
        using var process = Process.Start(info) ?? throw new IOException();
        using var registration = token.Register(() =>
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // The process may already have exited.
            }
        });
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await Task.WhenAll(process.WaitForExitAsync(), output, error).ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
        return (process.ExitCode, output.Result, error.Result);
    }

    private void Watch(Repository repo, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopWatching();

            var metadata = Path.Combine(repo.Root, ".git");
            var git = metadata + Path.DirectorySeparatorChar;
            var rootPrefix = Path.EndsInDirectorySeparator(repo.Root) ? repo.Root : repo.Root + Path.DirectorySeparatorChar;
            var refs = Path.Combine(repo.Common, "refs") + Path.DirectorySeparatorChar;
            var packed = Path.Combine(repo.Common, "packed-refs");
            var exclude = Path.Combine(repo.Common, "info", "exclude");
            bool Matters(string path) =>
                path.Equals(repo.Index, StringComparison.OrdinalIgnoreCase) || path.Equals(repo.Head, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(refs, StringComparison.OrdinalIgnoreCase) || path.Equals(packed, StringComparison.OrdinalIgnoreCase)
                || path.Equals(exclude, StringComparison.OrdinalIgnoreCase)
                || (path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase)
                    && !path.StartsWith(git, StringComparison.OrdinalIgnoreCase));

            // Linked worktrees can keep their HEAD, index and common refs outside the checkout.
            string[] roots = [repo.Root, Path.GetDirectoryName(repo.Head)!, Path.GetDirectoryName(repo.Index)!, repo.Common];
            foreach (var root in roots.OrderBy(path => path.Length))
            {
                if (_watchers.Exists(w => root.Equals(w.Path, StringComparison.OrdinalIgnoreCase)
                    || root.StartsWith(w.Path + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var watcher = new FileSystemWatcher(root)
                {
                    IncludeSubdirectories = true,
                    InternalBufferSize = 65536,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                _watchers.Add(watcher);
                watcher.Created += OnChange;
                watcher.Deleted += OnChange;
                watcher.Changed += OnChange;
                watcher.Renamed += OnChange;
                watcher.Error += (_, _) =>
                {
                    _repository = null;
                    Changed?.Invoke();
                };
                watcher.EnableRaisingEvents = true;
            }
            _repository = repo;

            void OnChange(object sender, FileSystemEventArgs args)
            {
                if (args.FullPath.Equals(metadata, StringComparison.OrdinalIgnoreCase)
                    || (args is RenamedEventArgs moved && moved.OldFullPath.Equals(metadata, StringComparison.OrdinalIgnoreCase)))
                    _repository = null;
                if (Matters(args.FullPath) || (args is RenamedEventArgs rename && Matters(rename.OldFullPath)))
                    Changed?.Invoke();
            }
        }
    }

    private void StopWatching()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        _repository = null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            StopWatching();
        }
    }
}
