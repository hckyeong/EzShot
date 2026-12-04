param(
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string] $Version,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{40}$')][string] $Commit,
    [Parameter(Mandatory)][string] $PrivateKeyPath,
    [Parameter(Mandatory)][string] $SignerPath,
    [string] $OutputDirectory = 'artifacts\installer'
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$directory = [IO.Path]::GetFullPath((Join-Path $repo $OutputDirectory))
if (!$directory.StartsWith($repo.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw '서명 산출물은 저장소 안에 생성해야 합니다.' }
$installer = Join-Path $directory 'EzShotSetup.exe'
$length = (Get-Item -LiteralPath $installer).Length
if ($length -le 0 -or $length -gt 512MB) { throw '설치파일 크기가 허용 범위를 벗어났습니다.' }
# 대응 소스가 같은 커밋·버전·설치파일을 가리킬 때만 정식 업데이트에 서명합니다.
Add-Type -AssemblyName System.IO.Compression.FileSystem
$sourceArchive = [IO.Compression.ZipFile]::OpenRead((Join-Path $directory 'EzShot-Source.zip'))
try {
    $entry = $sourceArchive.GetEntry('source-build.json')
    if (!$entry) { throw '대응 소스에 빌드 정보가 없습니다.' }
    $reader = [IO.StreamReader]::new($entry.Open())
    try { $source = $reader.ReadToEnd() | ConvertFrom-Json } finally { $reader.Dispose() }
} finally { $sourceArchive.Dispose() }
$installerHash = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash
if ($source.Version -cne $Version -or $source.SourceCommit -ine $Commit -or $source.SourceDirty -cne $false -or
    $source.InstallerVersion -cne $Version -or $source.ApplicationVersion -cne $Version -or $source.InstallerSha256 -ine $installerHash) {
    throw '대응 소스의 버전·커밋·변경 여부·설치파일 해시가 정식 배포와 일치하지 않습니다.'
}
# 실행파일 해시와 저장소 신원을 서명으로 묶어 배포 경로나 자산 교체를 검출합니다.
$manifest = [ordered]@{
    schema = 1; product = 'EzShot'; repository = 'hckyeong/EzShot'; repository_id = 1401309548
    platform = 'windows-x86_64'; version = $Version; asset = 'EzShotSetup.exe'
    sha256 = $installerHash.ToLowerInvariant()
    size = $length; commit = $Commit.ToLowerInvariant()
}
$path = Join-Path $directory 'ezshot-update.json'
[IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
& $SignerPath sign $PrivateKeyPath (Join-Path $repo 'installer\update-public-key.pub') $path "$path.minisig"
if ($LASTEXITCODE -ne 0) { throw '업데이트 서명 생성 또는 공개키 검증에 실패했습니다.' }
Write-Host "검증된 업데이트 서명 생성 완료: $Version"
