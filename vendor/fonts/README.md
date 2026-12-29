# Source Han Sans

Studio embeds Adobe's unmodified static Regular regional subset fonts under the SIL Open Font License 1.1. The full copyright and license are in [LICENSE.txt](LICENSE.txt), also embedded in the executable. WPF supplies bold simulation for bold interface text.

The fonts come from the [Adobe Source Han Sans repository](https://github.com/adobe-fonts/source-han-sans) at release revision [`a4f7cf94edfb9d7ffbdfc4841de276358bd7e0f2`](https://github.com/adobe-fonts/source-han-sans/tree/a4f7cf94edfb9d7ffbdfc4841de276358bd7e0f2).

| File / upstream path | Family | Official Git blob SHA-1 |
|---|---|---|
| `SubsetOTF/CN/SourceHanSansCN-Regular.otf` | Source Han Sans CN | `5e6605995d5cbc432c4273f566a5f2b8c376c682` |
| `SubsetOTF/TW/SourceHanSansTW-Regular.otf` | Source Han Sans TW | `788ceee86f8eddaeb2456dd1ef3791eff3a4ca0b` |
| `SubsetOTF/KR/SourceHanSansKR-Regular.otf` | Source Han Sans KR | `35c9fd399a72c1e9d8f52b36e024bc0f8916f51f` |

The editor and its test build embed each font as a separate lossless DEFLATE stream, including when built with `-WithoutGameAssets`. The CLI omits the desktop font resources. Studio verifies the SHA-256 of each required cached font under `%LOCALAPPDATA%/Gitadora-Customs-Studio/fonts/<SHA-256>/`. It decompresses a missing or damaged font to a temporary file, verifies the original bytes, then replaces the cache entry. Existing verified copies are reused across upgrades. WPF loads the fonts directly. Japanese uses Yu Gothic UI and English uses Arial, with CJK fallback for mixed-language song data.
