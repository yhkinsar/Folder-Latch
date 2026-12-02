using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;

namespace FolderLatch.Core;

/// <summary>
/// Minimal MS-SHLLINK reader: header, LinkTargetIDList, LinkInfo, StringData (skipped) and ExtraData (tracker and
/// environment blocks). Works on bytes already in memory: never opens, resolves or changes the link or its target.
/// Malformed input gives null, never an exception.
/// </summary>
internal static class ShellLinkFile
{
    /// <summary>HeaderSize (0x4C) followed by CLSID_ShellLink {00021401-0000-0000-C000-000000000046}.</summary>
    private static readonly byte[] Header =
        [0x4C, 0, 0, 0, 0x01, 0x14, 0x02, 0, 0, 0, 0, 0, 0xC0, 0, 0, 0, 0, 0, 0, 0x46];

    private const int HeaderSize = 0x4C;
    private const uint HasLinkTargetIdList = 0x1;
    private const uint HasLinkInfo = 0x2;
    private const uint IsUnicode = 0x80;
    private const uint VolumeIdAndLocalBasePath = 0x1;
    private const uint CommonNetworkRelativeLinkAndPathSuffix = 0x2;
    private const uint TrackerSignature = 0xA0000003;
    private const uint EnvironmentSignature = 0xA0000001;

    /// <summary>Every shell link embedded in a blob (a customDestinations-ms file is links with a small framing).</summary>
    public static List<ShellLinkData> ScanBlob(byte[] bytes)
    {
        var links = new List<ShellLinkData>();
        var from = 0;
        while (from < bytes.Length)
        {
            var at = bytes.AsSpan(from).IndexOf(Header);
            if (at < 0)
            {
                break;
            }

            at += from;
            var link = Parse(bytes, at);
            if (link is not null)
            {
                links.Add(link);
                from = at + Math.Max(link.Length, Header.Length);
            }
            else
            {
                from = at + Header.Length;
            }
        }

        return links;
    }

    /// <summary>Parses one link starting at <paramref name="offset"/>. Null if it isn't a well-formed link.</summary>
    public static ShellLinkData? Parse(byte[] bytes, int offset = 0)
    {
        if (offset < 0 || offset + HeaderSize > bytes.Length || !bytes.AsSpan(offset, Header.Length).SequenceEqual(Header))
        {
            return null;
        }

        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            return ParseCore(bytes, offset, pin.AddrOfPinnedObject());
        }
        catch (Exception e) when (e is ArgumentException or IndexOutOfRangeException or OverflowException)
        {
            return null;
        }
        finally
        {
            pin.Free();
        }
    }

    private static ShellLinkData? ParseCore(byte[] b, int offset, IntPtr basePtr)
    {
        var flags = U32(b, offset + 0x14);
        var p = offset + HeaderSize;
        byte[]? idList = null;
        string? linkInfoPath = null, envPath = null;
        var network = false;
        Guid? droid = null, birth = null;

        if ((flags & HasLinkTargetIdList) != 0)
        {
            var size = U16(b, p);
            if (p + 2 + size > b.Length)
            {
                return null;
            }

            if (size >= 2)
            {
                idList = b.AsSpan(p + 2, size).ToArray();
            }

            p += 2 + size;
        }

        if ((flags & HasLinkInfo) != 0)
        {
            var size = checked((int)U32(b, p));
            if (size < 0x1C || p + size > b.Length)
            {
                return null;
            }

            var headerSize = (int)U32(b, p + 4);
            var infoFlags = U32(b, p + 8);
            var basePathOffset = (int)U32(b, p + 16);
            var suffixOffset = (int)U32(b, p + 24);
            string? basePath = null, suffix = null;
            if (headerSize >= 0x24)
            {
                var basePathOffsetUnicode = (int)U32(b, p + 28);
                var suffixOffsetUnicode = (int)U32(b, p + 32);
                if ((infoFlags & VolumeIdAndLocalBasePath) != 0 && basePathOffsetUnicode != 0)
                {
                    basePath = UnicodeString(b, p + basePathOffsetUnicode, p + size);
                }

                if (suffixOffsetUnicode != 0)
                {
                    suffix = UnicodeString(b, p + suffixOffsetUnicode, p + size);
                }
            }

            if ((infoFlags & VolumeIdAndLocalBasePath) != 0 && basePath is null && basePathOffset != 0)
            {
                basePath = AnsiString(b, basePtr, p + basePathOffset, p + size);
            }

            if (suffix is null && suffixOffset != 0)
            {
                suffix = AnsiString(b, basePtr, p + suffixOffset, p + size);
            }

            network = (infoFlags & CommonNetworkRelativeLinkAndPathSuffix) != 0;
            if (basePath is not null)
            {
                linkInfoPath = string.IsNullOrEmpty(suffix) ? basePath : basePath.TrimEnd('\\') + "\\" + suffix;
            }

            p += size;
        }

        // StringData: NAME, RELATIVE_PATH, WORKING_DIR, COMMAND_LINE_ARGUMENTS, ICON_LOCATION (each a counted string).
        var unicode = (flags & IsUnicode) != 0;
        foreach (var bit in new uint[] { 0x4, 0x8, 0x10, 0x20, 0x40 })
        {
            if ((flags & bit) != 0)
            {
                p += 2 + (U16(b, p) * (unicode ? 2 : 1));
            }
        }

        // ExtraData blocks until the terminal block (size < 4).
        while (p + 4 <= b.Length)
        {
            var blockSize = checked((int)U32(b, p));
            if (blockSize < 4)
            {
                p += 4;
                break;
            }

            if (blockSize < 8 || p + blockSize > b.Length)
            {
                break;
            }

            var signature = U32(b, p + 4);
            if (signature == TrackerSignature && blockSize >= 0x60)
            {
                droid = new Guid(b.AsSpan(p + 48, 16));
                birth = new Guid(b.AsSpan(p + 80, 16));
            }
            else if (signature == EnvironmentSignature && blockSize >= 0x314)
            {
                var target = UnicodeString(b, p + 268, p + 268 + 520) ?? AnsiString(b, basePtr, p + 8, p + 8 + 260);
                envPath = string.IsNullOrEmpty(target) ? null : Environment.ExpandEnvironmentVariables(target);
            }

            p += blockSize;
        }

        return new ShellLinkData(linkInfoPath, idList, envPath, network, droid, birth, Math.Min(p, b.Length) - offset);
    }

    private static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at, 4));

    private static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at, 2));

    /// <summary>NUL-terminated UTF-16 string at <paramref name="at"/>, not reading past <paramref name="limit"/>.</summary>
    private static string? UnicodeString(byte[] b, int at, int limit)
    {
        limit = Math.Min(limit, b.Length);
        var end = at;
        while (end + 1 < limit && (b[end] != 0 || b[end + 1] != 0))
        {
            end += 2;
        }

        return end <= at ? null : Encoding.Unicode.GetString(b, at, end - at);
    }

    /// <summary>NUL-terminated string in the system ANSI code page (what the shell wrote), within the limit.</summary>
    private static string? AnsiString(byte[] b, IntPtr basePtr, int at, int limit)
    {
        limit = Math.Min(limit, b.Length);
        if (at < 0 || at >= limit)
        {
            return null;
        }

        var end = Array.IndexOf(b, (byte)0, at, limit - at);
        if (end < 0)
        {
            end = limit;
        }

        return end == at ? null : Marshal.PtrToStringAnsi(basePtr + at, end - at);
    }
}
