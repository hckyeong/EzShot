param(
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string] $Version,
    [string] $PrivateKeyPath = 'artifacts\private\update-signing\ezshot-update.key',
    [string] $CompilerPath,
    [string] $ReleaseNotesPath
)
$ErrorActionPreference = 'Stop'
$repo = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
# 게시 요청은 고정 저장소의 HTTPS API에만 전송하고 인증 헤더를 출력하지 않습니다.
function Invoke-ReleaseApi([string] $Method, [string] $Suffix, $Body = $null) {
    $request = @{ Uri = "https://api.github.com/repos/hckyeong/EzShot$Suffix"; Method = $Method; Headers = $headers; MaximumRedirection = 0; TimeoutSec = 120 }
    if ($null -ne $Body) { $request.Body = ($Body | ConvertTo-Json -Depth 8); $request.ContentType = 'application/json; charset=utf-8' }
    Invoke-RestMethod @request
}

Push-Location $repo
$oldPrompt = $env:GIT_TERMINAL_PROMPT
$oldInteractive = $env:GCM_INTERACTIVE
try {
    $branch = (& git branch --show-current).Trim()
    if ($LASTEXITCODE -ne 0 -or $branch -ne 'main') { throw 'main 브랜치에서만 정식 배포할 수 있습니다.' }
    $dirty = & git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $dirty) { throw '정식 배포 전에 변경 사항을 커밋하고 main에 푸시해 주세요.' }
    $commit = (& git rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $commit -notmatch '^[a-f0-9]{40}$') { throw '현재 커밋을 확인하지 못했습니다.' }
    $keyPath = [IO.Path]::GetFullPath((Join-Path $repo $PrivateKeyPath))
    if (!(Test-Path -LiteralPath $keyPath -PathType Leaf)) { throw '로컬 업데이트 서명키가 필요합니다.' }

    # 기존 Git 로그인은 메모리에서만 사용하며 서명용 개인키는 외부로 전송하지 않습니다.
    $env:GIT_TERMINAL_PROMPT = '0'
    $env:GCM_INTERACTIVE = 'Never'
    $credential = "protocol=https`nhost=github.com`n`n" | git credential fill 2>$null
    if ($LASTEXITCODE -ne 0) { throw '먼저 GitHub에 Git 로그인을 해 주세요.' }
    $tokenLine = @($credential | Where-Object { $_.StartsWith('password=') })
    if ($tokenLine.Count -ne 1) { throw 'GitHub 인증 정보를 확인하지 못했습니다.' }
    $headers = @{ Authorization = 'Bearer ' + $tokenLine[0].Substring(9); Accept = 'application/vnd.github+json'; 'User-Agent' = 'EzShot-release' }
    $credential = $null; $tokenLine = $null
    $repository = Invoke-ReleaseApi GET ''
    if ($repository.id -ne 1401309548 -or $repository.full_name -cne 'hckyeong/EzShot' -or $repository.private) { throw '지정한 공개 저장소의 신원이 일치하지 않습니다.' }
    $remote = Invoke-ReleaseApi GET '/git/ref/heads/main'
    if ($remote.object.sha -cne $commit) { throw '로컬 커밋과 GitHub main이 다릅니다. 먼저 푸시해 주세요.' }
    $immutable = Invoke-ReleaseApi GET '/immutable-releases'
    if (!$immutable.enabled) { throw '배포 전에 GitHub 릴리스 변경 금지를 활성화해 주세요.' }
    try {
        $latest = Invoke-ReleaseApi GET '/releases/latest'
        if ($latest.tag_name -notmatch '^v(\d+\.\d+\.\d+)$' -or [version]$Version -le [version]$Matches[1]) { throw '현재 정식 릴리스보다 높은 버전을 지정해 주세요.' }
    } catch {
        if (!$_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 404) { throw }
    }

    $outputName = 'EzShot-release-' + $Version.Replace('.', '-') + '-' + [Guid]::NewGuid().ToString('N').Substring(0, 8)
    & (Join-Path $PSScriptRoot 'Build-TauriRustInstaller.ps1') -Version $Version -OutputName $outputName -CompilerPath $CompilerPath
    # 빌드 도구가 모두 끝난 후 로컬 서명 도구에만 비밀키 파일 경로를 전달합니다.
    $cargo = Join-Path $repo 'artifacts\toolchain\rust\cargo\bin\cargo.exe'
    & $cargo build --locked --release --manifest-path scripts/update-signer/Cargo.toml
    if ($LASTEXITCODE -ne 0) { throw '로컬 서명 도구 빌드에 실패했습니다.' }
    $signer = Join-Path $env:CARGO_TARGET_DIR 'release\ezshot-update-signer.exe'
    & (Join-Path $PSScriptRoot 'New-UpdateManifest.ps1') -Version $Version -Commit $commit -PrivateKeyPath $keyPath -SignerPath $signer
    $dirty = & git status --porcelain --untracked-files=normal
    if ($LASTEXITCODE -ne 0 -or $dirty -or (& git rev-parse HEAD).Trim() -cne $commit) { throw '빌드 도중 소스가 변경되어 게시를 중단했습니다.' }

    # 네 파일을 초안에 모두 올린 후 한 번에 공개하여 불완전한 업데이트가 노출되지 않도록 합니다.
    $notes = if ($ReleaseNotesPath) { [IO.File]::ReadAllText((Resolve-Path -LiteralPath $ReleaseNotesPath).Path, [Text.Encoding]::UTF8) } else { '서명 검증을 사용하는 Windows x64 업데이트입니다. 설치파일과 대응 소스를 함께 제공합니다.' }
    $release = Invoke-ReleaseApi POST '/releases' @{
        tag_name = "v$Version"; target_commitish = $commit; name = "EzShot $Version"; draft = $true; prerelease = $false
        body = $notes
    }
    $releaseId = [long]$release.id
    foreach ($name in @('EzShotSetup.exe', 'EzShot-Source.zip', 'ezshot-update.json', 'ezshot-update.json.minisig')) {
        $path = Join-Path $repo "artifacts\installer\$name"
        $asset = Invoke-RestMethod -Uri "https://uploads.github.com/repos/hckyeong/EzShot/releases/$releaseId/assets?name=$name" -Method Post -Headers $headers -InFile $path -ContentType 'application/octet-stream' -MaximumRedirection 0 -TimeoutSec 600
        if ($asset.name -cne $name -or $asset.size -ne (Get-Item -LiteralPath $path).Length) { throw "릴리스 자산 업로드 확인 실패: $name" }
    }
    $published = Invoke-ReleaseApi PATCH "/releases/$releaseId" @{ draft = $false; make_latest = 'true' }
    if ($published.draft) { throw '릴리스가 아직 초안 상태입니다.' }
    Write-Host "정식 업데이트 게시 완료: https://github.com/hckyeong/EzShot/releases/tag/v$Version"
} finally {
    $headers = $null; $credential = $null; $tokenLine = $null
    $env:GIT_TERMINAL_PROMPT = $oldPrompt
    $env:GCM_INTERACTIVE = $oldInteractive
    Pop-Location
}
