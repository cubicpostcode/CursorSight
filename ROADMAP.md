# Roadmap

Order: keep what Windows has, then GNU/Linux, then macOS. State and evidence are in [PROJECT_STATUS.md](PROJECT_STATUS.md).

## Before a 2.0 beta

- Use by people with Narrator or NVDA on Windows and with Orca on GNU/Linux.
- Descriptions of real screens with a real Ollama.
- More tests for the Windows layer. Fair comparison of 2.0 with 1.0, feature by feature.
- Packages: MSIX for Windows ARM64 (x64 is done); for GNU/Linux a tar archive first, then deb or Flatpak.
- Third-party notices made for each package.

## Before 2.0

- GNU/Linux voice commands, offline. Candidate: Vosk (Apache-2.0).
- Wayland through the desktop portals, always with the user's consent.
- macOS: speech, screen capture, accessibility, shortcuts, each behind the system's own permission.
- Free Software Directory entry. Its rule: on GNU/Linux, a program must be as good as or better than on Windows. So GNU/Linux voice commands, a released
  GNU/Linux download and a trial with Orca come first. Ollama's archive for GNU/Linux contains NVIDIA's nonfree `libcudart`: leave it out when installing.
  Texts for the form, and the state of each point: [Packaging/FreeSoftwareDirectory.html](Packaging/FreeSoftwareDirectory.html).

## Later

- Find a control by name, find the pointer, copy what was read.
