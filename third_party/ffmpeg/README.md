# FFmpeg Staging

EzShot installer builds expect an LGPL-compatible FFmpeg binary at:

`third_party/ffmpeg/bin/ffmpeg.exe`

The selected FFmpeg build must satisfy these checks:

- `ffmpeg -version` does not include `--enable-gpl`.
- `ffmpeg -version` does not include `--enable-nonfree`.
- `ffmpeg -encoders` includes `h264_mf`.
- `ffmpeg -filters` includes `palettegen`.
- `ffmpeg -filters` includes `paletteuse`.

Do not commit `ffmpeg.exe` unless the repository policy explicitly changes. Store the binary in this folder locally before running `scripts/Build-LightweightInstaller.ps1`.
