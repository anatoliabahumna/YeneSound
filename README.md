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

Run the focused regression checks (no changes to system audio or saved settings):

```powershell
dotnet run --project .\Tests\YeneSound.RegressionTests.csproj -c Release
```

Add `-- --live-audio` to also check Windows device enumeration and notification registration without switching devices.

Run packaging regression checks in PowerShell:

```powershell
.\Tests\Packaging.Tests.ps1
```

The Windows checks workflow runs the behavioral and packaging suites on pull requests and pushes to `main`. It also compiles the UI fixture. Hosted checks use simulated devices and speech sessions; physical device and microphone checks remain local.

For interactive UI checks with isolated settings and simulated devices:

```powershell
dotnet run --project .\Tests\YeneSound.RegressionTests.csproj -c UiFixture
```

In the fixture, F6 toggles connected/empty devices and F7 toggles simulated switch failures. Switches take 1.2 seconds to make responsiveness checks repeatable. Fixture settings stay beside the test executable.

## Author

Anatoli Abahumna
