using System.Text;

namespace FolderLatch.Core.Tests;

public sealed class DenyRecordTests : IDisposable
{
    private const string Volume = @"\\?\Volume{00000000-1111-2222-3333-444444444444}\";
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private string RecordPath => Path.Combine(_temp.Root, "x.denies");

    [Fact]
    public void Missing_IsNull()
    {
        Assert.Null(DenyRecord.Read(RecordPath));
    }

    [Fact]
    public void Read_WhileAnotherHandleAppends_Works()
    {
        // Independent review L2: the appender holds the record open for writing (FileShare.Read). A reader that allowed
        // only other readers failed with a sharing violation, so the folder read as Missing for a moment.
        DenyRecord.AppendState(RecordPath, Volume, DenyRecord.Locking);
        using var appender = new FileStream(RecordPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read);

        Assert.Equal(DenyRecord.Locking, DenyRecord.Read(RecordPath)!.LastState);
    }

    [Fact]
    public void ScanIncomplete_IsReadUntilTheNextStateLine()
    {
        DenyRecord.AppendState(RecordPath, Volume, DenyRecord.Locking);
        DenyRecord.AppendScanIncomplete(RecordPath, Volume, 3);

        var record = DenyRecord.Read(RecordPath)!;
        Assert.Equal(DenyRecord.Locking, record.LastState);
        Assert.Equal(3, record.ScanIncomplete);
        Assert.Contains("scan incomplete 3", File.ReadAllLines(RecordPath));

        DenyRecord.AppendState(RecordPath, Volume, DenyRecord.Locked);
        Assert.Null(DenyRecord.Read(RecordPath)!.ScanIncomplete);
        Assert.Throws<ArgumentOutOfRangeException>(() => DenyRecord.AppendScanIncomplete(RecordPath, Volume, 0));
    }

    [Fact]
    public void Append_WritesHeaderOnce_AndReadsBack()
    {
        var a = new RecordedTarget(0x12a4f, false, @"D:\.folderlatch-store\id\photos\a b.jpg");
        var b = new RecordedTarget(UInt128.MaxValue, true, @"D:\.folderlatch-store\id\視頻");

        DenyRecord.AppendState(RecordPath, Volume, DenyRecord.Locking);
        DenyRecord.AppendTargets(RecordPath, Volume, [a, b]);
        DenyRecord.AppendTargets(RecordPath, "other", [a]); // duplicate ID, header not repeated
        DenyRecord.AppendState(RecordPath, Volume, DenyRecord.Locked);

        var lines = File.ReadAllLines(RecordPath, Encoding.UTF8);
        Assert.Equal(
        [
            "FLDENY 1",
            "volume " + Volume,
            "state locking",
            @"T F 00000000000000000000000000012a4f D:\.folderlatch-store\id\photos\a b.jpg",
            @"T D ffffffffffffffffffffffffffffffff D:\.folderlatch-store\id\視頻",
            @"T F 00000000000000000000000000012a4f D:\.folderlatch-store\id\photos\a b.jpg",
            "state locked",
        ], lines);
        Assert.NotEqual(0xEF, File.ReadAllBytes(RecordPath)[0]); // no BOM: `for /f` reads the first line as is

        var record = DenyRecord.Read(RecordPath)!;
        Assert.Equal(Volume, record.Volume);
        Assert.Equal(DenyRecord.Locked, record.LastState);
        Assert.Equal([a, b], record.Targets);
    }

    [Fact]
    public void CutOffLine_IsIgnored_AndDoesNotSwallowTheNextAppend()
    {
        DenyRecord.AppendState(RecordPath, Volume, DenyRecord.Locking);
        File.AppendAllText(RecordPath, "T F 0000000000000000000000", new UTF8Encoding(false)); // crash mid-line

        DenyRecord.AppendState(RecordPath, Volume, DenyRecord.Locked);

        var record = DenyRecord.Read(RecordPath)!;
        Assert.Equal(DenyRecord.Locked, record.LastState);
        Assert.Empty(record.Targets);
    }

    [Theory]
    [InlineData("T F 12a4f C:\\a")]                                  // id too short
    [InlineData("T X 00000000000000000000000000012a4f C:\\a")]       // bad kind
    [InlineData("T F 0000000000000000000000000001zzzz C:\\a")]       // not hex
    [InlineData("T F 00000000000000000000000000012a4f")]             // no path
    [InlineData("scan incomplete 2")]                                // a future line kind
    public void BadLines_AreIgnored(string line)
    {
        Assert.False(DenyRecord.TryParseTarget(line, out _));
    }

    [Fact]
    public void NewlinesInAPath_CannotStartAFakeLine()
    {
        var target = new RecordedTarget(1, false, "C:\\a\r\nstate unlocking");

        DenyRecord.AppendTargets(RecordPath, Volume, [target]);

        Assert.Null(DenyRecord.Read(RecordPath)!.LastState);
    }
}
