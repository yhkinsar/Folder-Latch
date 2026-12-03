using System.Security.Cryptography;
using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// One operation per store at a time (docs/LOCK-V2-DESIGN.md section 9): a named mutex per
/// <c>&lt;parent&gt;\.folderlatch-store</c>, <c>Local\FolderLatch.Store.&lt;16 hex of SHA-256&gt;</c> (nothing readable in the
/// name). A named mutex also excludes other threads of the same process, so the latch worker, the sign-out lock on the
/// SystemEvents thread and <c>--lock</c> in a second process never work on the same folder at once. Owned by the thread
/// that entered; dispose on that thread.
/// </summary>
public sealed class StoreGate : IDisposable
{
    private readonly List<Mutex> _held;

    private StoreGate(List<Mutex> held) => _held = held;

    /// <summary>
    /// The mutex name for the store of <paramref name="folderPath"/> (a folder's old path). Folders with the same parent
    /// share it.
    /// </summary>
    public static string NameFor(string folderPath)
    {
        var full = Path.GetFullPath(folderPath).TrimEnd('\\', '/');
        var parent = Path.GetDirectoryName(full) ?? full;
        var store = Path.Combine(parent, JunctionLatch.StoreName).ToUpperInvariant();
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(store)));
        return @"Local\FolderLatch.Store." + hash[..16];
    }

    /// <summary>
    /// Enters the gates of every store that <paramref name="folderPaths"/> live in, in a fixed order (no deadlock). Waits up
    /// to <paramref name="timeout"/> for each. Returns null if one was not free in time (nothing is held then).
    /// </summary>
    public static StoreGate? TryEnter(IEnumerable<string> folderPaths, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(folderPaths);
        var names = folderPaths
            .Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p))
            .Select(NameFor)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToList();
        var held = new List<Mutex>();
        foreach (var name in names)
        {
            var mutex = new Mutex(initiallyOwned: false, name);
            bool entered;
            try
            {
                entered = mutex.WaitOne(timeout);
            }
            catch (AbandonedMutexException)
            {
                entered = true; // the other process died while holding it: every step is idempotent, carry on
            }

            if (!entered)
            {
                mutex.Dispose();
                Release(held);
                return null;
            }

            held.Add(mutex);
        }

        return new StoreGate(held);
    }

    /// <summary>As <see cref="TryEnter"/>, but after the timeout carries on without the gates that were not free (for locks:
    /// lock wins, and every lock step is idempotent). <paramref name="timeout"/> is the total wait for all gates, not per
    /// gate, so a sign-out lock of folders in several busy stores waits at most that long.</summary>
    public static StoreGate EnterOrProceed(IEnumerable<string> folderPaths, TimeSpan timeout)
    {
        ArgumentNullException.ThrowIfNull(folderPaths);
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        var held = new List<Mutex>();
        foreach (var path in folderPaths.Where(p => !string.IsNullOrWhiteSpace(p) && Path.IsPathFullyQualified(p))
                     .Select(NameFor).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var mutex = new Mutex(initiallyOwned: false, path);
            bool entered;
            try
            {
                entered = mutex.WaitOne(TimeSpan.FromMilliseconds(Math.Max(0, deadline - Environment.TickCount64)));
            }
            catch (AbandonedMutexException)
            {
                entered = true;
            }

            if (entered)
            {
                held.Add(mutex);
            }
            else
            {
                mutex.Dispose();
            }
        }

        return new StoreGate(held);
    }

    public void Dispose() => Release(_held);

    private static void Release(List<Mutex> held)
    {
        for (var i = held.Count - 1; i >= 0; i--)
        {
            try
            {
                held[i].ReleaseMutex();
            }
            catch (ApplicationException)
            {
                // Not owned by this thread (should not happen): nothing to release.
            }

            held[i].Dispose();
        }

        held.Clear();
    }
}
