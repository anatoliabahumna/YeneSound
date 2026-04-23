param(
    [switch]$RemoveSettings
)

$ErrorActionPreference = "Stop"

$installRoot = Join-Path $env:LOCALAPPDATA "Programs\YeneSound"
$shortcutPath = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\YeneSound.lnk"
$settingsRoot = Join-Path $env:APPDATA "YeneSound"
$runKey = "HKCU:\Software\Microsoft\Windows\CurrentVersion\Run"

Get-Process YeneSound -ErrorAction SilentlyContinue | Stop-Process -Force

if (Test-Path -LiteralPath $shortcutPath) {
    Remove-Item -LiteralPath $shortcutPath -Force
}

if (Test-Path -LiteralPath $runKey) {
    Remove-ItemProperty -Path $runKey -Name "YeneSound" -ErrorAction SilentlyContinue
}

if (Test-Path -LiteralPath $installRoot) {
    Remove-Item -LiteralPath $installRoot -Recurse -Force
}

if ($RemoveSettings -and (Test-Path -LiteralPath $settingsRoot)) {
    Remove-Item -LiteralPath $settingsRoot -Recurse -Force
}

Write-Host "YeneSound uninstalled."
