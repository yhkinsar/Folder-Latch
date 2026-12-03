# Test environment for FolderLatch v2

Throw-away folders that imitate the owner's `G:\1`, so automated tests and the owner's full manual test never touch
the real folder. **Drive G: is refused by every script**, as are drive roots and any root without the
`.folderlatch-bench` marker (except when `New-TestEnv.ps1` creates a root fresh). Nothing here is part of
`FolderLatch.slnx`, `build.ps1` or CI. Needs PowerShell 7, no elevation.

## Rules

- **Exit your own FolderLatch before testing; only one can run per Windows session** (single-instance mutex). The
  scripts refuse to run while any `FolderLatch.exe` is running and never kill one.
- **Never add `G:\1` (or any real folder) to a test copy.** Add only the folders below.
- Unlock code of every test copy: **`test1234`** (PBKDF2, 1,000 iterations in the v1.0 settings file).

## What is where

| Path | What |
|---|---|
| `E:\FolderLatch-Test\Private-Big` | Imitates `G:\1`: `Archive\` bulk tree (default 50,000 items, ~22 per folder) plus real files: `Readme-Private.txt`, `Documents\notes.txt`, `Documents\budget.csv`, `Photos\holiday.jpg` (jpg-like bytes), `Tools\timeout.exe` (a real small exe, runs), `Projects\Alpha\Beta\deep.txt` |
| `E:\FolderLatch-Test\Private-Photos` | 300 small jpg-like files in 5 subfolders |
| `H:\FolderLatch-Test\Private-Docs` | Small text documents (second drive: local SSD) |
| `E:\FolderLatch-Test\Not-Latched` | Control folder, never latched |
| `E:\FolderLatch-Test\プライベート 写真` | Japanese names (functional-test `s13`, TESTING section JP): 265 files in 6 folders with kanji, hiragana, katakana, full-width letters and the ideographic space, e.g. `写真 アルバム\旅行 2026\京都の写真.jpg`, and one file in `長い名前 長長…` whose full path is 240 characters. Not in the v1.0 settings unless `Lock-TestEnvV1.ps1 -WithJapanese`. An environment made before it gets it (and its manifest entry) at the next `Reset-TestEnv.ps1` |
| `<root>\Shortcuts\*.lnk` | Shell shortcuts (with link tracking) to files and one subfolder in each private folder of that root |
| `E:\FolderLatch-Test\app-v1\` | FolderLatch **v1.0.0** (built from tag `v1.0.0`) + `folderlatch.settings.json` listing the three private folders, for the migration test |
| `E:\FolderLatch-Test\app-v2\` | The v2 exe with **no settings**: run Setup, add the three folders, code `test1234`; for the migration test copy `app-v1\folderlatch.settings.json` here first. Missing if no v2 exe existed when the environment was created (see below) |
| `E:\FolderLatch-Test\testenv.json` | Manifest (expected file and folder counts, used by `Get-TestEnvState.ps1 -Full`) |
| `E:\FolderLatch-Test\runkey-backup.json` | The saved HKCU Run value (see below) |
| `<root>\.folderlatch-store` | Appears when v2 adopts a folder (its parent is the root). Hidden + system; not listable while locked |

E: is an iSCSI LUN on HDDs, the same kind of storage as G:; H: is a local SSD. `Private-Big` is the one to use for
lock-time and shutdown tests.

## Scripts

| Script | Purpose |
|---|---|
| `New-TestEnv.ps1 [-BigItems 50000] [-V2Exe path] [-V1Exe path] [-ERoot] [-HRoot]` | Creates everything and prints the summary and the code. `-BigItems 552000` imitates `G:\1` (527,427 files + 25,013 folders, ~21 files per folder). The v2 exe defaults to `artifacts\publish\FolderLatch.exe`; if it does not exist, `app-v2` is skipped with a message. The v1.0.0 exe is built once from the git tag in a temporary worktree (`Build-V1Exe.ps1`) and cached in `%TEMP%\folderlatch-testenv\` |
| `Lock-TestEnvV1.ps1 [-WithJapanese]` | Locks the three private folders (`-WithJapanese`: also `プライベート 写真`, after rewriting app-v1's settings with four folders) the old v1.0 way (`app-v1\FolderLatch.exe --lock`): inherited Deny Everyone ACE + Hidden/System. Start of the migration test: then open `app-v2` (see below) |
| `Get-TestEnvState.ps1 [-Full]` | Read-only report per folder: missing / unlocked / `Locked-v1` / junction (v2 unlocked) / `Absent+store` (v2 locked), attributes, Deny entries, `Status` (from `app-v2\folderlatch2.settings.json`: NotAdopted / Pending / Adopted / Migrating), known files present, top-level count, store, running FolderLatch, Run key. `-Full` counts all files and folders and compares with the manifest. Never lists a folder that has a Deny entry |
| `Reset-TestEnv.ps1 [-V2Exe path] [-DryRun]` | Back to fresh without deleting the big folder: unlocks and releases everything (see below), rewrites the v1.0 settings, deletes the v2 settings (`app-v2\folderlatch*.settings.json*`; Setup runs again) and `%LOCALAPPDATA%\FolderLatch\folderlatch2.settings.json` (+ `.tmp`) **only if every folder in it is inside a test root** (otherwise it is left and a warning is printed: it could be the real one), `-DryRun` validates the roots and lists the settings files it would delete without changing anything, recreates missing known files and shortcuts, refreshes `app-v2\FolderLatch.exe` from the v2 exe, restores the Run key. Use it after every test and after rebuilding v2 |
| `Remove-TestEnv.ps1 [-CleanRecent]` | Same unwind, restores the Run key, then deletes both roots (and a test-only `%LOCALAPPDATA%\FolderLatch\folderlatch2.settings.json`, same rule as Reset). `-CleanRecent` also deletes Recent `.lnk` entries whose target is inside a test root (default off, it is your profile) |
| `Restore-RunKey.ps1 [-Force]` | Restores the HKCU Run value |
| `Save-OldSettings.ps1 -OwnCopies \| -Save [-WithRecent] \| -Restore \| -Clean` | TESTING section R (Recover after reinstall, simulated with a second Windows account). `-OwnCopies` (in the old account, before Setup): copies each private test folder as that account and replaces the original, so the account owns what it latches. `-Save` (old account, after FolderLatch ended): copies the settings app-v2 uses to `E:\FolderLatch-Test\old-settings` (`-WithRecent`: also that account's own Recent `.lnk` files that point into a test root, to `old-settingsecent`). `-Restore` (your account): puts the saved settings in place, backing up a different file first. `-Clean`: puts a backup back and deletes `old-settings`. Refuses while FolderLatch runs; no elevation |

Both `Reset` and `Remove` are safe in any state, including a half-done v2 lock:

- v1 old-style lock: `icacls <folder> /remove:d *S-1-1-0` and `attrib -s -h`.
- v2: remove the Deny on the store, on every denied shortcut target listed in `<id>.denies` (only paths inside the
  root), and on every id folder; remove the junction (`cmd /c rmdir`, the link only); move each id folder back to the
  path in its `<id>.origin`; delete the `.origin` / `.denies` files; remove the empty store. A real folder at the
  old path is never overwritten (warning, left in place).
- Nothing is deleted through a junction and nothing outside a marked root is touched. If something is left that the
  script cannot explain (a non-empty store), it warns and `Remove` stops without deleting.

## Typical flows

```powershell
./tools/testenv/New-TestEnv.ps1                    # create (add -BigItems 552000 for the full-size copy)
./tools/testenv/Get-TestEnvState.ps1               # what is it now?

