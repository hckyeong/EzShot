param(
    [string] $InstallerPath = 'artifacts\installer\EzShotSetup.exe',
    [string] $OutputPath = 'artifacts\installer\EzShot-Source.zip'
)

$ErrorActionPreference = 'Stop'
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$repoPrefix = $repoRoot.TrimEnd('\') + '\'

# 출력과 대응 바이너리의 절대 경로가 현재 저장소 안에 있는지 검사합니다.
function Resolve-SourceArchivePath([string] $Path) {
    $resolved = [IO.Path]::GetFullPath((Join-Path $repoRoot $Path))
    if (-not $resolved.StartsWith($repoPrefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "소스 묶음 경로는 저장소 내부여야 합니다: $resolved"
    }
    return $resolved
}

# 허용한 소스 폴더만 탐색하고 캐시·바이너리·사용자 파일·재분석 지점을 제외합니다.
function Get-ArchiveSourceFiles([string] $Directory) {
    foreach ($item in Get-ChildItem -LiteralPath $Directory -Force) {
        if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { continue }
        if ($item.PSIsContainer) {
            if ($item.Name -in @('bin', 'obj', 'TestResults', 'prerequisites') -or $item.Name.StartsWith('.')) { continue }
            Get-ArchiveSourceFiles -Directory $item.FullName
        }
        elseif ($item.Extension -in @('.cs', '.csproj', '.xaml', '.axaml', '.sln', '.manifest', '.ico', '.png', '.jpg', '.svg', '.ttf', '.otf', '.json', '.pubxml', '.ps1', '.iss', '.props', '.targets', '.txt', '.md', '.resx') -or $item.Name -eq 'LICENSE') {
            $item
        }
    }
}

# 메타데이터를 BOM 없는 UTF-8로 압축 파일 안에 기록합니다.
function Add-ArchiveText($Archive, [string] $Name, [string] $Text) {
    $entry = $Archive.CreateEntry($Name)
    $writer = New-Object IO.StreamWriter($entry.Open(), (New-Object Text.UTF8Encoding($false)))
    try { $writer.Write($Text) } finally { $writer.Dispose() }
}

$installer = Resolve-SourceArchivePath -Path $InstallerPath
$archivePath = Resolve-SourceArchivePath -Path $OutputPath
if (-not (Test-Path -LiteralPath $installer -PathType Leaf)) { throw "대응 설치 파일이 없습니다: $installer" }
if ([IO.Path]::GetExtension($archivePath) -ne '.zip') { throw '소스 묶음 출력은 .zip 파일이어야 합니다.' }
$sourceFiles = @(
    foreach ($name in @('src', 'tests', 'scripts', 'installer', 'docs', 'third_party\sharex', 'third_party\sharex-image-editor', 'third_party\ffmpeg\licenses')) {
        Get-ArchiveSourceFiles -Directory (Join-Path $repoRoot $name)
    }
    foreach ($name in @('EzShot.sln', 'Directory.Build.props', 'global.json', 'LICENSE.txt', 'NOTICE.md', 'SOURCE-BUILD.md')) {
        Get-Item -LiteralPath (Join-Path $repoRoot $name)
    }
) | Sort-Object FullName -Unique

$publishPath = Join-Path $repoRoot 'artifacts\publish\EzShot-win-x64-portable'
$metadata = [ordered]@{
    CreatedUtc = [DateTime]::UtcNow.ToString('o')
    Installer = [IO.Path]::GetFileName($installer)
    InstallerSha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
    ShareXCommit = 'df5097520dffbfa1997d6556e38a6a6fb25a9fa5'
    ShareXImageEditorCommit = '651b1d8de4bc1f874790870560314670cd038684'
    ApplicationBinaries = @('EzShot.App.dll', 'EzShot.Core.dll', 'EzShot.Infrastructure.dll', 'EzShot.ImageEditing.ShareX.dll') | ForEach-Object {
        @{ File = $_; Sha256 = (Get-FileHash -LiteralPath (Join-Path $publishPath $_) -Algorithm SHA256).Hash }
    }
}

Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory -Path ([IO.Path]::GetDirectoryName($archivePath)) -Force | Out-Null
# 검증한 단일 출력 파일만 새로 열어 압축 자료를 기록합니다.
$stream = [IO.File]::Open($archivePath, [IO.FileMode]::Create, [IO.FileAccess]::Write, [IO.FileShare]::None)
try {
    $archive = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create, $true)
    try {
        $hashes = @()
        foreach ($file in $sourceFiles) {
            $relative = $file.FullName.Substring($repoPrefix.Length).Replace('\', '/')
            [IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $file.FullName, $relative, [IO.Compression.CompressionLevel]::Optimal) | Out-Null
            $hashes += @{ File = $relative; Sha256 = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash }
        }
        Add-ArchiveText -Archive $archive -Name 'source-files.sha256.json' -Text ($hashes | ConvertTo-Json -Depth 4)
        Add-ArchiveText -Archive $archive -Name 'source-build.json' -Text ($metadata | ConvertTo-Json -Depth 4)
    }
    finally { $archive.Dispose() }
}
finally { $stream.Dispose() }
Write-Host "대응 소스 묶음 생성 완료: $archivePath ($($sourceFiles.Count)개 파일)"
