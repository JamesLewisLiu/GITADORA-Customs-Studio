param(
    [Parameter(Mandatory)][string]$Shared,
    [Parameter(Mandatory)][string]$Modern,
    [int]$ClassicVersion = 8
)

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$temp = Join-Path $env:TEMP ('GFDM-ChartEditor-Skin-' + [guid]::NewGuid().ToString('N') + '.exe')
$sources = @(
    (Join-Path $PSScriptRoot 'GameSkin.cs')
    (Join-Path $PSScriptRoot 'SkinExport.cs')
    (Join-Path $PSScriptRoot 'shared/Pcm.cs')
    (Join-Path $PSScriptRoot 'shared/Assets.cs')
    (Join-Path $PSScriptRoot 'shared/Ifs.cs')
)
$references = @('WPF/WindowsBase.dll', 'WPF/PresentationCore.dll', 'System.Xaml.dll') |
    ForEach-Object { '/reference:' + (Join-Path $framework $_) }
try {
    & $compiler /nologo /platform:x64 /codepage:65001 "/out:$temp" @references @sources
    if ($LASTEXITCODE -ne 0) { throw 'Skin extractor compilation failed.' }
    & $temp $Shared $Modern $ClassicVersion (Join-Path $PSScriptRoot 'assets')
    if ($LASTEXITCODE -ne 0) { throw 'Skin extraction failed.' }
}
finally {
    if (Test-Path -LiteralPath $temp) { Remove-Item -LiteralPath $temp }
}
