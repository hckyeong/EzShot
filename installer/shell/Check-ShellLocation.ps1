param([Parameter(Mandatory=$true)][string] $InstallDirectory)
$ErrorActionPreference = 'Stop'
$base = [IO.Path]::GetFullPath($env:ProgramW6432).TrimEnd('\')
$target = [IO.Path]::GetFullPath($InstallDirectory).TrimEnd('\')
if (-not $target.StartsWith($base + '\', [StringComparison]::OrdinalIgnoreCase)) { throw '탐색기 확장은 보호된 Program Files 하위 경로에만 설치할 수 있습니다.' }
$trusted = @('S-1-5-18', 'S-1-5-32-544', 'S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464')
$writeRights = [Security.AccessControl.FileSystemRights]::WriteData -bor [Security.AccessControl.FileSystemRights]::AppendData -bor [Security.AccessControl.FileSystemRights]::WriteExtendedAttributes -bor [Security.AccessControl.FileSystemRights]::WriteAttributes -bor [Security.AccessControl.FileSystemRights]::Delete -bor [Security.AccessControl.FileSystemRights]::DeleteSubdirectoriesAndFiles -bor [Security.AccessControl.FileSystemRights]::ChangePermissions -bor [Security.AccessControl.FileSystemRights]::TakeOwnership
$paths = @($target, (Join-Path $target 'shell'), (Join-Path $target 'shell\Manage-ShellIdentity.ps1'), (Join-Path $target 'shell\EzShot.ShellIdentity.msix'), (Join-Path $target 'EzShot.ShellExtension.dll'), (Join-Path $target 'EzShot.App.exe'))
$parent = Split-Path $target -Parent
while ($parent.Length -ge $base.Length) { $paths += $parent; if ($parent -eq $base) { break }; $parent = Split-Path $parent -Parent }
foreach ($path in $paths | Select-Object -Unique) {
    if (-not (Test-Path -LiteralPath $path)) { continue }
    $item = Get-Item -LiteralPath $path -Force
    if (($item.Attributes -band [IO.FileAttributes]::ReparsePoint) -ne 0) { throw "연결 경로에는 셸 확장을 설치할 수 없습니다: $path" }
    $acl = Get-Acl -LiteralPath $path
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]).Value -notin $trusted) { throw "설치 경로 소유자가 관리자 또는 시스템이 아닙니다: $path" }
    foreach ($rule in $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])) {
        if ($rule.AccessControlType -ne 'Allow' -or ($rule.PropagationFlags -band [Security.AccessControl.PropagationFlags]::InheritOnly) -ne 0) { continue }
        if ($rule.IdentityReference.Value -notin $trusted -and ($rule.FileSystemRights -band $writeRights) -ne 0) { throw "일반 사용자가 수정할 수 있는 경로에는 셸 확장을 설치할 수 없습니다: $path" }
    }
}
