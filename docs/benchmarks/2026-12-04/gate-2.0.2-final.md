# Gate (2.0.2, full length, label `2.0.2-final`)

Run on 2026-12-04 from 11:02 to 12:47 (+08:00), branch `claude/2.0.2`, HEAD cf52d9d. Debug exe for the functional test,
Release build for the unit tests. CSVs and logs are in `gate-2.0.2-final/`. No product code and no test driver was changed.

## Build

`./build.ps1`: 485 of 485 tests pass, Release exe published.

## Functional suite

| Run (CSV in `gate-2.0.2-final/`) | Scenarios | PASS | FAIL | SKIP |
|---|---|---|---|---|
| `functional-test-2.0.2-final.csv` | s1-s9, s11-s15 | 216 | 0 | 3 |
| `functional-test-2.0.2-final-s10.csv` | s10 at full length (idle 30 min, soak 45 min), run alone | 7 | 0 | 0 |
| `functional-test-2.0.2-final-s6big.csv` | s6big (552,000 items; the 50k environment was rebuilt afterwards) | 21 | 0 | 0 |
| `functional-test-2.0.2-final-tray.csv` | tray (visible desktop) | 5 | 0 | 0 |
| total | | 249 | 0 | 3 |

Per scenario (first run): s1 37, s2 33, s3 9, s4 12, s5 8, s6 16 PASS + 3 SKIP, s7 18, s8 15, s9 11, s11 4, s12 11, s13 21,
s14 12, s15 9. The 3 SKIPs are the s6 "while converting" steps: the 50k conversion finished 9 s after the first start, which is
too fast to test mid-way; they are covered by s6big (21 PASS). s5 (retries the root rename, names the holder on failure) passed
first time, so no holder output exists.

## s10 versus earlier gates

| | 2.0.1 gate | 2.0.2 shortened gate (20/35 min) | 2.0.2 full (30/45 min) |
|---|---|---|---|
| idle wake-ups, all locked | 0.182/s | 0.009/s (10 in 1141 s) | 0.133/s (231 in 1741 s) |
| idle CPU, all locked | 16 ms | 0 ms | 16 ms in 1741 s |
| idle memory | n/a | private 27.4 to 26.7 MB | private 26.9 to 26.2 MB, handles 1067 to 1010, GDI 134 to 134, USER 88 to 79, threads 26 to 17 |
| writes while idle | n/a | 0 | 0 ops |
| one unlocked + auto-lock, 5 min | n/a | 0 ms, 3 switches | 0 ms, 4 switches in 300 s |
| soak cycles | 682 (45 min) | 533 (35 min) | 685 (45 min), 0 failures |
| soak private floor | 33.2 to 33.9 MB | 34.2 to 34.4 MB | 32.9 to 32.8 MB |
| soak private peak | about 41 MB | 40.3 to 40.5 MB | 40.7 to 40.7 MB |
| soak handles / GDI / USER | flat | -0.7 / +0.0 / +0.0 | -1.3 / +0.0 / -0.3 |

Soak rate 685 cycles in 45 min = 15.2/min, same as before. No leak: floor and peak flat over the 45 minutes.

### The idle wake-up figure (0.133/s, 16 ms) is higher than the shortened gate

Per-thread data (`functest-idle-threads.csv`, 30 s buckets): 226 of the 231 context switches and all 16 ms of CPU are on an
unnamed .NET thread-pool thread; the UI thread had 42 and the worker 4 over the 30 minutes. They come in bursts, not a steady
rate: 160 switches in the 30 s bucket ending at 1531 s, 48 at 300 s, 17 at each of 270, 571, 931 and 1291 s; most buckets have 0
to 3. The bucket at 1531 s follows 5 `WM_DEVICECHANGE` broadcasts (wParam 0x7) at 1505 to 1507 s seen by the hidden test window
(`functest-idle-broadcasts.csv`), i.e. a device or volume event on the machine; the burst coincides with it (cause not proven, but the app
has watchers for volume events). That would be event work, allowed by the no-idle-work rule; the rest is at or below the 2.0.1 level (0.182/s, 16 ms).
Without that burst the rate would be about 0.04/s. It was not isolated further (no per-event attribution of the other
bursts), so the shortened gate's 0.009/s is a quiet-machine best case and this run's 0.133/s is what a 30-minute window on this
machine shows.

## Recovery script tests (`recovery-tests.log`)

`tools/recovery/Test-RecoverFolderLatch.ps1 -Shell both`: Windows PowerShell 5.1 251 PASS / 0 FAIL; PowerShell 7 251 PASS / 0 FAIL
(502 checks). Elevated cases not run (no elevation). Roots E:\flbench-recover and H:\flbench-recover were created with the
marker file for the run.

## Not run

Elevated recovery cases; the owner's manual test.

## Environment at the end

`Reset-TestEnv.ps1` run again, `Get-TestEnvState.ps1` clean (all folders Unlocked/Normal, no store, no FolderLatch running,
Run key absent). No FolderLatch / FuncTest / ping test process left. The two flbench-recover roots each still hold only the
empty `.folderlatch-bench` marker file: removing them was blocked by the harness safety check and is left to the owner.
