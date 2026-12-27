# Project status

Updated 2026-12-26. Branch `refactor/cross-platform-v2`, version 2.0.0-alpha.1. Not released. `main` still holds 1.0.0.
To continue the work, read [HANDOVER.md](HANDOVER.md).

## Milestones

| Milestone | State |
|---|---|
| 1.0 compiles again (source encoding repaired), kept in `legacy/` | Done |
| Shared core, Windows layer, GNU/Linux layer for X11 | Done, first version |
| macOS layer | First stage: pointer position, screens, pointer moves |
| Avalonia app: window, menu, rulers, tray, settings, help | Done, first version |
| CI on five systems | Done |
| Vision AI setup with one OK, offered at the first start | Done. Installs Ollama and the model for real on empty Windows x64 and Ubuntu x64 machines in CI |
| Store package (MSIX), Windows x64 | Done, tested as an installed package in CI. Not submitted |
| GNU/Linux voice commands, offline, with the speech model included | Done. Not tried by a person |
| GNU/Linux packages, x64 and ARM64: .deb and archive with installer | Done, installed on empty systems in CI. Not released |
| Wayland, through the desktop portals | First version, tested with GNOME 48 and 50. No rulers, edge wrap or control names |
| Rest of macOS | Not started |

## What was checked, and how

