# GITADORA Customs Studio

GITADORA Customs Studio is a Windows x64 chart editor and packaging tool for GFDM and GITADORA. Edit drums (DM), guitar (GF) and bass on a scrolling timeline, preview notes with their sound banks, and export a song for the M32-007 Hook.

## Download

Download the [latest Windows x64 release](https://github.com/JamesLewisLiu/GITADORA-Customs-Studio/releases/latest), extract the ZIP to a writable folder and start `Gitadora-Customs-Studio.exe`. The archive also contains `Gitadora-Customs-Cli.exe` and the dependency licenses. The release includes SHA-256 checksums for the ZIP and both executables.

## Build and start

Use Windows x64 with .NET Framework 4.6.2 or later. Run the following in PowerShell from the repository root.

```powershell
& ./build.ps1
& ./Gitadora-Customs-Studio.exe
```

The editor opens a demo chart in Japanese on first launch. To switch to English, choose **Settings** just before the save or export button, select **English** in the first dropdown and save. The five choices are Japanese, English, Korean, Simplified Chinese and Traditional Chinese, in that order. The selection takes effect immediately.

Settings and their last valid backup live beside the executable in `settings.json` and `settings.json.bak`. To migrate from an older release, copy `%LOCALAPPDATA%/Gitadora-Customs-Studio/settings.json` into that directory. You can configure an original MDB for EDIT projects and a default Hook export root. In folder pickers, press Ctrl+L to type or paste a path.

A clean checkout uses built-in drawing and synthesized sounds. The default build embeds any optional local game assets you supply. Use `-WithoutGameAssets` to skip them. The bundled audio decoders and regional Source Han Sans fonts remain available. Japanese text uses Yu Gothic UI and English uses Arial. [Local assets](assets/README.md) | [Audio dependencies](vendor/README.md) | [Fonts](vendor/fonts/README.md)

## Start a project

| Starting point | Action |
| --- | --- |
| Blank song | Choose **New project** or Ctrl+N. Enter a title, instrument family, BPM, number of 4/4 measures and project folder. Use **Add difficulty** to create the first chart. You can set the target ID later. |
| DTX file or ZIP | Choose **Import DTX**. Select **Import as new project** or append to an open project. |
| DTX directory | Choose **Project > Import DTX folder**. Directory and ZIP imports use the same song and difficulty detection. |
| Studio project | Choose **Project > Open project folder** and select the directory containing `project.json`. |
| Original game song | Choose **Open SQ / IFS** or Ctrl+O. A standalone SQ2, SQ3 or original SEQ IFS opens an EDIT project with references to the original song. |
| Exported Hook song | Choose **Project > Open Hook package folder** or open its SEQ IFS, chart, report or metadata XML. |
| Classic charts | Choose **Shared library** and select a GFDM V4–V8 Shared or data directory. Browse by version, song ID or title. |

New projects default to the working directory. Studio suggests a numbered folder if the name is taken. Keep the project, its import source and the Hook export destination in separate locations.

### Import a song and append instruments

Studio groups difficulties by song, using chart filenames and `SET.def`. Choose a song if the input contains several. The source ID identifies the import, while the target ID determines the exported filenames and song records. A four-digit prefix on a ZIP filename can supply the initial song ID.

For separate drum and string archives, import the drum ZIP as a new project and append the guitar/bass ZIP. You can also combine the files in one folder if the title and artist match and the instrument sets are complementary. When an instrument and difficulty already exist, choose **Skip**, **Replace** or **Cancel**. Skip is the default. Studio retains unsaved edits, stores each new batch of source files separately and remaps conflicting sound IDs in the appended notes.

DTX import supports UTF-8, UTF-16 with a byte order mark and CP932. Resolve random branches before importing. The importer preserves simultaneous notes, five frets, OPEN, HOLD, upward Wailing, AUTO events, tempo changes and measure lengths. It converts chip positions to 300 ticks per second and 480 beat units per quarter note. If source grids differ, Studio can map note and HOLD times onto the project's shared beat grid. [DTX channel reference](https://github.com/fisyher/gitadora-customs/blob/be26e0d6a0151e655c2e19a99b23619cf7e728f0/plugins/dtx.py)

Audio lookup uses `#PATH_WAV` and the chart directory. Built-in support covers 16-bit PCM WAV, Ogg Vorbis, MP3 and KWD1 XA. For other codecs, put `ffmpeg.exe` beside Studio, add it to `PATH` or set `GFDM_DTX_FFMPEG` to its absolute path. Channel `01` triggers the backing at the authored times.

### Save, move and recover

Use **Save project** or Ctrl+S to write a revision. Studio keeps the previous valid revision and offers to recover a newer autosave when you reopen a project. To move a custom project, copy the whole directory, including source files, assets and revisions.

```text
<project>/
  project.json
  mdb.xml
  notes_info.xml
  phrase_address_list.xml
  d<id>.sq3 / g<id>.sq3
  m<id>_seq.ifs
  m<id>_bgm.ifs
  cover.png
  mv<id>.wmv
  assets/
  source/
  revisions/
```

The list shows a custom project with all optional media. Charts are created for the available instrument families. A blank project can contain placeholder media while you work. Set a positive target ID and provide a PNG cover before exporting a custom Hook package.

An EDIT project uses the original song ID and resources. Studio looks up the original track in the configured MDB first, then nearby metadata or a previously selected MDB. If needed, choose an XML, binary XML or IFS containing the MDB. Keep the original media accessible when moving an EDIT project. Studio preserves original availability and counts for unedited difficulty slots. When DTX data is appended, matching waveforms and mix settings reuse existing IDs. Only new sound banks or backing tracks require corresponding additional archives.

## Export and update Hook packages

Choose **Project > Project settings & ratings** to set the title, artist, target ID, difficulty levels, export delay, preview, cover and EV2 data. Choose **Project > Export Hook package**, confirm the type available for your project, and select an output root. Studio creates `customs/<target-id>/` and rejects an existing destination. Five-digit IDs such as `20000` are supported.

| Output | Custom package | EDIT package |
| --- | --- | --- |
| Charts | SQ3 members inside `m<id>_seq.ifs` only | Standalone `d<id>.sq3` or `g<id>.sq3` |
| Sound and backing | VA3 in SEQ IFS, backing mixes and previews in `m<id>_bgm.ifs` | Original game resources plus any added banks or backing |
| Cover and video | `cover.png` and an optional validated `mv<id>.wmv` | Original game artwork and video settings |
| Metadata | Single-song MDB, Notes and Phrase XML, plus `export-report.json` | The same metadata files and report |

The Hook merges the song into the game catalog. The English export report lists warnings, the selected layout, media status and SHA-256 digests. Absolute source paths in the report are shortened to filenames. When sound references are missing, choose **Yes** to accept them for this export, **No** to repair the missing sounds or **Cancel** to stop. The report records accepted references.

To correct an exported song, open its package and choose **Save Hook package** or Ctrl+S. Studio updates the charts, metadata and report in place, recounts notes and backs up the previous package in `.studio-hook-backups` outside the scanned `customs` directory. If the package changes on disk during editing, reopen it before saving.

New custom packages use the SEQ IFS as the chart source. Legacy packages can contain both a standalone and an archived chart. Studio reads the valid standalone copy first in that layout and synchronizes the copies on save. To create a separate chart from a local project, use **Project > Export standalone SQ3**.

### Backing and video

Studio preserves separate backing tracks for each instrument. It reuses matching mixes that omit one instrument and reconstructs other combinations by subtracting rendered keysound stems. Preview the result, or supply a clean common backing track for greater control over the mix.

DTX projects retain the source video and initially select a game theme from `tm0000–0013`, `tm0020–0030` or `tm0033`. The selected ID persists with `xg_movie_disp_type=4`. To supply a dedicated video, choose **Validate and attach WMV** and provide an ASF/WMV file with WVC1 video plus `ffprobe.exe`. A successful validation switches the movie fields to `0/-1` and includes the WMV in the export.

For DTX projects, the M32-007 default `first_ver` is `30 29` in GF/DM order. An EDIT project takes version and video information from the original MDB.

## Edit notes

Guitar and bass scroll upward toward the top judgment line. Drums scroll downward. Yellow horizontal lines mark measures. Use the wheel, middle-button drag or scrollbar to move through the chart. At 1/32 snap, seven subdivisions appear between adjacent beats.

| Action | Control |
| --- | --- |
| Select or move | Press V. Drag vertically to change time or drag a drum note horizontally to change lanes. Alt-click cycles overlapping notes. |
| Place notes | Press N. Click empty space for a note or drag across lanes for a chord. Shift-click adds a fret to a chord. Esc cancels the drag. |
| Edit HOLD | On SQ3 guitar or bass, drag vertically from empty space to place a HOLD. To resize one, click its head twice quickly and drag on the second press. Vertical dragging from empty space cancels drum placement. |
| Place OPEN | Triple-click a guitar or bass note head, or use **Place OPEN (release all frets)**. Release all frets and strum. |
| Set Wailing | Click the side lane at a note. M32 cycles through up, down and off. XG2 adds forward before off. SQ2 toggles Wailing. |
| Edit properties | Select a note, edit its time, frets or lane, sound ID, level, time limit, HOLD duration or Wailing, then choose **Apply**. Use **Show automatic sound lane** for AUTO events. |
| Copy or remove | **Copy** duplicates the selection at the playhead. Delete removes it. |
| Undo or redo | Ctrl+Z undoes a change. Ctrl+Y or Ctrl+Shift+Z redoes it. |
| Add a difficulty | **Add difficulty** starts an empty chart. **Copy to new difficulty** copies the current instrument's notes, AUTO, HOLD and Wailing events to a free slot. |

**Music ID** updates the selected song. For standalone charts opened together, changing the ID updates matching drum, guitar and bass charts as a group.

### Playback

**Autoplay** or Shift+Space renders the edited chart and follows the audio clock. **Play backing** or Space plays the selected accompaniment. **Import audio** can attach a BMP BIN, a 16-bit PCM WAV, or a song's BGM and SEQ IFS archives. With matching filenames in the same folder, selecting one archive also locates its companion and the `_seq-p0.ifs` split. MP3, WMA and M4A are available for backing preview.

The editor updates on Windows composition frames and reports the measured frame rate during playback. A display running at 120 Hz or higher can show the high-refresh preview. **SPEED** and F1/F2 change scrolling speed independently of audio tempo. Each instrument family has a separate speed table. Changes during playback transition over 16 game update steps. Choose **Zoom** to return to the editing view after pausing. [WPF rendering](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/graphics-multimedia/how-to-render-on-a-per-frame-interval-using-compositiontarget) | [Game speed options](https://p.eagate.573.jp/game/gfdm/gitadora_galaxywave_delta/s/howto/option.html)

### Sound banks and volume

Enter a decimal or `0x` hexadecimal **Sound ID** and click its label to preview the sound. New notes use the entered ID until you clear it. DTX `#WAVxx` identifiers use base 36 and appear as decimal IDs in the editor. The **Sound bank** window can search a VA3 by ID or name, preview samples, export WAV files and assign IDs. Missing playable sounds can use the bundled default drum samples or synthesized preview sounds. The status bar reports missing AUTO sounds.

Adjust bank volume and pan, or replace a sample with mono or stereo 16-bit PCM WAV. Studio encodes replacement audio as ADPCM, keeps the ID and clears the old loop points. Use **Save VA3 as** to export a separate bank.

Choose **Sound bank > Create sound from audio** and open a WAV, OGG, MP3, XA or BMP BIN file. Select **Entire audio file** to use the complete recording or **Select a clip** to choose a range on the waveform.

- Click to set the start, drag to select, or adjust either edge. Scroll to zoom, middle-drag to pan, and use **Zoom to selection** for close edits. With the waveform focused, the arrow keys move the range by one sample frame. Shift+arrow adjusts its length.
- Preview the selection with Space, then choose **Add new sound**. Review the suggested free ID, name and volume (0–127). For clips, enter the start and length in seconds or refine the selection on the waveform. **Keep sampling after saving** advances to the next range in the same recording.
- **Save** adds the sound to the current instrument bank. Use **Use in note** to fill the note ID, then apply the edit or place a new note. Press Ctrl+S to save the project or Hook package. For a standalone bank, use **Save VA3 as**.

Sound IDs can be decimal or hexadecimal, from 1 to 65519. VA3 names use CP932 and are limited to 31 bytes. The input file limit is 128 MiB and the resulting VA3 must fit in 64 MiB. EDIT projects include the bank of the instrument that received the new sound.

- **Track volume** applies a fixed level, a percentage from 0 to 400%, or an offset. Select a lane, all playable lanes or AUTO, then choose the current difficulty or all difficulties of that instrument. For an offset, enter a nonnegative integer and choose **Add** or **Subtract**. Preview the result and limit counts before applying. One undo restores the batch.
- **Sound volume statistics** counts each distinct note level. **Lane summary** combines sounds on the same lane. **Sound details** separates sound IDs. Filter by scope, instrument, lane, name or ID, and include or exclude AUTO. Sort by clicking column headers and copy selected rows with Ctrl+C. The table includes unsaved edits and shows Hook levels as value × count.

SQ3 levels range from 0 to 127. SQ2 supports 0 to 255. Studio shows out-of-range native SQ3 values so they can be corrected before playback or export.

DTX `#VOLUME` and `#WAVVOL` set the VA3 base level to `round(127 × sqrt(percent / 100))`. Imported notes start at 127. The native amplitude factor is `(effectiveBankLevel / 127)² × (noteLevel / 127)²` for drums, guitar, bass and AUTO. Backing percentages remain linear.

Studio upgrades old linear DTX note levels in memory when a project opens. Saving records the migration once in `DtxVolumeEncoding`. In mixed projects, only DTX slots are migrated. When adding new sounds to a legacy bank, Studio converts its base levels and loop offsets while retaining the existing sample data, pan, IDs and aliases.

## Phrase and XML editing

On an SQ3 chart, open **Phrase** to see the current section. Studio looks for `phrase_address_list.xml` beside the chart and under `data/product/xml`. Use **Load XML** to attach a single-song record or a full table manually. Click a section or timeline marker to jump to its start, or choose **Previous** and **Next**.

In **Edit Phrase**, click the progress bar to add a divider. Drag it or enter its exact start in milliseconds. You can also remove dividers and choose a type. Confirm provisional sections once you have checked them.

| Type ID | Name |
| --- | --- |
| 1 | Intro |
| 2–8 | Phrase A through G |
| 9–11 | Special |
| 12–14 | Solo |
| 15 | Outro |

A song has up to 16 `addressN` / `typeN` pairs. Each address marks a start. Types may repeat, and existing codes in the range 0–255 are retained. Studio saves the original milliseconds and applies the project delay at export. Display positions use integer ticks at 300 Hz. For example, 11,803 ms maps to tick 3,540, or 11.800 seconds. The last section extends to the end of the chart.

The **Project** menu edits three XML files. Studio can load one song record or find the target or source ID in a full table. Project saves include the XML in the revision.

- `mdb.xml` holds song metadata, ratings, availability and movie fields. The title, artist and ratings also appear in project settings.
- `notes_info.xml` records playable notes by difficulty. **Note counts** previews the totals, exports a single record or merges it into an existing table while preserving unrelated songs and difficulty slots. Drum counts use the game's lane numbers. A guitar or bass chord counts as one note, with each fret also tallied. OPEN has its own count. Hook export checks totals and per-lane counts against the final charts.
- `phrase_address_list.xml` stores the section starts and numeric type IDs used by the Phrase editor.

Opening a standalone XML outside a project or Hook package brings up the XML workbench. You can edit a single record or select a song in an original table and save a copy with the other records intact.

## Command line

The CLI runs independently of the desktop executable. It shares the chart, archive and audio code and omits the editor UI, fonts and artwork. Build it from the repository root and substitute your own source filenames. For a multi-song input, choose the zero-based index printed by `project-songs`.

```powershell
& ./build.ps1 -Cli -WithoutGameAssets
$cli = './Gitadora-Customs-Cli.exe'
& $cli help
& $cli project-songs ./drums.zip
& $cli project-import ./drums.zip ./song-project --song 0 --source-id 1318 --target-id 20000
& $cli project-append ./song-project ./guitar-and-bass.zip
& $cli project-export ./song-project ./delivery --mode custom
```

The import and append commands accept a ZIP, a DTX file or a directory. Append skips conflicts by default. Use `--replace` to overwrite conflicting slots. Both append and export accept `--recover` to use the autosave. The export mode defaults to the project's type. Use `--mode edit` for an EDIT project.

Use `project-repair PROJECT WAV_ID AUDIO` to supply a missing sound, or `--accept-missing` on export to accept outstanding references once. Use `project-video PROJECT VIDEO.wmv FFPROBE.exe` to validate a dedicated movie.

### M32-007 ZIP packages and installation previews

**Packages & tools** builds a ZIP from the current song or a set of DTX files and `SET.def`. The ZIP contains `package.json`, SQ3 charts, VA3 banks, five BGM variants, selection previews and EV2. The mixer uses the highest difficulty of each instrument to render its keysound stem. The manifest records missing assets and provisional ratings in `studio_warnings`.

Use `path::LEVEL` or `path::PART:LEVEL` to choose an existing SQ3 chart or assign a DTX chart to a difficulty. Parts are `drum`, `guitar` and `bass`. Levels are `NOV`, `BSC`, `ADV`, `EXT` and `MAS`. Combined sources must share a BPM and measure grid. For a renamed song, pass the original package ID with `--unique-id`.

Set `$gameRoot` to an M32-007 installation or its `contents` directory. Staging accepts IDs 1–9999 and writes to a new directory outside the game tree.

```powershell
& $cli package ./m9009.zip 9009 './mix-ext.dtx::EXT' --rating drum:EXT=520
& $cli stage add ./m9009.zip $gameRoot ./stage-9009
& $cli stage rollback ./stage-9009 ./rollback-9009
& $cli convert ./mix-ext.dtx ./d9009.sq3 --part drum --music-id 9009
& $cli render ./d9009.sq3 ./preview.wav --part drum --level EXT
```

The staging plan lists operations and SHA-256 digests in `plan.json`. Studio stores a digest of the game directory so rollback can reject destinations inside it without publishing the local path. Older plans that specify `game_root` remain readable. Candidate files go in `apply/` and originals in `rollback/`. Updates and removals check `studio-custom-NNNN.json` to identify the package. Staging validates the M32 model and Delta catalog schema. See [format compatibility](COMPATIBILITY.md).

## Formats and verification

Every push to `main` builds the Windows x64 editor and CLI, runs the Hook, EDIT, append and audio checks, then publishes a numbered release. You can also start the [release workflow](https://github.com/JamesLewisLiu/GITADORA-Customs-Studio/actions/workflows/release.yml) manually on `main`. To reproduce the build locally, run `./build-release.ps1 -Output ./out/release` with a fresh output directory.

SQ2 uses three frets, six drum lanes and 300 ticks per second. SQ3 uses five frets, nine drum lanes and the timing scales stored in each block. Moving or inserting a note updates its beat position. HOLD length and sound duration are separate. Native chart writes preserve timing blocks, other difficulties, unknown events, unmodified fields and the original play boundaries. SQ3 ENJOY blocks are retained as raw data. [SQ2 reference](https://github.com/fisyher/gitadora-customs/blob/be26e0d6a0151e655c2e19a99b23619cf7e728f0/plugins/sq2.py) | [SQ3 reference](https://github.com/fisyher/gitadora-customs/blob/be26e0d6a0151e655c2e19a99b23619cf7e728f0/plugins/sq3.py)

To run the generated DTX and WAV fixture checks, use `verify-customs.ps1`. Supply `-GameRoot $gameRoot` to include staging and rollback. The editor suite also requires the optional local sprites and default drum bank. It can accept chart files, SEQ archives and GFDM Shared/data directories as additional arguments.

```powershell
& ./verify-customs.ps1
$test = Join-Path $env:TEMP 'GFDM-ChartEditor-Test.exe'
& ./build.ps1 -Test -Output $test
& $test --skip-media
```

Historical checks covered byte-for-byte round trips and edits on 18 charts, including V4–V7 song 1442, V8 song 1814, M32-006 song 3004, M32-007 songs 0015 and 3009, and split archive song 1433. They exercised both scroll directions, 1/32 snap, native graphics, synthesized previews, VA3 and backing playback, seeking, pause/resume and rerendering after edits. On M32-007 song 0015, shifting a HOLD by 60 ticks moved its interval from 31.800–35.200 s to 32.000–35.400 s. In-game song selection and full gameplay still require separate validation.
