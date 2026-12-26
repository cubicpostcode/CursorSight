# CursorSight — Microsoft Store Submission Notes

Product: **CursorSight**. Category: Utilities & tools (subcategory: Accessibility). Price: **$4.99 USD**, one-time paid app.
Licensing: native Microsoft Store licensing. Set **Pricing and availability → Base price → $4.99** in Partner Center. The app has no trial, no in-app purchases, no license checks of its own, no external payment links, no nag screens and no upsells.
Updates: delivered only by the Microsoft Store. The app contains no self-updater. The only program it can download and run is Ollama's official installer, after the user's OK.

**Before submitting 2.0:** the parts about Ollama and packaging below describe 2.0. The rest was written for 1.0 (WPF, menu names, reviewer steps) and must be checked against 2.0 first.

---

## 1. `runFullTrust` restricted capability justification (copy and paste)

> CursorSight is a WPF (.NET 10) desktop accessibility utility for blind and low-vision users. It tells the user, by speech and audio cues, what is under and around the mouse pointer in any application. It needs `runFullTrust` because its core features use classic Win32 desktop APIs that are not available to sandboxed (AppContainer) apps:
>
> 1. **Windows UI Automation client** (`UIAutomationClient`, `AutomationElement.FromPoint`). It reads the name, type, value and toggle state of controls that belong to other applications' windows under the pointer. AppContainer processes cannot act as a cross-process UI Automation client for arbitrary desktop windows.
> 2. **Screen capture of the region around the pointer** (GDI `BitBlt` through `Graphics.CopyFromScreen`). It captures a small square of up to 768 × 768 px for on-device OCR (RapidOcrNet/ONNX Runtime) and color/contrast analysis. Nothing is recorded or stored; the pixels stay in memory and are discarded after each read.
> 3. **A topmost, click-through overlay window** (`WS_EX_LAYERED | WS_EX_TRANSPARENT`, `SetWindowPos`). It draws high-contrast 0%–100% coordinate rulers and a crosshair over the whole monitor without intercepting input.
> 4. **Optional voice control as a hands-free keyboard and pointer** (`SetCursorPos`, and `SendInput` for clicks and a fixed list of navigation keys: Tab, Shift+Tab, Enter, Escape, Space, arrows, Home/End, Page Up/Down, Backspace, Delete, Alt+F4). Users who cannot use a keyboard or mouse can say "tab", "escape", "three pixels left", "next screen" or "click". This happens only after the user turns on the microphone (Push to Talk or Always Listening). Input is never sent to elevated windows: the app checks the foreground window and tells the user instead.
> 5. **Offline speech** (`System.Speech` SAPI TTS with W3C SSML, and grammar-based recognition on the default microphone) and in-memory audio cues (`winmm PlaySound`).
> 6. **Global hotkeys** (`RegisterHotKey`: Ctrl+Alt+Space talk, Ctrl+Alt+Enter "what's here", Ctrl+Alt+Escape pause) so blind users can use the app from any window. No keyboard hook is installed.
> 7. **Optional edge wrap** (`RegisterRawInputDevices` with `RIDEV_INPUTSINK` for relative mouse movement, then `SetCursorPos`). When the user turns it on, pushing the pointer past the outer left/right desktop edge brings it back on the opposite side. Raw input is read only for movement deltas; no low-level mouse hook is installed, and nothing is recorded.
>
> The app runs as a standard user (`asInvoker`) and never requests elevation. It writes only to `%LocalAppData%\CursorSight\` (installed as MSIX, Windows redirects this to the package's `LocalCache\Local\CursorSight\` folder, and the app shows that real path). It makes no network calls except to the local Ollama server, and only for the optional vision AI feature (setup, descriptions, Test Connection, Download Model, and the read-only check in Feature Status). In that case it talks only to the user's own local Ollama server (default `http://localhost:11434`) and refuses Ollama cloud models. The guided setup can, after the user confirms, start an Ollama app the user already installed (`%LocalAppData%\Programs\Ollama\ollama app.exe`) and ask that local Ollama server to download a model; it never uses administrator rights. If Ollama is missing, the setup shows one question that names Ollama and the model, their sizes and their folders. Only after the user's OK does it download Ollama's official installer (one fixed version, from Ollama's GitHub releases over HTTPS, checked by its SHA-256 sum) and run it. On Windows 10 it only opens https://ollama.com/download in the browser. No screen content, audio or telemetry ever leaves the PC.

### `unvirtualizedResources` justification (copy and paste)

