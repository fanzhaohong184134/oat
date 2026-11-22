# Installer Packaging

This folder contains the installer packaging pipeline for `dsat`.

## What it does

- Builds the full solution in `Release`.
- Collects the main app + child executables + dependent libraries into a staging folder.
- Creates an installable EXE using Inno Setup.
- Installer supports custom install directory selection.
- Runtime-generated data (for example, `device_info` and sample records) is cleaned from staging before packaging.
- Installer payload includes runtime folders:
  - `IMU_sample/record`
  - `camera_captures/record`
  - `camera_captures/log`
  - `camera_captures/preview_stream`

## Install components

| Component | Content | Default |
|---|---|---|
| 数字对中调节仪主机软件 | `dsat.exe` + 标定子工具 + 运行时目录 | always installed |
| 数字对中调节仪校准台 | `dsat_adj.exe` + `CalibrationEngine.exe` + 开始菜单快捷方式 | **unchecked (opt-in)** |

The calibration bench is an opt-in checkbox on the installer's component selection page.
It is off by default, so a standard installation only deploys the field measurement software.

## Files

- `BuildInstaller.ps1`: one-click build + package script.
- `Setup.iss`: Inno Setup script.

## Usage

Run from repository root:

```powershell
powershell -ExecutionPolicy Bypass -File .\installer\BuildInstaller.ps1
```

Optional flags:

```powershell
# Only prepare staging files, skip installer EXE compile
powershell -ExecutionPolicy Bypass -File .\installer\BuildInstaller.ps1 -SkipIscc

# Skip project build, package from existing Release output
powershell -ExecutionPolicy Bypass -File .\installer\BuildInstaller.ps1 -SkipBuild
```

Silent install (for CI / bulk deployment):

```powershell
# Default: host software only
.\installer\output\dsat_Setup_1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART

# With calibration bench
.\installer\output\dsat_Setup_1.0.0.exe /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /TASKS="calibbench"
```

## Output

- Staging payload: `installer/_staging/app`
- Installer EXE: `installer/output`

## Requirement

- Inno Setup 6 (`ISCC.exe`) is required to compile installer EXE.
- If ISCC is missing, the script still prepares complete staging payload and prints manual compile command.
- The target machine needs .NET Framework 4.6.1 or later; the installer checks this at startup and aborts with a clear message if missing.
