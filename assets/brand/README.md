# Brand and application icons

`treesi.svg` remains the approved full-detail color master for large presentations. It preserves nine open rings, the rounded canopy, reflection arc and dash, isolated inner strokes, gaps and central crossings. `treesi-brand.png` exports that master at 512px width. Do not use the detailed color mark for small window or taskbar icons.

`treesi-symbol.svg` is the optical small-size adaptation: a filled crown and solid version branches/nodes. `treesi-app-icon.svg` places the white symbol on a near-black tile. `treesi.png` is the embedded 256px window icon and Linux menu PNG; `treesi-icon-{size}.png` provides explicit 16–64px exports. `treesi-symbol-light.png` and `treesi-symbol-dark.png` have transparent backgrounds; the workspace switches between them with its theme.

Windows requires an ICO container: `treesi.ico` stores lossless PNG entries at 16–256px for the executable, installer and uninstaller. `treesi.icns` contains the solid icon as PNG members through 1024px for macOS. Operating-system icons use the same high-contrast tile regardless of the application theme; the in-app symbol changes dynamically.

Regenerate with `python tools/generate-icons.py`. CairoSVG 2.9.0 is an authoring-only requirement, not a product runtime or build dependency. Builds consume committed assets without Python, network access, external fonts or image conversion. The source SVGs contain no scripts or external resources.

The portable workflow decodes the ICNS with Apple's native `iconutil` before accepting either macOS archive. Native lab launch tests cover window startup. These checks do not substitute for human visual acceptance of Explorer, Finder, Dock, scaling or accessibility. Linux registration references the package's `treesi-icon.png` by absolute path and verifies its inventory hash before creating the descriptor. No icon-theme files are installed. See [Linux desktop integration](../../docs/LINUX_DESKTOP.md) for descriptor compatibility and removal.
