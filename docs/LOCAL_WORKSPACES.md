# Local workspaces

A workspace is a named collection of local repository shortcuts. It is separate from a Git branch, a linked worktree, a recent-location list and an open repository tab. Workspaces do not require an account or hosting-provider integration.

## Start without setup

Startup without a repository shows an empty canvas, never the repository chooser. If no workspace exists, an inline invitation offers **Create workspace** and **Not now**. Creation remains optional; skipping suppresses the invitation for this session. Closing the last tab returns to this canvas. Use **+** or Ctrl/Cmd+T to open the repository chooser explicitly.

The **+** is a split control: its main button keeps the repository chooser, while its independently clickable arrow opens **Open temporary repository…**. That action goes directly to a folder picker and never opens the repository chooser. Cancelling it changes nothing. The chooser contains no temporary-mode toggle: with an active workspace it adds the validated repository there; without one it opens a temporary tab. Temporary tabs show only a ghost icon, with round eyes, beside the repository name, with an accessible label and tooltip. A temporary tab and an associated tab for the same root can coexist, preserving independent views. Refreshing a temporary tab preserves its mode. **Add current** explicitly associates it with a workspace. Temporary tabs never create or update recent entries, including refresh, tab switching and window close. Associating a temporary tab with a workspace explicitly makes it eligible for recents. A pre-existing recent entry from a repository that still belongs to a workspace or has a normal tab is preserved; the temporary tab does not update it. Opening an unassociated temporary removes any legacy recent entry for that root. Tabs themselves are not restored on restart.

Newly opened repositories start in **Graph** at the current checkout, with its current local branch selected when available. Opening a specific file, through **Open file**, a dropped file or a launch path, starts in **Changes** with that file's comparison loaded instead. Detached checkouts use HEAD, and a repository without commits shows an empty graph. Working-tree diffs are loaded only when **Changes** is selected. Switching existing tabs restores their retained view; refreshing Changes keeps that view.

## Use the selector

Click the top-left selector to open the anchored **Workspaces** modal. **New workspace** inserts an editable row and focuses its name. Enter saves; Escape cancels without creating a group. Double-click an existing name to rename it inline with the same keys. Clicking outside dismisses the modal and discards any unfinished name draft. There is no separate name input or save-name button. Names are trimmed, contain 1–64 UTF-16 characters without control characters, and are unique ignoring case. The built-in **Recent repositories** entry is not an editable group. Each row shows its name, a circular repository count, and a vertical ellipsis on hover, selection or keyboard focus. The ellipsis opens actions for that exact item; it does not act on a different selected row.

For a selected workspace:

- **Add current** adds the already-validated active repository root without another Git request.
- **Add folder…** lets you choose a folder, validates it through the read-only inspection port, and stores the discovered working-tree root. It does not open a tab.
- **Replace location…** validates a replacement for the selected shortcut. This repairs a moved/unavailable location; it does not move or rename files.
- **Remove repository**, in the repository row's ellipsis menu, removes the location from this workspace only. Use it when a project no longer belongs to a group; its folder, Git history and open tabs remain intact. In Recent repositories it removes the recent entry.
- **Open selected** explicitly opens that repository, or restores its existing tab without reading Git again. Existing tabs keep their state.
- **Delete workspace**, in the workspace row's ellipsis menu, deletes that group and its membership list; repository files and tabs remain intact. Tabs with no remaining membership become temporary and lose their recent entry. Shared repositories still associated elsewhere keep their normal recent entries.

Browsing groups changes only the picker list. The top bar continues to name the applied workspace; it changes only after **Open selected** successfully opens or resumes the chosen repository. Creating and renaming a group do not apply it. All open tabs remain available across groups. A repository may belong to several groups. No bulk opening, checkout, fetch or background polling occurs. [Related worktrees](RELATED_WORKTREES.md) opens the Worktrees panel, which lists other working folders registered with `git worktree` for the active repository. Use it to review another branch in parallel without switching the current checkout. Listing does not create folders, change branches or edit workspace membership; the panel adds or removes a worktree only when you ask it to.

The **Recents** action and + / Ctrl/Cmd+T open an anchored repository chooser over the current code or graph. The + sits directly after the last tab; tabs show an avatar, repository name and close action. The chooser has no marketing section or Back to comparison action; dismiss it outside or with Escape to return. **Remove from recents** removes only that entry. Clearing recents does not clear workspace membership.

Repository rows show a local avatar beside three lines: name, location and up to three technology chips. An optional application port reads bounded local manifests on a background worker when a chooser lists repositories. It does not run Git, package managers, scripts or build evaluation. Unknown projects retain the avatar and location. Technology colors and symbols belong to the desktop presentation; they are not application-port data. This metadata is not persisted with workspace membership.

## Persistence and limits

`LocalWorkspace` is a domain value. `WorkspaceCatalog` manages metadata through the `IWorkspaceCatalogStore` application port, independently of Git and Avalonia. The desktop JSON adapter stores a version-1 catalog in `Treesi/workspace-groups.json` under the platform's local application-data directory. It is separate from the existing `workspaces.json` recent-history file.

