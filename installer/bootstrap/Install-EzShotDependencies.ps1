param()

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$logPath = Join-Path $env:TEMP 'EzShotBootstrap.log'
$downloadTimeoutSeconds = 600
$installTimeoutSeconds = 900
$script:progressForm = $null
$script:progressStatusLabel = $null
$script:progressPercentLabel = $null
$script:progressBar = $null

function Write-BootstrapLog([string] $Message) {
    $timestamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss'
    "[$timestamp] $Message" | Add-Content -LiteralPath $logPath -Encoding UTF8
}

function New-UiText([int[]] $CodePoints) {
    return -join ($CodePoints | ForEach-Object { [char]$_ })
}

$script:UiText = @{
    Title = New-UiText @(0x0045, 0x007A, 0x0053, 0x0068, 0x006F, 0x0074, 0x0020, 0xD544, 0xC218, 0x0020, 0xAD6C, 0xC131, 0x0020, 0xC694, 0xC18C, 0x0020, 0xC124, 0xCE58)
    Initial = New-UiText @(0xD544, 0xC218, 0x0020, 0xAD6C, 0xC131, 0x0020, 0xC694, 0xC18C, 0x0020, 0xD655, 0xC778, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    DotNetCheck = New-UiText @(0x002E, 0x004E, 0x0045, 0x0054, 0x0020, 0x0044, 0x0065, 0x0073, 0x006B, 0x0074, 0x006F, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xD655, 0xC778, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    DotNetDownload = New-UiText @(0x002E, 0x004E, 0x0045, 0x0054, 0x0020, 0x0044, 0x0065, 0x0073, 0x006B, 0x0074, 0x006F, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xB2E4, 0xC6B4, 0xB85C, 0xB4DC, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    DotNetInstall = New-UiText @(0x002E, 0x004E, 0x0045, 0x0054, 0x0020, 0x0044, 0x0065, 0x0073, 0x006B, 0x0074, 0x006F, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xC124, 0xCE58, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    DotNetDone = New-UiText @(0x002E, 0x004E, 0x0045, 0x0054, 0x0020, 0x0044, 0x0065, 0x0073, 0x006B, 0x0074, 0x006F, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xC900, 0xBE44, 0x0020, 0xC644, 0xB8CC)
    WindowsAppRuntimeCheck = New-UiText @(0x0057, 0x0069, 0x006E, 0x0064, 0x006F, 0x0077, 0x0073, 0x0020, 0x0041, 0x0070, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xD655, 0xC778, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    WindowsAppRuntimeDownload = New-UiText @(0x0057, 0x0069, 0x006E, 0x0064, 0x006F, 0x0077, 0x0073, 0x0020, 0x0041, 0x0070, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xB2E4, 0xC6B4, 0xB85C, 0xB4DC, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    WindowsAppRuntimeInstall = New-UiText @(0x0057, 0x0069, 0x006E, 0x0064, 0x006F, 0x0077, 0x0073, 0x0020, 0x0041, 0x0070, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xC124, 0xCE58, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    WindowsAppRuntimeDone = New-UiText @(0x0057, 0x0069, 0x006E, 0x0064, 0x006F, 0x0077, 0x0073, 0x0020, 0x0041, 0x0070, 0x0070, 0x0020, 0x0052, 0x0075, 0x006E, 0x0074, 0x0069, 0x006D, 0x0065, 0x0020, 0xC900, 0xBE44, 0x0020, 0xC644, 0xB8CC)
    FfmpegCheck = New-UiText @(0x0046, 0x0046, 0x006D, 0x0070, 0x0065, 0x0067, 0x0020, 0xD655, 0xC778, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    FfmpegInstall = New-UiText @(0x0046, 0x0046, 0x006D, 0x0070, 0x0065, 0x0067, 0x0020, 0xC124, 0xCE58, 0x0020, 0xC911, 0x002E, 0x002E, 0x002E)
    FfmpegDone = New-UiText @(0x0046, 0x0046, 0x006D, 0x0070, 0x0065, 0x0067, 0x0020, 0xC900, 0xBE44, 0x0020, 0xC644, 0xB8CC)
    Completed = New-UiText @(0xD544, 0xC218, 0x0020, 0xAD6C, 0xC131, 0x0020, 0xC694, 0xC18C, 0x0020, 0xC124, 0xCE58, 0x0020, 0xC644, 0xB8CC)
    Failed = New-UiText @(0xC124, 0xCE58, 0x0020, 0xC2E4, 0xD328)
    Log = New-UiText @(0xB85C, 0xADF8)
}

function Get-UiText([string] $Key) {
    return $script:UiText[$Key]
}

function Start-ProgressWindow {
    try {
        Add-Type -AssemblyName System.Windows.Forms
        Add-Type -AssemblyName System.Drawing
        [System.Windows.Forms.Application]::EnableVisualStyles()

        $form = New-Object System.Windows.Forms.Form
        $form.Text = Get-UiText 'Title'
        $form.Width = 480
        $form.Height = 160
        $form.StartPosition = 'CenterScreen'
        $form.FormBorderStyle = 'FixedDialog'
        $form.MaximizeBox = $false
        $form.MinimizeBox = $false
        $form.TopMost = $true

        $statusLabel = New-Object System.Windows.Forms.Label
        $statusLabel.Left = 22
        $statusLabel.Top = 20
        $statusLabel.Width = 420
        $statusLabel.Height = 28
        $statusLabel.Text = Get-UiText 'Initial'

        $progressBar = New-Object System.Windows.Forms.ProgressBar
        $progressBar.Left = 22
        $progressBar.Top = 58
        $progressBar.Width = 420
        $progressBar.Height = 22
        $progressBar.Minimum = 0
        $progressBar.Maximum = 100
        $progressBar.Style = 'Continuous'

        $percentLabel = New-Object System.Windows.Forms.Label
        $percentLabel.Left = 22
        $percentLabel.Top = 90
        $percentLabel.Width = 420
        $percentLabel.Height = 22
        $percentLabel.Text = '0%'
        $percentLabel.TextAlign = 'MiddleRight'

        $form.Controls.Add($statusLabel)
        $form.Controls.Add($progressBar)
        $form.Controls.Add($percentLabel)

        $script:progressForm = $form
        $script:progressStatusLabel = $statusLabel
        $script:progressPercentLabel = $percentLabel
        $script:progressBar = $progressBar

        $form.Show()
        [System.Windows.Forms.Application]::DoEvents()
    }
    catch {
        Write-BootstrapLog "Progress window could not start: $($_.Exception.Message)"
    }
}

function Set-BootstrapProgress([int] $Percent, [string] $Message) {
    $boundedPercent = [Math]::Max(0, [Math]::Min(100, $Percent))
    Write-BootstrapLog "$boundedPercent% $Message"

    if ($null -eq $script:progressForm -or $script:progressForm.IsDisposed) {
        return
    }

    try {
        $script:progressStatusLabel.Text = $Message
        $script:progressPercentLabel.Text = "$boundedPercent%"
        $script:progressBar.Value = $boundedPercent
        [System.Windows.Forms.Application]::DoEvents()
    }
    catch {
        Write-BootstrapLog "Progress window update failed: $($_.Exception.Message)"
    }
}

function Show-BootstrapFailure([string] $Message) {
    $failureMessage = "{0}: {1}. {2}: {3}" -f (Get-UiText 'Failed'), $Message, (Get-UiText 'Log'), $logPath
    Set-BootstrapProgress -Percent 100 -Message $failureMessage
    Start-Sleep -Seconds 5
}

function Close-ProgressWindow {
    if ($null -eq $script:progressForm) {
        return
    }

    try {
        if (-not $script:progressForm.IsDisposed) {
            $script:progressForm.Close()
            $script:progressForm.Dispose()
        }
    }
    catch {
        Write-BootstrapLog "Progress window close failed: $($_.Exception.Message)"
    }
    finally {
        $script:progressForm = $null
        $script:progressStatusLabel = $null
        $script:progressPercentLabel = $null
        $script:progressBar = $null
    }
}

function Invoke-WithLog([scriptblock] $Action) {
    try {
        & $Action
    }
    catch {
        Write-BootstrapLog $_.Exception.Message
        Show-BootstrapFailure -Message $_.Exception.Message
        throw
    }
    finally {
        Close-ProgressWindow
    }
}

function Set-BootstrapProgressText([int] $Percent, [string] $Key) {
    Set-BootstrapProgress -Percent $Percent -Message (Get-UiText $Key)
}

function Test-DotNetDesktopRuntime8Installed {
    $dotnetCommand = Get-Command 'dotnet.exe' -ErrorAction SilentlyContinue
    if ($null -eq $dotnetCommand) {
        return $false
    }

    $runtimes = & $dotnetCommand.Source --list-runtimes 2>$null
    return $runtimes -match '^Microsoft\.WindowsDesktop\.App 8\.'
}

function Test-WindowsAppRuntime18Installed {
    $package = Get-AppxPackage -AllUsers -Name 'Microsoft.WindowsAppRuntime.1.8' -ErrorAction SilentlyContinue |
        Select-Object -First 1

    return $null -ne $package
}

function Resolve-FfmpegPath {
    $pathCommand = Get-Command 'ffmpeg.exe' -ErrorAction SilentlyContinue
    if ($null -ne $pathCommand) {
        return $pathCommand.Source
    }

    $candidates = @(
        'C:\ffmpeg\bin\ffmpeg.exe',
        (Join-Path $env:LOCALAPPDATA 'Microsoft\WinGet\Links\ffmpeg.exe'),
        (Join-Path $env:LOCALAPPDATA 'Microsoft\WindowsApps\ffmpeg.exe')
    )

    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate -PathType Leaf) {
            return $candidate
        }
    }

    return $null
}

function Test-FfmpegInstalled {
    $ffmpegPath = Resolve-FfmpegPath
    if ([string]::IsNullOrWhiteSpace($ffmpegPath)) {
        return $false
    }

    $encoders = & $ffmpegPath -hide_banner -encoders 2>$null | Out-String
    return $encoders -match '\bh264_mf\b'
}

function Get-DotNetDesktopRuntimeInstallerUrl {
    $metadataUrl = 'https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/8.0/releases.json'
    $metadata = Invoke-RestMethod -Uri $metadataUrl
    $latestRuntime = $metadata.'latest-runtime'
    $release = $metadata.releases |
        Where-Object { $_.runtime.version -eq $latestRuntime } |
        Select-Object -First 1

    if ($null -eq $release) {
        throw 'Could not find the latest .NET 8 runtime from release metadata.'
    }

    $installer = $release.windowsdesktop.files |
        Where-Object { $_.rid -eq 'win-x64' -and $_.name -eq 'windowsdesktop-runtime-win-x64.exe' } |
        Select-Object -First 1

    if ($null -eq $installer -or [string]::IsNullOrWhiteSpace($installer.url)) {
        throw 'Could not find the .NET Desktop Runtime 8 x64 installer URL.'
    }

    return $installer.url
}

function Save-OnlineFile([string] $Uri, [string] $DestinationPath) {
    Write-BootstrapLog "Download started: $Uri"
    try {
        Invoke-WebRequest -Uri $Uri -OutFile $DestinationPath -UseBasicParsing -TimeoutSec $downloadTimeoutSeconds
    }
    catch {
        throw "Download timed out or failed: $Uri. $($_.Exception.Message)"
    }

    Write-BootstrapLog "Download completed: $DestinationPath"
}

function Assert-MicrosoftSignedFile([string] $Path) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.Status -ne 'Valid') {
        throw "Microsoft installer signature is not valid: $Path"
    }

    if ($signature.SignerCertificate.Subject -notmatch 'O=Microsoft Corporation') {
        throw "Microsoft installer signer is not Microsoft Corporation: $Path"
    }
}

function Start-ProcessWithTimeout([string] $FilePath, [object] $ArgumentList, [string] $DisplayName, [int] $TimeoutSeconds) {
    $process = Start-Process -FilePath $FilePath -ArgumentList $ArgumentList -WindowStyle Hidden -PassThru
    if (-not $process.WaitForExit($TimeoutSeconds * 1000)) {
        try {
            Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        }
        catch {
        }

        throw "Install timed out: $DisplayName after $TimeoutSeconds seconds."
    }

    return $process.ExitCode
}

function Install-DownloadedExe([string] $Path, [string] $Arguments, [string] $DisplayName) {
    Write-BootstrapLog "$DisplayName install started"
    $exitCode = Start-ProcessWithTimeout -FilePath $Path -ArgumentList $Arguments -DisplayName $DisplayName -TimeoutSeconds $installTimeoutSeconds
    if ($exitCode -notin @(0, 3010, 1641)) {
        throw "$DisplayName install failed. Exit code: $exitCode"
    }

    Write-BootstrapLog "$DisplayName install completed. Exit code: $exitCode"
}

function Install-DotNetDesktopRuntime8 {
    Set-BootstrapProgressText -Percent 5 -Key 'DotNetCheck'

    if (Test-DotNetDesktopRuntime8Installed) {
        Write-BootstrapLog '.NET Desktop Runtime 8 already installed'
        Set-BootstrapProgressText -Percent 35 -Key 'DotNetDone'
        return
    }

    $downloadPath = Join-Path $env:TEMP 'ezshot-windowsdesktop-runtime-8-win-x64.exe'
    Set-BootstrapProgressText -Percent 12 -Key 'DotNetDownload'
    $installerUrl = Get-DotNetDesktopRuntimeInstallerUrl
    Save-OnlineFile -Uri $installerUrl -DestinationPath $downloadPath
    Assert-MicrosoftSignedFile -Path $downloadPath
    Set-BootstrapProgressText -Percent 24 -Key 'DotNetInstall'
    Install-DownloadedExe -Path $downloadPath -Arguments '/install /quiet /norestart' -DisplayName '.NET Desktop Runtime 8'
    Set-BootstrapProgressText -Percent 35 -Key 'DotNetDone'
}

function Install-WindowsAppRuntime18 {
    Set-BootstrapProgressText -Percent 40 -Key 'WindowsAppRuntimeCheck'

    if (Test-WindowsAppRuntime18Installed) {
        Write-BootstrapLog 'Windows App Runtime 1.8 already installed'
        Set-BootstrapProgressText -Percent 60 -Key 'WindowsAppRuntimeDone'
        return
    }

    $downloadPath = Join-Path $env:TEMP 'ezshot-WindowsAppRuntimeInstall-x64.exe'
    $installerUrl = 'https://aka.ms/windowsappsdk/1.8/1.8.260529003/windowsappruntimeinstall-x64.exe'
    Set-BootstrapProgressText -Percent 45 -Key 'WindowsAppRuntimeDownload'
    Save-OnlineFile -Uri $installerUrl -DestinationPath $downloadPath
    Assert-MicrosoftSignedFile -Path $downloadPath
    Set-BootstrapProgressText -Percent 53 -Key 'WindowsAppRuntimeInstall'
    Install-DownloadedExe -Path $downloadPath -Arguments '--quiet' -DisplayName 'Windows App Runtime 1.8'
    Set-BootstrapProgressText -Percent 60 -Key 'WindowsAppRuntimeDone'
}

function Install-FfmpegWithWinget {
    Set-BootstrapProgressText -Percent 65 -Key 'FfmpegCheck'

    if (Test-FfmpegInstalled) {
        Write-BootstrapLog 'FFmpeg already installed'
        Set-BootstrapProgressText -Percent 90 -Key 'FfmpegDone'
        return
    }

    $wingetCommand = Get-Command 'winget.exe' -ErrorAction SilentlyContinue
    if ($null -eq $wingetCommand) {
        throw 'winget.exe is required to install FFmpeg automatically.'
    }

    Write-BootstrapLog 'FFmpeg LGPL winget install started'
    $arguments = @(
        'install',
        '--id',
        'BtbN.FFmpeg.LGPL.8.1',
        '-e',
        '--silent',
        '--disable-interactivity',
        '--accept-package-agreements',
        '--accept-source-agreements'
    )

    Set-BootstrapProgressText -Percent 70 -Key 'FfmpegInstall'
    $exitCode = Start-ProcessWithTimeout -FilePath $wingetCommand.Source -ArgumentList $arguments -DisplayName 'FFmpeg LGPL winget' -TimeoutSeconds $installTimeoutSeconds
    if ($exitCode -ne 0) {
        throw "FFmpeg winget install failed. Exit code: $exitCode"
    }

    if (-not (Test-FfmpegInstalled)) {
        throw 'Could not verify the h264_mf encoder after FFmpeg installation.'
    }

    Write-BootstrapLog 'FFmpeg LGPL winget install completed'
    Set-BootstrapProgressText -Percent 90 -Key 'FfmpegDone'
}

Invoke-WithLog {
    [Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
    Set-Content -LiteralPath $logPath -Value 'EzShot bootstrap started.' -Encoding UTF8
    Start-ProgressWindow
    Set-BootstrapProgressText -Percent 0 -Key 'Initial'

    Install-DotNetDesktopRuntime8
    Install-WindowsAppRuntime18
    Install-FfmpegWithWinget

    Set-BootstrapProgressText -Percent 100 -Key 'Completed'
    Start-Sleep -Milliseconds 500
    Write-BootstrapLog 'EzShot bootstrap completed.'
}
