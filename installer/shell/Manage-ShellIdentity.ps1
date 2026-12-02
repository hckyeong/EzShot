param(
    [Parameter(Mandatory=$true)][ValidateSet('InstallMachine','RegisterUser','RemoveMachine')][string] $Action,
    [Parameter(Mandatory=$true)][string] $InstallDirectory
)
$ErrorActionPreference = 'Stop'
$packageName = 'EzShot.ShellIdentity'
$publisher = 'CN=EzShot'
$root = [IO.Path]::GetFullPath($InstallDirectory)
$package = Join-Path $root 'shell\EzShot.ShellIdentity.msix'
# 패키지 이름과 게시자를 모두 확인하여 EzShot 등록만 가져옵니다.
function Get-EzShotPackages([switch] $AllUsers) {
    Get-AppxPackage -Name $packageName -AllUsers:$AllUsers | Where-Object { $_.Name -eq $packageName -and $_.Publisher -eq $publisher }
}
# 동일 게시자의 EzShot 프로비저닝과 모든 계정 등록만 제거합니다.
function Remove-EzShotPackages {
    $packages = @(Get-EzShotPackages -AllUsers)
    # 고정 게시자 CN=EzShot의 패키지 게시자 ID까지 대조합니다.
    foreach ($entry in Get-AppxProvisionedPackage -Online | Where-Object { $_.DisplayName -eq $packageName -and $_.PackageName -match '^EzShot\.ShellIdentity_[0-9.]+_x64__g46y187jhs7ym$' }) {
        Remove-AppxProvisionedPackage -Online -PackageName $entry.PackageName | Out-Null
    }
    foreach ($entry in $packages) { Remove-AppxPackage -Package $entry.PackageFullName -AllUsers }
}
if ($Action -eq 'RemoveMachine') { Remove-EzShotPackages; exit 0 }
if ([Environment]::OSVersion.Version.Build -lt 22621) { throw '탐색기 편집 메뉴는 Windows 11 22621 이상이 필요합니다.' }
$signature = Get-AuthenticodeSignature -LiteralPath $package
if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -ne $publisher) { throw '탐색기 편집 메뉴에는 신뢰할 수 있는 EzShot 서명 패키지가 필요합니다. 미서명 개발 패키지는 설치할 수 없습니다.' }
if ($Action -eq 'RegisterUser') {
    Add-AppxPackage -Path $package -ExternalLocation $root
    exit 0
}
# 외부 위치에 스테이징한 뒤 모든 기존·신규 사용자에게 프로비저닝합니다.
$previous = @(Get-EzShotPackages -AllUsers | ForEach-Object { $_.PackageFullName })
try {
    Add-AppxPackage -Stage -Path $package -ExternalLocation $root
    Add-AppxProvisionedPackage -Online -PackagePath $package -SkipLicense | Out-Null
}
catch {
    $deploymentError = $_
    # 실패한 이번 스테이징만 정리하고 기존 버전의 등록은 보존합니다.
    foreach ($entry in Get-EzShotPackages -AllUsers | Where-Object { $_.PackageFullName -notin $previous }) {
        try { Remove-AppxPackage -Package $entry.PackageFullName -AllUsers } catch { Write-Warning '실패한 셸 패키지의 스테이징 정리가 필요합니다.' }
    }
    throw $deploymentError
}
