# CursorSight: Partner Center step by step

Everything to paste is below, in the order Partner Center asks for it. The technical notes for certification
(the `runFullTrust` justification and the reviewer test script) are in `STORE_SUBMISSION_NOTES.md`, sections 1 and 2.

## 0. Before you start

- A Microsoft Store developer account (sign in at https://partner.microsoft.com/dashboard; check the current registration fee there).
- A public web address for the privacy policy. `privacy-policy.html` in this folder is ready to upload anywhere
  (GitHub Pages, your own site, any static host). Fill in the contact line first.

## 1. Reserve the name and get the package identity

1. Partner Center → **Apps and games** → **New product** → **MSIX or PWA app** → reserve **CursorSight**.
2. Open **Product management → Product identity**. Copy three values:
   - `Package/Identity/Name` (looks like `12345YourName.CursorSight`)
   - `Package/Identity/Publisher` (looks like `CN=XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX`)
   - `Package/Properties/PublisherDisplayName`
3. Build the Store package with them (PowerShell, in the `Packaging` folder):

```powershell
.\build-msix.ps1 -IdentityName "<Name>" -Publisher "<Publisher>" -PublisherDisplayName "<Display name>" -Version 2.0.0.0
```

   The result is `Packaging\out\CursorSight_2.0.0.0_x64.msix`. The Store signs it; you need no certificate.
   If the Windows SDK is not installed, add `-SdkBin "<folder with makeappx.exe and makepri.exe>"`.

## 2. Start a submission

### Pricing and availability
- **Markets:** all markets (the app is English-only; you can limit markets if you prefer).
- **Visibility:** choose **Private audience** first and add your own Microsoft account e-mail (and any testers).
  Once you have installed it from the Store and checked it, switch to **Public audience**; no new submission needed.
- **Pricing:** Base price **$4.99**. **Free trial:** No free trial.

### Properties
- **Category:** Utilities & tools.
- **Privacy policy URL:** the address where you put `privacy-policy.html`.
- **Website / support contact:** your own support address or page.
- **Product declarations:**
  - Tick "This app has been tested to meet accessibility guidelines" **only after** testing with NVDA or Narrator.
    It puts the app in the Store's accessibility filter, so it is worth doing that test first.
  - Leave the others unticked unless they apply.
- **System requirements:** Minimum: keyboard, mouse. Recommended: microphone (for voice commands).

### Age ratings
Fill in the IARC questionnaire: no violence, no user-generated content, no sharing of location or personal data,
no purchases inside the app, no unrestricted internet access. The expected result is 3+ / Everyone.

### Packages
Upload `CursorSight_2.0.0.0_x64.msix`. Device family: **Windows 10/11 Desktop**.

### Submission options → Notes for certification
Paste section 2 of `STORE_SUBMISSION_NOTES.md`. In **Restricted capabilities**, paste both justifications
from section 1: `runFullTrust` and `unvirtualizedResources`. Microsoft may refuse the second one. Then remove it and the
`virtualization` parts from `Package.appxmanifest`: CursorSight notices, and opens the Ollama download page instead.

## 3. Store listing (English, United States)

### Product name
CursorSight

### Description (paste as is)

CursorSight tells you what is under your mouse pointer and where the pointer is on the screen. It is made for blind and low-vision people, and is designed to work alongside NVDA, JAWS, Narrator and Windows Magnifier. Its optional picture descriptions use Ollama, separate free software that CursorSight can install for you.

Rest the pointer anywhere and CursorSight speaks what it finds: the name of a button or link, text inside pictures, scanned pages and apps that screen readers cannot reach, or the color and contrast of an area. Positions are spoken as simple percentages, X from 0% at the left to 100% at the right, and Y from 0% at the bottom to 100% at the top, so you can remember where things are and find them again. With several screens, each screen has its own 0% to 100% and is named when you move onto it.

Audio ticks pan from left to right and rise in pitch as you move up, so you can feel your way across the screen by ear. For low vision there are high-contrast rulers and a crosshair in a color pair that stays clear with every common type of color blindness.

Use your voice as a hands-free keyboard: say "tab", "enter" or "escape", move the pointer exactly with "three pixels left" or "go to x 30 y 70", jump with "next screen", and "click" with a spoken confirmation of what was clicked. Push to Talk (Control+Alt+Space) means it only listens when you ask.

Optional private vision AI describes pictures, icons and anything without text. It runs on your own PC with the free Ollama app. On Windows 11, one OK does everything: CursorSight recommends what your computer needs, installs Ollama and the right model with spoken progress, and then describes what is under your pointer.

Private by design: no account, no ads, no telemetry. Screen content and audio never leave your PC. Speech recognition works offline. One purchase, no subscription.

### Short description
Hear what is under your mouse pointer: controls, text in pictures, colors and private AI descriptions, with spoken coordinates and voice control. Made for blind and low-vision users.

### Product features (one per line, up to 20)
- Speaks what is under the pointer: controls, links, text in pictures and colors
- Spoken X and Y positions from 0% to 100%, per screen, with screen names
- Audio ticks that pan left to right and rise in pitch from bottom to top
- High-contrast rulers and crosshair in color-blind-safe orange and sky blue
- Voice as a hands-free keyboard: tab, enter, escape, arrows and more
- Exact pointer moves by voice: "three pixels left", "go to x 30 y 70"
- Push to Talk with Control+Alt+Space; works offline
- Optional private vision AI on your own PC with Ollama, set up in one step
- Designed to work alongside NVDA, JAWS, Narrator and Windows Magnifier
- Global shortcuts that work in every app
- Edge wrap: push past the desktop edge to come back on the other side
- Fully keyboard-operable menus and large high-contrast help
- No account, no ads, no telemetry; nothing leaves your PC
- One purchase, no subscription

### What's new in this version
First release.

### Search terms (up to 7)
blind; low vision; screen reader; accessibility; mouse pointer; OCR; voice control

### Screenshots (1920 × 1080, in this folder)
1. `1-main-window.png`: Hear what is under your mouse pointer
2. `2-vision-setup.png`: Private vision AI, set up in one step
3. `3-voice-commands.png`: Your voice as a hands-free keyboard

For each screenshot, fill in the caption field; screen-reader users of the Store hear it.

### Store logos
- 1:1 box art 300 × 300: `StoreLogo-300x300.png` (optional for apps, recommended).

## 4. Submit

Press **Submit to the Store**. Certification usually takes 1 to 3 business days. With Private audience you then
install it from the Store link shown in Partner Center, check it, and switch visibility to public.
