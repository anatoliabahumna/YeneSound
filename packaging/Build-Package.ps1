$ErrorActionPreference = "Stop"

$repoRoot = Split-Path -Parent $PSScriptRoot
$version = "1.1.0"
$publishDir = Join-Path $repoRoot "artifacts\publish\win-x64"
$packageDir = Join-Path $repoRoot "artifacts\package\YeneSound"
$zipPath = Join-Path $repoRoot "artifacts\YeneSound-$version-win-x64.zip"
$temporaryZip = Join-Path $repoRoot "artifacts\YeneSound-$version-$([Guid]::NewGuid().ToString('N')).tmp.zip"

Push-Location $repoRoot
try {
    dotnet publish .\YeneSound.csproj /p:PublishProfile=win-x64-self-contained
    if ($LASTEXITCODE -ne 0) {
        throw "Publishing YeneSound failed (exit code $LASTEXITCODE). The existing release package was preserved."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $publishDir "YeneSound.exe") -PathType Leaf)) {
        throw "Publishing did not produce YeneSound.exe in '$publishDir'. The existing release package was preserved."
    }

    if (Test-Path -LiteralPath $packageDir) {
        $resolvedPackageDir = (Resolve-Path -LiteralPath $packageDir).ProviderPath
        $artifactsPrefix = [IO.Path]::GetFullPath((Join-Path $repoRoot "artifacts")) + [IO.Path]::DirectorySeparatorChar
        if (-not $resolvedPackageDir.StartsWith($artifactsPrefix, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Refusing to replace a package directory outside '$artifactsPrefix'."
        }
        Remove-Item -LiteralPath $resolvedPackageDir -Recurse -Force
    }

    New-Item -ItemType Directory -Force -Path (Join-Path $packageDir "app") | Out-Null
    Copy-Item -Path (Join-Path $publishDir "*") -Destination (Join-Path $packageDir "app") -Recurse -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "packaging\Install-YeneSound.ps1") -Destination $packageDir -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "packaging\Uninstall-YeneSound.ps1") -Destination $packageDir -Force
    Copy-Item -LiteralPath (Join-Path $repoRoot "packaging\README.txt") -Destination $packageDir -Force

    Compress-Archive -Path (Join-Path $packageDir "*") -DestinationPath $temporaryZip -Force
    Move-Item -LiteralPath $temporaryZip -Destination $zipPath -Force
    Write-Host "Created $zipPath"
}
finally {
    if (Test-Path -LiteralPath $temporaryZip) {
        Remove-Item -LiteralPath $temporaryZip -Force
    }
    Pop-Location
}
