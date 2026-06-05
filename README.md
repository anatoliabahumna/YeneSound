# YeneSound

YeneSound is a lightweight Windows desktop utility for switching audio output and input devices from a clean tray-first interface.

## Features

- Fast output and input device switching
- Tray-first workflow
- Global hotkeys
- Hold-to-talk voice switching for speaker/headphones output mappings
- Start with Windows option
- Device-change refresh
- Compact overlay when switching
- Modern Windows-style UI

## Install

Download the Windows release zip, extract it, then run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Install-YeneSound.ps1 -Launch
```

The app installs per-user to:

```text
%LOCALAPPDATA%\Programs\YeneSound
```

## Build

Requires .NET 10 SDK on Windows.

```powershell
dotnet build .\YeneSound.csproj
```

To create the release package:

```powershell
powershell -ExecutionPolicy Bypass -File .\packaging\Build-Package.ps1
```

## Author

Anatoli Abahumna
