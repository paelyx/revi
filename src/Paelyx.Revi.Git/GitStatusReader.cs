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
    private string? _outsideDirectory;
    private bool _watchingIncompleteGit;
    private bool _disposed;

    public event Action<GitSignalKind>? Changed;

    public Task<GitStatus> ReadAsync(
        string projectRoot,
        long generation,
        Func<string, string>? resolvePath,
        CancellationToken token) =>
        Task.Run(() => ReadStatusAsync(projectRoot, generation, resolvePath, token), token);

    private async Task<GitStatus> ReadStatusAsync(
        string directory,
        long generation,
        Func<string, string>? resolvePath,
        CancellationToken token)
    {
        string? discoveredRoot = null;
        try
        {
            var repo = _repository;
            if (repo?.Directory != directory)
            {
                var metadata = Path.Combine(directory, ".git");
                var hadGit = Path.Exists(metadata);
                var hadMetadata = HasGitMetadata(metadata);
                var discovery = await RunAsync(directory, token, "rev-parse", "--path-format=absolute", "--show-toplevel",
                    "--git-path", "index", "--git-path", "HEAD", "--git-common-dir").ConfigureAwait(false);
                if (discovery.Exit != 0)
                {
                    var failure = Failure(discovery.Error);
                    if (failure.State == GitState.OutsideRepository)
                        WatchOutside(directory, hadGit, hadMetadata, token);
                    return failure;
                }

                var paths = discovery.Output.TrimEnd('\r', '\n').Split('\n');
                if (paths.Length != 4 || paths.Any(path => !Path.IsPathFullyQualified(path)))
                    return new(GitState.Failed);

                repo = new Repository(directory, Normalize(paths[0]), Normalize(paths[1]), Normalize(paths[2]), Normalize(paths[3]));
                discoveredRoot = resolvePath is null ? repo.Root : resolvePath(repo.Root);
                Watch(repo, token);
            }
            else
                discoveredRoot = resolvePath is null ? repo.Root : resolvePath(repo.Root);

            var result = await RunAsync(repo.Root, token, "status", "--porcelain=v2", "-z", "--branch",
                "--untracked-files=all", "--ignored=matching", "--renames").ConfigureAwait(false);
            if (result.Exit == 0)
                return Porcelain.Parse(discoveredRoot, generation, result.Output, resolvePath);
            _repository = null;
            var statusFailure = Failure(result.Error, discoveredRoot);
            if (statusFailure.State == GitState.OutsideRepository)
            {
                var metadata = Path.Combine(directory, ".git");
                WatchOutside(directory, Path.Exists(metadata), HasGitMetadata(metadata), token);
            }
            return statusFailure;
        }
        catch (Win32Exception error) when (error.NativeErrorCode == 2)
        {
            return new(GitState.Unavailable);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or Win32Exception or UnauthorizedAccessException)
        {
            return new(GitState.Failed, Root: discoveredRoot);
        }
    }

    private static string Normalize(string path) => Path.GetFullPath(path.TrimEnd('\r'));

    private static GitStatus Failure(string error, string? root = null) => new(
        error.Contains("not a git repository", StringComparison.Ordinal)
            ? GitState.OutsideRepository : GitState.Failed,
        Root: root);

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
        foreach (var key in RepositoryEnvironment)
            info.Environment.Remove(key);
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

    private static readonly string[] RepositoryEnvironment =
    [
        "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY",
        "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_CEILING_DIRECTORIES", "GIT_PREFIX", "GIT_NAMESPACE"
    ];

    private static readonly string[] MetadataEntries = ["HEAD", "objects", "refs", "commondir"];

    private void Watch(Repository repo, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopWatching();

            var metadata = Path.Combine(repo.Root, ".git");
            var boundaries = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { metadata };
            for (var dir = repo.Directory; dir is not null && !dir.Equals(repo.Root, StringComparison.OrdinalIgnoreCase);
                dir = Path.GetDirectoryName(dir))
            {
                var nested = Path.Combine(dir, ".git");
                boundaries.Add(nested);
                // Git can still discover the parent while a nested .git directory is incomplete.
                foreach (var entry in MetadataEntries)
                    boundaries.Add(Path.Combine(nested, entry));
            }
            var git = metadata + Path.DirectorySeparatorChar;
            var rootPrefix = Path.EndsInDirectorySeparator(repo.Root) ? repo.Root : repo.Root + Path.DirectorySeparatorChar;
            var refs = Path.Combine(repo.Common, "refs") + Path.DirectorySeparatorChar;
            var packed = Path.Combine(repo.Common, "packed-refs");
            var exclude = Path.Combine(repo.Common, "info", "exclude");
            bool BranchChanged(string path) => path.Equals(repo.Head, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(refs, StringComparison.OrdinalIgnoreCase) || path.Equals(packed, StringComparison.OrdinalIgnoreCase);
            bool ContentChanged(string path) =>
                path.Equals(repo.Index, StringComparison.OrdinalIgnoreCase)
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
                    Changed?.Invoke(GitSignalKind.Context);
                };
                watcher.EnableRaisingEvents = true;
            }
            _repository = repo;

            void OnChange(object sender, FileSystemEventArgs args)
            {
                var path = args.FullPath;
                var old = (args as RenamedEventArgs)?.OldFullPath;
                if ((boundaries.Contains(path) && (args.ChangeType != WatcherChangeTypes.Changed || !Directory.Exists(path)))
                    || (old is not null && boundaries.Contains(old)))
                {
                    _repository = null;
                    Changed?.Invoke(GitSignalKind.Boundary);
                }
                else if (BranchChanged(path) || (old is not null && BranchChanged(old)))
                    Changed?.Invoke(GitSignalKind.Context);
                else if (ContentChanged(path) || (old is not null && ContentChanged(old)))
                    Changed?.Invoke(GitSignalKind.Content);
            }
        }
    }

    private static bool HasGitMetadata(string metadata) =>
        Directory.Exists(metadata)
            ? File.Exists(Path.Combine(metadata, "HEAD"))
                && Directory.Exists(Path.Combine(metadata, "objects"))
                && Directory.Exists(Path.Combine(metadata, "refs"))
            : File.Exists(metadata);

    private static bool IsMetadataEntry(string? name) => MetadataEntries.Contains(name, StringComparer.OrdinalIgnoreCase);

    private void WatchOutside(string directory, bool hadGit, bool hadMetadata, CancellationToken token)
    {
        var appeared = false;
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            ObjectDisposedException.ThrowIf(_disposed, this);

            var metadata = Path.Combine(directory, ".git");
            var hasGitDir = Directory.Exists(metadata);
            var hasGitFile = !hasGitDir && File.Exists(metadata);
            var watchIncomplete = hasGitDir || hasGitFile;
            if (_outsideDirectory == directory && _watchers.Count > 0 && _watchingIncompleteGit == watchIncomplete)
            {
                appeared = (!hadGit && Path.Exists(metadata)) || (!hadMetadata && HasGitMetadata(metadata));
            }
            else
            {
                StopWatching();
                if (!Directory.Exists(directory))
                    return;

                FileSystemWatcher? dirWatcher = null;
                FileSystemWatcher? gitWatcher = null;
                try
                {
                    dirWatcher = new FileSystemWatcher(directory, ".git")
                    {
                        IncludeSubdirectories = false,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                    };
                    dirWatcher.Created += OnOutsideChange;
                    dirWatcher.Renamed += OnOutsideChange;
                    if (watchIncomplete)
                    {
                        dirWatcher.Deleted += OnOutsideChange;
                        dirWatcher.Changed += OnOutsideChange;
                    }
                    dirWatcher.Error += OnOutsideError;
                    dirWatcher.EnableRaisingEvents = true;
                    _watchers.Add(dirWatcher);
                    dirWatcher = null;

                    if (hasGitDir)
                    {
                        gitWatcher = new FileSystemWatcher(metadata)
                        {
                            IncludeSubdirectories = false,
                            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                        };
                        gitWatcher.Created += OnMetadataChange;
                        gitWatcher.Renamed += OnMetadataChange;
                        gitWatcher.Changed += OnMetadataChange;
                        gitWatcher.Error += OnOutsideError;
                        gitWatcher.EnableRaisingEvents = true;
                        _watchers.Add(gitWatcher);
                        gitWatcher = null;
                    }

                    _outsideDirectory = directory;
                    _watchingIncompleteGit = watchIncomplete;
                    appeared = (!hadGit && Path.Exists(metadata)) || (!hadMetadata && HasGitMetadata(metadata));
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException)
                {
                    dirWatcher?.Dispose();
                    gitWatcher?.Dispose();
                    if (_watchers.Count > 0)
                    {
                        _outsideDirectory = directory;
                        _watchingIncompleteGit = false;
                    }
                }

                void OnOutsideChange(object sender, FileSystemEventArgs args)
                {
                    var old = (args as RenamedEventArgs)?.OldFullPath;
                    var matches = args.FullPath.Equals(metadata, StringComparison.OrdinalIgnoreCase)
                        || (old is not null && old.Equals(metadata, StringComparison.OrdinalIgnoreCase));
                    if (!matches)
                        return;
                    if (args.ChangeType == WatcherChangeTypes.Changed && Directory.Exists(metadata))
                        return;
                    if (args.ChangeType == WatcherChangeTypes.Deleted
                        || (old is not null && old.Equals(metadata, StringComparison.OrdinalIgnoreCase)))
                    {
                        lock (_gate)
                            ReleaseIncompleteGitWatcher();
                    }
                    Changed?.Invoke(GitSignalKind.Context);
                }

                void OnMetadataChange(object sender, FileSystemEventArgs args)
                {
                    var oldName = (args as RenamedEventArgs)?.OldName;
                    if (IsMetadataEntry(args.Name) || IsMetadataEntry(oldName))
                        Changed?.Invoke(GitSignalKind.Context);
                }

                void OnOutsideError(object sender, ErrorEventArgs args)
                {
                    lock (_gate)
                    {
                        _outsideDirectory = null;
                        _watchingIncompleteGit = false;
                    }
                    Changed?.Invoke(GitSignalKind.Context);
                }
            }
        }

        if (appeared)
            Changed?.Invoke(GitSignalKind.Context);
    }

    private void ReleaseIncompleteGitWatcher()
    {
        if (_watchers.Count > 1)
        {
            _watchers[1].Dispose();
            _watchers.RemoveAt(1);
        }
        _watchingIncompleteGit = false;
    }

    private void StopWatching()
    {
        foreach (var watcher in _watchers)
            watcher.Dispose();
        _watchers.Clear();
        _repository = null;
        _outsideDirectory = null;
        _watchingIncompleteGit = false;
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
