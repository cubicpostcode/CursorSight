# Handover

Enough to resume without earlier conversations. Results and gaps are in [PROJECT_STATUS.md](PROJECT_STATUS.md).

## Resume here

1. The owner tries 2.0 on Windows with a screen reader. So far only `tests/windows/shell-check.ps1` has used the window.
2. Ask the owner how resting on photos in a real browser works now. With their OK, describe a real screen with their Ollama. `CURSORSIGHT_REAL_OLLAMA=<installed model>` and the test
   `Real_Ollama_describes_a_drawn_picture` try a real model without a window, a screen picture or a download.
3. A trial on GNU/Linux by someone who uses Orca, with [TRIAL.md](TRIAL.md). Its download links end on 2027-01-10: after a newer `[package]` run, change them.
4. Compare 2.0 with 1.0 feature by feature, and add tests for the Windows layer.
5. Packages, then the rest of [ROADMAP.md](ROADMAP.md).

## Build and test

Needs the .NET 11 SDK pinned in `global.json`. Warnings are errors, and package versions are locked.

```powershell
dotnet build CursorSight.slnx -c Release
```

Unit tests: build `tests/CursorSight.Tests`, then run the `CursorSight.Tests` program it makes. The Linux tests skip themselves elsewhere.

Linux integration tests, from Windows through WSL (Ubuntu 26.04 with xvfb, openbox, picom, at-spi2-core,
speech-dispatcher, espeak-ng, pulseaudio, xdotool, x11-utils and python3-gi with GTK 3):

1. `dotnet publish tests/CursorSight.Tests -f net11.0 -c Release -r linux-x64 --self-contained -o <folder>`
2. Copy that folder and `tests/linux` into the WSL home folder. Run as an ordinary user, not root.
3. `./run-integration.sh <folder>/CursorSight.Tests`
4. The same for the app: `./run-integration.sh <path>/shell-check.sh <folder with the CursorSight program>`

Wayland: `run-wayland.sh <folder>/CursorSight.Tests -class CursorSight.Tests.Linux.WaylandIntegrationTests` and `run-wayland.sh wayland-shell-check.sh <folder>`,
in a hidden GNOME session (packages: see `package-check.sh`). `approve.py` answers GNOME's questions there. In WSL, `/tmp/.X11-unix` is read-only and
needs a private mount: `unshare -m`, then `mount -t tmpfs -o mode=1777 none /tmp/.X11-unix`. `CURSORSIGHT_PICTURES=<folder>` keeps a picture of each failure.

Repeat the two X11 checks with `CURSORSIGHT_COMPOSITOR=0`. `CURSORSIGHT_DESKTOP=gnome` uses GNOME on X11, up to GNOME 48; `package-check.sh` runs the shortcut test that way. CI does all of this on every push to `refactor/**` (`.github/workflows/ci.yml`),
on standard runners, which are free for public repositories.

`tests/windows/shell-check.ps1` opens the real window, speaks and moves the pointer. Leave the mouse alone while it runs, and ask the owner
before running it on their PC. `--settings <folder>` keeps it away from their own settings.

Traps: a dialog can look focused while the window manager keeps the keyboard elsewhere (`keyboard` in shell-check.sh tests it). `xdotool key F10` sends Alt+F10 under Xvfb, so use key code 76. The AT-SPI client library remembers old states, so look
again from a new process. After changing packages, run `dotnet restore --force-evaluate` and commit the lock files.

`CursorSight --status` prints which features work on a computer and why others do not.

Vision installation: `VisionSetup` (steps and the question), `IOllamaProgram` (one class for each system), `VerifiedDownload`. For a newer Ollama,
change `OllamaPackage.Release`, and the sizes and SHA-256 sums in `WindowsOllama` and `LinuxOllama`. Then push a commit with `[real install]` in its
message: CI installs everything for real on empty Windows and Linux machines, and once more from the installed Store package. Never set `CURSORSIGHT_REAL_INSTALL` on a computer somebody uses.
On GNU/Linux, `LinuxOllama.IsNonfree` leaves out NVIDIA's folders. The real installation fails if a newer Ollama brings such files under other known names;
look through the list of files it prints.

GNU/Linux packages: `Packaging/linux/build.sh`. With `[package]` in the commit message, or when started by hand, CI builds them for x64 and ARM64 and
installs them in empty Debian and Ubuntu containers (`tests/linux/package-check.sh`). They can be downloaded from that run for two weeks.

Store package: `Packaging/build-msix.ps1` (needs the Windows SDK). If it says that the notices do not match, run `Packaging/make_notices.py` after it.
`tests/windows/package-check.ps1` checks the installed package, on CI only.

## Rules

- No paid services or credits without the owner's approval. Never force-push, merge into `main` or publish a release without it.
- No telemetry. Password fields are never read: the role is checked before any value is requested.
- Do not test against the owner's real Ollama without asking; use a fake local server. Do not keep opening windows on their screen.
- Do not claim that a system works without evidence.

Decisions and their reasons are in [ARCHITECTURE.md](ARCHITECTURE.md).

## Waiting for the owner

- Priority set by the owner on 2026-12-26: a listing in the Free Software Directory. `Packaging/FreeSoftwareDirectory.html` has the form texts and what is missing.
- Store submission of 2.0: Partner Center identity and the two capability requests. `unvirtualizedResources` needs Microsoft's approval; texts are in
  `STORE_SUBMISSION_NOTES.md`. If refused, remove it from the manifest and CursorSight opens the download page. Publish the new privacy policy first.
  The reviewer steps and screenshots still show 1.0.
