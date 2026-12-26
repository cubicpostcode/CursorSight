CursorSight for GNU/Linux

CursorSight speaks what is under the mouse pointer and takes voice commands. It is made for blind and low-vision people.

To install it for yourself, open a terminal in this folder and type:

  ./install.sh

Then start CursorSight from your applications menu. To remove it again:

  ./install.sh --remove

What it needs
- A desktop that uses X11, or Wayland with the RemoteDesktop portal version 2 and PipeWire. It is tested with GNOME 48 and 50.
  On Wayland, your desktop asks for permission when CursorSight starts the first time: switch on "Allow Remote Interaction", then
  press Share. A second question is about the shortcuts: press Add. The rulers, edge wrap and the names of controls under the
  pointer are not available there. CursorSight reads the text under the pointer instead.
- glibc 2.28 or newer, so it does not run on Alpine Linux.
- Speech Dispatcher with a voice, AT-SPI, and PulseAudio or PipeWire. Most desktops have them. Orca uses them too.
- The libraries ICU, OpenSSL and fontconfig, and on ARM64 also libatomic.
- For faster picture descriptions with a graphics card: its Vulkan driver, and the Vulkan loader (libvulkan).
- For the rulers on the screen: a desktop with a compositor.

On Debian, Ubuntu and their relatives, the .deb package is easier: it brings everything it needs.

Source code and help: https://github.com/cubicpostcode/CursorSight
Licence: GNU General Public License, version 3 or later. See files/share/doc/cursorsight.
