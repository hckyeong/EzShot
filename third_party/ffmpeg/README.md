# FFmpeg Staging

EzShot installer builds expect an LGPL-compatible FFmpeg binary at:

`third_party/ffmpeg/bin/ffmpeg.exe`

The selected FFmpeg build must satisfy these checks:

- `ffmpeg -version` does not include `--enable-gpl`.
- `ffmpeg -version` does not include `--enable-nonfree`.
- `ffmpeg -encoders` includes `h264_mf`.
- `ffmpeg -filters` includes `palettegen`.
- `ffmpeg -filters` includes `paletteuse`.
- `licenses/ffmpeg-source-url.txt` contains the exact source archive URL matching the staged binary.
- `licenses/ffmpeg-source-sha256.txt` contains the SHA256 hash of that exact source archive.

Do not commit `ffmpeg.exe` unless the repository policy explicitly changes. Store the binary in this folder locally before running `scripts/Build-LightweightInstaller.ps1`.
