# EzShot Runtime Prerequisites

EzShotSetup.exe bundles the official runtime installers in this folder:

- `windowsdesktop-runtime-8.0-win-x64.exe`
- `WindowsAppRuntimeInstall-x64.exe`

The setup bootstrap runs these local installers only when the matching runtime is missing.
It does not download .NET Desktop Runtime or Windows App Runtime during installation.

FFmpeg is intentionally not bundled here. EzShot installs LGPL FFmpeg externally with winget during setup when a usable FFmpeg is not already available.
