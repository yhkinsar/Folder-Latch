# Jump-list reader vs REAL Windows-written jump lists (2026-12-02)

Tool: [`tools/bench/JumpListCheck/`](../../../tools/bench/JumpListCheck/) (compiles the prototype's `JumpLists.cs`,
`Links.cs`, `Native.cs` from `tools/bench/ShortcutLatch/` unchanged). Windows 11 Pro 10.0.26300, non-elevated.
Test AppUserModelID `FolderLatch.Bench.JumpListTest`; test tree `E:\flbench-jlcheck\store\` (real folder) with
`E:\flbench-jlcheck\Visible` = junction to it (the adopted layout); files `FLJLTest-alpha.txt`, `FLJLTest-beta.txt`
(opened by real path) and `FLJLTest-folder\FLJLTest-gamma.txt` + the folder itself (opened through the junction).
Only the test AppID's jump-list pair and the test Recent links were read; every other file in `Recent`,
`AutomaticDestinations`, `CustomDestinations` was listed by name/size/time only.

## Result

| Kind | Reader works on the real file? | Evidence |
|---|---|---|
| customDestinations-ms (ICustomDestinationList: 1 custom category + 1 user task) | **Yes** | 2,621-byte file; header version 2, 2 categories, footer `BABFFBAB`. `ReadCustom` found 3/3 links (786, 920, 797 bytes, each parsed to its full length). LinkInfo and IDList paths as given to `SetPath` (two via the junction, one real). Each has a 96-byte tracker block; its droid object ID = birth object ID = the target's NTFS object ID (3/3 MATCH). `Resolve(NO_UI\|NOUPDATE)` on the bytes returns the same path. |
| automaticDestinations-ms (SHAddToRecentDocs + SHARD_APPIDINFO) | **Not verified with entries** | Windows created `<stem>.automaticDestinations-ms` for the test AppID (1,536 bytes) but it held only an **empty `DestList` stream (0 bytes) and no link streams**. `ReadAutomatic` opened it (STGM_READ\|DENY_NONE fails 0x800300FF STG_E_INVALIDFLAG, then STGM_TRANSACTED works: 8–17 ms first read, ~1 ms after) and returned 0 links without error. The test items went instead into a pre-existing 2.9 MB list (`5f7b5f1e01b83767`, almost certainly Explorer's Quick Access/Home recent list), which was not read. Same with a test ProgID registered for `.txt` (`AppUserModelID` value + `OpenWithProgids`) and SHCNE_ASSOCCHANGED, and with SetCurrentProcessExplicitAppUserModelID + SHARD_PATHW. So the DestList format version on this build was not observed. |
| Recent\*.lnk (written by the same SHAddToRecentDocs calls) | **Yes** | 4 test links (704–929 bytes) fully parsed; paths as passed (junction path kept for gamma and the folder); 96-byte tracker in all 4, object ID MATCH 4/4; `IShellLinkW` + `CopyDataBlock` agree. Windows also adds a link to each file's parent folder (`store.lnk`). |

Reader problems found: none in parsing. Notes for the design:

- An automatic list with zero entries is normal for an AppID Windows doesn't treat as a registered handler; the reader
  handles it (0 links). To test a populated automatic list, a real registered app (Start-menu shortcut with the AppID,
  or a packaged app) is probably needed.
- The first `ReadAutomatic` attempt (READ|DENY_NONE without TRANSACTED) always fails on real files too; trying
  TRANSACTED first saves a failed open (cosmetic).
- The automatic list's `DestList` entries also carry droid/birth object IDs; the reader skips `DestList` (fine while
  each numbered stream has its own tracker block, as in all links seen here).
- Items under `%TEMP%` are not recorded by SHAddToRecentDocs at all (first attempt from the scratchpad created no
  Recent link and no automatic entry), so jump-list tests need a root outside %TEMP%.
- The AppID -> file-name hash is not the CRC-64 (Jones) guess in the tool; the test files were identified as the only
  stem NEW in both folders.

## Profile side effects (cleanup)

Created and removed (confirmed gone by a final name listing):

- `AutomaticDestinations\127afaac0c0605ed.automaticDestinations-ms` (test AppID; `RemoveAllDestinations` left it, deleted)
- `CustomDestinations\127afaac0c0605ed.customDestinations-ms` (removed by `DeleteList`)
- `Recent\FLJLTest-alpha.txt.lnk`, `FLJLTest-beta.txt.lnk`, `FLJLTest-gamma.txt.lnk`, `FLJLTest-folder.lnk`, `store.lnk`
- 5 empty (1,536-byte) automaticDestinations files created as a side effect of `IApplicationDestinations.SetAppID` +
  `RemoveDestination` with guessed Explorer AppIDs (all returned 0x80070490 not found); deleted.
- `HKCU\Software\Classes\FolderLatch.Bench.JumpListTest.txt` and the value of that name under
  `HKCU\Software\Classes\.txt\OpenWithProgids` (pre-existing key; only the value was added and removed).
- Test trees `E:\flbench-jlcheck` and the scratchpad `jlcheck` (junctions removed first with RemoveDirectory).

Not reversible / left behind:

- **Windows evicted 5 of the owner's oldest Recent links** when the 5 new test links were added (Recent stays at its
  cap of 541 links). Re-running with the same names only updated the existing links (no further eviction).
- `5f7b5f1e01b83767.automaticDestinations-ms` (pre-existing, owner's) grew by ~3.6 KB with the test items; their
  targets no longer exist. Removing them needs that list's AppID (unknown) or reading the list, which was not done.
