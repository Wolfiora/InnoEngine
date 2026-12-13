using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace Inno.Assets.Pipeline;

/// <summary>
/// Collects physical source changes without invoking consumers on watcher threads.
/// </summary>
internal sealed class AssetWatcher : IDisposable
{
    private const int MAX_PENDING_CHANGES = 4096;

    private static readonly TimeSpan DEFAULT_IDLE_WAIT_TIMEOUT = TimeSpan.FromSeconds(10);

    private readonly AssetChangeBatchNormalizer m_assetChangeBatchNormalizer = new();
    private readonly string m_root;
    private readonly FileSystemWatcher m_watcher;
    private readonly Lock m_sync = new();
    private readonly List<AssetChangedEvent> m_pending = new(64);
    private readonly int m_flushDelayMs;

    private long m_lastEventTimestamp;
    private bool m_requiresFullRescan;
    private bool m_disposed;

    internal AssetWatcher(
        string assetRoot,
        int flushDelayMs
    ) {
        ArgumentNullException.ThrowIfNull(assetRoot);
        m_root = assetRoot;
        m_flushDelayMs = Math.Max(flushDelayMs, 1);
        m_watcher = new FileSystemWatcher(assetRoot)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
        };
        m_watcher.Changed += OnChanged;
        m_watcher.Created += OnChanged;
        m_watcher.Deleted += OnChanged;
        m_watcher.Renamed += OnRenamed;
        m_watcher.Error += OnError;
    }

    /// <summary>
    /// Releases the resources owned by this instance.
    /// </summary>
    public void Dispose()
    {
        if (m_disposed)
        {
            return;
        }
        m_disposed = true;
        m_watcher.EnableRaisingEvents = false;
        m_watcher.Changed -= OnChanged;
        m_watcher.Created -= OnChanged;
        m_watcher.Deleted -= OnChanged;
        m_watcher.Renamed -= OnRenamed;
        m_watcher.Error -= OnError;
        m_watcher.Dispose();
        lock (m_sync)
        {
            m_pending.Clear();
            m_requiresFullRescan = false;
        }
    }

    internal bool isWatching => m_watcher.EnableRaisingEvents;

    internal bool hasPendingChanges
    {
        get
        {
            lock (m_sync)
            {
                return m_pending.Count != 0 || m_requiresFullRescan;
            }
        }
    }

    internal void Start()
    {
        ThrowIfDisposed();
        m_watcher.EnableRaisingEvents = true;
    }

    internal void Stop()
    {
        if (!m_disposed)
        {
            m_watcher.EnableRaisingEvents = false;
        }
    }

    internal WatcherPollResult Poll(bool force)
    {
        ThrowIfDisposed();
        AssetChangedEvent[] raw;
        bool requiresFullRescan;
        lock (m_sync)
        {
            if (!force && m_pending.Count > 0 && !HasQuietPeriodElapsed())
            {
                return new WatcherPollResult([], false);
            }
            raw = m_pending.ToArray();
            m_pending.Clear();
            requiresFullRescan = m_requiresFullRescan;
            m_requiresFullRescan = false;
        }
        AssetChangedEvent[] changes = m_assetChangeBatchNormalizer.Normalize(m_root, raw);
        return new WatcherPollResult(changes, requiresFullRescan);
    }

    internal WatcherPollResult WaitForIdle()
    {
        ThrowIfDisposed();
        Stopwatch stopwatch = Stopwatch.StartNew();
        while (true)
        {
            lock (m_sync)
            {
                if ((m_pending.Count > 0 || m_requiresFullRescan) && HasQuietPeriodElapsed())
                {
                    return PollWhileLocked();
                }
                if (m_pending.Count == 0
                    && !m_requiresFullRescan
                    && stopwatch.ElapsedMilliseconds >= Math.Max(m_flushDelayMs * 2L, 50L)
                ) {
                    return new WatcherPollResult([], false);
                }
            }
            if (stopwatch.Elapsed > DEFAULT_IDLE_WAIT_TIMEOUT)
            {
                throw new TimeoutException("Timed out waiting for AssetWatcher to become idle.");
            }
            Thread.Sleep(Math.Min(m_flushDelayMs, 20));
        }
    }

    private WatcherPollResult PollWhileLocked()
    {
        AssetChangedEvent[] raw = m_pending.ToArray();
        m_pending.Clear();
        bool requiresFullRescan = m_requiresFullRescan;
        m_requiresFullRescan = false;
        return new WatcherPollResult(m_assetChangeBatchNormalizer.Normalize(m_root, raw), requiresFullRescan);
    }

    private bool HasQuietPeriodElapsed()
    {
        long elapsed = Stopwatch.GetTimestamp() - m_lastEventTimestamp;
        return elapsed >= (long)(Stopwatch.Frequency * (m_flushDelayMs / 1000d));
    }

    private void OnChanged(
        object sender,
        FileSystemEventArgs args
    ) => Enqueue(args.FullPath, args.ChangeType);

    private void OnRenamed(
        object sender,
        RenamedEventArgs args
    ) {
        string oldRelative = NormalizeRelativePath(Path.GetRelativePath(m_root, args.OldFullPath));
        Enqueue(args.FullPath, WatcherChangeTypes.Renamed, oldRelative);
    }

    private void OnError(
        object sender,
        ErrorEventArgs args
    ) {
        lock (m_sync)
        {
            if (m_disposed)
            {
                return;
            }
            m_pending.Clear();
            m_requiresFullRescan = true;
            m_lastEventTimestamp = Stopwatch.GetTimestamp();
        }
    }

    private void Enqueue(
        string fullPath,
        WatcherChangeTypes changeType,
        string oldRelativePath = ""
    ) {
        if (m_disposed)
        {
            return;
        }
        string relativePath = NormalizeRelativePath(Path.GetRelativePath(m_root, fullPath));
        if (AssetSourcePolicy.IsGeneratedPath(relativePath)
            && !relativePath.EndsWith(".imeta", StringComparison.OrdinalIgnoreCase)
        ) {
            return;
        }
        lock (m_sync)
        {
            if (m_disposed)
            {
                return;
            }
            m_lastEventTimestamp = Stopwatch.GetTimestamp();
            if (m_requiresFullRescan)
            {
                return;
            }
            // A partial batch cannot describe a checkout replacement. Reconcile the entire source instead.
            if (m_pending.Count == MAX_PENDING_CHANGES)
            {
                m_pending.Clear();
                m_requiresFullRescan = true;
                return;
            }
            m_pending.Add(new AssetChangedEvent(relativePath, changeType, oldRelativePath));
        }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(m_disposed, this);

    private static string NormalizeRelativePath(string relativePath)
    {
        string path = relativePath.Replace('\\', '/').Trim('/');
        return path == "." ? string.Empty : path;
    }
}
