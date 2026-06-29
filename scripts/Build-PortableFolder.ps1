param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-portable',
    [string] $FfmpegPath = 'third_party\ffmpeg\bin\ffmpeg.exe',
    [string] $LicenseDirectory = 'third_party\ffmpeg\licenses',
    [string] $WindowsSdkPath = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repoRoot

$publishOutputDirectory = Join-Path $repoRoot 'artifacts\publish\EzShot-win-x64-portable'

function Get-RepoChildPath([string] $Path, [string] $Description) {
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $repoRootWithSeparator = $repoRoot.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    if (-not $fullPath.StartsWith($repoRootWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "$Description must be inside the repository: $fullPath"
    }

    return $fullPath
}

function Clear-PublishOutputDirectory([string] $Path) {
    $safePath = Get-RepoChildPath -Path $Path -Description 'Publish output directory'

    if (Test-Path -LiteralPath $safePath) {
        Remove-Item -LiteralPath $safePath -Recurse -Force
    }
}

function Stop-PublishOutputEzShotProcesses([string] $Path) {
    $safePath = Get-RepoChildPath -Path $Path -Description 'Publish output directory'
    $safePathWithSeparator = $safePath.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    Get-Process -Name 'EzShot.App' -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Path -and $_.Path.StartsWith($safePathWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)
        } |
        Stop-Process -Force
}

function Resolve-WindowsSdkPath([string] $RequestedPath) {
    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (Test-Path -LiteralPath $RequestedPath -PathType Container) {
            return $RequestedPath
        }

        throw "Windows SDK path was not found: $RequestedPath"
    }

    $candidateRoots = @(
        ${env:ProgramFiles(x86)},
        $env:ProgramFiles
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($root in $candidateRoots) {
        $candidate = Join-Path $root 'Windows Kits\10'
        if (Test-Path -LiteralPath $candidate -PathType Container) {
            return $candidate
        }
    }

    throw "Windows SDK path was not found. Install Windows 10/11 SDK or pass -WindowsSdkPath."
}

function Assert-SupportedPortableFolderTarget() {
    if ($RuntimeIdentifier -ne 'win-x64') {
        throw "Portable folder build supports only RuntimeIdentifier win-x64. Requested: $RuntimeIdentifier"
    }

    if ($PublishProfile -ne 'win-x64-portable') {
        throw "Portable folder build supports only PublishProfile win-x64-portable. Requested: $PublishProfile"
    }
}

function Copy-PortableFfmpegFiles([string] $ResolvedFfmpegPath, [string] $ResolvedLicenseDirectory) {
    $safeFfmpegPath = Get-RepoChildPath -Path $ResolvedFfmpegPath -Description 'FFmpeg executable'
    $safeLicenseDirectory = Get-RepoChildPath -Path $ResolvedLicenseDirectory -Description 'FFmpeg license directory'
    $safePublishDirectory = Get-RepoChildPath -Path $publishOutputDirectory -Description 'Publish output directory'

    if (-not (Test-Path -LiteralPath $safeFfmpegPath -PathType Leaf)) {
        throw "FFmpeg executable was not found: $safeFfmpegPath"
    }

    if (-not (Test-Path -LiteralPath $safeLicenseDirectory -PathType Container)) {
        throw "FFmpeg license directory was not found: $safeLicenseDirectory"
    }

    $ffmpegDestinationDirectory = Join-Path $safePublishDirectory 'tools\ffmpeg'
    $licenseDestinationDirectory = Join-Path $safePublishDirectory 'licenses\ffmpeg'

    New-Item -ItemType Directory -Force -Path $ffmpegDestinationDirectory | Out-Null
    New-Item -ItemType Directory -Force -Path $licenseDestinationDirectory | Out-Null

    Copy-Item -LiteralPath $safeFfmpegPath -Destination (Join-Path $ffmpegDestinationDirectory 'ffmpeg.exe') -Force
    Get-ChildItem -LiteralPath $safeLicenseDirectory -Force |
        Copy-Item -Destination $licenseDestinationDirectory -Recurse -Force
}

Assert-SupportedPortableFolderTarget
$resolvedWindowsSdkPath = Resolve-WindowsSdkPath -RequestedPath $WindowsSdkPath
$resolvedFfmpegPath = Get-RepoChildPath -Path $FfmpegPath -Description 'FFmpeg executable'
$resolvedLicenseDirectory = Get-RepoChildPath -Path $LicenseDirectory -Description 'FFmpeg license directory'

powershell -NoProfile -File 'scripts\Verify-FfmpegLgpl.ps1' `
    -FfmpegPath $resolvedFfmpegPath `
    -LicenseDirectory $resolvedLicenseDirectory

if ($LASTEXITCODE -ne 0) {
    throw "FFmpeg LGPL verification failed with exit code $LASTEXITCODE"
}

Stop-PublishOutputEzShotProcesses -Path $publishOutputDirectory
Clear-PublishOutputDirectory -Path $publishOutputDirectory

dotnet publish 'src\EzShot.App\EzShot.App.csproj' `
    -c $Configuration `
    -r $RuntimeIdentifier `
    -p:PublishProfile=$PublishProfile `
    "-p:TargetPlatformSdkPath=$resolvedWindowsSdkPath" `
    "-p:WindowsSdkPath=$resolvedWindowsSdkPath" `
    -p:TargetPlatformDisplayName=Windows `
    "-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905"

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Copy-PortableFfmpegFiles -ResolvedFfmpegPath $resolvedFfmpegPath -ResolvedLicenseDirectory $resolvedLicenseDirectory

$portableSizeMb = [Math]::Round((
        Get-ChildItem -LiteralPath $publishOutputDirectory -Recurse -File |
            Measure-Object -Property Length -Sum
    ).Sum / 1MB, 1)

Write-Host "Portable folder created: $publishOutputDirectory ($portableSizeMb MB)"
