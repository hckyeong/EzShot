$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$parent = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts/validation'))
$fixture = Join-Path $parent ('source-release-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture -Force | Out-Null
Add-Type -AssemblyName System.IO.Compression.FileSystem
$installer = Join-Path $fixture 'EzShotSetup.exe'
[IO.File]::WriteAllBytes($installer, [byte[]](1..64))
$metadata = [ordered]@{ Version = '0.2.8'; SourceCommit = ('a' * 40); SourceDirty = $false; InstallerVersion = '0.2.8'; ApplicationVersion = '0.2.8'; InstallerSha256 = (Get-FileHash $installer).Hash }
$signer = Join-Path $fixture 'signer.ps1'
Set-Content $signer '$global:LASTEXITCODE = 0' -Encoding utf8
# 실제 게시 함수를 호출하기 전 시험용 대응 소스의 식별 정보를 기록합니다.
function Write-TestSource {
    $path = Join-Path $fixture 'EzShot-Source.zip'
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path }
    $archive = [IO.Compression.ZipFile]::Open($path, [IO.Compression.ZipArchiveMode]::Create)
    try {
        $writer = [IO.StreamWriter]::new($archive.CreateEntry('source-build.json').Open())
        try { $writer.Write(($metadata | ConvertTo-Json)) } finally { $writer.Dispose() }
    } finally { $archive.Dispose() }
}
# 버전·커밋·해시가 일치하지 않으면 서명 단계 전에 거절되는지 검사합니다.
function Assert-Mismatch([string] $Field, $Value) {
    $original = $metadata[$Field]
    $metadata[$Field] = $Value
    Write-TestSource
    $rejected = $false
    try { & (Join-Path $PSScriptRoot 'New-UpdateManifest.ps1') -Version '0.2.8' -Commit ('a' * 40) -PrivateKeyPath 'unused' -SignerPath $signer -OutputDirectory $fixture.Substring($repo.Length + 1) | Out-Null }
    catch { if ($_.Exception.Message -notlike '대응 소스의 버전*') { throw }; $rejected = $true }
    if (!$rejected) { throw "불일치 검사 실패: $Field" }
    $metadata[$Field] = $original
    Write-Host "통과: 대응 소스 $Field 불일치 거절"
}
try {
    Assert-Mismatch Version '0.2.7'
    Assert-Mismatch SourceCommit ('b' * 40)
    Assert-Mismatch SourceDirty $true
    Assert-Mismatch InstallerSha256 ('0' * 64)
    Assert-Mismatch ApplicationVersion '0.1.0'
    Write-TestSource
    & (Join-Path $PSScriptRoot 'New-UpdateManifest.ps1') -Version '0.2.8' -Commit ('a' * 40) -PrivateKeyPath 'unused' -SignerPath $signer -OutputDirectory $fixture.Substring($repo.Length + 1) | Out-Null
    $manifest = Get-Content (Join-Path $fixture 'ezshot-update.json') -Raw | ConvertFrom-Json
    if ($manifest.version -ne '0.2.8' -or $manifest.sha256 -ine $metadata.InstallerSha256) { throw '동일 버전 연결 실패' }
    Write-Host '통과: 동일 버전·커밋·설치파일의 서명 단계 연결'
} finally {
    # 이번 검사에서 만든 저장소 내부 임시 폴더만 제거합니다.
    $resolved = [IO.Path]::GetFullPath($fixture)
    if ([IO.Path]::GetDirectoryName($resolved) -ne $parent) { throw '검사 폴더 경계가 다릅니다.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