**Only the owner has used 2.0, briefly on Windows, and no screen reader has been tried with it** (Narrator, NVDA, JAWS, Orca, VoiceOver).
Everything else below is automatic. Results: [CI runs](https://github.com/cubicpostcode/CursorSight/actions/workflows/ci.yml).

| System | Compiles | Automated tests passed | App window opened by a test | Used by a person |
|---|---|---|---|---|
| Windows x64 and ARM64 | Yes | 77: core, OCR, vision, 3 for the Windows layer | Yes, read back through UI Automation. Also opened on the owner's PC | Briefly, by the owner |
| GNU/Linux X11, x64 and ARM64 | Yes | 86: core, OCR, vision, 11 integration | Yes, read back through AT-SPI | No |
| GNU/Linux Wayland, GNOME 48 and 50, x64 and ARM64 | Same build | 6 integration, besides the core | Yes, read back through AT-SPI | No |
| macOS ARM64 | Yes | 68: core, OCR, vision | No | No |
| macOS x64 | Not tried | None | No | No |

The GNU/Linux integration tests use a real X server, AT-SPI, a GTK 3 app, Speech Dispatcher and PulseAudio, on a virtual display.
They show that speech and sound are accepted, not that they can be heard.

## Feature parity

T = an automated test covers it on that system. B = built, not checked there by a test or a person. L = works with a limit. – = not available, and the app says why.

| Feature | Windows | Linux X11 | Linux Wayland | macOS |
|---|---|---|---|---|
| Pointer position, percent for each screen | T | T | T | B |
| Move and click the pointer | B | T | T | L: moves only, B |
| Name the control under the pointer | T | T | – : reads the text there | – |
| Read the focused control | B | T | T | – |
| Password fields never read | B | T | T, L: nothing is read while one has the focus | – |
| Screen capture for text, color and vision | B | T | T | – |
| Text recognition engine | T | T | T (same build) | T, but no capture yet |
| Guided setup for local vision AI (Ollama), fake server | T: steps, not the window | T | T: steps, not the window | T: steps, not the window |
| Installing Ollama and the model for you | T: x64, for real in CI. Dialog checked on x64 and ARM64 | T: x64, for real in CI | B | – : opens the download page |
| Resting on a picture describes it, fake server | T: all but the system layer | T: all but the system layer | T: all but the system layer | T: all but the system layer |
| Describing the screen with a real model | B: a drawn picture only, by hand | B | B | – |
| Speech | B | T | B | – |
| Position ticks and sounds | B | T | B | – |
| Voice commands | B | T: synthetic voices, virtual microphone | B | – |
| Shortcuts in every app | B | T | T, other key for pause | – |
| Rulers and crosshair | T | T, L: clear around the pointer, needs a compositor | – | – |
| Edge wrap | B | B | – | – |
| Menu, keyboard use, names for screen readers | T | T | L: opens and can be read, T | B |
| Settings file, same format as 1.0 | T | T | T (same build) | T |

"Windows B" means the 2.0 code there is new or moved from 1.0 and reports itself as available, but no test checks its result.

## Known problems

- On Windows ARM64 the test machine keeps another window in front, so focus and keyboard use are checked on x64 only.
- Real Ollama 0.40.26 on the owner's PC (RTX 4050, 6 GB), 2026-12-26, with models already installed and a drawn picture:
  `qwen3-vl:4b-instruct` was ready after 25 s and `gemma4:e4b` after 97 s, both from cold. The first sentence came 1 to 2 s later,
  and both were right. A real screen has not been tried with a real Ollama.
- Real installation in CI, 2026-12-26: from one OK to "ready" in about 2.5 minutes on Windows and 1.5 on Ubuntu, on a very fast connection.
  Without a graphics card the first description took 30 to 50 seconds. Not tried for real: ARM64, another folder or drive, updating an old Ollama.
- Store package, Windows x64: built and installed in CI on Windows Server 2025 (build 26100). One OK installed Ollama into its usual folders, and Ollama kept
  working after CursorSight was removed. Not tried: Windows 11 Home or Pro, Windows 10, a copy from the Store itself, and an update from 1.0.
- GNU/Linux voice commands, tried with synthetic voices only, 2026-12-26: two natural-sounding Windows voices got 38 of 39 commands right, and the miss
  ("backspace") is fixed. Three robotic espeak-ng voices got 33 to 36. None of 25 ordinary sentences set off a command. A command said right after
  other talk, without a pause, is ignored. English only. Real people, accents, noise and microphones have not been tried.
- Wayland, tried 2026-12-26 on GNOME 48 and 50 without a screen: one screen at 100%, one GTK 3 app. The permission is asked for once and remembered.
  Not tried: KDE, several or scaled screens, a real graphics card, what happens after the screen was locked, and a person using it.
  GNOME has no way to tell an app that a mouse button is held down, so CursorSight may speak while something is dragged.
- GNOME on X11, versions 46 and 48, 2026-12-27: only the shortcuts were tested there. Everything else on X11 was tested with openbox.
- GNU/Linux packages: installed in empty containers in CI on 2026-12-26, x64 and ARM64: Debian 12 and 13, Ubuntu 22.04, 24.04 and 26.04. Both the .deb and the archive
  install, start, find the speech recognizer and are removed completely. The window was used by keyboard on a virtual desktop. Not tried: a real
  desktop, a software center, Fedora, Arch or openSUSE, and speaking a command to the installed package.
- GNU/Linux: Ollama is installed without NVIDIA's nonfree CUDA files. Checked with the real Ollama on Ubuntu x64 in CI, 2026-12-26, without a graphics card.
  Not tried: a real NVIDIA, AMD or Intel card through Vulkan. On ARM64, NVIDIA cards are not used at all.
- CursorSight installs one tested Ollama version. On GNU/Linux it stays at that version, because nothing updates it there.
- The owner found that resting on a photo gave no description (vision AI was off, and nothing said so). Fixed on 2026-12-26 and
  tried with a drawn face with a hat and the real `qwen3-vl:4b-instruct`. Not yet tried on photos in a real browser.
- Photos with large flat areas may not be recognized when the app or page does not say that they are pictures. Ctrl+D always works.
- What is under the pointer can interrupt the spoken setup messages. The status line keeps showing the progress.
- Unlike 1.0, Feature Status does not say which version of a model is installed.
- With the pointer on CursorSight's own Under pointer box, it reads its own changing text, and on Linux it does not name its own controls.
- Feature Status is made at startup, so it does not notice a compositor that starts later. The rulers do.
- ONNX Runtime 1.29 has no build for Intel Macs, so text recognition cannot work there.
- No known vulnerable packages on 2026-12-26. Licences: [THIRD-PARTY.md](THIRD-PARTY.md).
