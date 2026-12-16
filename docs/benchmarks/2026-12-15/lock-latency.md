# Lock latency: why the window keeps showing "Unlocked" (2026-12-15, 2.0.2)

Owner's report: after a folder on G: (iSCSI LUN, HDD NAS) has been unlocked for a long time (a ~6 GB game, 283 files /
39 folders, extracted from a zip and played 2–4 h), pressing Lock leaves the window on "Unlocked" for a noticeably
long time. After a short session it is much faster.

Tool: `tools/bench/LockLatency` (FolderLatch.Core, steps L1–L7 timed through the internal step hook). Throw-away
folders under `E:\FolderLatch-Test` (iSCSI LUN, Synology, HDD) and `H:\FolderLatch-Test` (local SSD) only; synthetic
`.lnk` sources only (IShellLink, tracker block), stored on H: like the real Recent. The owner's FolderLatch was running,
so the app itself was not started (single instance); the UI delay is the job time plus the worker's state read
(`ui_est_ms`). Raw data: `lock-latency.csv` (times in ms since the job started; `L3_gone` = folder vanished).

## Code: when does the UI change?

- The worker publishes only after the whole job: `LatchWorker.Execute` LockAll `LatchWorker.cs:269-276`, Lock/Repair
  `:278-299` → `Publish` `:789-873` → `PostView` → `TrayContext.OnWorkerChanged` `:229` → `ApplyView` `:244` →
  `UpdateUi` `:338` (tray icon, tooltip) / `UpdateWindow` `:388` → `MainForm.UpdateView` `:119`.
- The job: `EntryLatch.LockEntries` `EntryLatch.cs:205-256` (gate `:211`) → `JunctionLatch.LockAll`
  `JunctionLatch.cs:597-659`: hide L1–L3 for each folder (`:622`, `Hide` `:688-713`), ONE scan L4 (`:637`), then
  L5–L7 per folder (`DenyTargets` `:765-820`). The folder is gone after L3, the UI changes after L7 + `Publish`.
- One worker thread, one job at a time (`LatchWorker.Run` `:219-263`); the parent watcher's Refresh after the junction
  disappears is queued behind the running lock, so it can't show the change earlier.
- Indicator: only the row Lock button (after the code) shows "Locking…" (`TrayContext.cs:603-623`). Lock all (window
  button `:68`, tray menu `:122`, shortcut `:144`, Win+L `:943-962`) hides the list (`:491`) and shows nothing new until
  the job ends; auto-lock (`:310-332`) sets no busy text (the row keeps "Locks in 1 min").
- Start/end delays: `StoreGate.EnterOrProceed` waits up to 5 s (`EntryLatch.LockWait`, `EntryLatch.cs:14`) only while
  another holder has the store (`--lock` process, sign-out `LockNow`, an unlock/convert); a job already running (e.g.
  a Refresh: one state read per folder, ~1 ms) delays the start. No retries or sleeps anywhere in the lock path.

## Nothing at lock scales with folder size or open files

- No enumeration of the folder; ACE writes are one object each (`SetKernelObjectSecurity` / `SetFileSecurity`,
  `FileIds.cs:373,406`, never inherited, no propagation). `FindExtraJunctions` lists the PARENT only (`JunctionLatch.cs:523`).
- L6 and the scan open by file ID / path for metadata only (`FILE_READ_ATTRIBUTES | READ_CONTROL [| WRITE_DAC]`,
  share all, `FileIds.cs:22,75-90,133`): share modes don't apply, so files held with FileShare.None, memory-mapped
  files and a process whose current directory is inside do not block or slow it (measured below).
- No file data is read. The only flushes are the small record appends (L1, L5, L7).
- Nothing grows while unlocked: unlock deletes the record (U4), so every lock re-records from the scan; FolderLatch
  keeps one auto-lock timer and one `_unlockedSince` entry per folder.
- What does scale: the number of shortcut-source links (Recent `.lnk`, jump-list entries, Desktop, Start Menu). Every
  link with a tracker block costs an object-ID lookup on each root volume, every stored path on a root volume an open;
  every target inside a folder costs one more open + DACL read/write at L6 (and one open at L5 for the hard-link check).

## Measurements

Warm cache (median of 3 reps, ms; each set also had 1,000 non-matching links: 500 to E: outside the folder, 500 to H:):

