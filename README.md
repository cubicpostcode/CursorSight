# CursorSight

CursorSight tells blind and low-vision people **what is under the mouse pointer** and **where the pointer is**, and lets them
control the computer by voice. It is free software under the GNU General Public License, version 3 or later.

> **This branch is version 2.0, an early alpha.** It is being rebuilt to run natively on Windows, GNU/Linux and macOS, and
> has not been tried by users yet. Version 1.0 for Windows is on the `main` branch, and its source is also here in `legacy/`.
> See what works, and how it was checked, in [PROJECT_STATUS.md](PROJECT_STATUS.md).

## What it does

- **Position** in percent for each screen: X from 0 at the left to 100 at the right, Y from 0 at the bottom to 100 at the top.
- **What is there**: the control's name from the accessibility service, then text recognition, then color, then an optional local AI description.
- **Ways to perceive it**: speech, stereo ticks (X from left to right, Y as pitch), high-contrast rulers and crosshair.
- **Voice as a hands-free keyboard**, offline, on Windows and GNU/Linux: "tab", "three pixels left", "go to x 30 y 70", "click", "what can I say".
- **Shortcuts in every app**: Ctrl+Alt+Space talk, Ctrl+Alt+Enter what's here, Ctrl+Alt+Escape pause (on Wayland: Ctrl+Alt+P).

`CursorSight --status`, or Help, Feature Status, says what your computer supports and why something is missing.

## Privacy

No telemetry, advertising or account. Everything stays on your computer. Screen pictures stay in memory and are never saved.
Password fields are never read. The microphone is off until you turn it on. The only connection is to
[Ollama](https://ollama.com) on the same computer, after you turn on vision AI. If you accept the recommended installation,
CursorSight downloads Ollama's official installer from its GitHub page, checks that it is unchanged, and Ollama downloads the model.

## GNU/Linux packages

There is no release of 2.0 yet. `Packaging/linux/build.sh` makes both packages, for x64 or ARM64:

- `.deb` for Debian 12, Ubuntu 22.04 and newer. It brings what it needs: `sudo apt install ./cursorsight_*.deb`
- `.tar.xz` for other systems. Unpack it and run `./install.sh`. It installs for you only, without a password, and `./install.sh --remove` undoes it.

Would you like to try it, above all with Orca? [TRIAL.md](TRIAL.md) leads you through it.

CursorSight works best on desktops that use X11, such as Xfce, MATE or Cinnamon. It also works on Wayland, tested with GNOME 48 and 50. There, your
desktop asks for permission the first time: switch on "Allow Remote Interaction" and press Share, then press Add for the shortcuts. On Wayland there
are no rulers and no edge wrap, and CursorSight reads the text under the pointer instead of the name of the control.

## Build

Install the .NET 11 SDK, then:

```
dotnet build CursorSight.slnx -c Release
```

To start it on GNU/Linux (on Windows, use `net11.0-windows`):

```
dotnet run --project src/CursorSight.Desktop -c Release -f net11.0
```

On GNU/Linux, CursorSight uses X11 or the desktop portals and PipeWire, AT-SPI, Speech Dispatcher and PulseAudio or PipeWire. The rulers need a desktop with a compositor.
For voice commands, a GNU/Linux build fetches the [Vosk](https://alphacephei.com/vosk/) speech recognizer and its small English model once (48 MB), checks
them and puts them beside the program. The app itself does not download them.
Tests are explained in [HANDOVER.md](HANDOVER.md).

## Licence

Copyright (C) 2026 Cubic Postcode. The program, its documentation and its logo are free software under the GNU General Public License,
version 3 or (at your option) any later version. The full text is in [LICENSE](LICENSE). Parts by others: [THIRD-PARTY.md](THIRD-PARTY.md).

## More

[ARCHITECTURE.md](ARCHITECTURE.md) · [ROADMAP.md](ROADMAP.md) · [THIRD-PARTY.md](THIRD-PARTY.md) · [LICENSE](LICENSE)
