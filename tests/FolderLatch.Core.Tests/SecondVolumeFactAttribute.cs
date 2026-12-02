namespace FolderLatch.Core.Tests;

/// <summary>
/// A test that needs a second local NTFS volume besides the one holding %TEMP%. It uses only the dedicated bench scratch
/// folder <c>E:\flbench-lockscale</c>, and only when that folder carries its <c>.folderlatch-bench</c> marker;
/// otherwise the test is skipped with the reason.
/// </summary>
public sealed class SecondVolumeFactAttribute : FactAttribute
{
    public const string ScratchFolder = @"E:\flbench-lockscale";
    private const string Marker = ".folderlatch-bench";

    public SecondVolumeFactAttribute()
    {
        Skip = Reason();
    }

    private static string? Reason()
    {
        try
        {
            if (!File.Exists(Path.Combine(ScratchFolder, Marker)))
            {
                return $"No second test volume: {ScratchFolder} with its {Marker} marker does not exist.";
            }

            var drive = new DriveInfo(ScratchFolder[..1]);
            if (drive.DriveType != DriveType.Fixed || !string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase))
            {
                return $"{ScratchFolder} is not on a local fixed NTFS drive.";
            }

            var tempVolume = ScannerNative.VolumeGuidPath(ScannerNative.VolumeMountPoint(Path.GetTempPath()) ?? "");
            var scratchVolume = ScannerNative.VolumeGuidPath(ScannerNative.VolumeMountPoint(ScratchFolder) ?? "");
            if (tempVolume is null || scratchVolume is null || string.Equals(tempVolume, scratchVolume, StringComparison.OrdinalIgnoreCase))
            {
                return $"{ScratchFolder} is on the same volume as %TEMP%.";
            }

            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return "Second test volume not usable: " + e.Message;
        }
    }
}
