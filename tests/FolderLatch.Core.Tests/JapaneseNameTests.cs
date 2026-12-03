using System.Text;

namespace FolderLatch.Core.Tests;

/// <summary>
/// Japanese names (kanji, hiragana, katakana, full-width letters and the ideographic space) and a path near MAX_PATH:
/// adopt, origin file, real shortcut scan (link and jump lists), deny record, lock, unlock, release, settings round-trip.
/// Real NTFS in %TEMP%; synthetic links only.
/// </summary>
public sealed class JapaneseNameTests : IDisposable
{
    private readonly TempFolder _temp = new();
    private readonly string _folder;
    private readonly string _links;
    private readonly string _longRel;

    private static readonly string Kyoto = Path.Combine("写真 アルバム", "旅行 2026", "京都の写真.jpg");
    private static readonly string Trip = Path.Combine("写真 アルバム", "旅行 2026");
    private static readonly string Letter = Path.Combine("ひらがな の てがみ", "てがみ 01.txt");
    private static readonly string FullWidth = Path.Combine("ＦＵＬＬ　ＷＩＤＴＨ　フォルダ", "全角　ファイル　１.txt");
    private const string Memo = "メモ.txt";

    public JapaneseNameTests()
    {
        _folder = Path.Combine(_temp.Root, "プライベート 写真");
        _links = Path.Combine(_temp.Root, "リンク");
        Directory.CreateDirectory(_links);
        foreach (var rel in new[] { Kyoto, Letter, FullWidth, Memo })
        {
            Write(rel, "内容 " + rel);
        }

        // A file whose full path is 240 characters at the folder's own path (more once it is in the store).
        var stem = Path.Combine(_folder, "長い名前 ");
        var dirName = "長い名前 " + new string('長', 240 - stem.Length - 1 - "長いファイル名.txt".Length);
        _longRel = Path.Combine(dirName, "長いファイル名.txt");
        Write(_longRel, "long");
        Assert.Equal(240, Path.Combine(_folder, _longRel).Length);
    }

    public void Dispose() => _temp.Dispose();

    private void Write(string rel, string text)
    {
        var path = Path.Combine(_folder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void AdoptLockUnlockRelease_WithJapaneseNames_AndALongPath()
    {
        var folder = AdoptedFolder.CreateNew(_folder);
        JunctionLatch.Adopt(folder);
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        Assert.Equal(new UTF8Encoding(false).GetBytes(_folder + "\r\n"), File.ReadAllBytes(folder.OriginPath));
        Assert.True(Path.Combine(folder.IdFolder, _longRel).Length > 260);

        // Shortcuts through the old (junction) path, as Explorer records them, plus two jump lists.
        TestShellLinks.Create(Path.Combine(_links, "京都の写真.jpg.lnk"), Path.Combine(_folder, Kyoto));
        TestShellLinks.Create(Path.Combine(_links, "旅行 2026.lnk"), Path.Combine(_folder, Trip));
        TestShellLinks.Create(Path.Combine(_links, "長い名前.lnk"), Path.Combine(_folder, _longRel));
        var tmp = Path.Combine(_temp.Root, "tmp");
        Directory.CreateDirectory(tmp);
        var j1 = TestShellLinks.Create(Path.Combine(tmp, "a.lnk"), Path.Combine(_folder, Letter));
        var j2 = TestShellLinks.Create(Path.Combine(tmp, "b.lnk"), Path.Combine(_folder, FullWidth));
        TestShellLinks.WriteCustom(Path.Combine(_links, "5f7b5f1e01b83767.customDestinations-ms"), [j1]);
        TestShellLinks.WriteAutomatic(Path.Combine(_links, "a7bd71699cd38d1c.automaticDestinations-ms"), [j2]);

        var report = JunctionLatch.Lock(folder, new ShortcutScanner([_links]));

        Assert.Equal(LatchState.Locked, JunctionLatch.GetState(folder));
        Assert.False(Path.Exists(_folder));
        Assert.Equal(5, report.NewlyRecorded);
        var record = DenyRecord.Read(folder.RecordPath)!;
        var expected = new[] { Kyoto, Trip, _longRel, Letter, FullWidth }.Select(r => Path.Combine(folder.IdFolder, r)).Order().ToList();
        Assert.Equal(expected, record.Targets.Select(t => t.Path).Order().ToList());
        foreach (var rel in new[] { Kyoto, _longRel, Letter, FullWidth })
        {
            Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(Path.Combine(folder.IdFolder, rel)));
        }

        Assert.Throws<UnauthorizedAccessException>(() => Directory.GetFiles(Path.Combine(folder.IdFolder, Trip)));
        Assert.Equal("内容 " + Memo, File.ReadAllText(Path.Combine(folder.IdFolder, Memo))); // known gap: untargeted file

        JunctionLatch.Unlock(folder);
        Assert.Equal(LatchState.Unlocked, JunctionLatch.GetState(folder));
        Assert.Equal("内容 " + Kyoto, File.ReadAllText(Path.Combine(_folder, Kyoto)));
        Assert.Equal("long", File.ReadAllText(Path.Combine(_folder, _longRel)));
        Assert.Empty(V2Folder.FilesWithV2Deny(folder.IdFolder));

        JunctionLatch.Release(folder);
        Assert.False(File.GetAttributes(_folder).HasFlag(FileAttributes.ReparsePoint));
        Assert.Equal("内容 " + FullWidth, File.ReadAllText(Path.Combine(_folder, FullWidth)));
        Assert.False(Directory.Exists(folder.Store));
    }

    [Fact]
    public void Settings_RoundTrip_JapanesePath_AndProtectedId()
    {
        var store = new SettingsStoreV3(Path.Combine(_temp.Root, "アプリ", SettingsStoreV3.FileName));
        var folder = AdoptedFolder.CreateNew(_folder);
        var entry = new FolderEntry(_folder) { Status = FolderStatus.Adopted };
        entry.SetStoreId(folder.Id);
        var settings = new LatchSettings { Folders = [entry], TrayName = "フォルダ ラッチ" };
        settings.SetCode(UnlockCode.Create("1234", 1_000));

        store.Save(settings);
        var loaded = store.Load()!;

        var back = Assert.Single(loaded.Folders);
        Assert.Equal(_folder, back.Path);
        Assert.Equal("プライベート 写真", back.Name);
        Assert.Equal(folder.Id, back.GetStoreId());
        Assert.Equal("フォルダ ラッチ", loaded.TrayName);
        Assert.DoesNotContain(folder.Id, File.ReadAllText(store.SettingsPath), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void PutBackByHand_JapaneseFolder_RemoveForgetsIt()
    {
        var folder = AdoptedFolder.CreateNew(_folder);
        JunctionLatch.Adopt(folder);
        TestShellLinks.Create(Path.Combine(_links, "京都の写真.jpg.lnk"), Path.Combine(_folder, Kyoto));
        JunctionLatch.Lock(folder, new ShortcutScanner([_links]));
        Directory.Move(folder.IdFolder, _folder); // careless restore: denies and record left

        Assert.Equal(LatchState.NotAdopted, JunctionLatch.GetState(folder));
        JunctionLatch.Release(folder);

        Assert.Empty(V2Folder.FilesWithV2Deny(_folder));
        Assert.Equal("内容 " + Kyoto, File.ReadAllText(Path.Combine(_folder, Kyoto)));
        Assert.False(Directory.Exists(folder.Store));
    }
}
