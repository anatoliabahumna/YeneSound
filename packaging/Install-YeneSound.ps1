param(
    [switch]$Launch
)

$ErrorActionPreference = "Stop"

$packageRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$appSource = Join-Path $packageRoot "app"
$exeSource = Join-Path $appSource "YeneSound.exe"

if (-not (Test-Path -LiteralPath $exeSource)) {
    throw "YeneSound.exe was not found in '$appSource'. Run this script from the packaged release folder."
}

$installRoot = Join-Path $env:LOCALAPPDATA "Programs\YeneSound"
$startMenuDir = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs"
$shortcutPath = Join-Path $startMenuDir "YeneSound.lnk"

Get-Process YeneSound -ErrorAction SilentlyContinue | Stop-Process -Force

New-Item -ItemType Directory -Force -Path $installRoot | Out-Null
Remove-Item -Path (Join-Path $installRoot "*") -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item -Path (Join-Path $appSource "*") -Destination $installRoot -Recurse -Force

$exePath = Join-Path $installRoot "YeneSound.exe"
$shell = New-Object -ComObject WScript.Shell
$shortcut = $shell.CreateShortcut($shortcutPath)
$shortcut.TargetPath = $exePath
$shortcut.WorkingDirectory = $installRoot
$shortcut.IconLocation = "$exePath,0"
$shortcut.Description = "YeneSound audio device switcher"
$shortcut.Save()

Write-Host "YeneSound installed to $installRoot"
Write-Host "Start menu shortcut created at $shortcutPath"

if ($Launch) {
    Start-Process -FilePath $exePath
}
