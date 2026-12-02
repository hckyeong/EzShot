param([string] $OutputDirectory = 'artifacts\native-packages')
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$root = [IO.Path]::GetFullPath((Join-Path $repo $OutputDirectory))
if (!$root.StartsWith($repo.TrimEnd('\') + '\', [StringComparison]::OrdinalIgnoreCase)) { throw '네이티브 패키지는 저장소 안에 준비해야 합니다.' }
$packages = @(
    @{ Name='skiasharp.nativeassets.win32'; Version='3.119.4'; Hash='RFv9fJMFUi44URCmcqQ/Fay/s2tcmFxa9UDbU0+ZzrOn3fkzogWH7gUnsU7fGxnLmxZ+eBvqJ1yis7d9mgJZzw==' },
    @{ Name='harfbuzzsharp.nativeassets.win32'; Version='8.3.1.5'; Hash='6Pmlfg3vn+ojrhs6nglE/KMOiWBOZtMCtcoW08kKSi6U62YRrKQ6M5SLvJWGhPdCO/H3VMeezbU3xs3R1NhH3A==' }
)
[IO.Directory]::CreateDirectory($root) | Out-Null
# 고정된 NuGet 패키지의 SHA-512를 확인한 뒤 네이티브 렌더러만 배포에 사용합니다.
foreach ($package in $packages) {
    $name = $package.Name; $version = $package.Version
    $archive = Join-Path $root "$name.$version.zip"
    Invoke-WebRequest -Uri "https://api.nuget.org/v3-flatcontainer/$name/$version/$name.$version.nupkg" -OutFile $archive
    $stream = [IO.File]::OpenRead($archive)
    $sha = [Security.Cryptography.SHA512]::Create()
    try { $hash = [Convert]::ToBase64String($sha.ComputeHash($stream)) } finally { $sha.Dispose(); $stream.Dispose() }
    if ($hash -ne $package.Hash) { throw "네이티브 패키지 해시가 일치하지 않습니다. $name" }
    Expand-Archive -LiteralPath $archive -DestinationPath (Join-Path $root "$name\$version") -Force
}
