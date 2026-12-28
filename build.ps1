param([string]$Output, [switch]$Test, [switch]$Cli, [switch]$WithoutGameAssets)

$ErrorActionPreference = 'Stop'
if (-not $Output) {
    $Output = if ($Test) { Join-Path $env:TEMP 'GFDM-ChartEditor-Test.exe' }
        elseif ($Cli) { Join-Path $PSScriptRoot 'Gitadora-Customs-Cli.exe' }
        else { Join-Path $PSScriptRoot 'Gitadora-Customs-Studio.exe' }
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$sources = @('Editor.cs', 'EditorIfsAudio.cs', 'EditorNotesInfo.cs', 'EditorSoundBank.cs', 'SoundBank.cs', 'Sequence.cs', 'DtxImport.cs', 'DtxZip.cs', 'DtxAudio.cs', 'DtxAudioDecoder.cs', 'DrumSounds.cs', 'Timeline.cs', 'ChartPreview.cs', 'GameSkin.cs', 'NotesInfo.cs', 'PhraseTable.cs', 'PreviewClock.cs', 'ScrollSpeed.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$sources += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'shared') -Filter '*.cs' -File | ForEach-Object FullName
$references = @('WPF/WindowsBase.dll', 'WPF/PresentationCore.dll', 'WPF/PresentationFramework.dll',
    'System.Xaml.dll', 'System.Windows.Forms.dll', 'System.Xml.Linq.dll', 'System.Web.Extensions.dll',
    'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$sources += Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'Custom*.cs' -File | Where-Object { $_.Name -notlike '*Test.cs' } | ForEach-Object FullName
$resources = @('/resource:' + (Join-Path $PSScriptRoot 'Editor.xaml') + ',editor.xaml')
$resources += '/resource:' + (Join-Path $PSScriptRoot 'ToneClip.xaml') + ',toneclip.xaml'
foreach ($fontRegion in @('CN', 'TW', 'KR')) {
    $fontPath = Join-Path $PSScriptRoot ('vendor/fonts/SourceHanSans' + $fontRegion + '-Regular.otf')
    $font = Get-Item -LiteralPath $fontPath
    if ($font.Length -eq 0) { throw "Empty bundled font: $fontPath" }
    $resources += '/resource:' + $font.FullName + ',fonts.' + $font.Name
}
$resources += '/resource:' + (Join-Path $PSScriptRoot 'vendor/fonts/LICENSE.txt') + ',fonts.LICENSE.txt'
if (-not $WithoutGameAssets) {
    $titles = Join-Path $PSScriptRoot 'assets/full-titles.tsv'
    if (Test-Path -LiteralPath $titles) { $resources += '/resource:' + $titles + ',full-titles.tsv' }
    $resources += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'assets') -Recurse -File -Filter '*.png' |
        Where-Object { $_.Directory.Name -ne 'gf' -or $_.Name -notlike 'hit-*' } | Sort-Object FullName | ForEach-Object {
            '/resource:' + $_.FullName + ',skin.' + $_.Directory.Name + '.' + $_.Name
        }
    $drums = Join-Path $PSScriptRoot 'assets/audio/dmxg_dflt.va3'
    if (Test-Path -LiteralPath $drums) { $resources += '/resource:' + $drums + ',audio.dmxg_dflt.va3' }
}
foreach ($name in @('NVorbis', 'NLayer')) {
    $dll = Join-Path $PSScriptRoot "vendor/$name.dll"
    $references += '/reference:' + $dll
    $resources += '/resource:' + $dll + ",audio.$name.dll"
    $resources += '/resource:' + (Join-Path $PSScriptRoot "vendor/$name.LICENSE.txt") + ",audio.$name.LICENSE.txt"
}
$entry = @('/target:winexe', '/main:GfdmChartEditor.Program')
if ($Cli) { $entry = @('/target:exe', '/main:GfdmChartEditor.CustomCli') }
if ($Test) {
    $sources += @('Test.cs', 'ProjectTest.cs') | ForEach-Object { Join-Path $PSScriptRoot $_ }
    $sources += Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'Custom*Test.cs' -File | ForEach-Object FullName
    $entry = @('/target:exe', '/main:GfdmChartEditor.Test')
}
& $compiler /nologo /platform:x64 /optimize+ /codepage:65001 /warnaserror "/out:$Output" @entry @references @resources @sources
if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
Get-Item -LiteralPath $Output
