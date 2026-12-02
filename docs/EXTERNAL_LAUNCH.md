# Open folders from the command line and the file manager

Treesi opens folders in a single window. The `treesi` command and the Explorer entry hand the folder to the running window instead of starting another one. This command belongs to the desktop app; it is not part of the read-only JSON CLI described in [tool and AI integration](INTEGRATION.md).

## Usage

- `treesi` starts Treesi, or brings the existing window forward.
- `treesi .` opens the current folder. `treesi <path>` opens that folder. Relative paths resolve against the directory the command was run from.
- On Windows, **Open with Treesi** in File Explorer opens a folder, or the folder you are viewing when you right-click its background.

The command returns to the prompt immediately, including on the first launch.

## One window

A folder that belongs to a saved workspace opens in that workspace. Any other folder opens as a temporary tab. A folder that is already open is activated without being read again. An open panel, an unsaved draft or a running write is never interrupted: requests are handled one at a time, in the order they arrive, and the window shows a notice when it cannot open a folder.

## Channel and security

The second process talks to the first through a per-user channel: a named pipe on Windows, a socket with mode 0600 on Linux and macOS. No TCP port is opened and no other account can reach it. On Windows, the channel name is derived from the user, the login session and the installation. On Linux and macOS it is derived from the user and the installation, and the socket lives in the user's private runtime directory. Either way, a portable copy and an installed copy do not share a window.

The second process sends only an absolute, normalized path. The receiving window treats it as untrusted input: it validates and bounds it, and nothing in the message is executed. If the channel does not answer within one second, for example because the running window is not responding or is closing, the second process opens its own window. When no Treesi is running, the check costs one file lock and no connection attempt.

## Windows

The installer has one component, checked by default, that adds the `bin` folder to the user `PATH` and registers the Explorer entry for folders and folder backgrounds. Setup records what it added, and uninstall removes only that. See [Windows installer](WINDOWS_INSTALLER.md) for details and the `/NOINTEGRATION` switch.

Windows 11 shows the entry under **Show more options**. UNC and device paths, such as `\\server\share` and `\\?\C:\repo`, are refused, both when Treesi starts with one and when a running window receives one. Mapped drives such as `Z:\` are allowed.

Portable Windows builds have no `treesi` command and no Explorer entry; only the installer adds them. From a portable build, run `Treesi.Desktop.exe <path>` directly. It hands the folder to a running window in the same way.

Scripts and AI tools should start `Treesi.Desktop.exe` directly, passing the folder as one element of an argument array, rather than calling `treesi.cmd`. A `.cmd` file runs through `cmd.exe`, which parses the command line again and gives characters such as `&`, `%`, `^` and quotes their own meaning.

## Linux

`Treesi.Integration register` writes a `treesi` shim to `~/.local/bin`. See [Linux desktop integration](LINUX_DESKTOP.md). When `XDG_RUNTIME_DIR` is not set, the channel lives under `~/.cache/treesi/run`, which must be on a local (non-NFS) filesystem.

## macOS

There is no installer integration yet. Create a shim by hand, in the same detached style as the Linux one. macOS has no `setsid`, so it uses `nohup`:

```sh
mkdir -p ~/.local/bin
cat > ~/.local/bin/treesi <<'EOF'
#!/bin/sh
nohup "/Applications/Treesi.app/Contents/MacOS/Treesi.Desktop" "$@" </dev/null >/dev/null 2>&1 &
EOF
chmod 755 ~/.local/bin/treesi
```

Adjust the app's location if it is installed elsewhere, then add `~/.local/bin` to `PATH`.

The shim does not use `open`. `open -a Treesi --args ...` delivers no arguments to an app that is already running, and `open -n` starts the process with `/` as its working directory, which breaks `treesi .`. Running the binary directly keeps the caller's working directory, returns immediately and reaches the single-instance channel. As on Linux, the channel needs a local home folder when `XDG_RUNTIME_DIR` is unset.

There is no Finder Quick Action yet.

## Not included

The Windows 11 first-level context menu, file entries in Explorer, and file-manager menus on Linux.
