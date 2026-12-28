# Format compatibility

Studio uses the GFDM chart editor's WPF interface and C# sequence model. The editor and CLI share their conversion and packaging code. The [gitadora-customs reference revision](https://github.com/fisyher/gitadora-customs/tree/be26e0d6a0151e655c2e19a99b23619cf7e728f0) documents the upstream formats.

| Area | Studio support | Limits |
| --- | --- | --- |
| DTX, SQ2, SQ3, JSON and WAV | Open, filter by instrument and difficulty, convert, assign song IDs, export DTX with audio, render WAV | Lossy conversions require an explicit choice. DTX export only distinguishes upward Wailing. |
| DSQ and GSQ | Read DSQ 0, 05, 1, 15, 2 and GSQ 1, 15, 2, 3. Specify headerless formats with `--input-format`. | Beat positions are inferred from timing markers. Supply `--legacy-bpm` when they are missing. Legacy coverage uses synthetic fixtures. |
| DTX cleanup and batch import | Resolve WAV references, read SET definitions, assign instruments and difficulties and build packages | Resolve random branches before import. Check the diagnostics for unavailable audio. |
| BGM | Generate five mixes and extract instrument stems from BGM folders or IFS archives | Phase separation depends on alignment, gain and compression. |
| VA3, VAS, VA2, WAV, BMP and AT3 | Pack, extract and edit VA3, extract VAS and VA2, convert WAV and BMP, use an external [vgmstream CLI](https://github.com/vgmstream/vgmstream) for AT3 | VAS supports PSX ADPCM and FRE. Set BMP loops explicitly. WAV loop metadata does not round-trip. |
| Archives | Pack and extract IFS, extract FCN | The editor can read adjacent split SEQ archives together. General extraction reads the specified file. |
| XML and events | Read and write text and binary XML, edit EV2 song IDs, remap matching bonus notes and preview catalog changes | Use single-song records for Hook packages and full tables for staged updates. |
| Images and packages | PNG covers, TXDT, TDXT and TEXBIN, song ZIPs and M32-007 installation previews with rollback plans | RGB and RGBA textures can be edited. Other texture formats can be preserved as raw TEX entries. Staging writes candidate files to a separate directory. |

See the [texture format reference](https://github.com/littlecxm/gitadora-textool/tree/fb55c4b813994fb46edecef358319432c17fe072), [audio decoder licenses](vendor/README.md) and [font license](vendor/fonts/LICENSE.txt).
