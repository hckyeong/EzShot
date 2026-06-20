# EzShot Runtime Prerequisites

Place these official runtime installers in this folder before building `EzShotSetup.exe`:

- `windowsdesktop-runtime-8.0-win-x64.exe`
- `WindowsAppRuntimeInstall-x64.exe`

The setup script runs them silently:

- .NET Desktop Runtime: `/install /quiet /norestart`
- Windows App Runtime: `--quiet`

These installers are external runtimes. They are installed by their own installers and are not copied into the EzShot app folder as private runtime DLLs.
