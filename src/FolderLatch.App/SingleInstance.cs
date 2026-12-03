namespace FolderLatch.App;

/// <summary>
/// One FolderLatch per Windows session. A second start signals the first one to show its window, then exits.
/// <c>--lock</c> in a second process signals it to re-read the folders (<see cref="SignalRefresh"/>), so its tray and
/// window follow at once also where no parent watcher sees the change (removable drives, a watcher that failed).
/// Both are named events the running copy waits on in the thread pool's wait thread: nothing runs until one is set.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\FolderLatch.Instance.7f3c2a91";
    private const string ShowEventName = @"Local\FolderLatch.Show.7f3c2a91";
    private const string RefreshEventName = @"Local\FolderLatch.Refresh.7f3c2a91";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle? _wait;
    private readonly EventWaitHandle? _refreshEvent;
    private readonly RegisteredWaitHandle? _refreshWait;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirst = createdNew;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        if (IsFirst)
        {
            _wait = ThreadPool.RegisterWaitForSingleObject(
                _showEvent, (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, executeOnlyOnce: false);
            _refreshEvent = new EventWaitHandle(false, EventResetMode.AutoReset, RefreshEventName);
            _refreshWait = ThreadPool.RegisterWaitForSingleObject(
                _refreshEvent, (_, _) => RefreshRequested?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, executeOnlyOnce: false);
        }
    }

    public bool IsFirst { get; }

    /// <summary>Raised on a thread-pool thread when another start asked to show the window.</summary>
    public event EventHandler? ShowRequested;

    /// <summary>Raised on a thread-pool thread when <c>--lock</c> in another process asked to re-read the folders.</summary>
    public event EventHandler? RefreshRequested;

    public void SignalFirstInstance() => _showEvent.Set();

    /// <summary>
    /// Tells a running FolderLatch (if any) to re-read its folders. Used by <c>--lock</c>, which runs without the
    /// single-instance check. Does nothing when no copy runs.
    /// </summary>
    public static void SignalRefresh()
    {
        if (EventWaitHandle.TryOpenExisting(RefreshEventName, out var refresh))
        {
            using (refresh)
            {
                refresh.Set();
            }
        }
    }

    public void Dispose()
    {
        _wait?.Unregister(null);
        _refreshWait?.Unregister(null);
        _showEvent.Dispose();
        _refreshEvent?.Dispose();
        if (IsFirst)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
    }
}
