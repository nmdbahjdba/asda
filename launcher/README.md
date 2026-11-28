# VIctory NVIDIA Launcher

Launcher and F1 menu by [asdaasdsaddf](https://github.com/asdaasdsaddf).
Built on [VIctory-NVIDIA](https://github.com/trustno1-coder/VIctory-NVIDIA) by trustno1-coder.

One window to set up and start the game without editing files:

- **Home:** Play, Close the game, Preload shaders, quick settings (console, resolution, DLSS, frame
  generation, FPS limit) and live FPS with a chart.
- **Settings:** every F1 menu option, each explained. The launcher writes the same
  `%LOCALAPPDATA%\victory\victory-settings.txt` the F1 menu uses, so both always show the same.
- **Stats:** the last session (median, worst and best FPS, draws, card busy).
- **Output:** what `victory.exe` writes while it runs.

- **Quick preload / Full preload:** quick builds only the pipelines your earlier runs used while
  loading (minutes); full builds every one the game ever made (can take an hour on a new build).
- **Updates by itself:** at start and every 6 hours it looks for a newer `victory.exe`
  (trustno1-coder's releases) and a newer launcher (this fork's `launcher-v*` releases), checks each
  download's SHA-256 and installs it once the game is closed. Settings › Launcher › Updates has the
  switch and a "Check now" button.

The in-game F1 menu is in colour too (title band, picked row, values, notes).

## Using a release

1. Install the [.NET 8 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/8.0) (x64) if you
   don't have it. WebView2 comes with Windows 11.
2. Extract the zip to a folder. `victory.exe` is included; a `victory.exe` beside
   `game_scarlett_master.exe` is found too.
3. Open `VIctoryLauncher.exe`, go to **Settings › Launcher** and pick your dump's
   `game_scarlett_master.exe`.
4. For DLSS and frame generation, use **Settings › Launcher › Download DLSS** (downloads from NVIDIA).
5. Click **Play**.

No game files come with the launcher. Nothing is sent to the internet.

## Building

Needs the .NET 8 SDK.

```powershell
.\build.ps1            # makes launcher\dist\VIctoryLauncher.exe
.\build.ps1 -Shortcut  # and puts a "VIctory NVIDIA" shortcut on the desktop
```

Inside the repository the launcher uses `target\release\victory.exe` (or `target\diag\victory.exe`
with the diagnostics build).

## License

GPL-3.0-or-later, like VIctory-NVIDIA. The window's shape (a WebView2 window with the page drawing
the title bar) follows the Project Neptune VI launcher (GPL-3.0-or-later), written anew for this fork.
