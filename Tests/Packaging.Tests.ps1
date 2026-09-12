$ErrorActionPreference = 'Stop'
$builder = Join-Path (Split-Path -Parent $PSScriptRoot) 'packaging\Build-Package.ps1'
$testRoot = Join-Path ([IO.Path]::GetTempPath()) ('YeneSoundPackaging-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $testRoot | Out-Null
$failures = 0

try {
    foreach ($scenario in @('PublishFailure', 'MissingExecutable', 'ArchiveFailure', 'Success')) {
        $scenarioRoot = Join-Path $testRoot $scenario
        $scripts = Join-Path $scenarioRoot 'packaging'
        $published = Join-Path $scenarioRoot 'artifacts\publish\win-x64'
        $staged = Join-Path $scenarioRoot 'artifacts\package\YeneSound'
        New-Item -ItemType Directory -Path $scripts, $published, $staged -Force | Out-Null
        Copy-Item -LiteralPath $builder -Destination $scripts
        foreach ($asset in @('Install-YeneSound.ps1', 'Uninstall-YeneSound.ps1', 'README.txt')) {
            Set-Content -LiteralPath (Join-Path $scripts $asset) -Value 'Packaging test placeholder'
        }
        Set-Content -LiteralPath (Join-Path $staged 'previous.txt') -Value 'Previous package'
        $archive = Join-Path $scenarioRoot 'artifacts\YeneSound-1.1.0-win-x64.zip'
        Set-Content -LiteralPath $archive -Value 'Previous release archive'
        $previousHash = (Get-FileHash -LiteralPath $archive).Hash
        if ($scenario -ne 'MissingExecutable') {
            Set-Content -LiteralPath (Join-Path $published 'YeneSound.exe') -Value 'Non-executable test placeholder'
        }

        try {
            $caught = $null
            try {
                & {
                    # Only simulate publishing; this suite neither builds nor executes an application.
                    function dotnet { $global:LASTEXITCODE = if ($scenario -eq 'PublishFailure') { 42 } else { 0 } }
                    if ($scenario -eq 'ArchiveFailure') {
                        function Compress-Archive {
                            param($Path, $DestinationPath, [switch]$Force)
                            Set-Content -LiteralPath $DestinationPath -Value 'Incomplete archive'
                            throw 'Simulated archive failure'
                        }
                    }
                    & (Join-Path $scripts 'Build-Package.ps1')
                }
            }
            catch { $caught = $_ }

            if ($scenario -eq 'Success') {
                if ($caught) { throw $caught }
                $zip = [IO.Compression.ZipFile]::OpenRead($archive)
                try {
                    $names = @($zip.Entries | ForEach-Object { $_.FullName.Replace('\', '/') })
                    foreach ($expected in @('app/YeneSound.exe', 'Install-YeneSound.ps1', 'Uninstall-YeneSound.ps1', 'README.txt')) {
                        if ($names -notcontains $expected) { throw "Archive is missing $expected" }
                    }
                    if ($names -contains 'previous.txt') { throw 'The new package retained old staging files.' }
                }
                finally { $zip.Dispose() }
            }
            else {
                if (-not $caught) { throw 'The failed packaging operation reported success.' }
                if ((Get-FileHash -LiteralPath $archive).Hash -ne $previousHash) { throw 'The previous release was overwritten on failure.' }
                if ($scenario -in @('PublishFailure', 'MissingExecutable') -and
                    -not (Test-Path -LiteralPath (Join-Path $staged 'previous.txt'))) { throw 'Publish failure destroyed the previous package.' }
            }
            if (Get-ChildItem -LiteralPath (Join-Path $scenarioRoot 'artifacts') -Filter '*.tmp.zip') {
                throw 'Packaging left an incomplete temporary archive.'
            }
            Write-Host "PASS $scenario"
        }
        catch {
            $failures++
            Write-Host "FAIL ${scenario}: $_"
        }
    }
}
finally {
    $resolvedTestRoot = (Resolve-Path -LiteralPath $testRoot).ProviderPath
    $tempPrefix = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
    if ($resolvedTestRoot.StartsWith($tempPrefix, [StringComparison]::OrdinalIgnoreCase) -and
        (Split-Path -Leaf $resolvedTestRoot) -like 'YeneSoundPackaging-*') {
        Remove-Item -LiteralPath $resolvedTestRoot -Recurse -Force
    }
    else { throw "Refusing to clean unexpected test path: $resolvedTestRoot" }
}
if ($failures) { throw "$failures packaging regression check(s) failed." }
Write-Host '4/4 packaging regression checks passed.'
