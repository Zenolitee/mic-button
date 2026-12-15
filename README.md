# Mic Button

A microphone mute button that sits on the Windows 11 taskbar.

| On | Muted | Right-click menu |
|---|---|---|
| ![White microphone icon on the taskbar](screenshots/on.png) | ![Red crossed-out microphone icon on the taskbar](screenshots/muted.png) | ![Menu with a microphone volume slider, Start with Windows and Quit](screenshots/menu.png) |

- **Click** to mute or unmute every connected microphone.
- **Drag** to move it along the taskbar. It remembers where you leave it.
- **Right-click** for the volume of your default microphone, Start with Windows, and Quit.

The icon also follows changes made elsewhere in Windows. Mute buttons inside apps such as Discord are separate and don't show here.

## Build and run

There is nothing to install: it builds with the C# compiler that ships with Windows.

1. Run `build.cmd`.
2. Open `MicButton.exe`.

To rebuild, quit the running button first.

## Test

With the button running:

```powershell
powershell -ExecutionPolicy Bypass -File test.ps1
```

This mutes your microphones for a few seconds and borrows your mouse pointer briefly, then puts both back.

## Limits

- It appears on the main monitor's taskbar only.
- It doesn't avoid taskbar icons, so drag it to an empty spot.

## Uninstall

Untick **Start with Windows**, choose **Quit**, then delete the folder. The saved position is in the registry under `HKEY_CURRENT_USER\Software\MicButton`.
