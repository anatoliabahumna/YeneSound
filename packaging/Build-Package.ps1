$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$version = "1.1.0"
$publishDir = Join-Path $repoRoot "artifacts\publish\win-x64"
$packageDir = Join-Path $repoRoot "artifacts\package\YeneSound"
$zipPath = Join-Path $repoRoot "artifacts\YeneSound-$version-win-x64.zip"

Push-Location $repoRoot
try {
    dotnet publish .\YeneSound.csproj /p:PublishProfile=win-x64-self-contained

    if (Test-Path -LiteralPath $packageDir) {
        Remove-Item -LiteralPath $packageDir -Recurse -Force
    }

    New-Item -ItemType Directory -Force -Path (Join-Path $packageDir "app") | Out-Null
    Copy-Item -Path (Join-Path $publishDir "*") -Destination (Join-Path $packageDir "app") -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "packaging\Install-YeneSound.ps1") -Destination $packageDir -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "packaging\Uninstall-YeneSound.ps1") -Destination $packageDir -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "packaging\README.txt") -Destination $packageDir -Force

    if (Test-Path -LiteralPath $zipPath) {
        Remove-Item -LiteralPath $zipPath -Force
    }

    Compress-Archive -Path (Join-Path $packageDir "*") -DestinationPath $zipPath -Force
    Write-Host "Created $zipPath"
}
finally {
    Pop-Location
}
