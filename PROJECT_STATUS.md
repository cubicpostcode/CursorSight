# Project status

Updated 2026-12-26. Branch `refactor/cross-platform-v2`, version 2.0.0-alpha.1. Not released. `main` still holds 1.0.0.
To continue the work, read [HANDOVER.md](HANDOVER.md).

## Milestones

| Milestone | State |
|---|---|
| 1.0 compiles again (source encoding repaired), kept in `legacy/` | Done, pushed |
| `CursorSight.Core`: geometry, engine, settings, voice grammar, OCR, local vision | Done, pushed |
| Platform layers: Windows, GNU/Linux on X11 | Written, pushed |
| Platform layer: macOS | First stage only: pointer position, screens, pointer moves |
| Linux integration tests | Done, pushed |
| `CursorSight.Desktop`: Avalonia window, menu, overlay, tray, settings | In progress |
| GitHub Actions CI | Not started |
| ARCHITECTURE, ROADMAP, CLAUDE, AGENTS, README, licence audit | Not started |
| Packages for each system | Not started |

## What was checked, and how

"Compiles", "automated tests" and "used by a person" are different claims. Nothing in 2.0 has been used by a person yet,
and nothing has been tried with a screen reader (Narrator, NVDA, JAWS, Orca or VoiceOver).

| System | Compiles | Automated tests | Used by a person |
|---|---|---|---|
| Windows x64 | Platform layer: yes | Core only: 50 pass. The Windows layer has no tests of its own | No |
| GNU/Linux X11 x64 | Yes | 58 pass (50 core, 8 integration) on Ubuntu 26.04 in WSL, virtual display | No |
| GNU/Linux Wayland | Same build | None | No |
| macOS | Yes, compiled on Windows | None | No |
| ARM64, any system | Not tried | None | No |

The 8 Linux integration tests use a real X server, AT-SPI, a GTK 3 app, Speech Dispatcher and PulseAudio. They cover the
pointer, screens, capture, naming controls, password protection, clicks, keys, focus, shortcuts, speech and sound being accepted.
They do not prove that sound can be heard.

## Known problems

- Linux has no voice commands yet.
- On Wayland, pointer, capture, input and overlay are reported as unavailable. "What's here" reads the focused control.
- macOS has no speech, screen capture or accessibility reading yet.
- `Packaging/build-msix.ps1` was not run after its paths changed. It still builds 1.0.
- README still describes 1.0 for Windows only.
- Text recognition in 2.0 has not been tried on real images.
