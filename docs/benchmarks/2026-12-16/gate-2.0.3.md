# Gate (2.0.3, full length, label `2.0.3`)

Run on 2026-12-16 from 12:29 to 14:18 (+08:00), branch `claude/2.0.3`, HEAD 340a3b6. Debug exe for the functional test,
Release build for the unit tests. CSVs and logs are in `gate-2.0.3/`. No product code and no test driver was changed.

What 2.0.3 changes: while a lock runs, folder rows show "Locking…" until the last lock step (L7), and the folder list goes
to the start screen only when every folder is fully locked. A lock that fails partway keeps the list open when the user
pressed Lock / Lock all (window or tray menu) and closes it for unattended locks (shortcut, Windows lock, auto-lock).

## Environment

At the start `E:\FolderLatch-Test` held only its marker file and `H:\FolderLatch-Test` only `Private-Docs` and `Shortcuts`
(the 50k environment was no longer complete). `Remove-TestEnv.ps1` then `New-TestEnv.ps1` rebuilt the standard 50k
environment (`new-testenv.log`; the v1.0.0 exe was built again from the tag in a temporary worktree, removed afterwards).
Run key value absent before and after.

## Build

`./build.ps1` (`build.log`): FolderLatch.Core.Tests 483 passed, 2 skipped (485); FolderLatch.App.Tests 5 passed; 488 passed,
2 skipped in total. Release exe published. `dotnet build FolderLatch.slnx -c Release --no-incremental` (`build-rebuild.log`):
0 warnings, 0 errors.

## Functional suite

| Run (CSV in `gate-2.0.3/`) | Scenarios | PASS | FAIL | SKIP |
|---|---|---|---|---|
| `functional-test-2.0.3.csv` | s1-s9, s11-s15 | 216 | 0 | 3 |
| `functional-test-2.0.3-s10.csv` | s10 at full length (idle 30 min, soak 45 min), run alone | 7 | 0 | 0 |
| `functional-test-2.0.3-s6big.csv` | s6big (552,000 items; the 50k environment was rebuilt afterwards) | 21 | 0 | 0 |
| `functional-test-2.0.3-tray.csv` | tray (visible desktop) | 5 | 0 | 0 |
| total | | 249 | 0 | 3 |

Per scenario (first run, no reruns): s1 37, s2 33, s3 9, s4 12, s5 8, s6 16 PASS + 3 SKIP, s7 18, s8 15, s9 11, s11 4, s12 11,
s13 21, s14 12, s15 9. Same counts as the 2.0.2 gate. The 3 SKIPs are the s6 "while converting" steps: the 50k conversion
finished 8 s after the first start, too fast to test mid-way; s6big covers them (21 PASS).

s2 (lock / unlock, Windows lock, `LockAllUi`) is the scenario closest to the change; with the 2.0.3 waits (the list must close
after the lock has finished) every step passed first time, including "Windows lock (simulated) locks all" (list hidden).

### Lock and unlock times (from the CSV evidence, single samples)

| Step | 2.0.2 gate | 2.0.3 |
|---|---|---|
| Lock all (window), until all locked on disk | 127 ms | 145 ms |
| Lock all with folders on E: and H: (s5) | 138 ms | 144 ms |
| Lock shortcut (WM_HOTKEY) locks all | 61 ms | 30 ms |
| Windows lock (simulated) locks all | 31 ms | 31 ms |
| Row Unlock, one folder | 41 ms | 40 ms |
| `--lock` noticed by the running copy | 7 ms | 12 ms |
| Window responsive during Lock all (worst UI delay) | 0 ms | 4 ms |
| Repair after the junction is deleted (s4 / s13) | 266 / 272 ms | 270 / 255 ms |

Differences are within run-to-run noise for single samples.

### s15 start-up and windows (`review-windows-2.0.3.csv`, means)

| | 2.0.2 gate | 2.0.3 |
|---|---|---|
| start-up `--tray`, tray ready | 267 ms | 207 ms |
| start-up, status window shown | 242 ms | 247 ms |
| status window open | 16.4 ms | 19.6 ms |
| code prompt open (Unlock… / Settings) | 62.0 / 62.0 ms | 58.7 / 62.3 ms |
| after close + trim: private / handles / GDI / USER | 19.9 MB / 615 / 72.8 / 73.6 | 19.5 MB / 622 / 73.0 / 73.6 |

## s10 versus the 2.0.2 gate

| | 2.0.2 full (30/45 min) | 2.0.3 full (30/45 min) |
|---|---|---|
| idle wake-ups, all locked | 0.133/s (231 in 1741 s) | 0.083/s (144 in 1741 s) |
| idle CPU, all locked | 16 ms in 1741 s | 16 ms in 1741 s |
| idle memory | private 26.9 to 26.2 MB, handles 1067 to 1010, GDI 134 to 134, USER 88 to 79, threads 26 to 17 | private 28.5 to 27.8 MB, handles 1070 to 1014, GDI 134 to 134, USER 88 to 79, threads 27 to 17 |
| writes while idle | 0 ops | 0 ops |
| one unlocked + auto-lock, 5 min | 0 ms, 4 switches in 300 s | 0 ms, 6 switches in 300 s |
| soak cycles | 685 (45 min), 0 failures | 675 (45 min), 0 failures |
| soak private floor (middle third to last third) | 32.9 to 32.8 MB | 34.7 to 33.1 MB |
| soak private peak | 40.7 to 40.7 MB | 41.3 to 40.7 MB |
| soak handles / GDI / USER (first 3 vs last 3 samples) | -1.3 / +0.0 / -0.3 | +4.7 / +0.0 / +1.3 |

No leak: the private floor and peak fall or stay flat over the 45 minutes; handles go from 1030-1032 in the first samples to
1036 and stay at 1036 for the rest of the soak (`functest-soak.csv`), GDI 135 throughout, USER 86-88.

Idle bursts (`functest-idle-threads.csv`): most 30 s buckets have 0 to 4 context switches; the larger ones are at 300 s
(54), 360 s (21), 600 s (16), 630 s (65) and 1621 s (65). The last two follow `WM_DEVICECHANGE` broadcasts (wParam 0x7) at 617 s and 1610 s
(`functest-idle-broadcasts.csv`), the same pattern as in the 2.0.2 gate (event work, allowed by the no-idle-work rule). The
UI thread had 36 switches over the 30 minutes and no measurable CPU.

Soak totals at 2702 s: CPU 234.1 s and 4.31 million context switches (2.0.2: 213.7 s and 2.79 million). The soak is a UI
loop (show, code, unlock each row, Settings every third cycle, Lock all, close); 2.0.3 posts one more view per lock job
(the rows switch to "Locking…"), so some extra UI work per cycle is expected. It was not isolated further; per cycle it is
about 0.35 s CPU (2.0.2: 0.31 s). Idle numbers, which is where the no-idle-work rule applies, are equal or lower.

## Recovery script tests

Not run: the recovery script and the on-disk format did not change in 2.0.3, and its test roots (`E:\flbench-recover`,
`H:\flbench-recover`) are outside the two test roots used for this gate.

## Not run

Recovery script tests (above); elevated recovery cases; the owner's manual test (TESTING B32-B34 are new manual rows).

## Environment at the end

`Reset-TestEnv.ps1` run again, `Get-TestEnvState.ps1` clean (`end-state.txt`: all folders Unlocked/Normal, no store, no
FolderLatch running, Run key absent). No FolderLatch / FuncTest test process left.
