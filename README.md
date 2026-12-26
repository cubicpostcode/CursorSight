# CursorSight

**CursorSight** is a free, open-source Windows accessibility application for blind and low-vision users.  
It tells you what is under the mouse pointer and where the pointer is, and it lets you control the computer by voice.

**License:** GNU General Public License v3.0 or later  
**Platform:** Windows 10 (version 2004+) and Windows 11, x64  
**Version:** 1.0.0 Â· 18 December 2026

---

## What CursorSight is

CursorSight is a Windows desktop accessibility app for **blind and low-vision users**. It tells you **what is under the mouse pointer** and **where the pointer is**, and it lets you control the computer by voice.

- **Position** is spoken as percentages for each screen: **X 0% (left) to 100% (right)**, **Y 0% (bottom) to 100% (top)**. With several monitors, each screen has its own 0â€“100% and is named when the pointer moves onto it.
- **What is under the pointer** comes from four tiers: accessibility data, text recognition, color, then optional local AI.
- **Ways to perceive it:** speech, stereo audio ticks (X pans left to right, Y raises the pitch), high-contrast on-screen rulers and crosshair, and short spoken descriptions from local vision AI.
- **Voice as a hands-free keyboard:** "tab", "enter", "escape", "three pixels left", "go to x 30 y 70", "next screen", "click", "describe this", "what can I say".
- **Privacy:** screen content and audio never leave the PC. The only network traffic is to a **local** Ollama server, and only after the user turns vision AI on.
- **License:** free software under the GNU GPL v3.0 or later. You can study, modify, and redistribute it.

---

## Decisions that are settled

| Topic | Decision | Reason |
|---|---|---|
| Platform | **Windows only**, one bundle | Every layer uses Windows-only technology. Mac and Linux would be a different product. |
| Settings format | **JSON** | Simple, readable; YAML was considered and rejected. |
| Coordinates | **0â€“100% per screen** | Predictable on multi-monitor setups. |
| Microphone | **Hands-free keyboard**, offline grammar; off until the user turns it on (Push to Talk or Always Listening) | What blind users need most; it never sends audio anywhere. |
| Edge wrap | Included (off by default) | Like PowerToys CursorWrap: push past an edge and the pointer comes back on the other side. |
| Vision AI | **Plug and play through Ollama**, guided setup | A first-time user should be impressed, not frustrated. |
| Downloads | **The app never downloads executables or models itself** | Trust and simplicity; Ollama downloads models after the user agrees. |
| winget / terminal setup | Removed from the app | May become an online web tool later. |
| Obfuscation / minification | **None** | Little protection for .NET, and it would make error reports harder to read. |
| Scope | Staged in tiers, at most one new setting per feature | Balances simplicity and ambition. |

---

## Language, runtime and build

- **Language:** C# (latest version), **.NET 10** (`net10.0-windows`), **x64** (`win-x64`).
- **Compiler settings:** nullable reference types on; implicit usings off; unsafe code allowed for pixel buffers.
- **UI frameworks:** **WPF** (XAML) for all windows; **Windows Forms** only for the system-tray icon (`NotifyIcon`).
- **Self-contained publish:** the .NET runtime is bundled, so nothing extra needs installing. About 196 MB installed, **89 MB as an MSIX**.
- **Deterministic, path-free binaries:** `PathMap` rewrites source paths to `/_/` and the debug info is embedded, so the shipped files hold no build-machine folder or Windows user name, while `error.log` stack traces still show file and line numbers.
- **Dependencies (a hard rule: only two direct NuGet packages):**

| Package | Version | Brings in | Used for |
|---|---|---|---|
| RapidOcrNet | 4.2.0 | Microsoft.ML.OnnxRuntime 1.29.0, SkiaSharp 3.119.1, Clipper2 2.0.0 | Offline text recognition (OCR), image handling |
| System.Speech | 10.0.0 | â€“ | Offline text-to-speech and speech recognition |

Everything else is part of .NET itself: `System.Text.Json`, `System.Net.Http`, `System.Windows.Automation`, `System.Drawing` (GDI+).

### Source layout

```
App.xaml(.cs)                 Startup, single instance, tray menu, global error logging
Models/AppSettings.cs         Settings model, JSON load/save, vision model presets
Services/
  CursorInspectorService.cs   The four-tier "what is under the pointer" pipeline
  ScreenCaptureService.cs     Screen capture, monitors and DPI, Win32 calls, input helpers
  SpeechService.cs            SSML text-to-speech and the offline voice-command grammar
  AudioCueService.cs          Generated stereo WAV ticks and event sounds
  OllamaVisionService.cs      HTTP client for the local Ollama server
Views/
  MainWindow.xaml(.cs)        Menu-first main window, hotkeys, voice commands, setup wizard, help
  OverlayWindow.xaml(.cs)     Click-through transparent rulers and crosshair
  SettingsWindow.xaml(.cs)    Tabbed settings dialog
Packaging/                    MSIX manifest, logos, build script
```

---

## How CursorSight finds out what is under the pointer

A background tracking loop checks the pointer every **50 ms**. When the pointer rests for **250 ms** (the â€œdwellâ€), it inspects a small box around it. A pixel-difference check skips the work when nothing has changed. The tiers run in order and stop at the first useful answer:

1. **Windows UI Automation** (`System.Windows.Automation`): the name, type and value of the control under the pointer, the same data screen readers use. **Password fields are never read.**
2. **OCR with RapidOcrNet:** the PaddleOCR v5 models run with ONNX Runtime on the CPU, fully offline. They ship inside the app (`models\v5\`) and load on first use.
3. **Color and contrast with SkiaSharp:** the dominant color, brightness and contrast.
4. **Local vision AI through Ollama** (optional): a short description of pictures, icons, charts and anything without text.

---

## Speech, sound and voice commands (all offline)

- Text-to-speech uses Windows SAPI voices with SSML.
- Voice commands use a fixed offline grammar (no cloud dictation).
- Audio ticks are generated in memory (stereo panning for X, pitch for Y).
- Global shortcuts: Ctrl+Alt+Space (push-to-talk), Ctrl+Alt+Enter (whatâ€™s here), Ctrl+Alt+Esc (pause).

---

## Local vision AI (Ollama)

CursorSight never downloads models itself. It talks to a local Ollama server.  
Recommended model: `qwen3-vl:4b-instruct` (â‰ˆ3.3 GB).  
Cloud models are refused. Screen content stays on the machine.

---

## Privacy and security

- No telemetry, analytics, ads or account.
- No internet connections by CursorSight except the optional local Ollama connection.
- Screen captures stay in memory and are never saved.
- Password fields are never read.
- Runs without administrator rights.

---

## Building

```bash
dotnet publish -c Release -r win-x64 --self-contained true
```

An MSIX packaging script is available under `Packaging/`.

---

## License

CursorSight is free software: you can redistribute it and/or modify it under the terms of the **GNU General Public License as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version**.

See the `LICENSE` file for the full text.
