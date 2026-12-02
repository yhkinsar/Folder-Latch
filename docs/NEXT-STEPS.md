# Next steps — handover (2026-12-02)

Start here in a new session. Read `AGENTS.md`, then this file, then `docs/REVIEW-PLAN.md` and `docs/BENCHMARKS.md`.

## Where things stand

- **Released:** v1.0.0 (tag `v1.0.0`, `main` at `305f05d`), the modern Windows 11 style UI. Earlier releases: v0.1.0, v0.2.0.
  Release flow: date the CHANGELOG `[Unreleased]` section in a small PR, merge, wait for CI on `main`, tag, publish the
  exe CI built for that commit, download it back, compare SHA-256.
- **Review in progress (paused):** branch `claude/full-review` holds the first review fixes plus this handover,
  `docs/REVIEW-PLAN.md` (the full remaining list) and `docs/BENCHMARKS.md` / `tools/bench/` (measurements and scripts).
  It is not merged; continue on it or cut a new branch from it.

## How the owner works (keep doing this)

- They test every build by hand before anything is pushed. Small commits, honest reports, measured numbers.
- Never push, open a PR, merge or release without their go-ahead. Auto-fix is turned on per PR when they say yes.
- `gh` is signed in as `john-jova` (a collaborator); git pushes as `yhkinsar`. `nuget.config` uses only nuget.org,
  because the machine's global NuGet feeds are private.
- Windows is in Chinese (Traditional), so command output may be localized. Two monitors: 125 % (main) and 100 %.
- Only one FolderLatch runs per Windows session. Never kill the owner's copy; ask them to exit it.
- **Never test on the owner's folders.** Their real latched folder `G:\1` (1.45 TB, 527,427 files, 25,013 folders,
  growing) is off-limits. Use throw-away folders only.

## Design principle (owner decision)

FolderLatch does, holds and writes nothing unless the user acts or an event requires it: no polling, windows only when
needed, writes only on real changes, minimal start-up work, repaint only on visible change. Refinements: outside changes
(icacls/attrib) must still be detected, via a folder watcher instead of polling; on-demand windows only if measurements
justify them; a rare cheap timer is acceptable where events cost more than they save, documented with its cost.

## Open design question: the lock mechanism at scale

Today a lock writes an inherited Deny ACE onto **every** file and folder (Windows lets anyone open a file by exact
path via "bypass traverse checking", so a rule on the top folder alone does not stop old shortcuts or recent-file
entries). Cost grows with file count: for `G:\1`, roughly 552,000 ACL writes per lock and again per unlock, and a lock
cut off at shutdown can leave deep files unprotected.

Alternative to evaluate: **junction swap**. Move the data once (instant rename on the same volume) into an unlistable
container such as `G:\.latch\<random-id>\`, and make `G:\1` a junction (`mklink /J`, no admin needed). Lock = remove
the junction and deny listing the container; unlock = recreate the junction. Both are instant at any size.

| | Per-file rule (current) | Junction swap |
|---|---|---|
| Lock/unlock time | Grows with file count | Instant, always |
| Shutdown risk | A lock can be cut off halfway | None (one small step) |
| Programs running from the folder | Keep working | Keep working |
| Old shortcuts / recent files (`G:\1\...`) | Blocked | Blocked (path gone) |
| Someone who knows the hidden real path | Blocked | Can open a file by exact path (some apps record the real path) |
| Backups / Windows Search | Blocked while locked | Stable real path; could keep working |
| Recovery without the app | `attrib` + `icacls` | Also recreate the junction (`mklink /J`) |

Suggested approach: (1) measure what a per-file lock really costs at ~50k/150k/500k items (planned in REVIEW-PLAN);
(2) prototype the junction swap on test folders and compare speed, protection and recovery; (3) let the owner choose
(keep, replace, or offer it for large folders), then update DESIGN (threat model, decisions log), RECOVERY, tests and the
`Latch.Unlock` migration rule (must still remove locks made by every earlier version).

## Kickoff message for the new session

> Read `AGENTS.md`, `docs/NEXT-STEPS.md`, `docs/REVIEW-PLAN.md` and `docs/BENCHMARKS.md` on branch
> `claude/full-review` of yhkinsar/Folder-Latch. Two jobs, in this order, asking me before each big decision:
> (1) the lock-design question in NEXT-STEPS: measure the current per-file lock at scale on throw-away test trees,
> prototype the junction swap, and give me a comparison so I can choose; (2) then finish the review in REVIEW-PLAN
> using the scripts in `tools/bench/`. Never test on my folders (G:\1 is off-limits), don't push without my OK.
