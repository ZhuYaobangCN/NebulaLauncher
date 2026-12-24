using NebulaLauncher.Application.Contracts;
using NebulaLauncher.Core.Models;

namespace NebulaLauncher.Infrastructure.Windows.Discovery;

public sealed class WindowsApplicationSourceMonitor : IApplicationSourceMonitor
{
    private readonly object _gate = new();
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly string? _excludedDataRoot;
    private readonly TimeSpan _debounce;
    private Timer? _timer;
    private bool _disposed;
    private bool _enabled;
    private bool _pending;
    private bool _requiresFullRescan;
    private long _generation;

    public WindowsApplicationSourceMonitor(string? excludedDataRoot = null, TimeSpan? debounce = null)
    {
        _excludedDataRoot = excludedDataRoot is null ? null : WindowsSourcePaths.Canonicalize(excludedDataRoot);
        _debounce = debounce ?? TimeSpan.FromMilliseconds(750);
        if (_debounce <= TimeSpan.Zero || _debounce > TimeSpan.FromSeconds(30))
            throw new ArgumentOutOfRangeException(nameof(debounce));
    }

    public long Generation { get { lock (_gate) return _generation; } }
    public event EventHandler<SourceChangeEventArgs>? Changed;

    public IReadOnlyList<string> Configure(IReadOnlyList<ApplicationSource> sources, bool enabled)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _generation++;
            _enabled = enabled;
            _pending = _requiresFullRescan = false;
            _timer?.Dispose();
            _timer = null;
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
            if (!enabled) return [];
            var generation = _generation;
            _timer = new Timer(_ => Flush(generation), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            var warnings = new List<string>();
            var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var source in sources)
            {
                try
                {
                    var path = WindowsSourcePaths.Canonicalize(source.DirectoryPath);
                    if (_excludedDataRoot is not null && WindowsSourcePaths.Contains(_excludedDataRoot, path) ||
                        WindowsSourcePaths.HasReparseAncestor(path))
                        throw new IOException("目录属于启动器数据或目录链接。");
                    if (!roots.Add(path)) continue;
                    if (Directory.Exists(path))
                    {
                        Watch(path, true, false);
                        // Only directory-name events in the parent are needed to detect root replacement.
                        // Never recursively watch the whole parent drive or unrelated sibling trees.
                        if (Path.GetDirectoryName(path) is { } parent) Watch(parent, false, true);
                    }
                    else
                    {
                        var ancestor = Path.GetDirectoryName(path) ?? path;
                        while (!Directory.Exists(ancestor))
                            ancestor = Path.GetDirectoryName(ancestor) ?? throw new DirectoryNotFoundException("没有可监测的上级目录。");
                        Watch(ancestor, false, true);
                        warnings.Add($"来源暂不可用，已等待目录恢复：{source.Name}");
                    }

                    void Watch(string watchPath, bool recursive, bool boundary)
                    {
                        if (WindowsSourcePaths.HasReparseAncestor(watchPath)) throw new IOException("上级目录是目录链接。");
                        var watcher = new FileSystemWatcher(watchPath)
                        {
                            IncludeSubdirectories = recursive,
                            NotifyFilter = boundary ? NotifyFilters.DirectoryName :
                                NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite,
                            InternalBufferSize = 32 * 1024
                        };
                        FileSystemEventHandler changed = (_, args) => Schedule(generation, path, args.FullPath, boundary);
                        watcher.Changed += changed; watcher.Created += changed; watcher.Deleted += changed;
                        watcher.Renamed += (_, args) =>
                        {
                            Schedule(generation, path, args.OldFullPath, boundary);
                            Schedule(generation, path, args.FullPath, boundary);
                        };
                        watcher.Error += (_, _) => Schedule(generation, path, path, true);
                        _watchers.Add(watcher); watcher.EnableRaisingEvents = true;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
                {
                    warnings.Add($"无法监测 {source.Name}：{exception.Message}");
                }
            }
            return warnings;
        }
    }

    private void Schedule(long generation, string sourceRoot, string changedPath, bool error)
    {
        try
        {
            var path = WindowsSourcePaths.Canonicalize(changedPath);
            if (!WindowsSourcePaths.Contains(sourceRoot, path) && !WindowsSourcePaths.Contains(path, sourceRoot)) return;
            if (_excludedDataRoot is not null && WindowsSourcePaths.Contains(_excludedDataRoot, path)) return;
            if (!error && (WindowsSourcePaths.HasReparseAncestor(path) ||
                File.Exists(path) && !FolderApplicationDiscovery.IsSupported(path))) return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // If access changes, request a conservative complete scan instead of losing the event.
            error = true;
        }
        lock (_gate)
        {
            if (_disposed || !_enabled || generation != _generation) return;
            _pending = true;
            _requiresFullRescan |= error;
            _timer!.Change(_debounce, Timeout.InfiniteTimeSpan);
        }
    }

    private void Flush(long generation)
    {
        SourceChangeEventArgs args;
        EventHandler<SourceChangeEventArgs>? handler;
        lock (_gate)
        {
            if (_disposed || !_enabled || generation != _generation || !_pending) return;
            args = new(generation, _requiresFullRescan);
            _pending = _requiresFullRescan = false;
            handler = Changed;
        }
        // Consumers recheck Generation after dispatch; never call UI subscribers while holding the gate.
        handler?.Invoke(this, args);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _enabled = false;
            _generation++;
            _pending = false;
            _timer?.Dispose();
            _timer = null;
            foreach (var watcher in _watchers) watcher.Dispose();
            _watchers.Clear();
            Changed = null;
        }
    }
}
