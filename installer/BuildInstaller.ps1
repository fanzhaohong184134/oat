param(
    [string]$Configuration = "Release",
    [string]$Platform = "",
    [ValidateSet("dsat","dsat_cal","both")]
    [string]$Target = "both",
    [switch]$SkipBuild,
    [switch]$SkipIscc
)

$ErrorActionPreference = "Stop"

function Resolve-MSBuild {
    $candidates = @(
        "C:\Program Files (x86)\Microsoft Visual Studio\2019\Community\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files (x86)\Microsoft Visual Studio\2019\Enterprise\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Professional\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files\Microsoft Visual Studio\2022\Enterprise\MSBuild\Current\Bin\MSBuild.exe",
        "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe"
    )
    foreach ($p in $candidates) { if (Test-Path $p) { return $p } }
    $vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
    if (Test-Path $vswhere) {
        $vsPath = & $vswhere -latest -products * -requires Microsoft.Component.MSBuild -property installationPath
        if ($vsPath) {
            $msb = Join-Path $vsPath "MSBuild\Current\Bin\MSBuild.exe"
            if (Test-Path $msb) { return $msb }
        }
    }
    $cmd = Get-Command msbuild -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    throw "MSBuild not found."
}

function Resolve-ISCC {
    $candidates = @(
        (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    foreach ($p in $candidates) { if (Test-Path $p) { return $p } }
    $cmd = Get-Command ISCC.exe -ErrorAction SilentlyContinue
    if ($cmd) { return $cmd.Source }
    return $null
}

# VC++ 2015-2022 运行时 DLL（原生 DLL 依赖：OpenCvSharpExtern、libcurl、websockets 等）
function Copy-VCRuntime {
    param([string]$StageApp)
    $vcRuntime = @(
        "vcruntime140.dll",
        "vcruntime140_1.dll",
        "msvcp140.dll",
        "msvcp140_1.dll",
        "msvcp140_2.dll"
    )
    $sysDir = Join-Path $env:SystemRoot "System32"
    foreach ($dll in $vcRuntime) {
        $src = Join-Path $sysDir $dll
        if (Test-Path $src) {
            Copy-Item $src (Join-Path $StageApp $dll) -Force
            Write-Host "  [VC Runtime] $dll -> staged"
        } else {
            Write-Warning "  [VC Runtime] Not found: $src"
        }
    }
}

function Build-DSAt {
    param([string]$Config, [string]$Plat, [bool]$DoBuild, [bool]$DoIscc)
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $sln = Join-Path $repoRoot "dsat.sln"
    $mainOut = Join-Path $repoRoot "dsat\bin\$Config"
    $adjOut = Join-Path $repoRoot "dsat\bin\$Config"
    $stageRoot = Join-Path $repoRoot "installer\_staging"
    $stageApp = Join-Path $stageRoot "app"
    $outDir = Join-Path $repoRoot "installer\output"
    $issPath = Join-Path $PSScriptRoot "dsat\Setup.iss"

    if (-not (Test-Path $sln)) { throw "Solution not found: $sln" }

    if ($DoBuild) {
        $genVer = Join-Path $repoRoot "dsat\generate_version.bat"
        if (Test-Path $genVer) { & $genVer }
        $msbuild = Resolve-MSBuild
        Write-Host "[1/5] Building dsat.sln..."
        $buildArgs = @($sln, "/t:Build", "/p:Configuration=$Config", "/verbosity:minimal")
        if (-not [string]::IsNullOrWhiteSpace($Plat)) { $buildArgs += "/p:Platform=$Plat" }
        & $msbuild @buildArgs
        if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
    }

    Write-Host "[2/5] Preparing staging directory..."
    if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stageApp -Force | Out-Null
    if (-not (Test-Path $mainOut)) { throw "Main output folder not found: $mainOut" }
    Copy-Item (Join-Path $mainOut "*") $stageApp -Recurse -Force

    # Child calibration apps
    $childOutputDirs = @(
        (Join-Path $repoRoot "src\shared\DataProcessing\Calibration\CameraCalibrationApp\bin\$Config"),
        (Join-Path $repoRoot "src\shared\DataProcessing\Calibration\InstrumentCalibrationApp\bin\$Config"),
        (Join-Path $repoRoot "src\shared\DataProcessing\Calibration\MountingCalibrationApp\bin\$Config"),
        (Join-Path $repoRoot "src\shared\DataProcessing\PostProcessing\PostProcessingApp\bin\$Config")
    )
    foreach ($childOut in $childOutputDirs) {
        if (Test-Path $childOut) {
            Get-ChildItem -Path $childOut -File | ForEach-Object { Copy-Item $_.FullName (Join-Path $stageApp $_.Name) -Force }
        }
    }

    # Calibration bench (dsat_adj) + engine + dsat_cal.Shared.dll: optional install component
    $calibBenchFiles = @("dsat_adj.exe", "dsat_adj.exe.config", "dsat_cal.Engine.exe", "dsat_cal.Shared.dll")
    foreach ($name in $calibBenchFiles) {
        $src = Join-Path $adjOut $name
        if (Test-Path $src) { Copy-Item $src (Join-Path $stageApp $name) -Force }
        else { Write-Warning "Missing calibration bench file: $src" }
    }

    # Runtime folders
    $runtimeDirs = @("IMU_sample\record","camera_captures\record","camera_captures\log","camera_captures\preview_stream")
    foreach ($rel in $runtimeDirs) { New-Item -ItemType Directory -Path (Join-Path $stageApp $rel) -Force | Out-Null }

    # Clean runtime-generated data
    foreach ($rel in @("logs","camera_captures\logs","device_info")) {
        $p = Join-Path $stageApp $rel
        if (Test-Path $p) { Remove-Item $p -Recurse -Force -ErrorAction SilentlyContinue }
    }
    $cameraCapturesPath = Join-Path $stageApp "camera_captures"
    if (Test-Path $cameraCapturesPath) { Get-ChildItem -Path $cameraCapturesPath -Recurse -File | Remove-Item -Force -ErrorAction SilentlyContinue }
    $imuRecordPath = Join-Path $stageApp "IMU_sample\record"
    if (Test-Path $imuRecordPath) { Get-ChildItem -Path $imuRecordPath -Recurse -File | Remove-Item -Force -ErrorAction SilentlyContinue }

    # Remove legacy files
    foreach ($name in @("Wit.Example_BWT901BLE.exe","Wit.Example_BWT901BLE.exe.config")) {
        $f = Join-Path $stageApp $name
        if (Test-Path $f) { Remove-Item $f -Force -ErrorAction SilentlyContinue }
    }
    $legacyResource = Join-Path $stageApp "zh-CN\Wit.Example_BWT901BLE.resources.dll"
    if (Test-Path $legacyResource) { Remove-Item $legacyResource -Force -ErrorAction SilentlyContinue }

    # Remove pdb/xml
    Get-ChildItem -Path $stageApp -Recurse -Include *.pdb,*.xml | Remove-Item -Force -ErrorAction SilentlyContinue

    # VC++ runtime DLLs
    Write-Host "[2b/5] Copying VC++ runtime DLLs..."
    Copy-VCRuntime -StageApp $stageApp

    Write-Host "[3/5] Staging completed: $stageApp"

    if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

    if (-not $DoIscc) {
        Write-Host "[5/5] Skip installer compile (--SkipIscc)."
        return
    }

    $iscc = Resolve-ISCC
    if (-not $iscc) {
        Write-Warning "Inno Setup ISCC.exe not found. Staging is ready, but installer EXE was not generated."
        return
    }

    Write-Host "[4/5] Building dsat installer with Inno Setup..."
    & $iscc "/DSourceDir=$stageApp" "/DOutDir=$outDir" "/DCommitHash=$(Get-CommitHash)" $issPath
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }
    Write-Host "[5/5] dsat installer generated in: $outDir"
}

function Build-DSAtCal {
    param([string]$Config, [string]$Plat, [bool]$DoBuild, [bool]$DoIscc)
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $sln = Join-Path $repoRoot "dsat_cal.sln"
    $uiOut = Join-Path $repoRoot "dsat_cal\dsat_cal.UI\bin\$Config"
    $stageRoot = Join-Path $repoRoot "installer\_staging_cal"
    $stageApp = Join-Path $stageRoot "app"
    $outDir = Join-Path $repoRoot "installer\output"
    $issPath = Join-Path $PSScriptRoot "dsat_cal\Setup.iss"

    if (-not (Test-Path $sln)) { throw "Solution not found: $sln" }

    if ($DoBuild) {
        $msbuild = Resolve-MSBuild
        Write-Host "[1/5] Building dsat_cal.sln..."
        $buildArgs = @($sln, "/t:Build", "/p:Configuration=$Config", "/verbosity:minimal")
        if (-not [string]::IsNullOrWhiteSpace($Plat)) { $buildArgs += "/p:Platform=$Plat" }
        & $msbuild @buildArgs
        if ($LASTEXITCODE -ne 0) { throw "Build failed with exit code $LASTEXITCODE" }
    }

    Write-Host "[2/5] Preparing staging directory..."
    if (Test-Path $stageRoot) { Remove-Item $stageRoot -Recurse -Force }
    New-Item -ItemType Directory -Path $stageApp -Force | Out-Null
    if (-not (Test-Path $uiOut)) { throw "UI output folder not found: $uiOut" }
    Copy-Item (Join-Path $uiOut "*") $stageApp -Recurse -Force

    # Engine exe + Shared dll (from Engine bin)
    $engineOut = Join-Path $repoRoot "dsat_cal\dsat_cal.Engine\bin\$Config"
    if (Test-Path $engineOut) {
        Get-ChildItem -Path $engineOut -File | ForEach-Object { Copy-Item $_.FullName (Join-Path $stageApp $_.Name) -Force }
    }

    # dsat_cal.Shared.dll (from Shared bin)
    $sharedOut = Join-Path $repoRoot "src\shared\dsat_cal.Shared\bin\$Config"
    if (Test-Path $sharedOut) {
        Get-ChildItem -Path $sharedOut -File | ForEach-Object { Copy-Item $_.FullName (Join-Path $stageApp $_.Name) -Force }
    }

    # dsat.Shared.dll (from shared bin)
    $dsatSharedOut = Join-Path $repoRoot "src\shared\bin\$Config"
    if (Test-Path $dsatSharedOut) {
        Get-ChildItem -Path $dsatSharedOut -File | ForEach-Object { Copy-Item $_.FullName (Join-Path $stageApp $_.Name) -Force }
    }

    # Runtime folders
    $runtimeDirs = @(
        "device_info","device_info\AT1",
        "device_info\AT1\camera_calibration\input","device_info\AT1\camera_calibration\output",
        "device_info\AT1\mounting_calibration\input","device_info\AT1\mounting_calibration\output",
        "device_info\AT1\heading_calibration\input","device_info\AT1\heading_calibration\output",
        "device_info\AT1\factory_verification\input","device_info\AT1\factory_verification\output"
    )
    foreach ($rel in $runtimeDirs) { New-Item -ItemType Directory -Path (Join-Path $stageApp $rel) -Force | Out-Null }

    # Remove pdb/xml
    Get-ChildItem -Path $stageApp -Recurse -Include *.pdb,*.xml | Remove-Item -Force -ErrorAction SilentlyContinue

    # VC++ runtime DLLs
    Write-Host "[2b/5] Copying VC++ runtime DLLs..."
    Copy-VCRuntime -StageApp $stageApp

    Write-Host "[3/5] Staging completed: $stageApp"

    if (-not (Test-Path $outDir)) { New-Item -ItemType Directory -Path $outDir -Force | Out-Null }

    if (-not $DoIscc) {
        Write-Host "[5/5] Skip installer compile (--SkipIscc)."
        return
    }

    $iscc = Resolve-ISCC
    if (-not $iscc) {
        Write-Warning "Inno Setup ISCC.exe not found. Staging is ready, but installer EXE was not generated."
        return
    }

    Write-Host "[4/5] Building dsat_cal installer with Inno Setup..."
    & $iscc "/DSourceDir=$stageApp" "/DOutDir=$outDir" "/DCommitHash=$(Get-CommitHash)" $issPath
    if ($LASTEXITCODE -ne 0) { throw "ISCC failed with exit code $LASTEXITCODE" }
    Write-Host "[5/5] dsat_cal installer generated in: $outDir"
}

# ── Main ──
# 当前 git 短 commit（用于安装包文件名，便于区分部署版本）
function Get-CommitHash {
    $repoRoot = Split-Path -Parent $PSScriptRoot
    $hash = & git -C $repoRoot rev-parse --short HEAD 2>$null
    if ($LASTEXITCODE -eq 0 -and $hash) { return $hash.Trim() }
    return "nocommit"
}

if ($Target -eq "dsat" -or $Target -eq "both") {
    Build-DSAt -Config $Configuration -Plat $Platform -DoBuild (-not $SkipBuild) -DoIscc (-not $SkipIscc)
}
if ($Target -eq "dsat_cal" -or $Target -eq "both") {
    if ($Target -eq "both") { Write-Host "" }
    Build-DSAtCal -Config $Configuration -Plat $Platform -DoBuild (-not $SkipBuild) -DoIscc (-not $SkipIscc)
}

Write-Host ""
Write-Host "=== Installer output ==="
$outDir = Join-Path (Split-Path -Parent $PSScriptRoot) "installer\output"
if (Test-Path $outDir) {
    Get-ChildItem -Path $outDir -Filter *.exe | ForEach-Object {
        Write-Host ("  {0}  ({1:N1} MB)" -f $_.FullName, ($_.Length / 1MB))
    }
}
