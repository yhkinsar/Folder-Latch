using System.Text;

namespace FolderLatch.Core.Tests;

/// <summary>"Recover folders" matching rules: path normalization, origin parsing, exact case-insensitive matching only.</summary>
public sealed class RecoveryPathsTests
{
    [Theory]
    [InlineData(@"D:\Private", @"D:\Private")]
    [InlineData(@"D:\Private\", @"D:\Private")]
    [InlineData(@"d:/private/", @"d:\private")]
    [InlineData(@"D:\Data\..\Private", @"D:\Private")]
    [InlineData(@"D:\Data\.\Private", @"D:\Data\Private")]
    [InlineData(@"E:\FolderLatch-Test\プライベート 写真", @"E:\FolderLatch-Test\プライベート 写真")]
    public void Normalize_FullPathWithoutTrailingSeparator(string input, string expected)
    {
        Assert.Equal(expected, RecoveryPaths.Normalize(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Private")]
    [InlineData(@"D:Private")]
    [InlineData(@"\Private")]
    [InlineData(@"\\server\share\Private")]
    [InlineData(@"\\?\D:\Private")]
    [InlineData(@"\\.\D:\Private")]
    [InlineData(@"D:\")]
    [InlineData(@"D:")]
    [InlineData(@"D:\.folderlatch-store")]
    [InlineData(@"D:\.folderlatch-store\0123456789abcdef0123456789abcdef")]
    [InlineData(@"D:\Data\.FolderLatch-Store\x")]
    [InlineData("D:\\Pri\nvate")]
    [InlineData("D:\\Pri\0vate")]
    public void Normalize_RefusesWhatCantBeALatchedFolder(string? input)
    {
        Assert.Null(RecoveryPaths.Normalize(input));
    }

    [Theory]
    [InlineData(@"D:\Private", @"d:\PRIVATE")]
    [InlineData(@"D:\Private", @"D:\Private\")]
    [InlineData(@"D:\Private", @"D:/Private")]
    [InlineData(@"D:\A\..\Private", @"D:\Private")]
    public void IsSameFolder_ExactIgnoringCase(string a, string b)
    {
        Assert.True(RecoveryPaths.IsSameFolder(a, b));
    }

    [Theory]
    [InlineData(@"D:\Private", @"D:\Private2")]
    [InlineData(@"D:\Private", @"D:\Privat")]
    [InlineData(@"D:\Private", @"E:\Private")]
    [InlineData(@"D:\Private", @"D:\Data\Private")]
    [InlineData(@"D:\Private", @"D:\Private\Sub")]
    [InlineData(@"D:\Private", null)]
    [InlineData(@"\\server\share\Private", @"\\server\share\Private")]
    public void IsSameFolder_NothingElse(string a, string? b)
    {
        Assert.False(RecoveryPaths.IsSameFolder(a, b));
    }

    [Fact]
    public void IsSameFolder_NoUnicodeFolding()
    {
        // "が" precomposed (U+304C) and decomposed (か + U+3099) are two different names on NTFS: never a match.
        Assert.False(RecoveryPaths.IsSameFolder("D:\\写真\u304C", "D:\\写真\u304B\u3099"));
    }

    [Fact]
    public void StoreFor_IsTheParentsStore()
    {
        Assert.Equal(@"D:\Data\.folderlatch-store", RecoveryPaths.StoreFor(@"D:\Data\Private\"));
        Assert.Null(RecoveryPaths.StoreFor(@"D:\"));
        Assert.Null(RecoveryPaths.StoreFor(@"\\server\share\Private"));
    }

    [Theory]
    [InlineData("D:\\Private\r\n", @"D:\Private")]
    [InlineData("D:\\Private\n", @"D:\Private")]
    [InlineData("D:\\Private", @"D:\Private")]
    [InlineData("E:\\FolderLatch-Test\\プライベート 写真\r\n", @"E:\FolderLatch-Test\プライベート 写真")]
    public void ParseOrigin_OneLine(string text, string expected)
    {
        Assert.Equal(expected, RecoveryPaths.ParseOrigin(Encoding.UTF8.GetBytes(text)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("\r\n")]
    [InlineData("D:\\Private\r\n\r\n")]
    [InlineData("D:\\Private\r\nD:\\Other\r\n")]
    [InlineData("D:\\Private\rD:\\Other")]
    [InlineData("Private\r\n")]
    [InlineData("\\\\server\\share\\Private\r\n")]
    [InlineData("D:\\\r\n")]
    [InlineData("\uFEFFD:\\Private\r\n")]
    public void ParseOrigin_RefusesAnythingElse(string text)
    {
        Assert.Null(RecoveryPaths.ParseOrigin(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void ParseOrigin_RefusesDamagedUtf8_AndHugeFiles()
    {
        Assert.Null(RecoveryPaths.ParseOrigin([(byte)'D', (byte)':', (byte)'\\', 0xC3, 0x28]));
        Assert.Null(RecoveryPaths.ParseOrigin(Encoding.UTF8.GetBytes(@"D:\" + new string('a', RecoveryPaths.MaxOriginBytes))));
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789abcdef.origin", "0123456789abcdef0123456789abcdef")]
    [InlineData("0123456789ABCDEF0123456789ABCDEF.ORIGIN", "0123456789abcdef0123456789abcdef")]
    public void IsOriginFileName_Valid(string name, string id)
    {
        Assert.True(RecoveryPaths.IsOriginFileName(name, out var parsed));
        Assert.Equal(id, parsed);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("x.origin")]
    [InlineData("0123456789abcdef0123456789abcdef.denies")]
    [InlineData("0123456789abcdef0123456789abcdef0.origin")]
    [InlineData("0123456789abcdef0123456789abcdeg.origin")]
    [InlineData("0123456789abcdef0123456789abcdef.origin.txt")]
    [InlineData("0123456789abcdef0123456789abcdef")]
    public void IsOriginFileName_Invalid(string? name)
    {
        Assert.False(RecoveryPaths.IsOriginFileName(name, out _));
    }
}