Only group IDs, names, normalized absolute roots and the selected group ID are stored. Patches, editor selections, open-tab sets, credentials and agent instructions are excluded. Startup reads the bounded settings file once and restores the selected group caption; it neither opens tabs nor checks the listed repositories. Missing roots remain visible as uninspected shortcuts until explicitly opened/validated. An opening error preserves the active comparison and offers existing recovery actions; the group shortcut can then be replaced.

Limits are 16 groups, 32 roots per group, 4,096 characters per root and a 256 KiB serialized file. Names, identities, selection and roots are validated as a whole. Roots are normalized with full-path/trailing-separator rules and platform-appropriate case comparison; the catalog does not claim to deduplicate every filesystem alias. A limit refusal never truncates a group or silently evicts a shortcut.

Writes replace the settings file atomically and clean up owned temporary files. A save failure leaves the edited catalog available in memory and displays **Session only**. Those changes will not survive a restart. A malformed, oversized or unknown-version file is preserved: the running catalog starts empty, reports the issue, and never saves over that file for the rest of the process. Correcting/recovering that settings file requires a restart before normal saving resumes. Persistence is a single-process preferences adapter; it does not merge concurrent edits from separate Treesi processes.

## Cancellation and accessibility

Opening the picker cancels unfinished inspection work and dismisses other drafts; a completed comparison remains available. New folder validation has its own cancellation source. Closing the picker, cancelling validation, changing groups, switching tabs or closing the window invalidates that request. Late results cannot update a different group. The existing Git timeout/output and executable-filter restrictions apply to explicit folder validation.

Tab/Shift+Tab stay inside the picker; Escape closes it and returns focus to its selector. Repository-list Enter opens the selected shortcut. Background review/session shortcuts are contained while the picker is open. Status text identifies successful metadata edits, uninspected roots, failed validation and persistence failures. Names and roots are displayed as text, never interpreted as commands or instructions. Manual assistive-technology/scaling acceptance remains separate from headless/native automation coverage.

The application port is available to future tool adapters. This change does not add workspace CLI commands, MCP transport, synchronization or analyzer execution.

## Graph and Compare workspace

The workspace header emphasizes the repository name and selected graph branch. Its two icon actions are Graph and Compare; opening folders, files and recent locations stays in the repository + menu. The selected branch is hidden while comparing.

Compare opens an anchored, outside-dismissible dialog. All comparison selectors accept search. Types include branches, commits, tags, commits across two branches, any local revision, and working changes. Cross-branch selection offers up to 50 commits from each selected branch; search matches message, author and ID. Paste a full commit ID or local reference when a bounded choice is omitted. Direct differences compare two trees; merge-base differences compare the common ancestor with target. These operations never fetch or check out a branch.

Selectors keep the committed value separate from the query. Open one to search inside its floating panel; the search field stays fixed while only the compact choice list scrolls. The panel measures all supplied choices before opening, including offscreen entries, and keeps that width through filtering and scrolling. Width is bounded by the window and 720 units; exceptionally long names are ellipsized with their full text in tooltips. A click or Enter commits and closes; Escape or an outside click discards the query. Reopening shows all choices. Base/Target also offer **Use entered revision** for a pasted full ID or revision expression that is not in the bounded list. Other selectors require a listed choice.

| Action | Purpose | Typical use |
| --- | --- | --- |
| Direct difference | Compare the exact Base and Target snapshots, equivalent to `git diff Base Target`. | Inspect what changed between two releases, tags or commits. Both endpoints may contain changes absent from the other. |
| Merge base difference | Compare the common ancestor of Base and Target with Target, equivalent to `git diff Base...Target`. | Review what a feature branch introduces since it diverged from the base branch, as in a pull request. This computes a diff; it does not perform a merge or predict conflict resolution. |
| Browse refs | List local branches, tags and HEAD, then assign one to Base or Target. | Inspect reference metadata or choose an endpoint from a dedicated list. The endpoint selectors additionally include remote-tracking refs already available in the loaded graph. |
| Working changes | Leave the historical comparison and inspect uncommitted changes. | Review unstaged changes (Working tree vs index), staged changes (Index vs HEAD), or the combined tracked changes (Working tree vs HEAD). |

The comparison mode and reference/working-change actions include contextual tooltips. See the [Git diff manual](https://git-scm.com/docs/git-diff) for endpoint and merge-base semantics.

The left sidebar stacks Base, a swap action and Target. Committed endpoints display pinned short IDs with full identities in tooltips. Swap reuses those pinned identities, including the captured merge base. An initial commit uses the empty tree and cannot be swapped. Working changes use the local index/HEAD/working-tree modes instead.

Below the separator, Commits lists commits reachable from target but not from the effective base, in pages of 50; this is a directed range, not a union of both histories. Inspect opens commit details without replacing the comparison. Files shows an expandable path tree; selecting a folder preserves the current file diff. Filtering matches full paths. Each repository tab retains its selected comparison navigation tab, loaded range and expanded folders. General history remains available through Browse history in commit details.

## Live inspection

[Recent changes](RECENT_CHANGES.md) follows saved changes across local branches and registered worktrees, with a header location picker, Tree/A–Z file navigation and an incremental read-only diff. It does not change workspace membership or record temporary repositories in recent locations.
