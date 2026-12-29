param([string]$Output, [switch]$Test, [switch]$Cli, [switch]$WithoutGameAssets)

$ErrorActionPreference = 'Stop'
if (-not $Output) {
    $Output = if ($Test) { Join-Path $env:TEMP 'GFDM-ChartEditor-Test.exe' }
        elseif ($Cli) { Join-Path $PSScriptRoot 'Gitadora-Customs-Cli.exe' }
        else { Join-Path $PSScriptRoot 'Gitadora-Customs-Studio.exe' }
}
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$compiler = Join-Path $framework 'csc.exe'
$includeUi = !$Cli -or $Test
$common = @('SoundBank.cs', 'Sequence.cs', 'DtxImport.cs', 'DtxZip.cs', 'DtxAudio.cs', 'DtxAudioDecoder.cs',
    'DrumSounds.cs', 'ChartPreview.cs', 'NotesInfo.cs', 'PhraseTable.cs')
$ui = @('Editor.cs', 'EditorIfsAudio.cs', 'EditorNotesInfo.cs', 'EditorSoundBank.cs', 'Timeline.cs',
    'GameSkin.cs', 'PreviewClock.cs', 'ScrollSpeed.cs')
if ($includeUi) { $common += $ui }
$sources = $common | ForEach-Object { Join-Path $PSScriptRoot $_ }
$sources += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'shared') -Filter '*.cs' -File |
    Where-Object { $includeUi -or $_.Name -ne 'WaveOutput.cs' } | ForEach-Object FullName
$references = @('WPF/WindowsBase.dll', 'WPF/PresentationCore.dll', 'WPF/PresentationFramework.dll',
    'System.Xaml.dll', 'System.Windows.Forms.dll', 'System.Xml.Linq.dll', 'System.Web.Extensions.dll',
    'System.IO.Compression.dll', 'System.IO.Compression.FileSystem.dll') | ForEach-Object { '/reference:' + (Join-Path $framework $_) }
$uiModules = @('CustomEmbeddedFonts.cs', 'CustomFolderPicker.cs', 'CustomGameXml.cs', 'CustomLocalization.cs',
    'CustomToneClip.cs', 'CustomToneWaveform.cs', 'CustomUserSettings.cs', 'CustomVolumeStatistics.cs')
$sources += Get-ChildItem -LiteralPath $PSScriptRoot -Filter 'Custom*.cs' -File | Where-Object {
    $_.Name -notlike '*Test.cs' -and ($includeUi -or
        ($_.Name -notlike '*Editor.cs' -and $_.Name -notlike '*Translations.cs' -and $_.Name -notin $uiModules))
} | ForEach-Object FullName
$resources = @()
if ($includeUi) {
    $resources += '/resource:' + (Join-Path $PSScriptRoot 'Editor.xaml') + ',editor.xaml'
    $resources += '/resource:' + (Join-Path $PSScriptRoot 'ToneClip.xaml') + ',toneclip.xaml'
    $resources += '/resource:' + (Join-Path $PSScriptRoot 'vendor/fonts/LICENSE.txt') + ',fonts.LICENSE.txt'
}
if ($includeUi -and !$WithoutGameAssets) {
    $titles = Join-Path $PSScriptRoot 'assets/full-titles.tsv'
    if (Test-Path -LiteralPath $titles) { $resources += '/resource:' + $titles + ',full-titles.tsv' }
    $resources += Get-ChildItem -LiteralPath (Join-Path $PSScriptRoot 'assets') -Recurse -File -Filter '*.png' |
        Where-Object { $_.Directory.Name -ne 'gf' -or $_.Name -notlike 'hit-*' } | Sort-Object FullName | ForEach-Object {
            '/resource:' + $_.FullName + ',skin.' + $_.Directory.Name + '.' + $_.Name
        }
}
if (!$WithoutGameAssets) {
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
function Write-StudioFontResource([string]$Source, [string]$Destination) {
    # Original SHA-256 followed by a raw DEFLATE stream. The cache key survives rebuilds.
    $inputFont = [IO.File]::OpenRead($Source)
    try {
        if (!$inputFont.Length) { throw "Empty bundled font: $Source" }
        $sha = [Security.Cryptography.SHA256]::Create()
        try { $hash = $sha.ComputeHash($inputFont) } finally { $sha.Dispose() }
        $inputFont.Position = 0
        $packed = [IO.File]::Create($Destination)
        try {
            $packed.Write($hash, 0, $hash.Length)
            $deflater = [IO.Compression.DeflateStream]::new($packed, [IO.Compression.CompressionLevel]::Optimal)
            try { $inputFont.CopyTo($deflater) } finally { $deflater.Dispose() }
        } finally { $packed.Dispose() }
    } finally { $inputFont.Dispose() }
}

$temporaryFonts = @()
try {
    if ($includeUi) {
        foreach ($region in @('CN', 'TW', 'KR')) {
            $fileName = "SourceHanSans$region-Regular.otf"
            $temporary = [IO.Path]::GetTempFileName()
            $temporaryFonts += $temporary
            Write-StudioFontResource -Source (Join-Path $PSScriptRoot "vendor/fonts/$fileName") -Destination $temporary
            $resources += "/resource:$temporary,fonts.$fileName.deflate"
        }
    }
    & $compiler /nologo /platform:x64 /optimize+ /codepage:65001 /warnaserror "/out:$Output" @entry @references @resources @sources
    if ($LASTEXITCODE -ne 0) { throw "Compilation failed ($LASTEXITCODE)." }
} finally {
    foreach ($temporary in $temporaryFonts) { Remove-Item -LiteralPath $temporary -Force }
}
Get-Item -LiteralPath $Output
