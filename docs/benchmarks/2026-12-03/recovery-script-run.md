# Recovery script: whole-PC run on the test PC (2026-12-03)

`tools/recovery/Recover-FolderLatch.ps1` run in **Windows PowerShell 5.1**, not elevated, with **no `-Path`** (all six
local fixed NTFS drives C: D: E: F: G: H:) and `-AppFolder E:\FolderLatch-Test\app-v2`. No `-TestSettingsFolder` and no
`-TestSkipRunKey`: the real `%LOCALAPPDATA%\FolderLatch` (absent) and the real HKCU Run value (absent) were checked.
No FolderLatch was running. G: (HDD NAS over iSCSI) was only read by the script's own scan.

## Prepared state

| Folder | State before the run |
|---|---|
| `E:\FolderLatch-Test\プライベート 写真` | 2.0 locked |
| `H:\FolderLatch-Test\Private-Docs` | 2.0 locked |
| `E:\FolderLatch-Test\Private-Photos` | 2.0 unlocked (junction) |
| `E:\FolderLatch-Test\Private-Big` | 1.0 lock (~50,000 items) |
| `E:\FolderLatch-Test\Private-Midway` | mid-conversion from 1.0 (extra folder, not in the test manifest) |

app-v2 held the Debug exe and `folderlatch2.settings.json` (listing three of the folders).

## Scan time per drive

Before: the previous script (one drive after the other; lists files and folders through a handle and reads the
permissions of every sub-folder). After: the new script (quick check of the settings first, then folders only with
`FindFirstFileExW` and large fetch, permissions read only for Hidden/System or unlistable folders, one worker thread per
drive, all drives at the same time).

| Drive | Folders | Before (first preview, sequential) | After (preview) | After (real run) | After (second preview) |
|---|---:|---:|---:|---:|---:|
| C: | 194,669 | C:, D:, F: together ~55 s | 8.9 s | 8.6 s | 8.6 s |
| D: | 13,253 | (see C:) | 0.6 s | 0.6 s | 0.7 s |
| E: | 98,391 | 2 min 35 s | 6.0 s | 5.7 s | 6.1 s |
| F: | 167,750 | (see C:) | 8.1 s | 8.2 s | 8.1 s |
| G: | 228,683 | 4 min 48 s | 7.6 s | 6.9 s | 6.7 s |
| H: | 420,050 | 1 min 38 s | 26.6 s | 21.8 s | 22.9 s |
| **Whole scan** | ~1.12 M | **596 s** (sum) | **~27 s** (slowest drive) | **~22 s** | **~23 s** |

Whole script (start to summary): preview 27.5 s, real run 26.7 s (including putting back the five folders; the 1.0
lock of ~50,000 items took most of the rest).

Caveat: the "before" preview was the first scan of the day, so much of its time was reading folder metadata from disk;
the "after" runs had a warm file-system cache. Same-cache comparison of the scan code alone (one drive at a time,
in-process, warm cache, G: not included because only the script itself may read it):

| Drive | Old scan | New scan | Findings (both) |
|---|---:|---:|---|
| C: | 11.4 s | 7.4 s | identical (639 couldn't check) |
| D: | 0.9 s | 0.5 s | identical |
| E: | 7.7 s | 4.8 s | identical (1 store, 1 1.0 lock) |
| F: | 11.2 s | 6.9 s | identical |
| H: | 28.5 s | 20.6 s | identical (1 store) |

So the folder-only listing is about 1.4–1.8 times faster per drive, and running the drives in parallel makes the total
the slowest drive (H:, ~22 s) instead of the sum (~60 s warm, ~10 min cold).

## Preview (-WhatIf)

Quick check: 1 settings file, 2 storage folders, 0 1.0 locks. Listed exactly the five test folders (1.0 lock,
mid-conversion, 2.0 unlocked with 307 items, two 2.0 locked) and 729 "couldn't check" folders (system and
other-account folders without List permission; nothing changed there). Nothing outside the test roots was listed to
put back or as "will not be changed".

An earlier preview (with the old script) had also listed a leftover store from an interrupted automated test run in the
test-temp folder; that leftover was deleted and the test cleanup that caused it was fixed before this run.

## Real run

Answered Y once. Result: **Put back: 5 folder(s)**, exit code 0.

| Folder | Items |
|---|---:|
| `E:\FolderLatch-Test\Private-Big` | 50,014 |
| `E:\FolderLatch-Test\Private-Midway` | 26 |
| `E:\FolderLatch-Test\Private-Photos` | 307 |
| `E:\FolderLatch-Test\プライベート 写真` | 271 |
| `H:\FolderLatch-Test\Private-Docs` | 49 |

The settings file in app-v2 was copied to a `FolderLatch-settings-backup-<time>` folder in `%TEMP%` (with
`where-from.txt`) and deleted.

## Verification

| Check | Result |
|---|---|
| All 5 folders are normal folders (not junctions, no Hidden/System) | pass |
| SHA-256 of every file (path, size, hash) equals the lists made before locking (48,380 + 24 lines) | pass |
| No Deny Everyone ACE (any shape: 2.0 explicit or 1.0 inherited) on any item of the 5 folders (~50,700 items) | pass (0) |
| No link inside the 5 folders | pass |
| No `.folderlatch-store` left in `E:\FolderLatch-Test` or `H:\FolderLatch-Test` | pass |
| Settings backup in `%TEMP%`; app-v2's settings file gone | pass |
| HKCU Run value `FolderLatch` still absent | pass |
| No FolderLatch running; `%LOCALAPPDATA%\FolderLatch` absent | pass |
| Second `-WhatIf` preview, no `-Path` | "No folders hidden by FolderLatch were found." |

G: scanned, nothing found.

## Afterwards

`Private-Midway` (test data) was deleted, `tools/testenv/Reset-TestEnv.ps1` put the Release exe from
`artifacts\publish` back into app-v2 (hash checked), and `Get-TestEnvState.ps1` showed all five test folders Unlocked,
no stores, no app-v2 settings, Run value absent, no FolderLatch running.

Tests at the same commit: `Test-RecoverFolderLatch.ps1` 179/179 checks in Windows PowerShell 5.1 and 179/179 in
PowerShell 7; `dotnet test` 400/400 (twice, test-temp folder empty afterwards).