| Drive | Links into folder | Folder gone (L3) | L4 scan | L6 denies | Total = UI change | Unlock |
|---|---:|---:|---:|---:|---:|---:|
| E: NAS | 0 | 4–10 | 23 | 0 | 30 | 8 |
| E: NAS | 100 | 5–11 | 42 | 10 | 72 | 16 |
| E: NAS | 1,000 | 5–10 | 190 | 87 | 362 | 98 |
| E: NAS | 3,000 | 8–16 | 663 | 288 | 1,152 | 343 |
| E: NAS | 10,000 | 5–14 | 1,943 | 1,048 | 3,529 | 944 |
| H: SSD | 0 | 6–14 | 54 | 0 | 70 | 10 |
| H: SSD | 100 | 8–11 | 80 | 9 | 119 | 16 |
| H: SSD | 1,000 | 8–12 | 190 | 75 | 321 | 84 |
| H: SSD | 3,000 | 8–17 | 413 | 225 | 775 | 254 |
| H: SSD | 10,000 | 8–13 | 1,203 | 757 | 2,239 | 771 |

(L4 = scan only, L6 = deny phase only; the rest of the total is L5: the hard-link check opens each new target once.)
Owner-like folder on E: (5.9 GB in 283 files / 40 folders, 283 links into it + 1,000 others):

| Case | Folder gone | Total = UI change |
|---|---:|---:|
| Settled | 4–9 | 132–161 |
| Right after writing another 6 GB into it | 25–88 | 193–269 |
| While another process writes 6 GB into it | 137–150 | 298–571 |
| 40 big files memory-mapped (1 dirty page each) + 20 files open share-none + cwd inside + a small file written every 50 ms | 5–9 | 125–153 |
| 20,000 files, depth 4, 283 links (warm) | 5–15 | 132–170 |

Cold metadata cache (after writing 30 GB of scratch data to E:, which pushed the NAS metadata of targets not touched
for ~1 h out of the Windows cache; 62 GB RAM). Unbuffered random 4 KB reads on E: take 9–13 ms (median).

| Links into folder (E:) | Folder gone | L4 scan | L6 | Total = UI change | Next lock (warm) |
|---|---:|---:|---:|---:|---:|
| 1,000 (+1,000 others) | 11 | **5,159** | 87 | **5,338** | 320 |
| 3,000 | 16 | **15,813** | 284 | **16,283** | 977 |
| 283 (touched ~10 min before) | 10 | 221 | 27 | 363 | 131 |
| 0 (1,000 others, touched every run) | 16 | 118 | 0 | 148 | – |

## Cause

The folder vanishes within ~10–20 ms in every case, but the window and tray change only when L4–L7 have finished.
L4 opens every link target on the root volume; on the NAS a cold open is ~5 ms per link (one random HDD read), 30–50×
the warm cost. Right after an unlock (which touches every target at U2) or a short session the metadata is still
cached; after hours of a game streaming GBs, it is not, so the same lock takes seconds. Folder size, data size, open,
mapped or written files have no measurable effect.

## Fix options (ranked)

1. **Publish the state right after L3** (hide phase done → post the view; the public state already reads Locked:
   NeedsRepair with the path absent). UI change in ~10–20 ms whatever the cache. Without the Repair queuing that
   `Publish` does for NeedsRepair, and with "Locking…" on rows until L7. No on-disk change (no RECOVERY/script change).
   Risk low–medium (worker/Core hook, tests with a blocking fake scanner). **Recommended for 2.0.3.**
2. Parallel opens in the scan (and L6): the NAS serves queued random reads much better than one at a time; expected
   cold 3–6× faster. Risk medium (scanner threading, deterministic results). 2.1 candidate, measure first.
3. Skip object-ID lookups whose tracker volume ID is not a root volume, and the path open after an object-ID hit:
   fewer opens per link, mainly for links elsewhere. Small cold gain for links into the folder. Risk low–medium.
4. Keep scan results / scan only links newer than the last scan / skip unchanged targets: needs the target list to
   survive unlock (record semantics, RECOVERY, recovery script). L6 is not the bottleneck cold. Risk high, not for a patch.
5. A start-screen "Locking…" text during the job (cheap, but option 1 makes it unnecessary).