# (a) Fresh v2 setup (no old lock)
./tools/testenv/Reset-TestEnv.ps1                  # fresh state, no settings in app-v2
# start E:\FolderLatch-Test\app-v2\FolderLatch.exe, run Setup: code test1234, add the three private folders only
./tools/testenv/Get-TestEnvState.ps1               # Status column: Adopted after the first lock

# (b) Migration test: v1.0-locked folders -> v2
./tools/testenv/Reset-TestEnv.ps1                  # fresh state, no settings in app-v2
./tools/testenv/Lock-TestEnvV1.ps1                 # lock the old way with the v1.0 copy
./tools/testenv/Get-TestEnvState.ps1               # three folders: Locked-v1
Copy-Item E:\FolderLatch-Test\app-v1\folderlatch.settings.json E:\FolderLatch-Test\app-v2\
# start E:\FolderLatch-Test\app-v2\FolderLatch.exe (v1.0 must not be running: single instance)
./tools/testenv/Get-TestEnvState.ps1               # while it works: Status Migrating, still hidden

# After any test
./tools/testenv/Reset-TestEnv.ps1                  # unlock + release + fresh settings
./tools/testenv/Remove-TestEnv.ps1                 # delete everything, restore the Run key
```

What v2 does with the copied v1 file (`docs/LOCK-V2-DESIGN.md`, section 7): it reads `folderlatch.settings.json` from
its own folder, writes `folderlatch2.settings.json` there and **deletes the copy**. Every folder starts `NotAdopted`.
A folder that is still locked the v1 way becomes `Migrating`: hidden the whole time, the old Deny rules are removed in
the background (minutes for a big folder; `Private-Big` at 552k items is about the v1 unlock time), then it is
`Adopted` (locked the v2 way: path absent, id folder in `.folderlatch-store`). An unlocked folder is adopted when you
lock. Expected after (b): `folderlatch.settings.json` gone from `app-v2`, `folderlatch2.settings.json` present, state
`Absent+store` / Status `Adopted`. `Get-TestEnvState.ps1` shows `Status` (and "id saved") from
`app-v2\folderlatch2.settings.json`; the id itself is DPAPI-protected and never decoded, paths come from the disk and
the store's `.origin` / `.denies` files. If the exe folder is not writable the app would use
`%LOCALAPPDATA%\FolderLatch\folderlatch2.settings.json` instead; `app-v2` is writable, so it does not. Since 2.0.2 a
settings file already in `%LOCALAPPDATA%\FolderLatch` wins over a writable exe folder without one: `Reset-TestEnv.ps1`
warns if one is there. A Debug test copy started with `FOLDERLATCH_TEST_SETTINGS_DIR=E:\FolderLatch-Test\app-v2` (the
functional test always sets it) uses only that folder.

A v2 exe that appears later: `./tools/testenv/Reset-TestEnv.ps1 -V2Exe path\to\FolderLatch.exe` (or copy it to
`E:\FolderLatch-Test\app-v2\`). Automated tests can parse `Get-TestEnvState.ps1 -Quiet` (returns an object).

## Shortcuts, Recent and jump lists

The `Shortcuts` folders hold ready-made `.lnk` files. Opening the real files in Explorer or an app (for example
`Tools\timeout.exe` from a shell, a photo in the viewer) also creates real Recent entries, jump list entries and
Quick Access items in your profile. The owner accepts that. `Remove-TestEnv.ps1 -CleanRecent` removes the Recent
`.lnk` files that point into the test roots; jump lists and Quick Access cannot be cleaned safely, so unpin or clear
them by hand if you want.

## The HKCU Run key

"Start with Windows" writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\FolderLatch`, which would replace
your real entry with the test copy. `New-TestEnv.ps1` only **reads** it and saves the exact value, kind, or "did not
exist" to `E:\FolderLatch-Test\runkey-backup.json`. `Remove-TestEnv.ps1`, `Reset-TestEnv.ps1` and `Restore-RunKey.ps1`
restore it exactly (or remove the value if it did not exist). If the current value is not a test copy and differs
from the backup, it is left alone unless `-Force`. Switch "Start with Windows" off in the test copy before you finish
if you can; restoring is the safety net. If the backup file is gone, check the value with
`reg query HKCU\Software\Microsoft\Windows\CurrentVersion\Run /v FolderLatch`.

## Limits

- The jump-list and Recent behaviour of a real shell is only exercised by what the tester opens.
- `Reset` finds denied shortcut targets from the `<id>.denies` records; a target denied without a record (a
  corrupted store) is not found. In that case use the RECOVERY steps in `docs/LOCK-V2-DESIGN.md` (§11).
- Test copies must exit before Reset/Remove; a copy left running makes the scripts refuse.
