$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
. (Join-Path $PSScriptRoot 'RustNotices.ps1')
$parent = [IO.Path]::GetFullPath((Join-Path $repo 'artifacts/validation'))
$fixture = Join-Path $parent ('license-notices-' + [Guid]::NewGuid().ToString('N'))
$packagePath = Join-Path $fixture 'package'
$supplement = Join-Path $fixture 'supplement'
New-Item -ItemType Directory -Path $packagePath, (Join-Path $supplement 'sample-1.0.0') -Force | Out-Null
$package = [pscustomobject]@{ name = 'sample'; version = '1.0.0'; license = 'MIT'; license_file = $null; manifest_path = (Join-Path $packagePath 'Cargo.toml') }
# 실패해야 하는 누락·변조 입력이 통과하지 않는지 검사합니다.
function Assert-Rejected([scriptblock] $Action, [string] $Message) {
    $failed = $false
    try { & $Action | Out-Null } catch { $failed = $true }
    if (!$failed) { throw "검사 실패: $Message" }
    Write-Host "통과: $Message"
}
try {
    Set-Content (Join-Path $packagePath 'LICENCE') '시험용 원본 고지' -Encoding utf8
    $found = Get-RustPackageNotices $package $supplement
    if ($found.Files.Count -ne 1 -or [IO.Path]::GetFileName($found.Files[0]) -ne 'LICENCE') { throw 'LICENCE 수집 실패' }
    Write-Host '통과: LICENCE 파일명 수집'
    Remove-Item -LiteralPath (Join-Path $packagePath 'LICENCE')
    Set-Content (Join-Path $supplement 'manifest.json') '[]' -Encoding utf8
    Assert-Rejected { Get-RustPackageNotices $package $supplement } '고지 누락 시 중단'
    $license = Join-Path $supplement 'sample-1.0.0/LICENSE'
    Set-Content $license '검증된 원본 고지' -Encoding utf8
    $entry = [pscustomobject]@{ name = 'sample'; version = '1.0.0'; license = 'MIT'; commit = ('a' * 40); files = @(@{ file = 'LICENSE'; sha256 = (Get-FileHash $license).Hash }) }
    ConvertTo-Json -InputObject @($entry) -Depth 5 | Set-Content (Join-Path $supplement 'manifest.json') -Encoding utf8
    @{git=@{sha1=('a' * 40)}} | ConvertTo-Json | Set-Content (Join-Path $packagePath '.cargo_vcs_info.json') -Encoding utf8
    $found = Get-RustPackageNotices $package $supplement
    if ($found.Files.Count -ne 1 -or !$found.Upstream) { throw '동일 버전 보완 고지 연결 실패' }
    Write-Host '통과: 동일 버전·커밋·해시의 보완 고지'
    $package.version = '1.0.1'
    Assert-Rejected { Get-RustPackageNotices $package $supplement } '다른 버전의 고지 재사용 거절'
    $package.version = '1.0.0'; $package.license = 'BSD-3-Clause'
    Assert-Rejected { Get-RustPackageNotices $package $supplement } '다른 라이선스 거절'
    $package.license = 'MIT'
    @{git=@{sha1=('b' * 40)}} | ConvertTo-Json | Set-Content (Join-Path $packagePath '.cargo_vcs_info.json') -Encoding utf8
    Assert-Rejected { Get-RustPackageNotices $package $supplement } '다른 원본 커밋 거절'
    @{git=@{sha1=('a' * 40)}} | ConvertTo-Json | Set-Content (Join-Path $packagePath '.cargo_vcs_info.json') -Encoding utf8
    Add-Content $license '변조'
    Assert-Rejected { Get-RustPackageNotices $package $supplement } '보완 고지 변조 거절'
    $package.license_file = '../outside/LICENSE'
    Assert-Rejected { Get-RustPackageNotices $package $supplement } '패키지 외부의 고지 경로 거절'
} finally {
    # 이번 검사에서 만든 저장소 내부 임시 폴더만 제거합니다.
    $resolved = [IO.Path]::GetFullPath($fixture)
    if ([IO.Path]::GetDirectoryName($resolved) -ne $parent) { throw '검사 폴더 경계가 다릅니다.' }
    Remove-Item -LiteralPath $resolved -Recurse -Force
}
