# Recent changes

Recent changes follows saved changes on disk. Choosing a branch or worktree here scopes inspection. The header action appears before Graph and Compare. Graph remains the initial view when opening a repository. Recent changes reuses the read-only diff canvas, search, context, layout and file tree.

## Local Git actions

- **Stage** and **Unstage** act on the selected file. Unstage keeps the working file. These actions operate on the whole file.
- **Commit** shows the number of staged files and commits the staging area after confirmation. Reopen the dialog if the staged contents changed after it opened. The form can use the repository identity or an explicitly supplied name and email.
- **Local branch actions** offers separate **Create branch** and **Switch branch** controls. Create starts from the current commit. Switch targets the selected working tree and uses Git's overwrite protection for local and ignored files.

Writes require an available working tree. Each action verifies the checked-out branch and commit. Treesi uses restricted Git configuration, refuses executable content filters and repository hooks relevant to the action, and leaves signing-required commits and in-progress merge, rebase, cherry-pick, or revert operations to the configured Git client. System and global Git configuration are excluded. Concurrent external Git activity can still race a write. Refresh the worktree before retrying a failed action.

Stage and Unstage refresh the selected worktree's status. Commit and branch actions refresh the branch catalog as well.

## Actions that change the folder

Another tool, such as an AI agent, may be editing the same working folder while you review it. These actions rewrite files there or move its checked-out commit: **Switch branch**, **Pull**, **Save stash**, **Apply stash**, **Prepare merge**, **Apply**, **Accept current** or **Accept incoming** in the merge editor, **Keep current** or **Take incoming** in the **Resolve conflict** panel, and **Abort merge**. They carry a folder glyph and ask for a second, inline confirmation before Git runs.

The confirmation states what will happen to the folder. It also lists changes made outside Treesi during the last five minutes: how many files, how long ago, a few paths, and whether Git state such as `HEAD`, the index or references changed. The list updates while the confirmation is open. Writes made by Treesi itself, and events in the two seconds after them, are not counted. When nothing changed, Treesi says how long it has been observing and that another tool may still be working. Absence of activity is not a guarantee. A conflict resolution shows activity only for that file or for Git state. The confirmation closes without writing if the selected location changes.

Viewing other branches, history, graph, comparisons and repository files never changes the folder. Staging, commits, branch creation, fetch, push and remote settings change only Git data and run without this step.

## Navigation

Choose a branch or worktree from the current location in the header. The searchable dropdown lists local branches and registered worktrees, including detached worktrees, with relative activity and changed file counts. A checked-out branch appears with its worktree. An inactive branch shows its latest commit against the first parent, or the empty tree for an initial commit. Selecting a location updates the file view without checking out a branch.

The sidebar opens in **A–Z** order by file name and shows the parent directory. Switch to **Tree** to browse by folder. File icons use Seti's filename and extension associations, including project files and compound extensions. Status marks show additions, modifications, deletions, renames, copies, type changes and conflicts. Separate **S** and **U** marks identify staged and unstaged changes, and tooltips explain each status. **Unstaged**, **Staged** and **Combined** change the selected file's comparison.

The location picker distinguishes branches from worktrees and marks the selected entry. Status badges combine a symbol with color and keep staged and unstaged changes separate when both apply. In compact layouts, long file names truncate before their badges. The picker entrance and segmented control transitions respect Reduce motion.

## Activity and reading stability

Each worktree shows a file count, monitoring state and relative activity time. A detected change adds a brief row pulse and an unread dot; Reduce motion suppresses the pulse. The timestamp represents activity observed by Treesi, not the historical modification time of every file. Existing dirty state is labeled **Existing changes**, uninspected locations **Not inspected**, and inactive branches show **Last commit** with the commit time. Full observed timestamps are available in tooltips. Relative labels update every 15 seconds without querying Git.

The tree reuses unchanged file and folder objects and retains expanded folders. Live diffs retain scroll offsets and keep the code canvas steady. When text is selected, monitoring continues and the viewer holds the current diff. **Updates available** applies the latest diff, and clearing selection allows automatic reconciliation. Changes to the selected file update its diff or show that the file is clean. Closing a window, opening another repository or leaving Recent changes disposes monitoring. Restoring an open repository tab can restore its Recent changes navigation.

## Bounded observation

