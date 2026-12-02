param(
    [string] $Configuration = 'Release',
    [string] $RuntimeIdentifier = 'win-x64',
    [string] $PublishProfile = 'win-x64-portable',
    [string] $WindowsSdkPath = ''
)

$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Set-Location $repoRoot

$publishOutputDirectory = Join-Path $repoRoot 'artifacts\publish\EzShot-win-x64-portable'

function Get-RepoChildPath([string] $Path, [string] $Description) {
    $fullPath = [System.IO.Path]::GetFullPath($Path)
    $repoRootWithSeparator = $repoRoot.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    if (-not $fullPath.StartsWith($repoRootWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)) {
        throw "$Description must be inside the repository: $fullPath"
    }

    return $fullPath
}

function Clear-PublishOutputDirectory([string] $Path) {
    $safePath = Get-RepoChildPath -Path $Path -Description 'Publish output directory'

    if (Test-Path -LiteralPath $safePath) {
        Remove-Item -LiteralPath $safePath -Recurse -Force
    }
}

# 실행 중인 편집 내용을 종료하지 않고 사용 중인 게시 폴더의 교체를 거부합니다.
function Assert-PublishOutputNotInUse([string] $Path) {
    $safePath = Get-RepoChildPath -Path $Path -Description 'Publish output directory'
    $safePathWithSeparator = $safePath.TrimEnd('\', '/') + [System.IO.Path]::DirectorySeparatorChar

    $running = @(Get-Process -Name 'EzShot.App' -ErrorAction SilentlyContinue |
        Where-Object {
            $_.Path -and $_.Path.StartsWith($safePathWithSeparator, [System.StringComparison]::OrdinalIgnoreCase)
        })
    if ($running.Count -gt 0) {
        throw "게시 폴더의 EzShot이 실행 중입니다. 해당 앱을 닫은 뒤 다시 빌드하세요: $safePath"
    }
}

function Resolve-WindowsSdkPath([string] $RequestedPath) {
    if (-not [string]::IsNullOrWhiteSpace($RequestedPath)) {
        if (Test-Path -LiteralPath $RequestedPath -PathType Container) {
            return $RequestedPath
        }

        throw "Windows SDK path was not found: $RequestedPath"
    }

    $candidateRoots = @(
        ${env:ProgramFiles(x86)},
        $env:ProgramFiles
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }

    foreach ($root in $candidateRoots) {
        $candidate = Join-Path $root 'Windows Kits\10'
        if (Test-Path -LiteralPath $candidate -PathType Container) {
            return $candidate
        }
    }

    throw "Windows SDK path was not found. Install Windows 10/11 SDK or pass -WindowsSdkPath."
}

function Assert-SupportedPortableFolderTarget() {
    if ($RuntimeIdentifier -ne 'win-x64') {
        throw "Portable folder build supports only RuntimeIdentifier win-x64. Requested: $RuntimeIdentifier"
    }

    if ($PublishProfile -ne 'win-x64-portable') {
        throw "Portable folder build supports only PublishProfile win-x64-portable. Requested: $PublishProfile"
    }
}

# 실제 실행 엔진과 유지 대상 고지를 확인하고 제외된 파일이 다시 들어오는 것을 막습니다.
function Assert-PortableRuntime() {
    $safePublishDirectory = Get-RepoChildPath -Path $publishOutputDirectory -Description 'Publish output directory'

    foreach ($required in @('EzShot.App.exe', 'ezshot_native.dll', 'EzShot.NativeBridge.dll', 'EzShot.ImageEditing.ShareX.dll', 'SkiaSharp.dll', 'HarfBuzzSharp.dll', 'SkiaSharp.HarfBuzz.dll', 'libSkiaSharp.dll', 'libHarfBuzzSharp.dll')) {
        if (-not (Test-Path -LiteralPath (Join-Path $safePublishDirectory $required) -PathType Leaf)) {
            throw "게시 결과에 필수 실행 파일이 없습니다: $required"
        }
    }
    foreach ($license in @('rust', 'graphics', 'sharex', 'sharex-image-editor')) {
        if (-not (Test-Path -LiteralPath (Join-Path $safePublishDirectory "licenses\$license") -PathType Container)) {
            throw "게시 결과에 필수 라이선스 폴더가 없습니다: $license"
        }
    }
    $excluded = @(Get-ChildItem -LiteralPath $safePublishDirectory -Recurse -File | Where-Object {
        $_.Extension -eq '.pdb' -or $_.Name -match '^(ffmpeg|ffprobe)\.exe$|^(onnxruntime|DirectML).*\.dll$|^(lib)?(avcodec|avformat|avutil|avfilter|avdevice|swscale|swresample|postproc)(-?[0-9]+)?\.dll$'
    })
    if ($excluded.Count -gt 0) { throw "배포 제외 파일이 게시 결과에 포함되었습니다: $($excluded.Name -join ', ')" }
}

Assert-SupportedPortableFolderTarget
$resolvedWindowsSdkPath = Resolve-WindowsSdkPath -RequestedPath $WindowsSdkPath
Assert-PublishOutputNotInUse -Path $publishOutputDirectory
Clear-PublishOutputDirectory -Path $publishOutputDirectory

dotnet publish 'src\EzShot.App\EzShot.App.csproj' `
    -c $Configuration `
    -r $RuntimeIdentifier `
    -p:PublishProfile=$PublishProfile `
    "-p:TargetPlatformSdkPath=$resolvedWindowsSdkPath" `
    "-p:WindowsSdkPath=$resolvedWindowsSdkPath" `
    -p:TargetPlatformDisplayName=Windows `
    "-p:WarningsNotAsErrors=NU1900%3BNU1901%3BNU1902%3BNU1903%3BNU1904%3BNU1905"

if ($LASTEXITCODE -ne 0) {
    throw "dotnet publish failed with exit code $LASTEXITCODE"
}

Assert-PortableRuntime

$portableSizeMb = [Math]::Round((
        Get-ChildItem -LiteralPath $publishOutputDirectory -Recurse -File |
            Measure-Object -Property Length -Sum
    ).Sum / 1MB, 1)

Write-Host "Portable folder created: $publishOutputDirectory ($portableSizeMb MB)"
