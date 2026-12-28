param([Parameter(Mandatory = $true)][string]$Output)

$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $root) { throw 'Choose a new release output directory.' }
$bundle = Join-Path $root 'bundle'
New-Item -ItemType Directory -Path $bundle | Out-Null
$gui = Join-Path $bundle 'Gitadora-Customs-Studio.exe'
$cli = Join-Path $bundle 'Gitadora-Customs-Cli.exe'
$test = Join-Path $root 'Studio-Test.exe'

& "$PSScriptRoot/build.ps1" -WithoutGameAssets -Output $gui
& "$PSScriptRoot/build.ps1" -Cli -WithoutGameAssets -Output $cli
& "$PSScriptRoot/build.ps1" -Test -WithoutGameAssets -Output $test
& $cli help | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'Release CLI failed to start.' }
foreach ($check in @('hook-package', 'edit-project', 'append-project', 'tone-clip')) {
    & $test "--$check" (Join-Path $root $check)
    if ($LASTEXITCODE -ne 0) { throw "Failed regression suite: $check" }
}
& "$PSScriptRoot/verify-customs.ps1" -Output (Join-Path $root 'audio-check')

# Only these files and the two release executables enter the download.
foreach ($relative in @('README.md', 'COMPATIBILITY.md', 'assets/README.md', 'vendor/README.md',
        'vendor/NLayer.LICENSE.txt', 'vendor/NVorbis.LICENSE.txt', 'vendor/fonts/LICENSE.txt', 'vendor/fonts/README.md')) {
    $target = Join-Path $bundle $relative
    New-Item -ItemType Directory -Path (Split-Path -Parent $target) -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot $relative) -Destination $target
}
$zip = Join-Path $root 'GITADORA-Customs-Studio-win-x64.zip'
Compress-Archive -Path (Join-Path $bundle '*') -DestinationPath $zip -CompressionLevel Optimal
$checksums = foreach ($file in @($zip, $gui, $cli)) {
    $hash = (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash.ToLowerInvariant()
    "$hash  $([IO.Path]::GetFileName($file))"
}
$checksums | Set-Content -LiteralPath (Join-Path $root 'SHA256SUMS.txt') -Encoding ascii
