# Loading presentation

Treesi uses one native vector jellyfish for startup and repository loading. Its bell, highlight strokes, interwoven tentacles, forks and nine commit nodes are derived from the full-detail brand mark. Turquoise, blue and violet gradients retain the original palette. The master brand assets are unchanged.

## Startup

The desktop composition root enables the splash inside the main window. It displays on the first available window frame while the optional startup repository is inspected and its initial graph, or the comparison of a startup file, is read. It remains fully visible for at least 1.5 seconds. Preparation runs during that interval; if it takes longer, the splash waits for readiness without adding another minimum hold afterward. The jellyfish then swims upward and the background fades to reveal the application over 560 ms. Without a startup repository, it reveals the optional workspace invitation. Failed inspection reveals the existing recovery panel instead of leaving the splash open. Window close cancels both the minimum hold and departure and releases animation resources. Repository loaders have no minimum duration.

## Repository loader

A smaller jellyfish occupies the work region during repository inspection and the first graph read. The header and cancellation action remain available. Refreshing a graph that already has a snapshot keeps that snapshot visible. Loader ownership follows the actual operation: an obsolete completion cannot dismiss the loader for a newer request. Success, failure, cancellation, tab switching and window close stop the animation. A repository that loads quickly is never held open to complete an animation cycle.

## Motion and rendering

The bell pulses and the tentacles sway with independent phases while their Git nodes stay attached. A dispatcher timer runs at at most 30 frames per second only while the mark is active and visible. It pauses when its window is hidden or minimized, resumes when visible, and stops when detached. Geometry is rendered locally without external media, network requests or a web runtime. The loader underneath the startup splash does not animate a second hidden mark.

General > Reduce motion applies to other interface transitions. The jellyfish splash, upward departure and repository loader remain animated independently of that preference. Loading status remains readable as text, with no fabricated percentage. Headless tests cover both themes, operation lifetimes, reduced motion, cancellation, stale completions and startup close.
