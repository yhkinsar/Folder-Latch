# Packaging variants: compression x ReadyToRun (REVIEW-PLAN item F)

Measured 2026-12-02 on branch `claude/lock-design` at 74cd434 (app code identical to the shipped build; csproj untouched,
variants built with command-line properties from a copy of `src/` in the scratch folder). Windows 11 build 26300, .NET SDK 10.0.404.
Raw data: [`packaging-startup.csv`](packaging-startup.csv), [`packaging-idle.csv`](packaging-idle.csv).
Tools: `tools/bench/Measure-Packaging.ps1` (driver), `tools/bench/PackagingBench/` (tray-ready timer), existing `Harness startup`, `Measure-IdleUsage.ps1`.

| Variant | Properties | Exe size |
|---|---|---:|
| A | compressed, no R2R (shipped) | 49,224,804 B (46.9 MB) |
| B | uncompressed, no R2R | 107,210,440 B (102.2 MB) |
| C | compressed + R2R | 52,841,112 B (50.4 MB) |
| D | uncompressed + R2R | 119,994,101 B (114.4 MB) |

## Start-up (ms, median [min-max]), interleaved A,B,C,D x 10 rounds

Rounds 1-3 "cold-ish": the per-variant bundle extraction folder (`DOTNET_BUNDLE_EXTRACT_BASE_DIR`) was deleted before the run, so native libraries were extracted again. The exe file itself stays in the OS file cache (cannot flush without elevation), so this is not a true cold boot. Rounds 4-10 warm (n=7).

| Variant | Window shown, warm | Window shown, cold-ish (n=3) | Tray ready, warm | Tray ready, cold-ish (n=3) |
|---|---|---|---|---|
| A | 313 [300-366] | 301 [295-306] | 263 [254-270] | 262 [246-271] |
| B | 229 [224-255] | 223 [219-501] | 195 [186-199] | 188 [183-192] |
| C | 350 [346-371] | 347 [333-482] | 323 [315-367] | 302 [298-306] |
| D | 202 [195-217] | 217 [187-223] | 167 [162-196] | 167 [157-173] |

Definitions:
- Window shown: `Harness startup` (launch without args -> visible status window with a "Lock &all" button), invisible desktop.
- Tray ready: `PackagingBench tray`: launch with `--tray` until the primary thread owns a window that answers WM_NULL, i.e. the message loop is pumping after `TrayContext` built the hidden form and tray icon. Invisible desktop, so the shell's icon-add round trip is not included.

## Idle in the tray (`--tray`, 20 s warm-up, then 60 s), normal desktop, 3 runs each, interleaved

| Variant | CPU per 60 s (3 runs) | Private MB | Working set MB | Threads | Handles | GDI/USER |
|---|---|---:|---:|---:|---:|---|
| A | 78 / 47 / 78 ms | 52.0 | 17.0 | 10 | 369-371 | 30/20 |
| B | 62 / 31 / 62 ms | 12.3 | 16.9 | 10 | 369-371 | 30/20 |
| C | 94 / 62 / 31 ms | 75.7 | 18.0-18.9 | 10 | 361 | 30/20 |
| D | 62 / 78 / 78 ms | 16.3 | 18.0 | 10 | 359-361 | 30/20 |

Idle CPU is quantised to 15.6 ms steps and the runs overlap: no real difference between variants (all ~0.05-0.15 % of one core).

## Findings

- ReadyToRun gives little: the framework is already R2R, only the small app/Core assemblies are precompiled. Uncompressed D vs B: ~25 ms faster to window; compressed C vs A: *slower* by ~35 ms and +3.6 MB (larger bundle to decompress) and +24 MB private.
- Compression costs ~85 ms start-up (A vs B) and ~40 MB private memory (decompressed bundle held in memory), and saves 55 MB on disk.
- Working set after the trim is equal in all variants (17-19 MB); idle CPU equal.
- Memory: private bytes B 12 MB vs A 52 MB.

## Recommendation (needs owner's OK; csproj not changed)

- If download/disk size matters (GitHub release asset, one exe): keep **A** (46.9 MB), cost is +85 ms start and +40 MB private.
- If the footprint of a always-on tray app matters more: **B** (`EnableCompressionInSingleFile=false`): 102 MB exe, fastest-per-byte (~230 ms to window), 12 MB private, no extra complexity. This matches the no-idle-work principle (less memory, less start-up CPU).
- ReadyToRun is not worth it with compression (C is worse than A); with uncompressed it adds 12 MB of exe for ~25-30 ms (D vs B). Not recommended.

## Caveats

- Other agents ran benchmarks on H:/E: at the same time; variants were interleaved so load hits all equally, but absolute numbers carry noise. Warm start-up spread was small (about +-10 %); cold-ish outliers (B 501 ms, C 482 ms in round 1) are first-run effects.
- Cold-ish is not a real cold boot (file cache not flushed). A real cold start of the 102-120 MB uncompressed exe off a slow disk may read more bytes than the 47 MB compressed one; not measured.
- One FolderLatch process (not started by the script) was seen once between rounds 3 and 4; the first driver run stopped there; it was gone moments later (likely another agent's bench or a lingering process of ours) and the run was resumed from round 4 with a 10 s grace check added. No process was killed except those the tools started.
- Tray-ready is a proxy (message loop pumping), measured on a hidden desktop without a real tray. Start-up CPU noise ~15 ms.
- Idle CPU granularity 15.6 ms; 3 runs only.
