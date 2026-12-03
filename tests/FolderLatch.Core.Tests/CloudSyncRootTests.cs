using System.Runtime.InteropServices;

namespace FolderLatch.Core.Tests;

/// <summary>
/// The cloud refusal (docs/LOCK-V2-DESIGN.md section 6) with a REAL sync root: a temp folder registered with
/// CfRegisterSyncRoot (no provider connected, no elevation), unregistered afterwards. The UI path can't reach this with a
/// provider-less root (the folder dialog treats it as a shell location), so the check is covered here. Skipped (passes
/// without asserting) where the cloud filter isn't available.
/// </summary>
public sealed class CloudSyncRootTests
{
    [Fact]
    public void CheckAdoptable_RefusesSyncRootAndFoldersInsideIt()
    {
        using var temp = new TempFolder();
        var root = Path.Combine(temp.Root, "CloudRoot");
        var inner = Path.Combine(root, "Inner");
        Directory.CreateDirectory(inner);
        Assert.Null(JunctionLatch.CheckAdoptable(inner));

        if (!Register(root))
        {
            return; // no cloud filter (e.g. some CI images)
        }

        try
        {
            Assert.True(VolumeInfo.IsInCloudSyncRoot(root));
            Assert.Contains("synced by OneDrive or another cloud app", JunctionLatch.CheckAdoptable(root), StringComparison.Ordinal);
            Assert.Contains("synced by OneDrive or another cloud app", JunctionLatch.CheckAdoptable(inner), StringComparison.Ordinal);
            Assert.Null(JunctionLatch.CheckAdoptable(temp.Private)); // a sibling outside the root is fine
        }
        finally
        {
            _ = CfUnregisterSyncRoot(root);
        }

        Assert.False(VolumeInfo.IsInCloudSyncRoot(root));
    }

    private static bool Register(string path)
    {
        try
        {
            var identity = "folderlatch-tests"u8.ToArray();
            var handle = GCHandle.Alloc(identity, GCHandleType.Pinned);
            try
            {
                var registration = new SyncRegistration
                {
                    StructSize = (uint)Marshal.SizeOf<SyncRegistration>(),
                    ProviderName = "FolderLatchTests",
                    ProviderVersion = "1.0",
                    SyncRootIdentity = handle.AddrOfPinnedObject(),
                    SyncRootIdentityLength = (uint)identity.Length,
                    ProviderId = new Guid("2c0c8b8e-3f6a-4d43-9f1e-6a3c1d2b4e5f"),
                };
                var policies = new SyncPolicies { StructSize = (uint)Marshal.SizeOf<SyncPolicies>() };
                return CfRegisterSyncRoot(path, ref registration, ref policies, 0) >= 0;
            }
            finally
            {
                handle.Free();
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SyncRegistration
    {
        public uint StructSize;
        public string ProviderName;
        public string ProviderVersion;
        public IntPtr SyncRootIdentity;
        public uint SyncRootIdentityLength;
        public IntPtr FileIdentity;
        public uint FileIdentityLength;
        public Guid ProviderId;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SyncPolicies
    {
        public uint StructSize;
        public ushort HydrationPrimary, HydrationModifier, PopulationPrimary, PopulationModifier;
        public uint InSync, HardLink, PlaceholderManagement;
    }

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    private static extern int CfRegisterSyncRoot(string path, ref SyncRegistration registration, ref SyncPolicies policies, int flags);

    [DllImport("cldapi.dll", CharSet = CharSet.Unicode)]
    private static extern int CfUnregisterSyncRoot(string path);
}
