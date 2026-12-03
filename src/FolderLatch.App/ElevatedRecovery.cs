using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using FolderLatch.Core;

namespace FolderLatch.App;

/// <summary>
/// The ONLY place where FolderLatch asks for administrator rights: "Recover folders" starts one elevated copy of itself
/// (ShellExecute verb "runas", <c>--recover-ownership --sid &lt;this user&gt; --settings &lt;settings file&gt;</c>) when the
/// storage of a folder belongs to another Windows account. That copy only changes owners (<see cref="OwnershipRepair"/>)
/// and exits; this app waits for it without blocking the window, then does all the rest without elevation.
/// <para>
/// Debug builds only: with <c>FOLDERLATCH_TEST_ELEVATION_LOG=&lt;file&gt;</c> the request is appended to that file instead
/// of starting anything, and treated like a cancelled prompt, so the functional test can see whether elevation WOULD be
/// requested without ever elevating.
/// </para>
/// </summary>
internal static class ElevatedRecovery
{
    private const int ErrorCancelled = 1223;

    /// <summary>Starts the helper and waits for it.</summary>
    /// <returns>The helper's exit code (<see cref="OwnershipRepair.ExitDone"/>, ...), or null if the user cancelled the prompt.</returns>
    /// <exception cref="Win32Exception">The helper could not be started.</exception>
    public static async Task<int?> RunAsync(string settingsPath)
    {
        SecurityIdentifier user;
        using (var identity = WindowsIdentity.GetCurrent())
        {
            user = identity.User ?? throw new InvalidOperationException("The current Windows user has no SID.");
        }

        var arguments = OwnershipRepair.Arguments(user, settingsPath);
#if DEBUG // the Release exe has no trace of this seam
        if (Environment.GetEnvironmentVariable("FOLDERLATCH_TEST_ELEVATION_LOG") is { Length: > 0 } log)
        {
            try
            {
                File.AppendAllText(log, $"{DateTime.Now:HH:mm:ss.fff}\trunas\t{arguments}{Environment.NewLine}");
            }
            catch (IOException)
            {
                // Test aid only.
            }

            return null;
        }
#endif

        Process? process;
        try
        {
            process = Process.Start(new ProcessStartInfo(AppPaths.ExePath, arguments)
            {
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppPaths.ExeDirectory,
            });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return null; // the user said No (or closed the prompt): nothing was started
        }

        if (process is null)
        {
            throw new Win32Exception("The administrator step did not start.");
        }

        using (process)
        {
            await process.WaitForExitAsync().ConfigureAwait(true);
            return process.ExitCode;
        }
    }
}