> CursorSight's optional picture descriptions need Ollama (https://ollama.com), separate free software that runs AI models on the user's own PC. Our users are blind or have low vision, and finding, downloading and installing a second program through a web browser is a real barrier for them. After one clearly worded question and the user's OK, CursorSight therefore runs Ollama's official, signed, per-user installer.
>
> Without this capability, Windows would redirect what that installer writes into CursorSight's private package folder. Other programs, including Ollama's own updater and uninstaller, could not find it, and it would vanish when CursorSight is uninstalled.
>
> We exempt only what Ollama's installer needs: its folders `%LocalAppData%\Programs\Ollama` and `%LocalAppData%\Ollama`, the user's Start menu folder for its shortcut, and the registry keys `HKCU\Environment` (the user's PATH and Ollama's model folder), `HKCU\Software\Classes\ollama` and Ollama's own uninstall entry. CursorSight's own settings and log stay virtualized. Nothing is written there unless the user agrees to install Ollama. The user can remove Ollama at any time in Windows Settings, Apps. This follows Store policy 10.2.3: the secondary software directly enhances CursorSight.

---

## 2. Notes for Certification (reviewer test script, under 2 minutes, clean VM)

Paste this into **Submission options → Notes for certification**:

> No account, sign-in, microphone, GPU, or internet connection is needed. All features below work offline on a clean VM.
>
> 1. **Launch** CursorSight from Start. The main window opens with a menu bar. Color-coded 0%–100% rulers and a crosshair appear over the screen right away. X is orange `#E69F00` and Y is sky blue `#56B4E9`, the color-blind-safe Okabe–Ito pair, and the app says "CursorSight ready." if audio output exists. A tray icon appears in the notification area.
> 2. **UI Automation:** rest the mouse on the Windows **Start** button or any button for about half a second. The app speaks the coordinates and the control, for example "X 2%, Y 1%. Start button." The **Under cursor** box shows the same text.
> 3. **OCR:** rest the mouse over plain text in an app that has little UI Automation text, such as an image of text or a PDF. You hear "Text: …". The first OCR read takes about 1 second while the bundled offline model loads.
> 4. **Color fallback:** rest the mouse over the desktop wallpaper. You hear a description such as "Dark blue area, dim, low contrast."
> 5. **Audio rulers:** move the mouse slowly across the screen. A short tick plays each time the pointer crosses a 10% line. It is panned left to right and rises in pitch from bottom to top.
> 6. **Menus and keyboard:** press **Alt** to reach the menu bar. Try **Rulers → Grid Step → 25%** (the rulers redraw), **Rulers → Coordinate Clues → X% Only**, **Voice → Where Am I** (Ctrl+Space) and **Esc** (stop speaking). From any other app, **Ctrl+Alt+Enter** speaks what is under the pointer. Every menu item has an access key and an accessible name.
> 7. **Settings:** **Settings → Customize Everything…** opens a tabbed dialog. Changes apply live and are saved to `%LocalAppData%\CursorSight\settings.json`. **Reset to Defaults** restores everything. **Settings → Export Settings…** saves the current settings as JSON. The Save dialog suggests `CursorSight-settings.json` in Documents, and any name can be typed. **Settings → Import Settings…** loads such a file, validates it and applies it live.
> 8. **Graceful degradation (expected on a clean VM):**
>    - **Voice → Microphone → Push to Talk** with no microphone: the selection returns to Off and the app says/shows that microphone voice control is unavailable. It does not crash or show an error dialog.
>    - **Vision → Describe Under Cursor Now** (Ctrl+D) or **Vision → Set Up Vision AI (Guided)…**: the app offers its guided setup (Ctrl+D first asks "Set up local vision AI now?"), then checks for a local Ollama. On a clean VM Ollama is not installed, so one question recommends installing it with a vision model (about 5.4 GB), and names both folders. The same question appears once at the first start. **Cancel** changes nothing. **OK, Install** downloads and installs both, which needs an internet connection and about 12 GB of space. On Windows 10 it asks whether to open the Ollama download page instead.
> 9. **Help menu:** press **F1** for the Quick Start Guide. Each help window has large high-contrast text, reads itself aloud, speaks one line at a time with the Up/Down arrows, and has Read Aloud, Copy and Close (Esc) buttons. **Help → Feature Status & Troubleshooting** reports which features work on this PC. On a clean VM this means no microphone or recognizer and Ollama off, and no connection is attempted. **Help → Privacy & Local Data** and **Help → About CursorSight** show the Local-Only Data Notice; About also lists version, system and third-party license information.
> 10. **Exit:** File → Exit, Alt+F4 or tray → Exit. All resources are released and the tray icon is removed.
>
> Note: by default the ruler overlay is excluded from screen capture on purpose (`SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)`) so the app's own OCR never reads its ruler labels. As a result, it does not appear in screenshots or screen recordings, but it is visible on the physical or VM display. **Settings → Rulers & Clues → Hide rulers from screenshots and screen sharing** turns this off.

---

## 3. MSIX `Package.appxmanifest` requirements

### Capabilities

