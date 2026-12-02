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
# 실행파일 해시와 저장소 신원을 서명으로 묶어 배포 경로나 자산 교체를 검출합니다.
$manifest = [ordered]@{
    schema = 1; product = 'EzShot'; repository = 'hckyeong/EzShot'; repository_id = 1401309548
    platform = 'windows-x86_64'; version = $Version; asset = 'EzShotSetup.exe'
    sha256 = (Get-FileHash -LiteralPath $installer -Algorithm SHA256).Hash.ToLowerInvariant()
    size = $length; commit = $Commit.ToLowerInvariant()
}
$path = Join-Path $directory 'ezshot-update.json'
[IO.File]::WriteAllText($path, ($manifest | ConvertTo-Json), [Text.UTF8Encoding]::new($false))
& $SignerPath sign $PrivateKeyPath (Join-Path $repo 'installer\update-public-key.pub') $path "$path.minisig"
if ($LASTEXITCODE -ne 0) { throw '업데이트 서명 생성 또는 공개키 검증에 실패했습니다.' }
Write-Host "검증된 업데이트 서명 생성 완료: $Version"
