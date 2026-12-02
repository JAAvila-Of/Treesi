# Source presentation

Treesi colors source already loaded by the desktop adapter for Files, Blame and diffs. Domain records, patches, JSON CLI results and Git comparison options remain unchanged. Coloring does not read additional repository files or load repository-provided grammars, editor configurations, plug-ins or language servers.

## TextMate in Files, Blame, and diffs

Files and Blame show the source immediately with local colors where available. For the extensions below, TextMateSharp applies [bundled grammars](../src/Treesi.Desktop/Assets/Syntax/README.md) on a worker. A grammar carries its state across source lines. The desktop maps scopes to its own theme brushes and updates colors without replacing the document or its selection. Only the most recently used compiled grammar is cached globally. Superseded work is discarded, and unavailable or time-limited tokenization leaves the initial presentation in place.

Markdown source coloring distinguishes headings, emphasis, links, quotations and code spans or blocks. Fenced blocks receive a code color without loading an additional language grammar. Files and Blame display the original Markdown source.

Diffs display local colors first, then apply TextMate on a worker when an embedded grammar is available. The update preserves the document, selection, inline changes and row backgrounds. Each side has its own grammar state and a new hunk starts without prior state. The unified layout uses the after-side colors for context rows; the split layout shows each side's colors. Full context exposes more surrounding source to the grammar. Treesi reads only the lines in the requested diff.

## Fragment colors

The desktop matches file extensions case-insensitively.

| Language or format | Extensions |
| --- | --- |
| C# | `.cs`, `.csx` |
| JSON and JSON with comments | `.json`, `.jsonc` |
| JavaScript | `.js`, `.jsx`, `.mjs`, `.cjs` |
| TypeScript | `.ts`, `.tsx`, `.mts`, `.cts` |
| Python | `.py`, `.pyw`, `.pyi` |
| Rust | `.rs` |
| Go | `.go` |
| Java | `.java` |
| Shell | `.sh`, `.bash` |
| YAML | `.yaml`, `.yml` |
| TOML | `.toml` |
| Markdown | `.md`, `.markdown` |

The local diff lexer recognizes common keywords, strings, numbers and comments. TextMate uses dedicated JSX and TSX grammars. Unknown extensions and Markdown awaiting grammar results use standard foreground colors. Context rows advance both grammar states. Diff metadata is excluded.

For supported programming languages, syntax cues also distinguish common types, declarations, call names, member names, variables and directives. JSON/JSONC, YAML and TOML use separate colors for keys and values. TOML section names and simple Shell variable expansions have their own colors. These colors use local lexical cues, so the same name can have different colors according to its role on a line. No project-wide symbol resolution is performed.

Each hunk starts with unknown surrounding source and resets lexical state. A fragment that begins inside a multiline construct can therefore be colored imperfectly. Interpolations and newer language constructs are not semantically interpreted. Turn Code colors off when lexical hints are distracting. Colors never establish that a program or JSON document is valid.

Analysis retains styles for at most 4,000,000 source characters per diff or file preview; TextMate grammars additionally stop after their time budget and the built-in lexer colors the rest. A line longer than 4,096 UTF-16 code units disables lexical coloring for the remainder of that side's hunk or file preview, avoiding a false continuation state after an unscanned line. Resource bounds fall back to ordinary rendering and keep all loaded text selectable.

## Inline changes

Within each contiguous change run, removed and added source lines are paired by position. Metadata such as the missing-final-newline marker is excluded. Unpaired lines keep only their existing row background. This is a positional review aid, not moved-line detection, semantic matching or a new Git diff algorithm.

Comparison uses Unicode text elements, preserving surrogate pairs, combining sequences and joined emoji at range boundaries. A bounded longest-common-subsequence calculation allows several distinct changed ranges per pair. It accepts up to 256 text elements per line and spends at most 500,000 matrix cells across the diff. On budget exhaustion or larger element counts it falls back to common prefix/suffix emphasis. Lines longer than 4,096 UTF-16 code units and entirely unrelated pairs keep only their full-row background. Repeated text can have several equally valid alignments; emphasis does not establish edit intent.

## Rendering and controls

One cached model supplies unified and side-by-side editors. Semantic Code resources supply token colors in both themes. Diff.AddInline and Diff.RemoveInline supply the stronger edit background inside added and removed lines; under conflict review, Diff.ModifiedInline does so inside modified blocks. Signs, original/new line numbers and full-row backgrounds carry change direction: red and green for comparisons, modified/added/deleted block colours for conflicts. Code token colours keep 4.5:1 contrast on every diff background in both themes. Selection and search retain their existing behavior. Theme switching resolves fresh brushes without reading Git or rebuilding source text.

Syntax highlighting and Emphasize changed text are session-only display preferences in the diff Options draft. Apply redraws the editors without reloading the diff when context/whitespace options are unchanged. Defaults resets display toggles as well as Git diff defaults; Cancel/Escape discard the draft. Turning both off restores ordinary diff coloring. Files and Blame use syntax colors automatically for supported types.

Tests cover lexical separation and resets, JSON literals, escapes, Unicode boundaries, multiple edits, budget fallbacks, metadata/unpaired rows, both themes/layouts, rendered background pixels and token colors, contrast of source colors against each diff background, unchanged search/selection and repository-call counts. This is correctness coverage, not proof of application startup, memory or large-repository performance budgets.
