param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$logPath = Join-Path $env:TEMP 'EzShotDependencyUninstall.log'

function Write-UninstallLog([string] $Message) {
    $timestamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "[$timestamp] $Message" | Add-Content -LiteralPath $logPath -Encoding UTF8
}

function Invoke-WingetUninstall([string] $PackageId, [string] $DisplayName) {
    $wingetCommand = Get-Command 'winget.exe' -ErrorAction SilentlyContinue
    if ($null -eq $wingetCommand) {
        Write-UninstallLog "winget.exe was not found. Skipped $DisplayName."
        return
    }

    $arguments = @(
        'uninstall',
        '--id',
        $PackageId,
        '-e',
        '--silent',
        '--disable-interactivity',
        '--accept-source-agreements',
        '--source',
        'winget'
    )

    try {
        Write-UninstallLog "$DisplayName uninstall started."
        $process = Start-Process -FilePath $wingetCommand.Source -ArgumentList $arguments -WindowStyle Hidden -PassThru
        $process.WaitForExit()
        Write-UninstallLog "$DisplayName uninstall completed. Exit code: $($process.ExitCode)"
    }
    catch {
        Write-UninstallLog "$DisplayName uninstall failed. $($_.Exception.Message)"
    }
}

function Convert-UninstallStringToSilentArguments([string] $UninstallString) {
    $productCodeMatch = [regex]::Match($UninstallString, '\{[0-9A-Fa-f\-]{36}\}')
    if ($productCodeMatch.Success -and $UninstallString -match 'MsiExec(\.exe)?') {
        return @{
            FilePath = "$env:SystemRoot\System32\msiexec.exe"
            Arguments = "/x $($productCodeMatch.Value) /qn /norestart"
        }
    }

    $quotedMatch = [regex]::Match($UninstallString, '^"([^"]+)"\s*(.*)$')
    if ($quotedMatch.Success) {
        return @{
            FilePath = $quotedMatch.Groups[1].Value
            Arguments = ($quotedMatch.Groups[2].Value + ' /quiet /norestart').Trim()
        }
    }

    $firstSpace = $UninstallString.IndexOf(' ')
    if ($firstSpace -gt 0) {
        return @{
            FilePath = $UninstallString.Substring(0, $firstSpace)
            Arguments = ($UninstallString.Substring($firstSpace + 1) + ' /quiet /norestart').Trim()
        }
    }

    return @{
        FilePath = $UninstallString
        Arguments = '/quiet /norestart'
    }
}

function Invoke-RegistryUninstallByDisplayNamePattern([string] $DisplayNamePattern, [string] $DisplayName) {
    $registryRoots = @(
        'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*',
        'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
    )

    foreach ($registryRoot in $registryRoots) {
        $entries = Get-ItemProperty -Path $registryRoot -ErrorAction SilentlyContinue |
            Where-Object { $_.DisplayName -like $DisplayNamePattern }

        foreach ($entry in $entries) {
            $uninstallCommand = if (-not [string]::IsNullOrWhiteSpace($entry.QuietUninstallString)) {
                $entry.QuietUninstallString
            }
            else {
                $entry.UninstallString
            }

            if ([string]::IsNullOrWhiteSpace($uninstallCommand)) {
                Write-UninstallLog "$DisplayName registry entry has no uninstall command: $($entry.DisplayName)"
                continue
            }

            try {
                $command = Convert-UninstallStringToSilentArguments -UninstallString $uninstallCommand
                Write-UninstallLog "$DisplayName registry uninstall started: $($entry.DisplayName)"
                $process = Start-Process -FilePath $command.FilePath -ArgumentList $command.Arguments -WindowStyle Hidden -PassThru
                $process.WaitForExit()
                Write-UninstallLog "$DisplayName registry uninstall completed. Exit code: $($process.ExitCode)"
            }
            catch {
                Write-UninstallLog "$DisplayName registry uninstall failed: $($entry.DisplayName). $($_.Exception.Message)"
            }
        }
    }
}

function Invoke-WindowsAppRuntimePackageUninstall() {
    try {
        $packages = Get-AppxPackage -AllUsers -Name 'Microsoft.WindowsAppRuntime.1.8' -ErrorAction SilentlyContinue
        foreach ($package in $packages) {
            try {
                Write-UninstallLog "Windows App Runtime 1.8 Appx uninstall started: $($package.PackageFullName)"
                Remove-AppxPackage -Package $package.PackageFullName -AllUsers -ErrorAction Stop
                Write-UninstallLog "Windows App Runtime 1.8 Appx uninstall completed: $($package.PackageFullName)"
            }
            catch {
                Write-UninstallLog "Windows App Runtime 1.8 Appx uninstall failed: $($package.PackageFullName). $($_.Exception.Message)"
            }
        }
    }
    catch {
        Write-UninstallLog "Windows App Runtime 1.8 Appx lookup failed. $($_.Exception.Message)"
    }
}

Set-Content -LiteralPath $logPath -Value 'EzShot dependency uninstall started.' -Encoding UTF8

Invoke-WingetUninstall -PackageId 'BtbN.FFmpeg.LGPL.8.1' -DisplayName 'FFmpeg LGPL'
Invoke-WingetUninstall -PackageId 'Microsoft.WindowsAppRuntime.1.8' -DisplayName 'Windows App Runtime 1.8'
Invoke-WingetUninstall -PackageId 'Microsoft.DotNet.DesktopRuntime.8' -DisplayName '.NET Desktop Runtime 8'
Invoke-WindowsAppRuntimePackageUninstall
Invoke-RegistryUninstallByDisplayNamePattern -DisplayNamePattern 'Microsoft Windows Desktop Runtime - 8.*(x64)*' -DisplayName '.NET Desktop Runtime 8'

Write-UninstallLog 'EzShot dependency uninstall completed.'
