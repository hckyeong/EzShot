param(
    [Parameter(Mandatory = $true)]
    [string] $FfmpegPath,

    [Parameter(Mandatory = $true)]
    [string] $LicenseDirectory
)

$ErrorActionPreference = 'Stop'

if (-not (Test-Path -LiteralPath $FfmpegPath)) {
    throw "FFmpeg executable was not found: $FfmpegPath"
}

if (-not (Test-Path -LiteralPath $LicenseDirectory)) {
    throw "FFmpeg license directory was not found: $LicenseDirectory"
}

foreach ($fileName in @('FFmpeg_NOTICE.txt', 'LGPL-2.1.txt', 'ffmpeg-source-url.txt')) {
    $path = Join-Path $LicenseDirectory $fileName
    if (-not (Test-Path -LiteralPath $path)) {
        throw "Required FFmpeg license file is missing: $path"
    }
}

$lgplText = Get-Content -LiteralPath (Join-Path $LicenseDirectory 'LGPL-2.1.txt') -Raw
if ($lgplText -notmatch 'GNU LESSER GENERAL PUBLIC LICENSE') {
    throw 'LGPL-2.1.txt does not contain the LGPL heading.'
}

if ($lgplText.Length -lt 20000) {
    throw 'LGPL-2.1.txt is too short to be the complete LGPL 2.1 text.'
}

$sourceUrlText = Get-Content -LiteralPath (Join-Path $LicenseDirectory 'ffmpeg-source-url.txt') -Raw
$sourceUrl = $sourceUrlText.Trim()
if ([string]::IsNullOrWhiteSpace($sourceUrl)) {
    throw 'ffmpeg-source-url.txt must contain the exact FFmpeg source archive URL for the bundled binary.'
}

if ($sourceUrl -eq 'https://ffmpeg.org/download.html') {
    throw 'ffmpeg-source-url.txt must not contain only the generic FFmpeg download page.'
}

if ($sourceUrl -match 'PLACEHOLDER|TODO|TBD') {
    throw 'ffmpeg-source-url.txt still contains a placeholder.'
}

if ($sourceUrl -notmatch '^https://ffmpeg\.org/releases/ffmpeg-[0-9][^/]*\.(tar\.xz|tar\.bz2|tar\.gz)$') {
    throw 'ffmpeg-source-url.txt must contain an exact official FFmpeg release source archive URL such as https://ffmpeg.org/releases/ffmpeg-7.1.1.tar.xz.'
}

$sourceSha256Path = Join-Path $LicenseDirectory 'ffmpeg-source-sha256.txt'
if (-not (Test-Path -LiteralPath $sourceSha256Path)) {
    throw "Required FFmpeg source hash file is missing: $sourceSha256Path"
}

$sourceSha256 = (Get-Content -LiteralPath $sourceSha256Path -Raw).Trim()
if ($sourceSha256 -notmatch '^[0-9a-fA-F]{64}$') {
    throw 'ffmpeg-source-sha256.txt must contain the SHA256 hash of the exact FFmpeg source archive.'
}

$versionOutput = & $FfmpegPath -version 2>&1 | Out-String
if ($LASTEXITCODE -ne 0) {
    throw "ffmpeg -version failed with exit code $LASTEXITCODE"
}

if ($versionOutput -notmatch 'ffmpeg version (?<RawVersion>[nN]?[0-9][0-9A-Za-z.\-_]*)') {
    throw 'Could not parse FFmpeg release version from ffmpeg -version output.'
}

$rawBinaryVersion = $Matches['RawVersion']
$binaryVersionWithoutPrefix = $rawBinaryVersion.TrimStart('n', 'N')
if ($binaryVersionWithoutPrefix -notmatch '^(?<ReleaseVersion>[0-9]+(?:\.[0-9]+){1,3})') {
    throw "Could not normalize FFmpeg release version from ffmpeg version $rawBinaryVersion."
}

$binaryVersion = $Matches['ReleaseVersion']
if ($sourceUrl -notmatch "/ffmpeg-$([regex]::Escape($binaryVersion))\.(tar\.xz|tar\.bz2|tar\.gz)$") {
    throw "ffmpeg-source-url.txt version must match bundled FFmpeg binary version $binaryVersion."
}

if ($versionOutput -match '--enable-gpl') {
    throw 'Bundled FFmpeg is not LGPL-compatible because it was built with --enable-gpl.'
}

if ($versionOutput -match '--enable-nonfree') {
    throw 'Bundled FFmpeg is not LGPL-compatible because it was built with --enable-nonfree.'
}

$versionOutput.TrimEnd() | Out-File -LiteralPath (Join-Path $LicenseDirectory 'ffmpeg-build-info.txt') -Encoding utf8

$encodersOutput = & $FfmpegPath -hide_banner -encoders 2>&1 | Out-String
if ($encodersOutput -notmatch '\bh264_mf\b') {
    throw 'Bundled FFmpeg does not provide h264_mf encoder.'
}

$filtersOutput = & $FfmpegPath -hide_banner -filters 2>&1 | Out-String
if ($filtersOutput -notmatch '\bpalettegen\b') {
    throw 'Bundled FFmpeg does not provide palettegen filter.'
}

if ($filtersOutput -notmatch '\bpaletteuse\b') {
    throw 'Bundled FFmpeg does not provide paletteuse filter.'
}

Write-Host 'FFmpeg LGPL verification passed.'
