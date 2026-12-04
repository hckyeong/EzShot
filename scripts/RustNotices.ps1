# 패키지에 포함된 고지를 찾고 누락 시 검증된 동일 버전의 원본 고지로 보완합니다.
function Get-RustPackageNotices($Package, [string] $SupplementRoot) {
    $directory = [IO.Path]::GetDirectoryName($Package.manifest_path)
    $label = "$($Package.name)-$($Package.version)"
    $notices = @(Get-ChildItem -LiteralPath $directory -File | Where-Object {
        $_.Name -match '^(LICEN[SC]E|COPYING|COPYRIGHT|NOTICE|UNLICENSE)([-_.].*)?$'
    } | Select-Object -ExpandProperty FullName)
    if ($Package.license_file) {
        $file = [IO.Path]::GetFullPath((Join-Path $directory $Package.license_file))
        $prefix = $directory.TrimEnd('\', '/') + [IO.Path]::DirectorySeparatorChar
        if (!$file.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) { throw "라이선스 경로가 패키지 밖입니다. $label" }
        if ($file -notin $notices -and (Test-Path -LiteralPath $file -PathType Leaf)) { $notices += $file }
    }
    $upstream = $null
    if ($notices.Count -eq 0) {
        $catalog = Get-Content -LiteralPath (Join-Path $SupplementRoot 'manifest.json') -Raw | ConvertFrom-Json
        $entries = @($catalog | Where-Object { $_.name -ceq $Package.name -and $_.version -ceq $Package.version })
        if ($entries.Count -ne 1) { throw "배포 고지가 없습니다. 해당 버전의 공식 고지를 보완해 주세요: $label" }
        $upstream = $entries[0]
        $vcs = Get-Content -LiteralPath (Join-Path $directory '.cargo_vcs_info.json') -Raw | ConvertFrom-Json
        if ($upstream.license -cne $Package.license -or $upstream.commit -cne $vcs.git.sha1) {
            throw "보완 고지의 라이선스 또는 원본 커밋이 패키지와 다릅니다. $label"
        }
        foreach ($item in $upstream.files) {
            if (!$item.file -or [IO.Path]::GetFileName($item.file) -cne $item.file) { throw "보완 고지 파일명이 잘못되었습니다. $label" }
            $file = Join-Path (Join-Path $SupplementRoot $label) $item.file
            if (!(Test-Path -LiteralPath $file -PathType Leaf) -or (Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ine $item.sha256) {
                throw "보완 고지가 없거나 해시가 일치하지 않습니다. $label / $($item.file)"
            }
            $notices += $file
        }
    }
    if ($notices.Count -eq 0 -or @($notices | Where-Object { (Get-Item -LiteralPath $_).Length -eq 0 }).Count -gt 0) {
        throw "비어 있는 고지를 배포할 수 없습니다. $label"
    }
    [pscustomobject]@{ Files = @($notices); Upstream = $upstream }
}
