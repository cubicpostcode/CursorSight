# Architecture

One app, one shared core, one thin layer for each operating system. C# 15, .NET 11, Avalonia 12 with MVVM.

```
src/CursorSight.Desktop            window, menu, rulers, tray, settings; builds every object in App.axaml.cs
  ├─ src/CursorSight.Core          geometry, engine, tiers, OCR, voice grammar, sounds, settings, Ollama client
  └─ one of
     src/CursorSight.Platform.Windows   Win32, UI Automation, SAPI
     src/CursorSight.Platform.Linux     X11, Wayland portals and PipeWire, AT-SPI over D-Bus, Speech Dispatcher, PulseAudio protocol
     src/CursorSight.Platform.MacOS     CoreGraphics (first stage)
tests/CursorSight.Tests            unit tests, plus integration tests for the system they run on
tests/linux                        private virtual desktop for the integration tests
legacy/CursorSight.Wpf             version 1.0 for Windows, frozen as the reference
```

Core knows no operating system. Its interfaces are in `Core/Platform/Interfaces.cs`. A layer returns one `PlatformServices`
record, in which a missing feature is null, and a `CapabilityReport` that gives the reason in plain words. The user sees
the same report in Help, Feature Status and with `CursorSight --status`. `PlatformFactory` is the only place that chooses a system.

## From pointer to speech

`PointerTracker` follows the pointer. When it rests, `CursorSightEngine` asks `InspectionPipeline`, which stops at the first useful answer:

1. The accessibility service names the control.
2. Text recognition reads the screen near the pointer.
3. The main color and contrast.
4. A local Ollama model describes the picture, if the user turned that on. Resting on a picture is enough: the accessibility
   role says so, or `PictureDetector` sees it in the pixels. The model gets the whole picture when its edges are known.
   Loading the model does not stop when the pointer moves on.

A password field ends the pipeline before anything is read or captured.

## Threads

Engine events may arrive on any thread. `MainViewModel` and `OverlayController` move them to the UI thread and keep only the newest position.
Each X11 display connection is used under its lock.

## Decisions

| Decision | Reason |
|---|---|
| Avalonia | One interface for the three systems, with its own UI Automation, AT-SPI and macOS accessibility support |
| Constructor parameters, no container | The object graph is small and is built in one place |
| `Avalonia.BuildServices` excluded | It sends build statistics to its vendor |
| X11 not used in a Wayland session, except to show CursorSight's own window | Xwayland answers are wrong for Wayland windows |
| Wayland: one RemoteDesktop portal session for screens, pointer and keys, asked for before the window opens | One question instead of three. The pointer position is only available together with the screen images. The permission is remembered in a file only the user can read |
| Wayland: nothing on the screen is read while a password field has the focus | Wayland does not say which control is under the pointer, so a password field there could not be recognised |
| GNU/Linux: pause is Ctrl+Alt+P | GNOME uses Ctrl+Alt+Escape itself and does not say so when an app asks for it |
| No rulers without a compositor | The window would be solid black and hide the screen |
| Area around the pointer clear on Linux | X11 cannot hide a window from capture, and OCR would read the rulers |
| Models listed in the Core project | The OCR package does not copy them for indirect references |
| Ollama installed by its own installer, one fixed version with a SHA-256 check | Nothing changed or half downloaded ever runs. Ollama keeps itself up to date on Windows |
| One question for the whole vision setup | People agree once to everything: what, how much, and which folder |
| On GNU/Linux, NVIDIA's CUDA folders in Ollama's archive are not unpacked | They are not free software. Graphics cards are used through Vulkan, which Ollama's ARM64 archive lacks. The download itself is one file and still contains them, until it is deleted after installing |
| GNU/Linux voice commands use Vosk, called directly, with its model included | Offline, free, nothing to set up. Its NuGet package is old and has no ARM64 library. The model only knows CursorSight's own commands and ignores other talk |
| The Store (MSIX) package exempts Ollama's folders and keys from its private storage, on Windows 11 | Otherwise Ollama would land in the package's private folder. Windows 10 cannot do this, so the download page opens there |
| Settings as JSON, same format as 1.0 | People keep their settings |
| Both target frameworks on every system | One lock file, so locked restore works everywhere |
