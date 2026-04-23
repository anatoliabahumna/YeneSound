YeneSound for Windows

Install
1. Extract this folder.
2. Right-click Install-YeneSound.ps1 and choose Run with PowerShell.
   Or run:
      powershell -ExecutionPolicy Bypass -File .\Install-YeneSound.ps1 -Launch

The installer copies YeneSound to:
   %LOCALAPPDATA%\Programs\YeneSound

It also creates a Start menu shortcut.

Uninstall
Run:
   powershell -ExecutionPolicy Bypass -File .\Uninstall-YeneSound.ps1

To remove saved app settings too:
   powershell -ExecutionPolicy Bypass -File .\Uninstall-YeneSound.ps1 -RemoveSettings
