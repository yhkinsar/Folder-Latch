using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// Windows DPAPI for the current user (CryptProtectData / CryptUnprotectData, no NuGet package). Data protected here can
/// be read back only by the same Windows account on the same install (lost after a Windows reinstall or a new account;
/// see docs/LOCK-V2-DESIGN.md section 4). Used to keep a folder's store id out of plain text in the settings file.
/// </summary>
public static partial class Dpapi
{
    /// <summary>Entropy for store ids, so other DPAPI data of this user can't be swapped in.</summary>
    public const string StoreIdEntropy = "FolderLatch.v2";

    private const int UiForbidden = 0x1;

    [StructLayout(LayoutKind.Sequential)]
    private struct DATA_BLOB
    {
        public int Size;
        public IntPtr Data;
    }

    public static byte[] Protect(byte[] data, byte[]? entropy = null) => Run(data, entropy, protect: true);

    /// <exception cref="CryptographicException">The data was not protected by this user, or is damaged.</exception>
    public static byte[] Unprotect(byte[] data, byte[]? entropy = null) => Run(data, entropy, protect: false);

    /// <summary>A store id protected for the settings file (base64).</summary>
    public static string ProtectStoreId(string id) =>
        Convert.ToBase64String(Protect(Encoding.UTF8.GetBytes(id), Encoding.UTF8.GetBytes(StoreIdEntropy)));

    /// <summary>The store id, or null if this user can't read it (other account, reinstall, damaged text).</summary>
    public static string? TryUnprotectStoreId(string? protectedId)
    {
        if (string.IsNullOrWhiteSpace(protectedId))
        {
            return null;
        }

        try
        {
            var bytes = Unprotect(Convert.FromBase64String(protectedId), Encoding.UTF8.GetBytes(StoreIdEntropy));
            return Encoding.UTF8.GetString(bytes);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return null;
        }
    }

    private static byte[] Run(byte[] data, byte[]? entropy, bool protect)
    {
        ArgumentNullException.ThrowIfNull(data);
        var input = GCHandle.Alloc(data, GCHandleType.Pinned);
        var salt = GCHandle.Alloc(entropy ?? [], GCHandleType.Pinned);
        var output = default(DATA_BLOB);
        try
        {
            var inBlob = new DATA_BLOB { Size = data.Length, Data = input.AddrOfPinnedObject() };
            var saltBlob = new DATA_BLOB { Size = entropy?.Length ?? 0, Data = salt.AddrOfPinnedObject() };
            var ok = protect
                ? CryptProtectData(ref inBlob, null, ref saltBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output)
                : CryptUnprotectData(ref inBlob, IntPtr.Zero, ref saltBlob, IntPtr.Zero, IntPtr.Zero, UiForbidden, out output);
            if (!ok)
            {
                throw new CryptographicException(Marshal.GetLastPInvokeError());
            }

            var result = new byte[output.Size];
            Marshal.Copy(output.Data, result, 0, output.Size);
            return result;
        }
        finally
        {
            if (output.Data != IntPtr.Zero)
            {
                LocalFree(output.Data);
            }

            input.Free();
            salt.Free();
        }
    }

    [LibraryImport("crypt32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptProtectData(ref DATA_BLOB data, string? description, ref DATA_BLOB entropy, IntPtr reserved,
        IntPtr prompt, int flags, out DATA_BLOB output);

    [LibraryImport("crypt32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CryptUnprotectData(ref DATA_BLOB data, IntPtr description, ref DATA_BLOB entropy, IntPtr reserved,
        IntPtr prompt, int flags, out DATA_BLOB output);

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr LocalFree(IntPtr memory);
}
