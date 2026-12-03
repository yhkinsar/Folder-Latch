# Next steps — handover (2026-12-03)

Start here in a new session. Read `AGENTS.md`, then this file, then `docs/REVIEW-PLAN.md`.

## Where things stand

- **Branch:** `claude/lock-design` (local only, not pushed, no PR), FolderLatch **2.0.0**, unreleased. The last release
  is v1.0.0 (tag `v1.0.0`, `main` at `305f05d`).
- **Lock v2 is built and accepted** (junction swap into `<parent>\.folderlatch-store\<id>`, targeted shortcut deny).
  Current description: `docs/DESIGN.md`. History and implementation notes: `docs/LOCK-V2-DESIGN.md`.
- **The owner's manual test of lock v2 passed.**
- **Recover folders** (after a Windows reinstall or from another account) is built. Its owner test is `docs/TESTING.md`
  section R (the elevated step is tested only by the owner; agents never elevate).
- **Last-resort recovery script** `tools/recovery/Recover-FolderLatch.ps1`, with tests (`docs/RECOVERY.md`, `docs/TESTING.md` S).
- **MIT license** added (`LICENSE`).
- Tests: 399 Core tests pass. The automated functional test of the real exe is in
  `docs/benchmarks/2026-12-02/functional-test.md`.

## Still open

1. **Owner's packaging decision.** Four variants (compressed or not, ReadyToRun or not) are measured in
   `docs/benchmarks/2026-12-02/packaging.md`. Recommendation: uncompressed without ReadyToRun. Nothing in the csproj
   changes until the owner chooses.
2. **Push, PR and release.** Only when the owner says so. Release flow: date the CHANGELOG `[Unreleased]` section in a
   small PR, merge, wait for CI on `main`, tag, publish the exe CI built for that commit, download it back, compare SHA-256.
3. **Remaining items in `docs/REVIEW-PLAN.md`** (idle/soak of the review build, `taskkill` without `/f`, two small
   timer/registry items, memory and start-up measurements, context switches, `--lock` from a second process).

## How the owner works (keep doing this)

- They test every build by hand before anything is pushed. Small commits, honest reports, measured numbers.
- Never push, open a PR, merge or release without their go-ahead. Auto-fix is turned on per PR when they say yes.
- `gh` is signed in as `john-jova` (a collaborator); git pushes as `yhkinsar`. `nuget.config` uses only nuget.org,
  because the machine's global NuGet feeds are private.
- Windows is in Chinese (Traditional), so command output may be localized. Two monitors: 125 % (main) and 100 %.
- Only one FolderLatch runs per Windows session. Never kill the owner's copy; ask them to exit it.
- **Never test on the owner's folders.** Their real latched folder `G:\1` (1.45 TB, 527,427 files, 25,013 folders,
  growing) is off-limits, also for reading ACLs. Use throw-away folders only (`tools/testenv`, `E:\FolderLatch-Test`).
- Design principle: FolderLatch does, holds and writes nothing unless the user acts or an event requires it
  (`AGENTS.md`).

## History

The v1.0 lock wrote a Deny ACE on every file; its cost grew with file count (about 3.5 minutes per lock for `G:\1`).
The per-file lock, the comparison with the junction swap and the old kickoff message were replaced by lock v2: see
`docs/LOCK-V2-DESIGN.md` and the measurements in `docs/BENCHMARKS.md` §7–8.
