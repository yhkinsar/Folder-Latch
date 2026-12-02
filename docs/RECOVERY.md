# Recovery — unlock a folder without FolderLatch

Use this if the settings file was lost, the code is forgotten, the app won't start, or Windows was reinstalled.
Replace `D:\Private` with your folder. Commands use the SID `*S-1-1-0` (Everyone), which works in any Windows language.

**Several folders (v0.2+):** each folder is locked separately — repeat the steps for every folder.
If you don't remember which folders were latched, open `folderlatch.settings.json` (next to `FolderLatch.exe`,
or in `%LOCALAPPDATA%\FolderLatch\`) in Notepad: every `"Path"` under `"Folders"` is one latched folder
(v0.1 files have a single `"FolderPath"`).

## 1. Normal case (you are signed in as the account that locked it)

Open **Command Prompt** (no admin needed):

```bat
attrib -s -h "D:\Private"
icacls "D:\Private" /remove:d *S-1-1-0
```

The second command removes the Deny rule; files and subfolders lose the inherited rule automatically.

## 2. After a clean Windows reinstall, or from another account

The new account is not the folder's owner, so take ownership first. Open **Command Prompt as administrator**:

```bat
takeown /f "D:\Private"
icacls "D:\Private" /remove:d *S-1-1-0
attrib -s -h "D:\Private"
takeown /f "D:\Private" /r /d y
icacls "D:\Private" /reset /t
```

The order matters: take ownership of the folder itself, remove the Deny rule so its contents can be listed,
then take ownership of everything inside. `/reset /t` restores normal inherited permissions.

## 3. Check it worked

```bat
icacls "D:\Private"
dir "D:\Private"
```

There should be no `(DENY)` entry for `Everyone`, and `dir` should list the files.

## 4. Start fresh in FolderLatch

Run FolderLatch, open **Settings** (or Setup), choose the folder again and set a new unlock code.
