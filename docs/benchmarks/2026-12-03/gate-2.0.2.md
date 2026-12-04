# Gate (2.0.2)

Run on 2026-12-03 23:15 to 2026-12-04 00:40 (+08:00), branch `claude/2.0.2` (9 commits on v2.0.1 = 53b695f), Debug exe for the
functional test, Release build for the unit tests. CSVs and logs are in `gate-2.0.2/`.

## Build

`./build.ps1`: 448 of 448 tests pass, Release exe published.

## Functional suite (label `2.0.2-gate`)

All scenarios except s6big and tray. Because of the owner's shut-down deadline, scenario s10 ran SHORTER than the full
gate (idle 20 min instead of 30, soak 35 min instead of 45), in a separate run after the other scenarios and the recovery tests.

| Run | Scenarios | (not compared) | FAIL | SKIP |
|---|---|---|---|---|
| `functional-test-2.0.2-gate.csv` | s1-s9, s11-s15 | 191 | 4 | 3 |
| `functional-test-2.0.2-gate-rerun.csv` | s7, s8 after the driver fix below | 25 | 0 | 0 |
| `functional-test-2.0.2-gate-s10.csv` | s10 (20 min idle, 35 min soak) | 7 | 0 | 0 |

Per scenario (first run): s1 37, s2 33, s3 9, s4 12, s5 8, s6 16 (+3 SKIP: conversion finished in 8 s, covered by s6big),
s7 6 PASS / 1 FAIL + abort, s8 3 PASS + abort, s9 11, s11 4, s12 10, s13 21, s14 12, s15 9; s1-s6, s9, s11-s15 have no failures.

### The 4 failures: stale test driver, not the product

s7 ("remove refused for a conflict") and s8 ("needs attention (conflict)") create an EMPTY folder at the path of a locked folder and
expect a Conflict. Since 2.0.2 (commit 5ed56c8, review L5) an empty folder there is NeedsRepair and is repaired toward Locked, so
the app showed the normal remove question and `Directory.Delete` then failed (the folder was gone), aborting s7 (+ Run key
check) and s8. s11 had been updated for L5; s7/s8 had not. Fix in the driver only (a file `conflict.txt` is put in the folder, so it
is a real Conflict; delete recursively). Re-run of s7 and s8: 25 PASS, 0 FAIL. No product code was changed.

## s10 idle and soak (shortened) versus the 2.0.1 gate

| | 2.0.1 gate | 2.0.2 gate (20 min idle, 35 min soak) |
|---|---|---|
| idle wake-ups, all locked | 0.182/s | 10 context switches in 1141 s (0.009/s) |
| idle CPU | 16 ms | 0 ms in 1141 s |
| idle memory | n/a | private 27.4 to 26.7 MB, handles 1067 to 1010, GDI 135 to 135, USER 88 to 79 |
| nothing written while idle | (not compared) | 0 write operations |
| one unlocked + auto-lock, 5 min | (not compared) | 0 ms CPU, 3 context switches in 300 s |
| soak cycles | 682 (45 min) | 533 (35 min), 0 failures |
| soak private floor | 33.2 to 33.9 MB | 34.2 to 34.4 MB |
| soak private peak | about 41 MB | 40.3 to 40.5 MB |
| handles / GDI / USER | flat | -0.7 / +0.0 / +0.0 |

The per-minute rates are comparable (2.0.1: 682 cycles in 45 min = 15.2/min; 2.0.2: 533 in 35 min = 15.2/min). The soak is
shorter than the full gate, so a leak slower than the 35-minute window would not show.

## Recovery script tests (`recovery-tests.log`)

`tools/recovery/Test-RecoverFolderLatch.ps1`, both shells, including the 2 new cases (deny record cut inside a multi-byte
character read leniently without a sweep; a damaged record is reported and swept): Windows PowerShell 5.1 195 PASS / 0 FAIL;
PowerShell 7 195 PASS / 0 FAIL. Elevated cases not run (no elevation). Test roots E:\flbench-recover and H:\flbench-recover were created
for the run (with the marker file), cleaned by the harness and removed afterwards.

## Not verified

s6big and tray (not requested); full-length s10 (idle 30 / soak 45 min); elevated recovery cases; manual owner test.
Reset-TestEnv printed no warning about a settings file in %LOCALAPPDATA%\FolderLatch (the folder does not exist).

