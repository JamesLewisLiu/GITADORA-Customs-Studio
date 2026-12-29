# Optional local assets

Studio can draw its own lanes and use synthesized preview sounds. To include local artwork and drum samples, place the following files under `assets/` and rebuild with `build.ps1`.

| Path | Contents |
| --- | --- |
| `gf/` | Guitar and bass lane artwork, fret indicators and Wailing icons |
| `dm/` | Drum panel and pad icons |
| `sq2/`, `sq3/` | Basic note and lane-header PNGs for each chart format |
| `audio/dmxg_dflt.va3` | Default drum sounds |
| `full-titles.tsv` | Optional song titles for the Shared library |

To regenerate the basic SQ2 and SQ3 sprites, run the following from the repository root. Set `$sharedRoot` to a GFDM Shared or data directory and `$modernRoot` to the GITADORA directory containing `data/product/afp`.

```powershell
& .\export-skin.ps1 -Shared $sharedRoot -Modern $modernRoot -ClassicVersion 8
& .\build.ps1
```

The extractor writes PNGs to `sq2/` and `sq3/`. The example uses the V8 Shared texture `tex_gf_game2.bin` and modern PXET textures. The additional M32-007 lane graphics come from `afp_game_gf_10.ifs` and `afp_game_dm_10.ifs`. The original up/down Wailing notes came from `afp_skn_nts_gf100.ifs.bak`, and the three direction indicators came from the GF lane archive.

Use **Change note skin** to select local sprites at runtime. The `-WithoutGameAssets` build switch skips the optional artwork, default drums and title list. The editor includes the [bundled fonts](../vendor/fonts/README.md). Both executables include the [audio decoders](../vendor/README.md). The CLI can also embed the optional default drum bank for rendering.
