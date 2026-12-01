# 构建并打包 出厂校准工装(独立安装，和 dsat 主应用解耦)
# 用法: powershell -ExecutionPolicy Bypass -File installer\package.ps1
$ErrorActionPreference = "Stop"
$root  = Split-Path -Parent $PSScriptRoot          # dsat_cal\
$sln   = Join-Path $root "dsat_cal.sln"
$dist  = Join-Path $PSScriptRoot "dist\dsat_cal"

# 1. 定位 MSBuild(VS2019)
$vswhere = "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe"
$vsPath  = & $vswhere -latest -products * -property installationPath
$msb     = Join-Path $vsPath "MSBuild\Current\Bin\MSBuild.exe"
if (-not (Test-Path $msb)) { throw "未找到 MSBuild: $msb" }

# 2. 编译 Release
& $msb $sln /t:Rebuild /p:Configuration=Release /v:minimal /nologo
if ($LASTEXITCODE -ne 0) { throw "编译失败" }

# 3. 暂存
if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Force -Path $dist | Out-Null
New-Item -ItemType Directory -Force -Path "$dist\samples" | Out-Null

$uiBin = "$root\dsat_cal.UI\bin\Release"
Copy-Item "$uiBin\dsat_cal.UI.exe" $dist -Force
Copy-Item "$uiBin\dsat_cal.Engine.exe" $dist -Force
# OpenCvSharp 托管库 + 原生库（ChArUco 检测依赖）
Copy-Item "$uiBin\OpenCvSharp.dll" $dist -Force
Copy-Item "$uiBin\System.Buffers.dll", "$uiBin\System.Memory.dll",
         "$uiBin\System.Numerics.Vectors.dll", "$uiBin\System.Runtime.CompilerServices.Unsafe.dll" $dist -Force
Copy-Item "$uiBin\dll\x64" "$dist\dll\x64" -Recurse -Force
Copy-Item "$uiBin\dll\x86" "$dist\dll\x86" -Recurse -Force
# 视觉算法库
Copy-Item "$uiBin\dsat_cal.Vision.dll" $dist -Force
Copy-Item "$uiBin\dsat.Shared.dll" $dist -Force

Copy-Item "$root\samples\*_input.json" "$dist\samples" -Force
Copy-Item "$root\README.md" $dist -Force -ErrorAction SilentlyContinue

# 4. 生成绿色版 zip
$zip = Join-Path $PSScriptRoot "dsat_cal_Portable_1.0.0.zip"
if (Test-Path $zip) { Remove-Item $zip -Force }
Compress-Archive -Path "$dist\*" -DestinationPath $zip
Write-Output "绿色版: $zip"

# 5. 若安装了 Inno Setup 则编译安装包
$iscc = Get-Command ISCC.exe -ErrorAction SilentlyContinue
if ($iscc) {
    & $iscc.Source (Join-Path $PSScriptRoot "dsat_cal.iss")
    Write-Output "安装包已生成(见 installer 输出目录)"
} else {
    Write-Output "未检测到 Inno Setup(ISCC.exe)，已跳过安装包编译；绿色版 zip 可直接分发。"
}