```xml
<Package
  xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10"
  xmlns:uap="http://schemas.microsoft.com/appx/manifest/uap/windows10"
  xmlns:rescap="http://schemas.microsoft.com/appx/manifest/foundation/windows10/restrictedcapabilities"
  IgnorableNamespaces="uap rescap">

  <!-- ... Identity / Properties / Resources ... -->

  <Dependencies>
    <TargetDeviceFamily Name="Windows.Desktop" MinVersion="10.0.19041.0" MaxVersionTested="10.0.26100.0" />
  </Dependencies>

  <Applications>
    <Application Id="CursorSight" Executable="CursorSight.exe" EntryPoint="Windows.FullTrustApplication">
      <uap:VisualElements DisplayName="CursorSight"
                          Description="Hear what is under your mouse pointer, with audio and visual coordinate rulers and voice control."
                          BackgroundColor="transparent"
                          Square150x150Logo="Assets\Square150x150Logo.png"
                          Square44x44Logo="Assets\Square44x44Logo.png">
        <uap:DefaultTile Wide310x150Logo="Assets\Wide310x150Logo.png" />
      </uap:VisualElements>
    </Application>
  </Applications>

  <Capabilities>
    <rescap:Capability Name="runFullTrust" />
    <!-- Optional: only used when the user turns on the microphone (Push to Talk or Always Listening). -->
    <DeviceCapability Name="microphone" />
  </Capabilities>
</Package>
```

- `runFullTrust` is **required** (restricted; paste the justification from section 1).
- `microphone` is **optional**. It makes CursorSight appear under *Settings → Privacy & security → Microphone*. Voice features degrade gracefully when access is denied or no microphone exists.
- `unvirtualizedResources` is **restricted** too; paste its justification from section 1. The exact exceptions are in `Packaging\Package.appxmanifest`, which is the manifest that counts; the one above is shortened.
- `internetClient` is not needed: a full-trust desktop process can connect without it.
- No `allowElevation`, no `broadFileSystemAccess` and no other restricted capabilities.

### Packaging checklist

- [x] Build the package with `Packaging\build-msix.ps1` (publishes self-contained `win-x64`, adds the logos from `Packaging\Assets`, writes the manifest from `Packaging\Package.appxmanifest`, indexes `resources.pri` and packs with `makeappx`). Step-by-step Partner Center instructions and listing text: `Packaging\StoreListing\PARTNER_CENTER_GUIDE.md`.
- [ ] Make sure `models\v5\*.onnx` and `ppocrv5_latin_dict.txt` are in the package (the RapidOcrNet build targets copy them to the output). The app pins its working directory to the install folder at startup so OCR finds them.
- [ ] Package identity name, publisher and publisher display name match the values reserved in Partner Center.
- [ ] Version uses four parts with the last part 0 (for example `2.0.0.0`).
- [ ] Run the **Windows App Certification Kit** (`appcert.exe`) on the `.msix` locally before you submit.
- [ ] The app never writes to its install folder (settings and `error.log` go only to `%LocalAppData%\CursorSight\`).
- [ ] The app manifest is `asInvoker` (the .NET SDK default embedded manifest; no elevation is requested).

### Asset checklist (PNG, transparent background where allowed)

| Asset | Size(s) |
|---|---|
| Square44x44Logo | 44×44 (plus scale-200 88×88, scale-400 176×176; targetsize-16/24/32/48/256 unplated) |
| Square150x150Logo | 150×150 (plus scale-200 300×300) |
| Wide310x150Logo | 310×150 (plus scale-200 620×300) |
| Small71x71Logo | 71×71 (optional, recommended) |
| StoreLogo | 50×50 (plus scale-200 100×100) |
| SplashScreen | 620×300 (optional for full-trust apps) |
| **Store listing screenshots** | **At least 1, up to 10. PNG, 1366×768 or larger** (1920×1080 recommended), desktop |
| Store logo (listing) | 1:1 300×300 (and optionally 2:3 720×1080 poster art) |

Suggested screenshots: (1) the main window status readout over a desktop app; (2) the Settings dialog on each tab; (3) the rulers and crosshair: turn off **Hide rulers from screenshots and screen sharing** in Settings first, because the overlay is excluded from capture by default (see the note in section 2).

### Store listing essentials

- Accessibility statement: check **"This product has been tested to meet accessibility guidelines"** (keyboard-operable menus, accessible names on all controls, high-contrast readout, full speech output).
- Privacy policy URL: required because the app can access the microphone. State that no data is collected or transmitted, and that all processing is on-device.
- Age rating questionnaire: no user-generated content, no data sharing, no purchases. The expected rating is 3+.

---

## Build commands

```powershell
dotnet restore CursorSight.csproj -r win-x64
dotnet build CursorSight.csproj -c Release -r win-x64 --no-restore
dotnet publish CursorSight.csproj -c Release -r win-x64 --self-contained true --no-restore -o publish\win-x64
```

The output in `publish\win-x64` is ready for MSIX packaging (`Packaging\build-msix.ps1` does both steps). The app itself has no winget features. Optionally, administrators can install the Store listing with `winget install <Store ID> --source msstore`; that needs no extra manifest from us.

