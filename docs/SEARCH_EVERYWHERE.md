# Search everywhere

Search everywhere finds files, changed files, branches, tags, commits and text inside files in the active repository from one field, and opens a result in the view it belongs to.

## Open and close

- Press **Shift** twice, on its own, in quick succession, or choose the search button at the right of the tab bar.
  - Shift held down, Shift used to type another key, or another key pressed between the two taps does not count.
  - The second tap must come within 400 ms of the first.
- **Escape** closes the panel and returns focus to where it was.

The panel opens near the top centre of the window with the same entrance motion as other panels. **Reduce motion** removes it.

## Search

Type part of what you are looking for. Results update as you type; each keystroke cancels the previous search.

| Tab | Searches | Notes |
| --- | --- | --- |
| **All** | Everything below | Shows up to five results of each kind, grouped, with a link to see all of them. |
| **Files** | Every file of the checked-out commit | Matches file names. A `/` or a space in the query also matches folders. |
| **Commits** | Commit messages, authors and IDs in the whole history | Uses **All branches** (branches, tags and remote-tracking branches) or only the current branch. Up to 50 results, newest first; a matching ID comes first. |
| **Branches & tags** | Local branches, remote-tracking branches and tags | With nothing typed, the current branch comes first. |
| **Changes** | Files with uncommitted changes | With nothing typed, lists every changed file. |
| **Text** | Text inside files | See [Text](#text). Not part of All, because reading file contents costs more than the other searches. |

**Matching**
- Names match when their letters appear in order, ignoring case: `mwg` finds `MainWindow.Graph.cs`.
- The start of a name, the start of each word and consecutive letters rank higher, and an exact name comes first.
- Matched letters are highlighted.
- Commit text is matched as literal text, never as a pattern.

**Shortcuts:** type `/` to see them, then a space to continue.

| Shortcut | Tab |
| --- | --- |
| `/f` | Files |
| `/c` | Commits |
| `/b` | Branches & tags |
| `/x` | Changes |
| `/t` | Text |

## Text

**Text** finds lines that contain what you type, from two characters on.

**Options**
- **Cc** matches case.
- **W** matches whole words only.
- **.*** treats the text as a regular expression (extended syntax). An invalid expression shows a message instead of results.
- **File mask** limits the search to file names such as `*.cs`, or paths such as `src/**/*.md`. Separate patterns with
  commas. Patterns without `/` match file names.
- **Working copy** searches the files on disk now, including uncommitted and untracked files, but not ignored ones.
- **Committed** searches the checked-out commit.

Binary files are skipped. Git's output is read as it arrives and only about 1,600 bytes around each match are kept, so very long lines, such as minified or generated files, and large repositories never exceed the output limit; Git stops as soon as enough matches are found. A line kept only in part shows ellipses, and its preview shows that part instead of the whole file. Results show each matching line with the match highlighted, cut around the match when the line is long, followed by the file name and line number. A search shows at most 200 matches and 20 per file; when there are more, a note suggests narrowing it. The search waits briefly while you type, and each keystroke stops the previous search.

The preview shows the whole file with the match selected near the middle, read from disk or from the commit, depending on the source.

## Preview

The selected result is previewed below the list:
- **Files:** the first lines of the file, with code colours.
- **Changed files:** their diff.
- **Commits:** the full message, author and changed files with added and removed line counts.
- **Branches and tags:** their latest commit.

The preview waits briefly while you move through results, so browsing does not start a read for every row. While a new preview loads, the previous one stays dimmed.

The button beside **All branches** hides or shows the preview, and Treesi remembers the choice.

## Open a result

| Result | Enter | Alt+Enter |
| --- | --- | --- |
| File | Files, showing the file's content | The file's history in Files |
| Changed file | Recent changes, with the file's diff | The file's content in Files |
| Branch, tag or remote | Graph, starting at that reference | Compare it with the current commit |
| Commit | Graph, with the commit selected and its details open; when it is outside the loaded window, the graph starts at it | Review all of the commit's changes |
| Text match | Files at that line, with the match selected. A working-copy match in a file with uncommitted changes opens that file's diff in Changes at the line instead, because Files shows committed content only. | The file's history in Files |

The footer shows the selected result's full path, reference or commit ID, and a button for the Alt+Enter action.

## Keyboard

| Key | Action |
| --- | --- |
| Up / Down, Page Up / Page Down | Move through results; headings are skipped |
| Tab / Shift+Tab | Next / previous tab |
| Enter | Open the selected result, or show all results of a group |
| Alt+Enter | Run the selected result's secondary action |
| Escape | Close |

## Limits and safety

- Search is read-only. It never fetches, checks out, or changes the index or the working tree.
- The file list is read once per repository with a single Git call and kept in memory. Long lists are ranked away from the interface thread.
- Commit search is limited to 200 characters without control characters and returns at most 50 commits. It is also available from the command line as `search-commits`; see [integration](INTEGRATION.md).
- Text search reads with `git grep`, which treats paths literally; file masks are matched by Treesi and passed as literal paths. Working-copy previews read only files inside the repository and never follow a link. Text search is available from the command line as `search-text`.
- Results come from repository content and are treated as untrusted text.
