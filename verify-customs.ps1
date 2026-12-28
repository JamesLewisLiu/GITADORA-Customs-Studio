param([string]$GameRoot, [string]$Output)

$ErrorActionPreference = 'Stop'
if (-not $Output) { $Output = Join-Path $env:TEMP ("gitadora-studio-" + [Guid]::NewGuid().ToString('N')) }
$Output = [IO.Path]::GetFullPath($Output)
if (Test-Path -LiteralPath $Output) { throw "Use a new output directory." }
$null = New-Item -ItemType Directory -Path $Output
$cli = Join-Path $Output 'Gitadora-Customs-Cli.exe'
& "$PSScriptRoot/build.ps1" -Cli -WithoutGameAssets -Output $cli | Out-Null
function Invoke-Studio {
    & $cli @args
    if ($LASTEXITCODE -ne 0) { throw "Command failed: $($args[0])" }
}
function Write-Tone($file, $frames, $frequency) {
    $writer = [IO.BinaryWriter]::new([IO.File]::Create($file))
    try {
        $writer.Write([byte[]][Text.Encoding]::ASCII.GetBytes('RIFF'))
        $writer.Write([int](36 + 2 * $frames))
        $writer.Write([byte[]][Text.Encoding]::ASCII.GetBytes('WAVEfmt '))
        $writer.Write([int]16)
        $writer.Write([int16]1)
        $writer.Write([int16]1)
        $writer.Write([int]48000)
        $writer.Write([int]96000)
        $writer.Write([int16]2)
        $writer.Write([int16]16)
        $writer.Write([byte[]][Text.Encoding]::ASCII.GetBytes('data'))
        $writer.Write([int](2 * $frames))
        for ($i = 0; $i -lt $frames; $i++) { $writer.Write([int16](8500 * [Math]::Sin($i * $frequency * 2 * [Math]::PI / 48000))) }
    } finally { $writer.Dispose() }
}
Write-Tone "$Output/back.wav" 96000 220
Write-Tone "$Output/drum.wav" 7200 100
Write-Tone "$Output/guitar.wav" 12000 660
Write-Tone "$Output/bass.wav" 11000 150
$editorFixture = @'
#TITLE Studio fixture
#ARTIST Synthetic audio
#DLEVEL 38
#GLEVEL 50
#BLEVEL 49
#BPM 120
#WAV01 back.wav
#WAV02 drum.wav
#WAV03 guitar.wav
#WAV04 bass.wav
#00001:01
#00012:00020002
#00024:00030000
#00028:00010000
#0002A:00000100
#000A4:00000004
#00102:0.75
#00111:02
'@
[IO.File]::WriteAllText("$Output/mixed-ext.dtx", $editorFixture)
[IO.File]::WriteAllText("$Output/mixed-bsc.dtx", $editorFixture.Replace('#DLEVEL 38', '#DLEVEL 20').Replace('#00012:00020002', '#00012:02000000'))
Invoke-Studio package "$Output/m9009.zip" 9009 "$Output/mixed-ext.dtx::EXT" "$Output/mixed-bsc.dtx::BSC"
Invoke-Studio convert "$Output/mixed-ext.dtx" "$Output/chart.json" --part guitar
Invoke-Studio convert "$Output/chart.json" "$Output/chart.sq3"
Invoke-Studio convert "$Output/mixed-ext.dtx" "$Output/d9009.sq3" --part drum --music-id 9009
Invoke-Studio render "$Output/d9009.sq3" "$Output/render.wav"
Invoke-Studio clean-dtx "$Output/mixed-ext.dtx" "$Output/cleaned.dtx"
Invoke-Studio bmp-encode "$Output/back.wav" "$Output/sample.bin"
Invoke-Studio bmp-decode "$Output/sample.bin" "$Output/sample.wav"
$testZip = [IO.Compression.ZipFile]::OpenRead("$Output/m9009.zip")
try {
    $reader = [IO.StreamReader]::new($testZip.GetEntry('package.json').Open())
    try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
    if ($manifest.music_id -ne 9009 -or $manifest.difficulty.drum.basic -ne 200 -or $manifest.difficulty.drum.extreme -ne 380) {
        throw "DTX mapping or manifest mismatch."
    }
    $hashes = @($manifest.files.bgm.PSObject.Properties | ForEach-Object {
        $entry = $testZip.GetEntry($_.Value)
        $stream = $entry.Open()
        try { (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
    } | Sort-Object -Unique)
    if ($hashes.Count -ne 5) { throw "Expected five distinct BGM variants for the three-instrument fixture." }
} finally { $testZip.Dispose() }
if ($GameRoot) {
    Invoke-Studio stage add "$Output/m9009.zip" $GameRoot "$Output/stage"
    Invoke-Studio stage rollback "$Output/stage" "$Output/rollback"
    $plan = Get-Content -LiteralPath "$Output/stage/plan.json" -Raw | ConvertFrom-Json
    foreach ($change in $plan.changes | Where-Object input_sha256) {
        $file = Join-Path "$Output/rollback/apply" $change.path
        if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $change.input_sha256) { throw "Rollback SHA does not match." }
    }
    Invoke-Studio unpack "$Output/stage/apply/data/ifs_pack/d900/m9009_seq.ifs" "$Output/unpacked"
    Invoke-Studio xml-decode "$Output/unpacked/event9009.ev2" "$Output/bonus.xml"
    $event = [xml](Get-Content -LiteralPath "$Output/bonus.xml" -Raw)
    if ($event.xg_eventdata.music.musicid.'#text' -ne '9009') { throw "EV2 ID mismatch." }
    $notesPath = "$Output/stage/apply/data/product/xml/notes_info.xml"
    if ([IO.File]::ReadAllBytes($notesPath)[0] -eq 160) {
        Invoke-Studio xml-decode $notesPath "$Output/notes_info.xml"
        $notesPath = "$Output/notes_info.xml"
    }
    $notes = [xml](Get-Content -LiteralPath $notesPath -Raw)
    $drum = $notes.SelectSingleNode('/seq_xg/seq_info[music_id="9009"]/dm/diff_level3')
    if ($null -eq $drum -or $drum.notes_nr.'#text' -ne '3' -or $drum.pad.'#text' -ne '1 2 0 0 0 0 0 0 0') {
        throw "Staged drum counts must follow native SQ3 lane IDs."
    }
}
Write-Output "Verified Studio fixture: $Output"
