# Worktrees

A worktree is another folder of the same repository with its own branch checked out, so you can review or work on that branch without switching the folder you are in.

Open **Worktrees** from the header, the first button before Recent changes, in any view. The workspace chooser in the upper left offers the same panel as **Related worktrees**. Treesi reads the locations registered with the active repository. This is a metadata query: it reads Git's worktree registrations and never opens or inspects the other folders. Besides this panel, the graph reads the same list after it loads, to mark branches checked out in another worktree, and Recent changes lists worktrees in its location picker.

The transient selector shows location, branch or detached state, current/open-tab status and lock/prune annotations. Select a location and choose Open selected or press Enter. An existing tab resumes its saved view without another inspection; a new location goes through normal repository opening and receives independent review state. No checkout, branch switch or repository modification occurs. Close or Escape returns focus to the workspace chooser; Tab stays within the selector.

Locked worktrees remain readable: the lock protects Git's administrative lifetime and does not make the folder read-only. Bare repositories and records whose folder is missing are listed with opening disabled. Other registered paths are not assumed to be available; explicit opening can fail if a location was moved, is offline or has unsafe configuration. Use normal opening recovery.

## Add, lock, remove and clean up

These actions change only the worktree they name. The folder of the active tab, its checkout and its index stay as they are.

- **New worktree** checks a branch out into a new folder. Choose **New branch** to start one at the commit this tab has checked out, or **Existing branch** to pick a local branch that no worktree has checked out; Git checks a branch out in one place at a time. The folder is suggested beside the main worktree, named after the repository and the branch, until you type your own. It must be new or empty and outside every worktree of the repository. The folder itself must not be a link; links higher up its path, such as `/var` on macOS, are followed, and the folder they lead to must meet the same rules. **Open it in a new tab**, on by default, opens the worktree when it is ready.
- **Lock** keeps Git from removing or cleaning up a linked worktree, for example while its folder is on a removable drive; **Unlock** releases it. The main worktree cannot be locked.
- **Remove…** asks first, then deletes a linked worktree's folder and its record. The branch and its commits stay. Git keeps a folder that has changes or untracked files, and Treesi never forces it. The main worktree, the worktree of the active tab, a worktree open in another tab and a locked worktree cannot be removed; the button's tooltip says why.
- **Clean up** appears when a registered folder no longer exists, and drops those records. Their branches stay.

Like other writes, adding refuses repositories with `post-checkout` or `reference-transaction` hooks, so a hook you rely on is never skipped silently. Writes use the restricted Git configuration described in [Recent changes](RECENT_CHANGES.md#local-git-actions).

To keep a discovered location in a named workspace, open it first, select the workspace and use Add current. Discovery never changes saved groups or opens several repositories at once. The selector is dismissed when changing repository or opening another navigation panel; superseded results are discarded.

## Port and CLI

`IWorktreeWriter` is the write port for adding, removing, locking and cleaning up, implemented by the Git adapter and validated by `WorktreeWriteService`. The CLI stays read-only and does not expose it.

`IWorktreeService.ListAsync` is a shared application port with a Git adapter and an optional instrumentation decorator (`worktrees` operation). The command is:

```sh
dotnet src/Treesi.Cli/bin/Release/net11.0/Treesi.Cli.dll worktrees /path/to/repository
```

The JSON envelope's data contains `root`, `items` and `contentTrust`. Each item includes its root, commit ID (null for bare/unborn states), branch, bare/detached/locked/prunable flags and optional lock/prune reasons. `capabilities.worktrees` reports availability and the 128-entry limit. Metadata is untrusted evidence, including paths and annotation text. A host must authorize the query and any subsequent access to another root separately; discovery does not authorize an AI to open every returned location.

The adapter uses Git's [NUL-delimited porcelain worktree list](https://git-scm.com/docs/git-worktree#_porcelain_format), including when called from a linked working tree. It does not run status or inspect files in the returned locations. Paths are limited to 4,096 characters, annotations to 4,096 characters and lists to 128 entries; oversized results fail explicitly. Existing Git process bounds remain 16 MiB stdout, 64 KiB stderr and 15 seconds per command. Discovery may use several commands. Unknown, duplicate or incomplete porcelain attributes are rejected. Desktop labels replace control characters with spaces; CLI paths retain their original JSON-escaped text. No filesystem-alias deduplication beyond existing tab-root normalization is promised.

## Verification

Synthetic repositories cover SHA-1/SHA-256 linked trees, detached heads, lock reasons, unusual paths, unborn heads, bare primary repositories, prunable records and index/registration nonmutation. Application tests reject inconsistent provider records and duplicate locations. Headless tests cover both themes at 900 × 560, explicit discovery, tab reuse, blocked actions, retries, focus containment and late-result rejection. The isolated Windows scenario discovers a real linked worktree, reviews its changes and resumes the original tab. Native automation remains excluded from the regular test solution.