- Up to eight resolved, available worktrees are monitored in the active repository view. Other locations show **Paused · monitor limit**. Selecting one promotes it into the monitored set. Up to 500 local branch choices plus registered worktrees are listed; a notice identifies truncation.
- `IRepositoryActivitySource` separates file notifications from application scheduling. The Git adapter uses `FileSystemWatcher`, with separate attention to worktree files, per-worktree HEAD/index, shared refs and administrative metadata. Object/log writes do not directly invalidate status.
- `RecentChangesMonitor` has a single consumer and a 300 ms grouping window. Continuous saves cannot indefinitely postpone a batch. It retains at most 256 distinct paths per worktree; excess paths collapse into one resynchronization request. Events arriving during a read remain queued for the next batch.
- An initial validated status supplies the baseline. Ordinary file batches use literal pathspecs and merge only those results into the prior snapshot. Metadata, ignore-rule changes, overflow and large argument batches require a full reconciliation. A shared reference batch reads the catalog once. Status results, rather than raw file events, determine pending files; ignored output does not become a changed-file row.
- Only the selected file's diff is read. Snapshot-based diff inspection revalidates the repository and configuration without repeating the full status query. Existing external-filter, path/link, process timeout, output, no-optional-lock and no-lazy-fetch protections remain in force.
- Monitor failures preserve the prior view and expose a recovery notice. Refresh retries discovery and subscriptions. Network filesystems and platform watch-resource exhaustion may require manual refresh; this version does not promise lossless event delivery or silently introduce frequent polling.

`FileSystemWatcher` may duplicate or lose events. Watch installation costs and limits differ by platform, particularly for very large directory trees. A file-event overflow requests reconciliation; activation also refreshes the selected worktree. There is no stored copy of every save, source indexing service, language server or background fetch. Latency depends on Git and filesystem work; 300 ms is the grouping interval, not an end-to-end timing guarantee.

## Merge local branches

Open **Merge** in the Recent changes footer, choose a local source branch and select **Prepare merge**. The worktree must be clean. Treesi prepares both fast-forwardable and divergent branches for review, preserving the current commit until you select **Commit merge**. Prepared changes appear in the file list and regular diff.

When a regular text file is in conflict, select it to resolve it in the three-pane [merge editor](MERGE_EDITOR.md): **Current**, an editable **Result** and **Incoming**. Apply writes the result and stages the resolution after checking that nothing changed outside Treesi. For files the editor cannot model, such as binary files, use **Resolve…** in the comparison header during a merge: its panel offers **Keep current** and **Take incoming** for the whole file. A file with a deleted side has no such action; resolve it, and conflicts outside a merge, in your configured Git client.

