<p align="center">
  <img src="assets/OLED-Guard.png" width="100" alt="">
</p>

# OLED Guard

**English** · [Русский](README.ru.md)

OLED Guard dims a display when you’re not using it and the picture stays still. You can keep working on an external monitor while your laptop’s OLED screen dims automatically.

**[Download for Windows 11 x64](https://github.com/nadilk/oled-guard/releases/latest)** · [Report an issue](https://github.com/nadilk/oled-guard/issues)

## Getting started

1. Run `OLED-Guard-Setup-…-x64.exe` or put `OLED-Guard-Portable.exe` in its own writable folder and run it there.
2. Right-click the tray icon and open **Monitors**. Select the displays you want to dim. By default, only the laptop’s built-in display is selected.
3. Under **Protection mode**, choose **Full blackout** or a **Black overlay**. Higher percentages make the overlay darker. Your Windows brightness setting stays the same.
4. Set **Delay** to choose how long to wait before dimming. The default is three minutes.

**Portable** keeps `settings.ini` next to the executable. Move both files together. The installed version keeps its settings in `%LOCALAPPDATA%\OLED-Guard\settings.ini`. Exit one copy before starting the other.

Switch languages in the tray under **Language / Язык**.

With one display, the pointer dims along with the screen. Move the mouse or press a key to clear the overlay. If you click without moving the mouse first, that click only wakes the display.

For multiple monitors, choose **Extend** in Windows. Moving the pointer onto a dimmed display immediately removes the translucent overlay. If you move it back quickly, the overlay returns without restarting the timer.

**When you share your screen, others may see the windows beneath the overlay.** OLED Guard compares frames locally and never saves screenshots.

## Build

Run `.\build.ps1` in PowerShell to run the tests and build the app in the `releases` folder. To build the installer too, pass the path to the Inno Setup 6 compiler with `-Iscc`.
