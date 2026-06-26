# FFmpeg Staging

EzShotSetup.exe does not bundle FFmpeg.

EzShotSetup.exe uses an online bootstrap script to install `BtbN.FFmpeg.LGPL.8.1` with winget when FFmpeg is missing.

The portable folder build copies the staged binary into:

`artifacts/publish/EzShot-win-x64-portable/tools/ffmpeg/ffmpeg.exe`

EzShot searches:

- app-local `tools\ffmpeg\ffmpeg.exe`
- `PATH`
- `C:\ffmpeg\bin\ffmpeg.exe`
- `%LOCALAPPDATA%\Microsoft\WinGet\Links\ffmpeg.exe`
- `%LOCALAPPDATA%\Microsoft\WindowsApps\ffmpeg.exe`

If you stage a local FFmpeg binary for verification, place it at:

`third_party/ffmpeg/bin/ffmpeg.exe`

The selected external or staged FFmpeg build must satisfy these checks:

- `ffmpeg -version` does not include `--enable-gpl`.
- `ffmpeg -version` does not include `--enable-nonfree`.
- `ffmpeg -encoders` includes `h264_mf`.
- `ffmpeg -filters` includes `palettegen`.
- `ffmpeg -filters` includes `paletteuse`.
- `licenses/ffmpeg-source-url.txt` contains the exact source archive URL matching the staged binary.
- `licenses/ffmpeg-source-sha256.txt` contains the SHA256 hash of that exact source archive.

Do not commit `ffmpeg.exe` unless the repository policy explicitly changes.