The **Review merge** panel reports unresolved files and enables **Commit merge** once they are resolved. **Abort merge** requires a separate confirmation, as described in [Actions that change the folder](#actions-that-change-the-folder). Treesi detects unstaged edits outside conflicted files before aborting. Changes to the index after opening the panel require a fresh review before either action. [Git merge](https://git-scm.com/docs/git-merge) · [Git restore](https://git-scm.com/docs/git-restore)

## Review conflicts

When the active worktree has a merge, rebase, cherry-pick or revert in progress, or conflicted files, every repository view shows a one-line banner under the header, such as `Merge in progress · 3 conflicted files`. It counts files, not the conflict blocks inside them. In the file list, a conflicted file's badge shows the number of conflicts left in the [merge editor](MERGE_EDITOR.md#file-list), `!` while it is not yet known. A badge that shows `0` means no conflicts are left, with or without a draft: apply the result to mark the file resolved. A file Git cannot read during a count keeps its last known number. This includes operations started in a terminal; Treesi checks again when its window is activated. Conflicts without an operation, such as those left by applying a stash, show only the count. The banner disappears when no operation or conflict remains.

**Review conflicts** opens Recent changes at the active worktree with the **Conflicts (n)** filter on and selects the first conflicted file. A text filter that matches a conflicted file stays; one that hides every conflict is cleared. The chip replaces the file heading and count, which move to its tooltip and its accessible name. It limits the list to conflicted files and works together with the text filter. Turning it on from a clean file selects the next conflict. The filter stays on when you switch to another view of the same repository and return, until no conflicts remain; opening another repository or switching repository tabs turns it off. With more than one conflict, the banner's arrows and **F7** / **Shift+F7** move to the next or previous conflicted file. Navigation follows the displayed A–Z or Tree order and wraps at either end. The arrows and keys work only while Recent changes lists a working tree, not while it shows a branch's latest commit, and the keys are left to a focused text field.

After **Apply**, **Accept current** or **Accept incoming**, the selection moves to the next conflict in the list as it was shown, with or without the filter. This also applies when **Accept current** leaves the file identical to the last commit and it drops out of the list. When no conflict follows, the resolved file stays selected if it is still listed; otherwise the nearest remaining file is selected. Resolving the last conflict turns the filter off, lists every changed file, and changes the banner to `Merge in progress · no conflicts left` with **Review merge**, which opens the merge panel to commit or abort. During a rebase, cherry-pick or revert, the banner and filter are available and conflicted files open in the same merge editor; Treesi shows the provider's continue command to run in a terminal instead of continuing itself. See [Merge editor](MERGE_EDITOR.md).

## Stage or unstage a change block

In **Recent changes**, select a modified text file and use **Unstaged** or **Staged**. The arrows beside the block counter select a block when there are several. **Stage block** or **Unstage block** updates the index for that block only and keeps the working file in place, even when Git groups it with nearby blocks in one hunk. The button is disabled whenever no block is selected, so select a block first when a hunk holds several. A hunk with a line that holds a lone carriage return cannot be split, so the action reports that the block is unavailable; stage the file as a whole instead. These actions work in Unified and Side by side layouts with exact whitespace, nonzero context and the changes-only view. Use the file-level actions for additions, deletions, binary files, renames and file mode changes. If the diff changed since review, refresh and select the block again.

## Save and apply a stash

Open the **Stash** icon next to the file list heading. **Save stash** sets aside the worktree's staged and unstaged changes to tracked files. An optional name makes the entry easier to find in the searchable picker. Untracked and ignored files stay in the working folder.

**Apply stash** restores the worktree and staging area while retaining the saved entry. Apply is available in a clean worktree at the stash's original commit. Entries containing untracked files can be listed and applied in your configured Git client. The picker lists up to 100 recent entries. If Git cannot complete the apply, the entry remains available for recovery.

## Sync with upstream

In **Recent changes**, open **Sync** to see the upstream branch and the fetch and push addresses for the selected worktree's checked-out branch.

- **Fetch** updates the remote-tracking reference while leaving the checked-out files and the local branch in place. Use it to inspect the latest upstream commits before deciding whether to integrate them.
- **Pull** fetches the selected upstream, then advances the local branch if a fast-forward is possible. It requires a clean worktree and reports divergent histories so you can choose how to integrate them.
- **Push** sends the current commit to the displayed upstream branch. The remote can reject the update when it contains commits that are missing locally.

The **Remotes** tab lets you add an HTTPS remote or edit a configured fetch address, including before the first commit. Saving only changes local Git configuration and preserves a separately configured push address. On a checked-out branch with a commit, choose a known branch in the searchable picker or enter its exact name, then select **Fetch & track** to fetch that branch and set the local branch's upstream. The current commit and working files stay in place. This flow uses Git's default remote branch mapping.

For a local branch without an upstream, **Publish branch** creates a branch of the same name at the displayed destination and sets it as upstream. Publishing requires a shared fetch and push address and refuses an existing remote branch, including one already at the same commit. Use **Fetch & track** to follow an existing branch. If the upload succeeds and tracking setup fails, the panel reports that the remote branch exists and offers the same recovery path. The current commit becomes the remote branch tip, and uncommitted edits stay local. [Git push](https://git-scm.com/docs/git-push)

Sync supports one HTTPS address per direction. Private remotes that accept HTTP Basic authentication can use a username and access token entered in the panel. Treesi clears the credential fields after submission, dismissal or a destination change and does not persist either credential. Transfers require TLS validation and keep redirects, credential helpers, background fetching and local hooks disabled. Staging, commits and offline inspection continue without network access. [Git remote](https://git-scm.com/docs/git-remote) · [Git branch](https://git-scm.com/docs/git-branch)

## Integration and verification

`IRecentChangesReader` exposes catalog, snapshot/delta and selected-diff operations independently of Avalonia. Domain records carry activity and target identities. The composition root uses `InstrumentedRecentChangesReader`, publishing `recent.catalog`, `recent.changes` and `recent.diff` through the existing `Treesi.Inspection` telemetry without path/content tags. A future CLI or analysis adapter can consume these ports without automating the UI; no new public transport is introduced here.

FluentOperations tests cover real Git snapshots and linked worktrees, SHA-1/SHA-256, repeated modifications, partial reconciliation, ignore changes, atomic replacement, configuration checks, bounded bursts, late events, cancellation and headless light/dark navigation. Private integration checks exercise actual notifications through the native diff presentation and verify index preservation. Native desktop automation remains reserved for isolated machines.

See the underlying Git and filesystem documentation. [Git apply](https://git-scm.com/docs/git-apply) · [Git stash](https://git-scm.com/docs/git-stash) · [Git worktree](https://git-scm.com/docs/git-worktree) · [Git status](https://git-scm.com/docs/git-status) · [FileSystemWatcher](https://learn.microsoft.com/en-us/dotnet/api/system.io.filesystemwatcher)
