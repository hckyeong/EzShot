param(
    [Parameter(Mandatory = $true)][string] $ProductDir,
    [Parameter(Mandatory = $true)][string] $OutputDir,
    [Parameter(Mandatory = $true)][string] $DotnetPath,
    [Parameter(Mandatory = $true)][string] $SamplesDir,
    [switch] $LifetimeOnly,
    [switch] $CropOnly,
    [switch] $ExportEnhancementsOnly,
    [switch] $RecordingOwnerOnly,
    [switch] $CanvasResolutionOnly,
    [switch] $TimelineFitOnly,
    [switch] $CpuPreviewOnly,
    [switch] $AssetInsertOnly,
    [switch] $SettingsImportOnly,
    [switch] $LibrarySelectionOnly,
    [switch] $TimelineSnappingOnly,
    [switch] $CpuPreviewEndOnly,
    [switch] $CpuPreviewBenchmarkOnly,
    [switch] $SeekPreviewOnly,
    [switch] $SeekPreviewBenchmarkOnly,
    [switch] $SeekPreviewSteadyBenchmarkOnly,
    [string] $WorkspaceSource = '',
    [ValidateRange(30, 3600)][int] $TimeoutSeconds = 600,
    [string] $WindowsSdkPath = ''
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$productPath = (Resolve-Path -LiteralPath $ProductDir).Path.TrimEnd('\', '/')
$outputPath = [System.IO.Path]::GetFullPath($OutputDir).TrimEnd('\', '/')
$dotnet = (Resolve-Path -LiteralPath $DotnetPath).Path
$dotnetDirectory = Split-Path -Parent $dotnet
$previousDotnetRoot = $env:DOTNET_ROOT
$previousDotnetRootX64 = $env:DOTNET_ROOT_X64
$previousPath = $env:PATH

# 두 경로의 포함 관계를 판정하여 제품 폴더에 검사 파일을 쓰지 않도록 합니다.
function Test-WithinPath([string] $Child, [string] $Parent) {
    return $Child.Equals($Parent, [StringComparison]::OrdinalIgnoreCase) -or
        $Child.StartsWith($Parent + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)
}

# 실제 제품의 DLL·PRI·XBF를 상대 경로와 해시로 기록합니다.
function Get-ProductHashes([string] $Root) {
    return @(Get-ChildItem -LiteralPath $Root -Recurse -File |
        Where-Object { $_.Extension -in '.dll', '.pri', '.xbf' } |
        ForEach-Object {
            [pscustomobject]@{
                path = [IO.Path]::GetRelativePath($Root, $_.FullName)
                sha256 = (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash
            }
        } | Sort-Object path)
}

# 해시 목록의 파일이 모두 존재하고 원본과 동일한지 검증합니다.
function Assert-ProductHashes([string] $Root, [object[]] $Hashes) {
    foreach ($entry in $Hashes) {
        $path = Join-Path $Root $entry.path
        if (!(Test-Path -LiteralPath $path -PathType Leaf) -or
            (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $entry.sha256) {
            throw "제품 파일 해시가 다릅니다: $path"
        }
    }
}

if ((Test-WithinPath $outputPath $productPath) -or (Test-WithinPath $productPath $outputPath)) {
    throw '검사 출력 폴더와 제품 폴더는 서로 포함될 수 없습니다.'
}
if (!(Test-WithinPath $outputPath $repoRoot) -or $outputPath -eq $repoRoot) {
    throw '검사 출력 폴더는 저장소 아래의 별도 새 폴더로 지정해야 합니다.'
}
if (Test-Path -LiteralPath $outputPath) {
    throw '검사 출력 폴더가 이미 존재합니다. 실행 중 파일과 이전 결과 보호를 위해 새 폴더를 지정하세요.'
}
foreach ($file in @('EzShot.App.dll', 'EzShot.Core.dll', 'EzShot.Infrastructure.dll', 'EzShot.ImageEditing.ShareX.dll', 'EzShot.App.pri', 'tools/ffmpeg/ffmpeg.exe')) {
    if (!(Test-Path -LiteralPath (Join-Path $productPath $file) -PathType Leaf)) { throw "제품 파일 누락: $file" }
}
New-Item -ItemType Directory -Path $outputPath | Out-Null
if ($LifetimeOnly) {
    if (!(Test-Path -LiteralPath (Join-Path $WorkspaceSource 'current-project.json'))) { throw '수명 검사에 재개할 검사 프로젝트가 필요합니다.' }
    Copy-Item -LiteralPath $WorkspaceSource -Destination (Join-Path $outputPath 'workspace') -Recurse
    $sourceWorkspace = (Resolve-Path -LiteralPath $WorkspaceSource).Path
    $copiedWorkspace = Join-Path $outputPath 'workspace'
    foreach ($index in Get-ChildItem -LiteralPath (Join-Path $copiedWorkspace 'MediaLibrary') -Filter 'library.json*' -File) {
        $assets = @(Get-Content -LiteralPath $index.FullName -Raw | ConvertFrom-Json)
        foreach ($asset in $assets) {
            foreach ($field in @('VideoPath', 'AudioPath')) {
                if ($asset.$field) {
                    $relative = [IO.Path]::GetRelativePath($sourceWorkspace, $asset.$field)
                    if ($relative.StartsWith('..')) { throw '수명 검사 복제는 원본 검사 보관소 내부 파일만 허용합니다.' }
                    $asset.$field = [IO.Path]::GetFullPath((Join-Path $copiedWorkspace $relative))
                }
            }
        }
        ConvertTo-Json -InputObject $assets -Depth 8 | Set-Content -LiteralPath $index.FullName -Encoding utf8
    }
}
$runnerPath = Join-Path $outputPath 'runner'
$reportPath = Join-Path $outputPath 'results.json'
$summaryPath = Join-Path $outputPath 'execution.json'
$process = $null
$hashes = Get-ProductHashes $productPath
$hashes | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $outputPath 'product-hashes.json') -Encoding utf8
$passed = $false
$failure = $null
$processExitCode = $null
try {
    $env:DOTNET_ROOT = $dotnetDirectory
    $env:DOTNET_ROOT_X64 = $dotnetDirectory
    $env:PATH = $dotnetDirectory + [IO.Path]::PathSeparator + $previousPath
    $version = & $dotnet --version
    if ($LASTEXITCODE -ne 0 -or $version -notmatch '^10\.') { throw '지정한 dotnet 경로에 .NET 10 SDK가 필요합니다.' }
    $project = Join-Path $repoRoot 'tests\EzShot.App.VideoSmokeTests\EzShot.App.VideoSmokeTests.csproj'
    $arguments = @('build', $project, '-c', 'Release', '-r', 'win-x64',
        "-p:ProductDir=$productPath", "-p:OutputPath=$runnerPath\", "-p:OutDir=$runnerPath\",
        '-p:AppendTargetFrameworkToOutputPath=false', '-p:AppendRuntimeIdentifierToOutputPath=false',
        '-nr:false', '-p:UseSharedCompilation=false')
    if ($WindowsSdkPath) { $arguments += "-p:WindowsSdkDir=$WindowsSdkPath" }
    & $dotnet @arguments
    if ($LASTEXITCODE -ne 0) { throw '숨김 영상 편집기 검사 프로젝트 빌드 실패' }

    # 제품 런타임과 원본 XAML 리소스를 전용 실행 폴더에 복사합니다.
    Get-ChildItem -LiteralPath $productPath -Force | ForEach-Object {
        Copy-Item -LiteralPath $_.FullName -Destination $runnerPath -Recurse -Force
    }
    Assert-ProductHashes $runnerPath $hashes
    Assert-ProductHashes $productPath $hashes

    $executable = Join-Path $runnerPath 'EzShot.App.VideoSmokeTests.exe'
    if (!(Test-Path -LiteralPath $executable -PathType Leaf)) { throw '검사 실행 파일이 생성되지 않았습니다.' }
    # 앱 호스트를 직접 실행하여 WinUI PRI 기준 경로를 유지하고 사용자 포커스를 변경하지 않습니다.
    $arguments = @('"' + $reportPath + '"', '"' + (Join-Path $outputPath 'workspace') + '"', '"' + (Resolve-Path -LiteralPath $SamplesDir).Path + '"')
    if ($LifetimeOnly) { $arguments += '--lifetime-only' }
    if ($CropOnly) { $arguments += '--crop-only' }
    if ($ExportEnhancementsOnly) { $arguments += '--export-enhancements-only' }
    if ($RecordingOwnerOnly) { $arguments += '--recording-owner-only' }
    if ($CanvasResolutionOnly) { $arguments += '--canvas-resolution-only' }
    if ($TimelineFitOnly) { $arguments += '--timeline-fit-only' }
    if ($CpuPreviewOnly) { $arguments += '--cpu-preview-only' }
    if ($AssetInsertOnly) { $arguments += '--asset-insert-only' }
    if ($SettingsImportOnly) { $arguments += '--settings-import-only' }
    if ($LibrarySelectionOnly) { $arguments += '--library-selection-only' }
    if ($TimelineSnappingOnly) { $arguments += '--timeline-snapping-only' }
    if ($CpuPreviewEndOnly) { $arguments += '--cpu-preview-end-only' }
    if ($CpuPreviewBenchmarkOnly) { $arguments += '--cpu-preview-benchmark-only' }
    if ($SeekPreviewOnly) { $arguments += '--seek-preview-only' }
    if ($SeekPreviewBenchmarkOnly) { $arguments += '--seek-preview-benchmark-only' }
    if ($SeekPreviewSteadyBenchmarkOnly) { $arguments += '--seek-preview-steady-benchmark-only' }
    $process = Start-Process -FilePath $executable -ArgumentList ($arguments -join ' ') -WorkingDirectory $runnerPath -WindowStyle Hidden -PassThru
    if (!$process.WaitForExit($TimeoutSeconds * 1000)) {
        $running = Get-Process -Id $process.Id -ErrorAction SilentlyContinue
        if ($null -ne $running -and $running.Path -and $running.Path.Equals($executable, [StringComparison]::OrdinalIgnoreCase)) {
            Stop-Process -Id $running.Id -Force -ErrorAction SilentlyContinue
        }
        throw "숨김 영상 편집기 검사 제한시간 초과: $TimeoutSeconds 초"
    }
    $process.Refresh()
    $processExitCode = $process.ExitCode
    if ($processExitCode -ne 0) { throw "검사 프로세스 비정상 종료: $processExitCode" }
    if (!(Test-Path -LiteralPath $reportPath -PathType Leaf)) { throw '구조화된 검사 결과가 없습니다.' }
    $report = Get-Content -LiteralPath $reportPath -Raw -Encoding utf8 | ConvertFrom-Json
    if (!$report.completed -or !$report.passed -or @($report.results).Count -eq 0 -or @($report.results | Where-Object { !$_.pass }).Count -gt 0) {
        throw '검사 결과에 실패 또는 미완료 단계가 있습니다.'
    }
    # 첫 프로세스를 종료한 뒤 같은 설정만 새 프로세스에서 읽어 복원한다.
    if ($SettingsImportOnly) {
        $restoreReport = Join-Path $outputPath 'settings-restore-results.json'
        $restoreArguments = @('"' + $restoreReport + '"', '"' + (Join-Path $outputPath 'workspace') + '"', '"' + (Resolve-Path -LiteralPath $SamplesDir).Path + '"', '--settings-restore-only')
        $restore = Start-Process -FilePath $executable -ArgumentList ($restoreArguments -join ' ') -WorkingDirectory $runnerPath -WindowStyle Hidden -PassThru
        try {
            if (!$restore.WaitForExit(60000)) { Stop-Process -Id $restore.Id -Force; throw '새 프로세스 설정 복원 검사 시간 초과' }
            $restore.Refresh()
            if ($restore.ExitCode -ne 0) { throw '새 프로세스 설정 복원 검사 실패' }
            $restored = Get-Content -LiteralPath $restoreReport -Raw -Encoding utf8 | ConvertFrom-Json
            if (!$restored.completed -or !$restored.passed) { throw '새 프로세스 설정 복원 결과가 유효하지 않습니다.' }
        }
        finally { $restore.Dispose() }
    }
    Assert-ProductHashes $runnerPath $hashes
    Assert-ProductHashes $productPath $hashes
    $passed = $true
}
catch {
    $failure = $_.Exception.Message
}
finally {
    $env:DOTNET_ROOT = $previousDotnetRoot
    $env:DOTNET_ROOT_X64 = $previousDotnetRootX64
    $env:PATH = $previousPath
    if ($null -ne $process) { $process.Dispose() }
    [pscustomobject]@{
        schemaVersion = 1
        passed = $passed
        error = $failure
        productDir = $productPath
        runnerDir = $runnerPath
        resultPath = $reportPath
        exitCode = $processExitCode
        verifiedFiles = $hashes.Count
    } | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $summaryPath -Encoding utf8
}
if (!$passed) { Write-Error $failure; exit 1 }
Write-Output "숨김 영상 편집기 검사 통과: $reportPath"
