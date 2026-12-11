using System.Collections.Concurrent;
using System.IO.Compression;
using System.IO.Enumeration;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QuickFileSearch;

internal sealed record SearchResult(string FullPath, long ModifiedUtcTicks)
{
    [JsonIgnore] public string Name { get; } = Path.GetFileName(FullPath);
    [JsonIgnore] public string SearchName { get; } = SearchQuery.NormalizeName(Path.GetFileName(FullPath));
    [JsonIgnore] public string Extension { get; } = Path.GetExtension(FullPath).TrimStart('.').ToLowerInvariant();
    [JsonIgnore] public DateTime Modified => new DateTime(ModifiedUtcTicks, DateTimeKind.Utc).ToLocalTime();
}

internal readonly record struct IndexStatus(int Revision, int Count, bool Ready, bool Scanning);

internal sealed class LocalFileIndex : IDisposable
{
    internal const int Limit = 100;
    private const int ChangeLimit = 10_000;
    private static readonly TimeSpan ReconcileInterval = TimeSpan.FromMinutes(30);
    private static readonly EnumerationOptions Enumeration = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint
    };
    private static readonly StringComparer PathComparer = StringComparer.OrdinalIgnoreCase;
    private static readonly Comparer<SearchResult> ByDate = Comparer<SearchResult>.Create((left, right) =>
    {
        var date = right.ModifiedUtcTicks.CompareTo(left.ModifiedUtcTicks);
        return date == 0 ? PathComparer.Compare(left.FullPath, right.FullPath) : date;
    });

    private readonly object gate = new();
    private readonly string[] roots;
    private readonly string[] priorityFolders;
    private readonly string dataFolder;
    private readonly string cacheFile;
    private readonly CancellationTokenSource cancellation = new();
    private readonly ConcurrentDictionary<string, bool> changes = new(PathComparer);
    private readonly Task worker;
    private Dictionary<string, SearchResult> byPath = new(PathComparer);
    private SortedSet<SearchResult> ordered = new(ByDate);
    private int revision;
    private int rebuildRequested;
    private int overflow;
    private bool ready;
    private bool scanning = true;

    internal LocalFileIndex(string[] roots, string dataFolder, string[]? priorityFolders = null)
    {
        this.roots = roots;
        this.priorityFolders = priorityFolders ?? [];
        this.dataFolder = dataFolder;
        cacheFile = Path.Combine(dataFolder, "index-v1.json.gz");
        worker = Task.Run(() => Run(cancellation.Token));
    }

    internal static string[] FixedDrives() => DriveInfo.GetDrives()
        .Where(drive => drive.DriveType == DriveType.Fixed)
        .Select(drive => drive.RootDirectory.FullName).ToArray();

    internal IndexStatus Status
    {
        get { lock (gate) return new(revision, byPath.Count, ready, scanning); }
    }

    internal void RequestRebuild() => Interlocked.Exchange(ref rebuildRequested, 1);

    internal List<SearchResult> Search(SearchQuery? query)
    {
        var matches = new List<SearchResult>(Limit);
        if (query is null)
            return matches;

        var start = query.ModifiedDate?.ToUniversalTime().Ticks ?? long.MinValue;
        var end = query.ModifiedDate?.AddDays(1).ToUniversalTime().Ticks ?? long.MaxValue;
        lock (gate)
        {
            foreach (var file in ordered)
            {
                if (file.ModifiedUtcTicks < start)
                    break;
                if (file.ModifiedUtcTicks >= end || !query.Matches(file))
                    continue;
                matches.Add(file);
                if (matches.Count == Limit)
                    break;
            }
        }

        return matches;
    }

    private async Task Run(CancellationToken token)
    {
        var watchers = new List<FileSystemWatcher>();
        try
        {
            foreach (var root in roots)
            {
                StartWatching(root, directoryEvents: false, watchers);
                StartWatching(root, directoryEvents: true, watchers);
            }

            LoadCache(token);
            if (!Status.Ready)
                IndexPriorityFolders(token);
            Rebuild(token);
            var lastRebuild = DateTime.UtcNow;
            var lastSave = lastRebuild;
            var savedRevision = SaveCache(token);

            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(token))
            {
                var now = DateTime.UtcNow;
                var needsReconciliation = Volatile.Read(ref overflow) != 0 && now - lastRebuild >= TimeSpan.FromMinutes(2);
                if (Interlocked.Exchange(ref rebuildRequested, 0) != 0 || needsReconciliation || now - lastRebuild >= ReconcileInterval)
                {
                    Interlocked.Exchange(ref overflow, 0);
                    Rebuild(token);
                    lastRebuild = DateTime.UtcNow;
                }

                ApplyChanges(token);
                if (now - lastSave >= TimeSpan.FromMinutes(2) && Status.Revision != savedRevision)
                {
                    savedRevision = SaveCache(token);
                    lastSave = now;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            foreach (var watcher in watchers)
                watcher.Dispose();
        }
    }

    private void StartWatching(string root, bool directoryEvents, List<FileSystemWatcher> watchers)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(root)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = 64 * 1024,
                NotifyFilter = directoryEvents ? NotifyFilters.DirectoryName : NotifyFilters.FileName | NotifyFilters.LastWrite
            };
            watcher.Created += (_, args) => QueueChange(args.FullPath, directoryEvents);
            watcher.Deleted += (_, args) => QueueChange(args.FullPath, directoryEvents);
            watcher.Changed += (_, args) => QueueChange(args.FullPath, false);
            watcher.Renamed += (_, args) =>
            {
                QueueChange(args.OldFullPath, directoryEvents);
                QueueChange(args.FullPath, directoryEvents);
            };
            watcher.Error += (_, _) => Interlocked.Exchange(ref overflow, 1);
            watcher.EnableRaisingEvents = true;
            watchers.Add(watcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            watcher?.Dispose();
        }
    }

    private void QueueChange(string path, bool directoryPossible)
    {
        if (InDataFolder(path))
            return;
        if (changes.Count >= ChangeLimit)
        {
            Interlocked.Exchange(ref overflow, 1);
            return;
        }
        changes.AddOrUpdate(path, directoryPossible, (_, previous) => previous || directoryPossible);
    }

    private void ApplyChanges(CancellationToken token)
    {
        // Keep applying small batches between queries even during sustained filesystem activity.
        foreach (var path in changes.Keys.Take(1024))
        {
            token.ThrowIfCancellationRequested();
            if (!changes.TryRemove(path, out var directoryPossible))
                continue;
            try
            {
                var attributes = File.GetAttributes(path);
                if ((attributes & FileAttributes.ReparsePoint) != 0 || IsUnderReparseDirectory(path))
                {
                    RemovePath(path, directoryPossible);
                    continue;
                }
                if ((attributes & FileAttributes.Directory) == 0)
                    Update(new SearchResult(path, File.GetLastWriteTimeUtc(path).Ticks));
                else if (directoryPossible)
                    foreach (var file in Enumerate(path, token))
                        Update(file);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                RemovePath(path, directoryPossible);
            }
        }
    }

    private bool IsUnderReparseDirectory(string path)
    {
        for (var parent = Path.GetDirectoryName(path); parent is not null; parent = Path.GetDirectoryName(parent))
        {
            if ((File.GetAttributes(parent) & FileAttributes.ReparsePoint) != 0)
                return true;
        }
        return false;
    }

    private void Update(SearchResult file)
    {
        lock (gate)
        {
            if (byPath.TryGetValue(file.FullPath, out var previous))
            {
                if (previous.ModifiedUtcTicks == file.ModifiedUtcTicks && previous.FullPath == file.FullPath)
                    return;
                ordered.Remove(previous);
            }
            byPath[file.FullPath] = file;
            ordered.Add(file);
            revision++;
        }
    }

    private void RemovePath(string path, bool directoryPossible)
    {
        lock (gate)
        {
            if (byPath.Remove(path, out var file))
            {
                ordered.Remove(file);
                revision++;
            }
            else if (directoryPossible)
            {
                var prefix = Path.TrimEndingDirectorySeparator(path) + Path.DirectorySeparatorChar;
                foreach (var child in byPath.Keys.Where(key => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToArray())
                {
                    ordered.Remove(byPath[child]);
                    byPath.Remove(child);
                    revision++;
                }
            }
        }
    }

    private void Rebuild(CancellationToken token)
    {
        lock (gate) scanning = true;
        var files = new Dictionary<string, SearchResult>(PathComparer);
        foreach (var root in roots)
            foreach (var file in Enumerate(root, token))
                files[file.FullPath] = file;
        Replace(files, scanningNow: false, token);
    }

    private void IndexPriorityFolders(CancellationToken token)
    {
        var files = new Dictionary<string, SearchResult>(PathComparer);
        foreach (var directory in priorityFolders)
        {
            if (!roots.Any(root => directory.StartsWith(root, StringComparison.OrdinalIgnoreCase)) || !CanIndexDirectory(directory))
                continue;

            foreach (var file in Enumerate(directory, token))
                files[file.FullPath] = file;
            if (files.Count > 0)
                Replace(new Dictionary<string, SearchResult>(files, PathComparer), scanningNow: true, token);
        }
    }

    private bool CanIndexDirectory(string path)
    {
        try
        {
            return (File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory &&
                !IsUnderReparseDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private IEnumerable<SearchResult> Enumerate(string root, CancellationToken token)
    {
        IEnumerator<SearchResult> enumerator;
        try
        {
            var entries = new FileSystemEnumerable<SearchResult>(root,
                (ref FileSystemEntry entry) => new(entry.ToFullPath(), entry.LastWriteTimeUtc.UtcTicks), Enumeration)
            {
                ShouldIncludePredicate = (ref FileSystemEntry entry) => !entry.IsDirectory,
                ShouldRecursePredicate = (ref FileSystemEntry entry) => !InDataFolder(entry.ToFullPath())
            };
            enumerator = entries.GetEnumerator();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        using (enumerator)
        {
            while (true)
            {
                token.ThrowIfCancellationRequested();
                SearchResult file;
                try
                {
                    if (!enumerator.MoveNext())
                        yield break;
                    file = enumerator.Current;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    yield break;
                }
                yield return file;
            }
        }
    }

    private bool InDataFolder(string path) => PathComparer.Equals(path, dataFolder) ||
        path.StartsWith(dataFolder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    private void Replace(Dictionary<string, SearchResult> files, bool scanningNow, CancellationToken token)
    {
        var sorted = new SortedSet<SearchResult>(files.Values, ByDate);
        token.ThrowIfCancellationRequested();
        lock (gate)
        {
            byPath = files;
            ordered = sorted;
            ready = true;
            scanning = scanningNow;
            revision++;
        }
    }

    private void LoadCache(CancellationToken token)
    {
        try
        {
            using var stream = new GZipStream(File.OpenRead(cacheFile), CompressionMode.Decompress);
            var files = new Dictionary<string, SearchResult>(PathComparer);
            foreach (var file in JsonSerializer.Deserialize<List<SearchResult>>(stream) ?? [])
            {
                token.ThrowIfCancellationRequested();
                if (file?.FullPath is { } path && Path.IsPathFullyQualified(path) &&
                    file.ModifiedUtcTicks is >= 0 and <= 3155378975999999999L)
                    files[path] = file;
            }
            Replace(files, scanningNow: true, token);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentException) { }
    }

    private int SaveCache(CancellationToken token)
    {
        var temporary = cacheFile + ".tmp";
        try
        {
            Directory.CreateDirectory(dataFolder);
            using (var stream = new GZipStream(File.Create(temporary), CompressionLevel.Fastest))
                JsonSerializer.Serialize(stream, byPath.Values);
            token.ThrowIfCancellationRequested();
            File.Move(temporary, cacheFile, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return revision;
    }

    public void Dispose()
    {
        cancellation.Cancel();
        _ = worker.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
    }
}
