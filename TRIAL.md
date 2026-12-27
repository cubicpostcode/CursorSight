# Trying CursorSight 2.0 on GNU/Linux

Thank you for helping. This guide is for people who use GNU/Linux, above all with the Orca screen reader.

CursorSight says what is under the mouse pointer and where the pointer is. It can also take voice commands. It works beside Orca and does not
replace it. So far only automated tests have used it on GNU/Linux. You may be the first person to try it there.

The main part takes about 30 minutes. Stop whenever you like: one answer already helps. A problem you find is a good result, not your mistake.

## Before you start

- This is an early test version. Do not rely on it, and save your work in other apps first.
- **CursorSight has its own voice.** It may talk at the same time as Orca. How bad that is, is one of the things we want to know.
- To silence it at once, press the pause shortcut: Control+Alt+P on Wayland, Control+Alt+Escape on X11. The same keys turn it on again.
  If that does nothing, press Control+P in the CursorSight window. On GNOME with X11 this can happen, because GNOME uses Control+Alt+Escape itself.
- It sends nothing over the internet by itself. The microphone is off until you turn it on.
- You need Debian 12 or newer, or Ubuntu 22.04 or newer. Other systems can work, but nobody has tried them.

To find out whether you have Wayland or X11, type this in a terminal:

```
echo $XDG_SESSION_TYPE
```

On Wayland, only GNOME 48 and 50 have been tested. With an older GNOME, please choose the session with "Xorg" in its name when you log in.

## 1. Install

1. Download the package. You need to be signed in to GitHub, and the links work until 9 January 2027.
   - For most computers: [CursorSight for x64, 188 megabytes](https://github.com/cubicpostcode/CursorSight/actions/runs/51948092180/artifacts/17911679301)
   - For ARM computers: [CursorSight for ARM64, 175 megabytes](https://github.com/cubicpostcode/CursorSight/actions/runs/51948092180/artifacts/17911419426)
2. Unpack the zip file into a folder of its own, and open a terminal in that folder.
3. Type this, then your password:

```
sudo apt install ./cursorsight_*.deb
```

If the last line says that the download was performed unsandboxed as root, that is harmless.

## 2. Start it

Start CursorSight from your applications, or type `cursorsight` in a terminal.

**On Wayland, your desktop first asks two questions**, before the CursorSight window opens:

1. Whether CursorSight may see and control the screen. Switch on "Allow Remote Interaction", then press Share. If you have more than one display, select them all first.
2. Whether it may have its shortcuts. Press Add.

Then CursorSight offers to install vision AI, which describes pictures. That is a download of several gigabytes. For this trial, press Escape to skip it.

Please note:

- Could you answer each question with Orca, without help?
- Did you understand what was being asked, and why?

## 3. The window

Press Tab to move between three boxes: Status, Position and Under pointer. Press F10 for the menus. F1 opens a quick start.

- Does Orca read the three boxes, the menus, and which menu options are on?
- Open Settings, More Settings. Can you hear and change every setting there?
- Did you ever lose the focus, or land on something without a name?

## 4. The pointer

Move the pointer with a mouse or touchpad, then let it rest. CursorSight says where it is, then what is there. X goes from 0 percent at the left to
100 at the right. Y goes from 0 at the bottom to 100 at the top. You also hear ticks as the pointer moves.

Try these in an app you know well, such as your file manager or browser:

1. Rest the pointer on a button, on some text, and on an empty area. Is what you hear right, and does it come soon enough?
2. Press Control+Alt+Enter to hear again what is there. Press it twice quickly to hear where you are.
3. Press the pause shortcut, move the pointer, and press it again. Was CursorSight silent in between?

On Wayland, CursorSight reads the text under the pointer. It cannot say that something is a button, and there are no rulers on the screen.

## 5. Password fields

Please **do not use a real password**. Type a made-up word into any password field, and leave the focus there. Then rest the pointer on the field.

CursorSight must never say what you typed. On X11 it says that this is a password field. On Wayland it does not read anything on the screen while the focus is there.

If you hear any part of what you typed, please report that first.

## 6. Voice commands, if you have a microphone

These are in English only. Speech is recognized on your computer.

1. In the CursorSight window, choose Voice, Microphone, Push to Talk.
2. Press Control+Alt+Space, wait for the sound, then say a command.
3. Try "what can I say", "where am I", "go to center", "move left" and "tab".

"Click" really clicks whatever is under the pointer, so rest it on something harmless first.

- Which commands were understood, and which were not?
- Did CursorSight ever do something that you had not said?

## 7. Start it a second time

Choose File, Exit, then start CursorSight again. On Wayland, your desktop should not ask its questions again. Did it?

If you can, lock the screen, unlock it, and check whether CursorSight still works. Nobody has tried that yet on Wayland.

## 8. Tell us

Copy this form and fill in what you can. Short answers are fine.

```
System and version:
Desktop, and Wayland or X11:
Orca version:
Number of displays, and scaling if you use it:

Installing:
Questions at the first start:
The window with Orca:
Pointer and speech:
CursorSight and Orca talking at the same time:
Shortcuts:
Password field:
Voice commands:
Second start, and after locking the screen:

The biggest problem:
What was useful, if anything:
Would you use it? Why, or why not?
May we say publicly that a person tried it with Orca? (without your name)
```

Help, Feature Status says what works on your computer. Copying that text into your report helps a lot.

Send the report to the person who gave you this guide, or [open an issue on GitHub](https://github.com/cubicpostcode/CursorSight/issues/new).
**An issue is public**, so leave out anything private.

If CursorSight crashed, there may be a file `error.log` in the folder `.config/CursorSight` in your home folder. Read it before you send it: it can contain
your user name in the names of folders.

## Remove it

```
sudo apt purge cursorsight
```

This deletes your settings and the remembered permission too, if you want nothing left:

```
rm -rf ~/.config/CursorSight ~/.local/state/cursorsight
```
