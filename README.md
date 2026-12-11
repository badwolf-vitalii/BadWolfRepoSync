# BadWolfRepoSync

Windows desktop utility (.NET 8 / WPF) for synchronizing the `src` directories of two local Git repositories, typically GitHub and Azure DevOps clones.

## Getting started

Install .NET 8 SDK, Git for Windows (available on PATH), and optionally Beyond Compare or another editor/diff/merge tool. Open `src/BadWolfRepoSync.sln` in Visual Studio or run:

```powershell
dotnet run --project src/BadWolfRepoSync/BadWolfRepoSync.csproj
```

Only one instance runs per Windows session. Starting BadWolfRepoSync again restores and activates the existing window instead of opening a second copy, preserving the current profile, selections and synchronization state. If a modal dialog is open, it receives focus instead.

### Launch from Visual Studio

In Visual Studio, open **Tools → External Tools** and add (or edit) a tool with:

- **Title:** `&RepoSync`
- **Command:** the full path to `BadWolfRepoSync.exe`
- **Arguments:** `"$(SolutionDir)\."`
- **Initial directory:** `$(SolutionDir)`

The quotes preserve paths with spaces, and the final `\.` avoids a trailing backslash escaping the closing quote. The title provides the **Alt+T, R** menu shortcut if no other tool uses that mnemonic.

On a fresh launch, the optional absolute solution directory argument is compared with both saved repository roots (GitHub and Azure), ignoring case and trailing directory separators. A solution inside a repository's `src` or another subdirectory also matches. If several roots match, the nearest ancestor wins; equal matches prefer the last active profile, then saved order. The selected profile becomes the remembered active profile. With no valid match or no argument, the usual last-profile startup behavior is unchanged. The startup status line (and its tooltip) shows the received arguments, resolved directory, working directory and match result. Paths containing spaces should be quoted as shown above; the application also tolerates a trailing quote caused by Windows command-line escaping and reconstructs split unquoted arguments when they identify an existing directory. If RepoSync is already running, subsequent arguments are ignored and only the existing window is activated. No scan or synchronization is started automatically.

### Configure repositories

Select the two **repository roots**, not their src folders. Name and save the profile. The last active saved profile is remembered when you select it and restored on the next launch, without needing to save the profile again. Select a direction, scan, review the differences, and apply. The branch names appear in the preview. Commit and push manually using your usual Git client.

Use **Hide project settings** to maximize the changes table; click **Show project settings** to edit the profile again. While focused on a change row, **Space** toggles its checkbox (if the change is applicable) and **Enter** opens the same diff as a double-click. The theme button in the header switches between light and dark immediately and remembers your preference.

The changes filter limits **Select safe**, **Select all applicable** and **Apply selected changes** to the rows matching the filter (including rows below the current scroll position). Selected files hidden by the filter remain checked, but are not applied; the selection counter shows visible selections and reports hidden selections separately. **Deselect all** clears every checkbox, even for hidden files. For a full Azure → GitHub refresh, all differences must be visible, applicable and selected; clear any restrictive filter first. Partial mirrors are not allowed.

To open repositories in **Git Extensions**, configure its executable path in **External tools → Git Extensions**. Use **Detect** for standard installation folders or **Browse** to select GitExtensions.exe manually. When the executable exists, each repository root has its own Git Extensions icon button. The compact repository action icons have tooltips for Browse, Open folder, Git Extensions and (GitHub only) Pull and Pull & Sync.

The **Pull** icon next to GitHub root explicitly runs Git pull for the currently checked-out local branch and its configured upstream. It requires a clean working tree (including no non-ignored untracked files), an active branch, and an existing upstream. Pull is fast-forward only: no automatic merge commits, rebases, stashes, branch switches or recursive submodule updates. Divergent history and incomplete Git operations must be resolved manually. Git uses its existing credential configuration. Pull updates the entire GitHub repository, including tracked files outside `src`; the sync ignore rules do not apply to Git operations. The old synchronization preview is cleared and a new scan is required, even if pull fails. Azure is not pulled or modified by this action. No automatic commits or pushes are performed by RepoSync.

The **Pull & Sync** icon immediately next to Pull combines the same safe Git pull with a fresh **Scan GitHub → Azure**, including when the branch is already up to date. Both repository roots must exist and must not overlap. If Pull fails, scanning does not start. If scanning fails after Pull, the application reports the two outcomes separately and clears the preview. Review the resulting changes and use **Apply selected changes** to transfer files; Pull & Sync never automatically writes to Azure.

