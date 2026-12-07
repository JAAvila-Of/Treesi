# Merge editor

When a merge, rebase, cherry-pick or revert leaves a regular text file in conflict, selecting it in Recent changes opens a three-pane merge editor: **Current | Result | Incoming**. Treesi starts from the file Git left, shows what still needs a decision, and writes the result only when you apply it. See [Review conflicts](RECENT_CHANGES.md#review-conflicts) for the banner, the **Conflicts (n)** filter and file navigation.

## Layout

- **Result** takes half the width and is the text that will be saved. You can edit it by hand. **Current** and **Incoming** are read-only.
- Each side header shows the reference and short commit, such as `main · 4f2a1c9`. The **(i)** button opens a flyout with the subject, author, date and full commit ID, with a copy action.
- Click a side header to fold that side into a 22 px strip. The strip still marks where conflicts are, and another click unfolds it. Drag a separator to resize; the sides are capped at one third of the width each and the two separators behave symmetrically. Arrow keys adjust a focused separator and a double-click resets it. Side widths and folding are saved as a reading preference.
- The three panes scroll together. Vertically each side follows the result by region, so matching lines meet at the reading line even where a side has more lines. Horizontally all three share one offset, so a long line stays at the same column; a side whose lines are shorter stops at its own end. A folded side catches up when unfolded.
- The toolbar shares the comparison header row, so code keeps the screen. A ruler beside the result marks conflicts and changes; a click jumps to them.

## Colours

| Colour | Meaning |
|---|---|
| Red | Unresolved conflict. The result shows the base text until you choose. |
| Purple | A change made on one side only, with no conflict. |
| Green | Added lines. |
| Grey rule | A place where one side removed lines present in the base. |
| Faint purple with a check mark | A change already applied to the result. |
| Sparkle mark | A conflict resolved automatically by the wand. |
| Grey background | A conflict side you discarded. |
| Amber bar or mark | A possible problem the checks found in the result. |

Blue is reserved for interaction. Both light and dark themes are supported.

## Starting point and actions

The result starts as Git's own merge: changes without a conflict are already applied and marked with a check mark. Only conflicts remain to decide.

Each region has actions in the channel between panes:

- `»` takes the current side and `«` takes the incoming side. Taking both sides of a conflict, one after the other, keeps both in the order taken.
- `×` discards a side, which turns grey. Discarding both sides keeps the base text.
- A conflict counts as resolved only when each side is taken or discarded. Taking one side shows its text in the result right away, but the conflict stays red and in the counter until you decide the other side as well. The wand and editing the region by hand resolve it in one step.
- The check mark marks an applied change. Click it to revert the change.

The toolbar, in order:

- Up and down arrows move to the previous or next change or conflict, wrapping at either end. The block you land on is framed in blue in all three panes and in both channels, and its position, such as `3 of 8`, appears beside the arrows. Alt+Left and Alt+Right act on that block.
- **Current**, **Both** and **Incoming** re-apply the non-conflicting changes from that side that you reverted. They appear only once you have reverted something, since the result starts with all of those changes applied, and each acts as one undo step.
- The wand (**Resolve simple conflicts**) is described below.
- **Accept current** and **Accept incoming** take a whole file, after an inline confirmation. In a narrow window they move into the options menu, and the re-apply buttons keep only their arrows, so the counter is never cut.
- The counter shows changes and unresolved conflicts, such as `4 changes · 1 conflict`.
- **Apply** writes the result. It is enabled only when no conflicts remain; a region you edited by hand counts as resolved.
- The options menu has **Restore Git's result**, which returns the result to its starting state and can be undone.

## Shortcuts

| Keys | Action |
|---|---|
| Alt+Up / Alt+Down | Previous or next change or conflict |
| Alt+Left / Alt+Right | Take Current or Incoming for the block at the caret |
| Ctrl+Z / Ctrl+Y (Ctrl+Shift+Z also redoes) | Undo and redo, including channel actions and the wand, as one history |
| Ctrl+F | Find in the merge editor |
| F3 / Shift+F3 | Next or previous match |
| F7 / Shift+F7 | Next or previous conflicted file |

On macOS, Cmd replaces Ctrl for undo, redo and find.

## Find

While the merge editor is open, Ctrl+F focuses the search field, and F3 and Shift+F3 work from any pane, including the Result and the read-only sides. The field's placeholder reads `Find in merge…`; F3 and Shift+F3 go to the next and previous match. The search covers **Current**, **Result** and **Incoming**, and wraps around at either end. It starts in the pane you used last, the Result by default, and moves on to the other panes after the last match in that one. A match inside a folded side unfolds it. The status line reads `Match selected in merge` or `Text not found in the merge`. A match that Find selects in the Result does not hold back live refresh. A selection you make with the mouse or keyboard still does.

## The wand

A conflict is simple when a word-level three-way merge of the region has no overlapping or touching edits. For example, one side changed `0.19m` and the other changed text elsewhere on the same line. The wand applies that merge to every simple conflict and marks each as resolved automatically; a click on the mark reverts it. It never decides a conflict where both sides edit the same words, and it skips regions larger than 4,000 tokens. In markers-only mode, a block written without a base section, as Git's default style writes it, has no known base, so the wand leaves it alone. With no simple conflicts left, the button is disabled and its tooltip says so. The check and the resolution run in the background, so the window stays responsive on large files; the button keeps its previous state and tooltip while a check runs, and shows `Checking for simple conflicts…` only when a check takes longer than 300 ms.

## Empty conflicts and line joins

An empty pending conflict stays pending until you take or discard its sides, or type into it. Joining the lines around it, with Backspace or Delete or any edit that spans several regions, does not resolve it.

Pressing Enter just before a decided conflict behaves as in any editor: a new line appears, the conflict stays pending, and the result is always what the editor shows. Delete or Backspace on that line break joins the lines like a normal edit.

Typing into an empty conflict puts the text on its own line. If the next conflict is still pending, Treesi adds a line break so that conflict stays on a line of its own and stays pending. The wand, and toggling a conflict back to pending, start that conflict on its own line in the same way when the line before it has no line break at the end.

A known limit: when a pending conflict is the last thing in the file and its text ends with a line break, typing on the empty line after it resolves that conflict. Undo restores it.

## Editing in the Result

- Tab, Shift+Tab and any other edit that touches several lines at once, such as pasting or replacing a selection, are one undo step.
- Auto-indent never removes text. Pressing Enter inside an indented line indents the new line like the one above, and pressing Enter at the start of an indented line keeps that line's indent.

## Checks on the result

While you decide, Treesi checks the result for problems your choices may have caused. The checks read only the three versions and the result. They do not compile anything, run the project's tools or read other files, so they finish at once and can be wrong. A warning never blocks Apply.

- **Names left out:** a name one side introduced in several of its blocks, such as a field declared in one block and used in another, that the result keeps in some of those blocks and drops from another you already decided. Undecided conflicts are not counted yet. A name mentioned only in a comment counts as neither, so a comment in the base that already names it does not hide the warning. Code files only.
- **Brackets:** the result opens more `(`, `[` or `{` than it closes, or the other way round, while all three versions balance them. Strings and comments are skipped.
- **JSON and XML:** the result does not parse while all three versions do. XML is read without document types or external entities.
- **Repeated lines:** taking both sides of a conflict that bring the same line.
- **Leftover markers:** a conflict marker line in the result that none of the versions has.

A region with a warning gets an amber bar at the result's right edge and an amber mark on the overview. The amber button in the toolbar shows how many there are and moves to the next one. On a block with a warning, a one-line notice above the panes says what was found and, for a name left out, offers **Go to block N**. The block whose decision left the name out shows the notice too, as soon as you decide it, and leads to where the name is still used. Results over 2 MB are not checked.

## Apply safety

- **Apply** first asks for an inline confirmation that states what will be written and lists changes made outside Treesi in the last few minutes, as for other [actions that change the folder](RECENT_CHANGES.md#actions-that-change-the-folder).
- Before writing, Treesi verifies the conflict fingerprint and the working file's bytes. If the file or the conflict changed since you opened it, nothing is written and the editor shows that the file changed outside Treesi.
- Conflict markers are written only when a version of the file already contained them. The result never shows markers for pending conflicts.
- A byte order mark, CRLF line endings and the executable mode are kept. The file is then marked resolved in the index, and the selection moves to the next conflicted file.

## Drafts

Decisions are kept per file while you move between files, refresh, or press F7. If the file changes outside Treesi, your draft is kept, Apply is disabled, and a notice offers **Reload**, which drops the draft and reads the file again. Closing a tab or the window with unapplied decisions asks for confirmation before discarding them. Aborting a merge through Treesi clears its drafts.

## Markers-only mode

Treesi normally models the three versions exactly. It falls back to **markers-only** when it cannot: the working file was edited after Git wrote it, the installed Git is older than 2.44, or Git's file merge fails for that file. The editor then opens the working file as it is, recognises only conflict blocks still marked in it in any Git conflict style, treats other text as edited by hand, and says so in the toolbar. Reverting individual changes and **Both** are unavailable because the origin of each change is unknown. Resolving the remaining blocks and applying works as usual.

## Other operations

The editor works for merge, rebase, cherry-pick and revert, and labels the sides to match. In a rebase, Current is the commit being rebased onto, together with the commits already replayed on it, and Incoming is the commit being replayed from your branch. For a revert, Incoming reads as the revert of the commit.

Only a merge is completed in Treesi, through **Review merge**. For the others, resolving every file shows `All conflicts resolved` with the provider's continue command, such as `git rebase --continue`, and a button to copy it. A stop that had no conflicts in Treesi's view, such as a rebase paused at an `edit` or `break`, reads `No conflicts left` with the same command. Treesi never runs it; continue, skip and abort stay in your terminal. Cherry-pick, revert and rebase are also detected in reftable repositories, where their state is not kept in files; this needs Git 2.45 or later, which reftable itself requires. Treesi refuses its own writes while any such operation is in progress. A current branch whose name is not valid UTF-8 never blocks opening a conflict, counting conflicts or applying: merge labels show the short commit ID, and branch and worktree lists show the name with its unusual bytes escaped. Labels taken from the operation's state are shown only when they are plain, safe text; otherwise the short commit ID is shown.

## File list

During an operation the list groups files as **Conflicts (n)** and **Resolved or merged (n)**. Each conflicted file shows a badge with the number of conflicts the merge editor shows for it, so the two agree:

- `!` until the count is known. A file Git cannot read during one count keeps the count it had until the next one.
- `n` for the pending conflicts. It follows your draft while you edit, and without a draft it is the count of the file's model.
- `0` when no conflicts are left, with or without a draft. The tooltip reads `No conflicts left · apply it to mark the file resolved`.

Counting runs in the background and only while an operation is in progress. The banner still counts conflicted files, not conflicts. Whether an operation stopped on conflicts is read from the provider's own state when it can, so `No conflicts left` also appears after reopening Treesi; the session's memory is only the fallback.

The change-block counter in diffs counts runs of changed lines rather than hunks, so a file shown with full context no longer counts as one block. When a hunk holds several runs, the stage action reads **Stage N blocks**.

Treesi reads a file's three versions with one Git process. If the working file is locked or cannot be read, the editor falls back to the previous comparison instead of reporting an error. During live refresh, a locked conflicted file that is shown keeps the editor and your draft, the status reads `Live · the file is in use by another program`, and the editor refreshes on the next change.

While a conflict is open, Treesi reads the next conflicted file in the list in the background, so stepping to it with F7 or after Apply opens it without waiting for Git. Right after it opens, Treesi checks that the file has not changed since then; if it has, the editor reloads it the way any outside change does, and Apply always checks again before writing.

## Command line

`treesi conflict <repository> <path>` returns the same three-way model as JSON, and `inspect` reports `operation.continueCommand`. See [Integration](INTEGRATION.md).

Files with a deleted side, renames, binary data, submodules and special modes are not modelled, and a file the editor cannot read in full, such as one too large to open, falls back the same way. During a merge, such a file keeps the two-pane comparison with **Resolve…**, whose panel offers **Keep current** and **Take incoming** for the whole file; a file with a deleted side has no such action. Resolve those, and any unmodelled file during a rebase, cherry-pick or revert, in your configured Git client.
