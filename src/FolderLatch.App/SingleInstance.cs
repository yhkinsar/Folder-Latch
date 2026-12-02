namespace FolderLatch.App;

/// <summary>
/// One FolderLatch per Windows session. A second start signals the first one to show its window, then exits.
/// </summary>
internal sealed class SingleInstance : IDisposable
{
    private const string MutexName = @"Local\FolderLatch.Instance.7f3c2a91";
    private const string ShowEventName = @"Local\FolderLatch.Show.7f3c2a91";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle? _wait;

    public SingleInstance()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsFirst = createdNew;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);

        if (IsFirst)
        {
            _wait = ThreadPool.RegisterWaitForSingleObject(
                _showEvent, (_, _) => ShowRequested?.Invoke(this, EventArgs.Empty), null, Timeout.Infinite, executeOnlyOnce: false);
        }
    }

    public bool IsFirst { get; }

    /// <summary>Raised on a thread-pool thread when another start asked to show the window.</summary>
    public event EventHandler? ShowRequested;

    public void SignalFirstInstance() => _showEvent.Set();

    public void Dispose()
    {
        _wait?.Unregister(null);
        _showEvent.Dispose();
        if (IsFirst)
        {
            _mutex.ReleaseMutex();
        }

        _mutex.Dispose();
    }
}