- **GitHub → Azure:** only source changes with a known common baseline are selected automatically. New files without a baseline, deletions and conflicts require manual selection. Azure-only changes (including destination-only deletions) are preserved by default. Selecting a conflict without merging explicitly replaces the destination with the source. For an eligible Preserved row, right-click the file and enable **Force sync from source** to explicitly restore (Add) or Replace it. The action enables its checkbox for the current scan; uncheck the menu item to revoke the override. The reason identifies the override and its tooltip shows source/destination presence in the scanned inventory. Select safe, Select all applicable and the asterisk never grant new overrides. Select all applicable can include rows you already explicitly authorized; Deselect all clears checkboxes but does not revoke those permissions. Apply lists selected forced files and warns before writing, and uses the normal backup, stale-preview validation, history and Undo mechanism. A new scan clears all overrides. Destination-only files without a source version and Blocked rows cannot be forced or deleted by this feature.
- **Azure → GitHub:** refreshes the Git-visible source inventory, including removal of obsolete Git-visible destination files. All differences must be selected and applicable. Review the deletion count before confirming. An empty Azure inventory cannot overwrite a non-empty GitHub inventory.
- Only tracked and non-ignored untracked files under src participate. Files outside src, Git metadata, bin, obj, .vs, .idea and configured ignore patterns are excluded. Ignored files occupying a planned path block the operation. Empty directories are not mirrored. Symlinks, junctions, submodules and case-only path collisions are not supported.
- Baselines are learned from identical files and successful transfers, separately for each repository-path and branch pair. On a first scan, different files have no common baseline; inspect them manually. SHA-256 compares actual working-tree bytes, including line endings.
- External tools: configure executable and arguments in External tools. Beyond Compare 4/5, VS Code, Notepad and WinMerge presets are available where appropriate. Diff/preview work on temporary copies. Editor opens the actual file. Merge uses destination ($LOCAL), source ($REMOTE), baseline ($BASE) and output ($MERGED) snapshots; save and close the merge tool before accepting the result. A merge result does not establish a common baseline unless both repositories match.
- Backup manifests and snapshots are created before writes. Undo/recover restores the latest transaction for the same roots and branches, and refuses to overwrite subsequent edits. Avoid editing files or switching branches during synchronization. File transactions are not a filesystem-wide atomic operation; interruption may require recovery. Empty directories created by a transfer can remain after undo.
- Profiles, baselines, backups and temporary preview/merge files are stored locally under `%LOCALAPPDATA%\BadWolfRepoSync`. These may contain source code; protect the directory and remove old snapshots manually when no longer needed. No telemetry or automatic Git network operations are implemented; network access occurs only when you explicitly invoke Pull or Pull & Sync (or use an external tool).

Ignore patterns are separated by semicolons or newlines. A pattern without a slash matches any path segment; a pattern with a slash matches the relative src path. This is a simple wildcard syntax, not full gitignore syntax.

Only transfer company code to repositories authorized by your organization; review credentials and other sensitive files before committing externally.

## Keyboard shortcuts

These shortcuts work throughout the main window, except that Ctrl+Z and the asterisk retain their normal text editing behavior when a text field has focus. They are also shown in the corresponding tooltips. Commands use the same validation, availability rules and confirmations as their buttons. Holding a shortcut does not repeat the operation. Shortcuts are inactive in modal dialogs and while a background operation is running.

| Shortcut | Action |
| --- | --- |
| F1 | Focus the profile combo box (show project settings if hidden) |
| F3 | Focus Filter |
| F5 | Pull the active GitHub branch from its upstream |
| F6 | Pull & Sync |
| Ctrl+Enter | Apply selected changes / refresh GitHub src |
| F7 | Open GitHub repo in Git Extensions |
| F8 | Open Azure repo in Git Extensions |
| Ctrl+F7 | Open GitHub folder |
| Ctrl+F8 | Open Azure folder |
| F9 | Scan GitHub → Azure |
| Ctrl+F9 | Scan Azure → GitHub |
| Ctrl+Z (outside text fields) | Undo / recover last synchronization |
| Esc | External tools |
| Ctrl+F1 | Hide/show project settings |
| F10 | History |
| F2 | Focus Ignore patterns (show project settings if hidden) |
| Shift+F5 | Edit source |
| Shift+F6 | Edit destination |
| Ctrl+F3 | Three-way merge... |
| Ctrl+Del | Clear merge result |
| Ctrl+Shift+S | Preview source |
| Ctrl+Shift+D | Preview destination |
| Ctrl+S | Save profile |
| Ctrl+N | New profile |
| Ctrl+Shift+Del | Delete profile |
| `*` (main keyboard or numeric keypad, outside text fields) | Select all visible applicable files, or deselect all if already selected |
| Space (change row) | Toggle file selection |
| Enter (change row) | Open diff |

The asterisk shortcut respects the current filter when selecting. If every visible applicable file is already selected, it clears all selections, including hidden files, just like Deselect all. If there are no visible applicable files, it does nothing. When any text box has focus, including Filter and Ignore patterns, typing an asterisk inserts the literal character instead of changing file selection. Move focus outside the text box to use the selection shortcut.

Ctrl+Z performs normal text undo in text fields, even if there is nothing to undo. Outside text fields it invokes synchronization undo. Ctrl+Del clears the selected file's merge result. File-specific commands require a suitable selected row. Ctrl+Enter respects the filter and the full-refresh safety rules; it does not bypass confirmation.

## Verification

```powershell
dotnet build src/BadWolfRepoSync.sln
dotnet run --project tests/BadWolfRepoSync.Tests
dotnet run --project tests/BadWolfRepoSync.UiTests
```
