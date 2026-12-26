# Handover

Enough to resume without earlier conversations. Results and gaps are in [PROJECT_STATUS.md](PROJECT_STATUS.md).

## Resume here

1. Finish `src/CursorSight.Desktop`, test it on both systems, commit and push.
2. GitHub Actions: Windows, Linux (with `tests/linux/run-integration.sh`) and macOS, only within the free allowance.
3. ARCHITECTURE, ROADMAP, CLAUDE, AGENTS, README, licence audit of packages, models and assets.
4. Tests for the Windows layer.
5. Later: Linux voice commands, Wayland portals, the rest of macOS, packages.

## Build and test

Needs the .NET 11 SDK pinned in `global.json`. Warnings are errors, and package versions are locked.

```powershell
dotnet build CursorSight.slnx -c Release
```

Unit tests: build `tests/CursorSight.Tests`, then run the `CursorSight.Tests` program it makes. The Linux tests skip themselves elsewhere.

Linux integration tests, from Windows through WSL (Ubuntu 26.04 with xvfb, openbox, at-spi2-core, speech-dispatcher,
espeak-ng, pulseaudio, xdotool and python3-gi with GTK 3):

1. `dotnet publish tests/CursorSight.Tests -f net11.0 -c Release -r linux-x64 --self-contained -o <folder>`
2. Copy that folder and `tests/linux` into the WSL home folder. Run as an ordinary user, not root.
3. `./run-integration.sh <folder>/CursorSight.Tests`

`CursorSight --status` prints which features work on a computer and why others do not.

## Rules

- No paid services or credits without the owner's approval. Never force-push, merge into `main` or publish a release without it.
- No telemetry. Password fields are never read: the role is checked before any value is requested.
- Do not test against the owner's real Ollama without asking; use a fake local server. Do not keep opening windows on their screen.
- Do not claim that a system works without evidence.

## Decisions

- `legacy/CursorSight.Wpf` is 1.0, frozen as the reference for behaviour until 2.0 matches it.
- Platforms are passed in as one `PlatformServices` record. No dependency-injection container.
- `Avalonia.BuildServices` is excluded in every project that uses Avalonia, because it sends build statistics to its vendor.
- A password field stops every tier, even with control naming off. 1.0 did not do this.
- X11 is not used in a Wayland session, even when Xwayland is there, because it would give wrong answers.
- X11 cannot hide the overlay from screen capture, so the area around the pointer stays clear.
- Settings keep the 1.0 JSON format.

## Waiting for the owner

- Linux voice commands: Vosk (Apache-2.0) would need a model of about 40 MB. Bundle it, or let people add it?
