CursorSight for GNU/Linux

CursorSight speaks what is under the mouse pointer and takes voice commands. It is made for blind and low-vision people.

To install it for yourself, open a terminal in this folder and type:

  ./install.sh

Then start CursorSight from your applications menu. To remove it again:

  ./install.sh --remove

What it needs
- A desktop that uses X11. On Wayland, most functions are not available. 
  Xfce, MATE and Cinnamon normally use X11. New versions of GNOME, as in Ubuntu 25.10 and later, offer only Wayland.
- glibc 2.28 or newer, so it does not run on Alpine Linux.
- Speech Dispatcher with a voice, AT-SPI, and PulseAudio or PipeWire. Most desktops have them. Orca uses them too.
- The libraries ICU, OpenSSL and fontconfig, and on ARM64 also libatomic.
- For faster picture descriptions with a graphics card: its Vulkan driver, and the Vulkan loader (libvulkan).
- For the rulers on the screen: a desktop with a compositor.

On Debian, Ubuntu and their relatives, the .deb package is easier: it brings everything it needs.

Source code and help: https://github.com/cubicpostcode/CursorSight
Licence: GNU General Public License, version 3 or later. See files/share/doc/cursorsight.
