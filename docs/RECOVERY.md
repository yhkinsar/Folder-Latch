# Recovery — get your folders back without FolderLatch

Use this if the app won't start, the settings file was lost, the code is forgotten, or Windows was reinstalled.
You only need tools that come with Windows. Nothing is encrypted, so nothing can be lost by following these steps.

## Last resort: the recovery script

If nothing else works, or you simply want every folder back and FolderLatch gone, use the script
`Recover-FolderLatch.ps1` (in FolderLatch's source code, folder `tools\recovery`; it is a single file). It needs no app, no settings
file and no unlock code. It finds every folder FolderLatch has hidden, on all your drives, and puts each one back where
it was as a normal folder. Your files are not changed.

1. Exit FolderLatch if it runs (tray icon, Exit). The script refuses to run while it does.
2. Copy `Recover-FolderLatch.ps1` to any folder (for example your Desktop or a USB stick).
3. Right-click the file, **Run with PowerShell**. If Windows asks about the execution policy, answer **Y**.
   Or open **Windows PowerShell** (Start, type `PowerShell`) and type this (change the folder to where you put it):

   ```powershell
   powershell -ExecutionPolicy Bypass -File "$HOME\Desktop\Recover-FolderLatch.ps1"
   ```

4. The script first checks the places FolderLatch's settings name (a few seconds), then looks through all your drives
   at the same time, folders only, never files (the slowest drive sets the time; each drive's time is shown; on the test
   PC six drives with about 1.1 million folders took about 25 seconds, more the first time after a restart). It lists
   what it found. Nothing is changed yet (without administrator rights a storage folder's block is lifted for a moment
   to read it during scanning, and put back). Then it asks
   **once**: `Put all N folders back? [Y/N]`. Type `Y` and press Enter.
5. It puts the folders back, then removes FolderLatch's settings and its "start with Windows" entry, so nothing of
   FolderLatch is left. It keeps a copy of the settings in your TEMP folder and tells you where. At the end it shows a
   summary and where its log file is.

Good to know:

- To look only at one drive or folder, add `-Path`, e.g. `... -File "...\Recover-FolderLatch.ps1" -Path 'D:\'`. Give the
  folder that **contained** the hidden folder (or the drive). To see what it would do without changing anything, add
  `-WhatIf`.
- A folder is **left where it is** when something else is now at its old path, or FolderLatch's note of its old path is
  missing or damaged. The script never guesses: it tells you where the folder is, so you can move it by hand
  (section 2 below). An **empty** folder at the old path is the exception: the list says so before the question, and
  the script removes it (only if it is still empty) and puts your folder back there.
- The script also removes the copies FolderLatch kept of a settings file it could not read
  (`folderlatch2.settings.damaged.json`, `…-2.json`, …), with the copy in TEMP like the other settings files.
- After a Windows reinstall, or when the folders belong to another Windows account, the script says
  **run it as administrator**: Start, type `PowerShell`, right-click **Windows PowerShell**, **Run as administrator**, then
  type the line from step 3. As administrator it only makes you the owner of FolderLatch's own storage folders and of the
  few files FolderLatch blocked one by one.
- If FolderLatch is still installed and you start it afterwards, it runs Setup as on a new PC. If the script kept the
  settings (because a folder was left behind), FolderLatch shows the folders that were put back as Unlocked; after
  Unlock… and the code the list shows them as **Needs attention**: remove them in Settings, or delete its settings file
  to start fresh (section 5).

The rest of this page does the same by hand, one folder at a time.

## What FolderLatch 2.0 does on disk

Example: you latched `D:\Private`.

| Where | What it is |
|---|---|
| `D:\.folderlatch-store` | A hidden system folder next to your folder (the **store**). Nobody can list what is inside. |
| `D:\.folderlatch-store\<id>` | **Your real folder**, with all its files. `<id>` is 32 letters and digits, for example `2e8c012a494dd6734fb065b9ba830b18`. |
| `D:\.folderlatch-store\<id>.origin` | A text file with the old path, `D:\Private`. |
| `D:\.folderlatch-store\<id>.denies` | A text file listing files and subfolders that shortcuts or Recent files point to. Each of them got its own block. Only there while locked. |
| `D:\Private` | While **unlocked**: a link (junction) to the real folder; it shows a link arrow. While **locked**: nothing. |

Locked means: the link is gone, and the store, the real folder and every file in `<id>.denies` carry one **Deny** rule
for **Everyone**. The commands below remove those rules (`*S-1-1-0` is Everyone in any Windows language) and move the
folder back. A folder locked by FolderLatch **1.0 or earlier** is different: it stays at its own path, hidden. See section 4.

## Before you start

1. Exit FolderLatch if it runs (tray icon, Exit). Close programs that use files from the folder.
2. Open **Windows PowerShell**: Start, type `PowerShell`, open **Windows PowerShell**. No administrator rights needed
   (except in section 3). Copy each line below, replace the example values, paste it and press Enter.
3. Paths go in **single quotes**, e.g. `'D:\My Photos'`. Spaces and Chinese or other non-English names are fine. If a
   name contains a single quote, type it twice: `'D:\Tom''s files'`.
4. `icacls` answers with `Successfully processed 1 files; Failed processing 0 files`. Non-English names may look
   garbled in its messages; that is only the display.

## 1. Which folders were latched?

- Open `folderlatch2.settings.json` (next to `FolderLatch.exe`, or in `%LOCALAPPDATA%\FolderLatch\`) in Notepad. Every
  `"Path"` under `"Folders"` is one latched folder. The `"Id"` there is encoded and can't be used here; step 2.1 shows
  the ids.
- No settings file? Look for `.folderlatch-store` in the parent folder: `Get-ChildItem -LiteralPath 'D:\' -Force`.
  Its `.origin` files name every folder (step 2.1).
- Only `folderlatch.settings.json` (no `2`), or the folder is still at its path but hidden and "Access denied": it was
  locked by FolderLatch 1.0 or earlier. Go to section 4.

Several folders: repeat section 2 for each one. Folders with the same parent share one store.

## 2. FolderLatch 2.0 folder, same Windows account

### 2.1 Open the store and find the id

```powershell
$store = 'D:\.folderlatch-store'
icacls $store /remove:d '*S-1-1-0'
Get-ChildItem -LiteralPath $store -Force -Filter '*.origin' | ForEach-Object { $_.BaseName + '   ' + (Get-Content -LiteralPath $_.FullName -Encoding UTF8) }
```

The last line prints one line per latched folder: the id, then the old path, e.g.
`2e8c012a494dd6734fb065b9ba830b18   D:\Private`.

### 2.2 Remove the blocks

Set the three values for **one** folder (the id from 2.1, the old path), then remove the block on the folder and the
blocks on single files:

```powershell
$id = '2e8c012a494dd6734fb065b9ba830b18'
$old = 'D:\Private'
$folder = "$store\$id"
icacls $folder /remove:d '*S-1-1-0'
Get-Content -LiteralPath "$folder.denies" -Encoding UTF8 | Where-Object { $_ -like 'T *' } | ForEach-Object { icacls $_.Substring(37) /remove:d '*S-1-1-0' }
```

- The `icacls $folder` line can take a few minutes for a very big folder (Windows updates every item inside). Wait for
  its "Successfully processed" line.
- The last line prints one "Successfully processed" per listed file. If it says the `.denies` file does not exist, the
  folder had no single-file blocks; go on.
- If a line says a file can't be found (it was renamed or moved after the lock), or you are not sure every block is
  gone, run this instead. It goes through every item, so it is slow for big folders:

  ```powershell
  icacls $folder /remove:d '*S-1-1-0' /t /c /q
  ```

- **A folder that was being converted from FolderLatch 1.0** ("Updating…" in the app) when things stopped: the same
  `icacls $folder` line also removes the old 1.0 block from every item inside. Then also run `attrib -h -s $folder`.

### 2.3 Put the folder back

Choose **one**:

**A. A normal folder again** (you stop using FolderLatch for it):

```powershell
if (Test-Path -LiteralPath $old) { [System.IO.Directory]::Delete($old) }
Move-Item -LiteralPath $folder -Destination $old
Remove-Item -LiteralPath "$folder.denies", "$folder.origin" -ErrorAction SilentlyContinue
```

The first line removes a leftover link at the old path (only the link; your files are in `$folder`). If it says
"The directory is not empty", a real folder is at the old path: rename that folder first, then run the lines again.

If FolderLatch still lists a folder put back this way, it shows it as Unlocked, and after Unlock… and the code the
folder list shows it as **Needs attention** ("A normal folder again"). Then either:

- **Remove** it in Settings: FolderLatch forgets it and deletes only its own leftovers (the `.denies` and `.origin`
  files, an empty `<id>` folder, the store if nothing else is in it, and any block it set on the folder or its files).
  Your files are not moved or changed. Removing every folder this way also works.
- or **Lock** it (or Lock all): FolderLatch sets it up again (moves it back into the store) and locks it.

If only part of the folder was moved back (the `<id>` folder still holds files), FolderLatch shows "Something else is
now at this path" (in the folder list after the code) and refuses Remove. It never touches the folder at the path, but
if it runs it blocks what is still in the `<id>` folder again. Exit FolderLatch, do section 2.2 again for the `<id>`
folder, then move the rest back by hand:

```powershell
Get-ChildItem -LiteralPath $folder -Force | Move-Item -Destination $old
```

If it says an item already exists, a file with that name is in both places: keep the one you want by hand. Then start
FolderLatch again; Remove or Lock work as above (the empty `<id>` folder is FolderLatch's to delete).

When you stop using FolderLatch altogether, you can also start fresh (section 5).

**B. Reachable again, FolderLatch keeps working** (same Windows account, settings file still there):

```powershell
Remove-Item -LiteralPath "$folder.denies" -ErrorAction SilentlyContinue
New-Item -ItemType Junction -Path $old -Target $folder
```

This puts back the link FolderLatch makes when it unlocks. FolderLatch then shows the folder as **Unlocked** and locks it
again as usual (it also puts the store's block back).

### 2.4 Check it worked

```powershell
icacls $old
Get-ChildItem -LiteralPath $old -Recurse -Force | Measure-Object
```

There should be no `(DENY)` line for `Everyone`, and the count should match the number of files and subfolders you
expect. Open a few files.

### 2.5 Remove the store (option A only, when no `<id>` folder is left in it)

```powershell
Get-ChildItem -LiteralPath $store -Force
Get-ChildItem -LiteralPath $store -Force -File | Remove-Item -Force
[System.IO.Directory]::Delete($store)
```

The first line shows what is left. The last line removes the store only if it is empty; if it says "The directory is not
empty", another latched folder is still inside: do section 2 for it first.

## 3. After a Windows reinstall, or from another Windows account

The encoded ids in the settings file don't work on the new Windows, and the new account doesn't own the store; the
`.origin` files still name every folder.

### 3.1 First choice: Recover folders in FolderLatch

You need the **old settings file** `folderlatch2.settings.json` and the **old unlock code**.

1. Put the old settings file where FolderLatch reads it: next to `FolderLatch.exe` (if that folder is writable; this is
   automatic when the exe was on a data drive), otherwise in `%LOCALAPPDATA%\FolderLatch\`. FolderLatch 2.0.2 and later
   read a settings file next to the exe first, then one in `%LOCALAPPDATA%\FolderLatch\`. Back up a settings file that
   is already there first.
2. Start FolderLatch. The window shows the folders as Locked (or Unlocked); nothing else is shown before the code.
3. Click **Unlock…** and enter the **old** code. The folder list shows those folders as **Needs attention** ("This
   Windows account can't open its storage") and offers **Recover folders…** (also in Settings).
4. Click **Recover folders…** and enter the **old** code again. A wrong code changes nothing.
5. If the folders belong to the old account, FolderLatch explains that it needs administrator permission once, and
   Windows asks for it (one prompt for all drives). Approve it. If you cancel, nothing is changed.
6. FolderLatch says "N folder(s) recovered". Every folder is back as it was (locked or unlocked), with the same code,
   shortcut and options. If some could not be recovered (for example the folder was renamed, or the settings file lists
   a different path than its `.origin` file), the folder list still shows them as **Needs attention**: use 3.2 for those.

The administrator step only makes the new account the owner of FolderLatch's storage folders and of the files that had
a block of their own; it doesn't move, delete or open your files and doesn't remove any block. FolderLatch then works as
before. Without the old settings file or the old code, use 3.2.

### 3.2 By hand (fallback)

Open **Windows PowerShell as administrator** (right-click, Run as administrator), then:

```powershell
$store = 'D:\.folderlatch-store'
takeown /f $store
icacls $store /remove:d '*S-1-1-0'
Get-ChildItem -LiteralPath $store -Force -Filter '*.origin' | ForEach-Object { $_.BaseName + '   ' + (Get-Content -LiteralPath $_.FullName -Encoding UTF8) }
```

Then for each folder:

```powershell
$id = '2e8c012a494dd6734fb065b9ba830b18'
$old = 'D:\Private'
$folder = "$store\$id"
takeown /f $folder /r /d y
icacls $folder /reset /t /c /q
```

`/reset` gives every item inside the normal permissions of its parent again; this removes every block. `/d y` answers
"yes" for folders the account can't list; on a Windows in another language, use the letter that `takeown /?` shows for
"yes" if `y` is refused. Then do step 2.3 A, 2.4 and 2.5.

## 4. Folders locked by FolderLatch 1.0 or earlier

The folder is still at its own path, hidden, with one Deny rule that every item inside inherits. In Windows PowerShell
(no administrator):

```powershell
$old = 'D:\Private'
attrib -s -h $old
icacls $old /remove:d '*S-1-1-0'
```

The second command removes the rule; Windows then updates every item inside (minutes for a very big folder). If some
files still say "Access denied" afterwards, run `icacls $old /remove:d '*S-1-1-0' /t /c /q`.

**After a Windows reinstall or from another account** (PowerShell as administrator; the order matters):

```powershell
takeown /f $old
icacls $old /remove:d '*S-1-1-0'
attrib -s -h $old
takeown /f $old /r /d y
icacls $old /reset /t /c /q
```

Take ownership of the folder itself, remove the rule so its contents can be listed, then take ownership of everything
inside. `/reset /t` restores normal inherited permissions. Check it as in 2.4.

## 5. Start fresh in FolderLatch

When every folder is back:

1. Delete `folderlatch2.settings.json` (and `folderlatch.settings.json` if there is one).
2. Make sure no `.folderlatch-store` is left next to a folder you want to latch again (2.5). FolderLatch refuses a
   folder whose parent still holds a store it doesn't know ("already latched"), so nobody can take over a latched
   folder by deleting the settings.
3. Start FolderLatch. Setup runs: choose the folders again and set a new unlock code.
