# dsat_cal — 数字对中仪出厂校准工装

独立的出厂校准程序：**无界面引擎 exe** + **C# WinForms 界面**，与 dsat 主应用/后处理程序**完全解耦**（仅进程调用），可独立安装。

技术栈：.NET Framework 4.7.2 / C# / WinForms，零第三方依赖（JSON 用 `DataContractJsonSerializer`）。

## 组成

| 项目 | 产物 | 说明 |
|------|------|------|
| `dsat_cal.Engine` | `dsat_cal.Engine.exe` | 无界面引擎：0A/0B/0C/0D 解算+判据+写配置+归档 |
| `dsat_cal.UI` | `dsat_cal.UI.exe` | 界面：采集输入、调用引擎、展示结果 |
| `dsat_cal.Vision` | `dsat_cal.Vision.dll` | 视觉算法：ChArUco marker 检测 + 棋盘格角点 + Zhang 标定 + PnP（依赖 OpenCvSharp4） |
| `installer` | zip / Inno Setup | 独立打包安装 |
| `samples/SIM_DEV/input` | *_input.json | 可运行样例 |

## 构建

```powershell
# 需 Visual Studio 2019 (MSBuild) + .NET Framework 4.7.2 targeting pack
& "<VS>\MSBuild\Current\Bin\MSBuild.exe" dsat_cal.sln /t:Rebuild /p:Configuration=Release
```

## 打包（独立安装）

```powershell
powershell -ExecutionPolicy Bypass -File installer\package.ps1
# 产出: installer\dsat_cal_Portable_1.0.0.zip（绿色版）
#       若装了 Inno Setup(ISCC.exe) → 生成安装包
```

## 使用

- 界面：运行 `dsat_cal.UI.exe`，填设备编号/设备根目录，点各步骤按钮选输入 JSON 执行；引擎自动写 `device_info\<编号>\calibration_config.json` 并归档。
- 命令行：

```
dsat_cal.Engine.exe --step 0D --input samples\SIM_DEV\input\0D_input.json --output out.json --config calibration_config.json --device-root . --device-id AT1
```

## 校准流程与判据

| 步骤 | 内容 | 放行判据 |
|------|------|----------|
| 0A | 相机内参 | 重投影 RMS < 0.5 px |
| 0B | 天底点标定(δ_pitch/δ_roll) | 各次偏差 ≤ 0.05° |
| 0C | 航向 ψ_offset（≥8 方位） | 残差 < 0.1° |
| 0D | 综合验证（旋转一致性 + 外部真值） | σ_rot<0.3mm 且 外部真值绝对偏差≤0.3mm（必选） |

## 采集编排（旋转采集只 0C/0D 需要，且共用一次采集）

- 旋转台仅 **0C 与 0D** 需要，二者**共用一次 8/9 方位 step-and-stare 采集**；0A（棋盘格多姿态静态）、0B（铅垂静止多帧）不转台。
- 界面「采集编排」分组：设方位间隔°/方位数/每方位帧数/稳定秒 → 一键采集：
  - `采集 0B(静止)` → 生成 `acquired\0B_input.json`
  - `采集 0C/0D(多方位)` → 生成 `acquired\0C_input.json`、`acquired\0D_input.json`
  - 之后用步骤按钮选对应文件执行。
- 当前数据源为**模拟**（`Acquisition/Sim/SimulatedBench`），硬件访问抽象为 HAL 接口（`IRotaryStage`/`ISceneCapture`）；接入真实相机/旋转台/IMU 只需实现同接口替换模拟类。

## 数据源切换与真实驱动骨架

界面「数据源与硬件」有**数据源下拉（模拟 / 真实）**（无电动旋转台，界面无旋转台串口配置；多方位采集用手动挪位采样）：

- **模拟**：无硬件，按已知真值合成，端到端可跑通。
- **真实**：使用 `Acquisition/Real` 下的驱动：
  - `RealRotaryStage`（`System.IO.Ports` 串口，**可用实现**；协议 `MOVE/LOCK/STAT?`，按转台改命令帧即可）
  - `RealSceneCapture`（**完整实现** PnP 位姿→offset/H/姿态/方位 换算，含 Rodrigues）
  - 三个 IO 驱动：`IndustrialCameraSource`（相机 SDK，骨架）、`Bwt901ImuSource`（对接 `Bwt901ble`，骨架）、`OpenCvCharucoPnpSolver`（**含 OpenCvSharp 参考实现**，见下）。
  - 真实模式内参**自动从 `calibration_config.json` 读取**（`ConfigLoader`），未找到时用占位内参并提示先做 0A。

### 真实 PnP（ChArUco 板，OpenCvSharp4）

`OpenCvCharucoPnpSolver` 走 OpenCvSharp4 官方 API：`CvAruco.DetectMarkers → CharucoBoard.Assemble（PnP 解算）`。`OpenCvCharucoDetector`（位于 `dsat_cal.Vision`）用 `CvAruco.DetectMarkers` 检测 ArUco marker，`CharucoBoard` 两遍单应装配内角点，`ZhangCalibrator` 直接标定（marker 带唯一编码，无 180° 方向歧义）。

按物理靶标板修改 `OpenCvCharucoDetector` / `CharucoBoard` 的板参数（格数/尺寸/字典）；棋盘格检测器（`ChessboardDetector`）保留为纯棋盘格兼容路径。

接入真实硬件只需实现相机/IMU 两个骨架类的方法体（PnP 参考实现已给出），采集编排/引擎/界面/契约均无需改动。

### 相机 / IMU 接入的两种方式

- **委托注入（推荐，零耦合）**：用 `DelegatingCameraSource(grab, open)` 与 `DelegatingImuSource(read, open)` 把任意相机/IMU SDK 的读取封成委托传入，UI 无需引用厂商程序集。
- **Wit SDK 参考实现**：`Bwt901ImuSource` 在定义 `USE_WITSDK` 并引用 Wit SDK 后，用 `Bwt901ble.OnRecord + GetDeviceData(WitSensorKey.*)` 填 `ImuReading`（默认走骨架）。

## 手动挪位采样（无旋转台）

界面「手动挪位采样」分组：人工把设备转/挪到各位置，逐站触发，累积后生成与自动流程相同的输入契约。

- 设「名义方位°」→ 点 **采集本站(0C/0D)**（每站取『每方位帧数』帧，站数+1）；转到下一方位改角度再采，重复 ≥3 站（推荐 8 站）。
- 点 **生成0C/0D** 产出 `acquired\*.json`；**重置会话** 清空。
- 0B 不走手动会话（铅垂固定姿态，无需挪位），用 0B 面板的 **采集 0B(铅垂线)** 自动采集。
- 数据源同样可选模拟/真实；真实模式每站采当前物理位置。

## 连接自检与真机接线示例

- 「采集编排」分组的 **连接自检** 按钮：逐项检查 内参(config)、旋转台串口、场景采集一帧(相机+PnP+IMU)，输出 ✔/✖ 诊断。模拟模式全通过；真实模式会指出未接入的驱动。
- [Acquisition/Real/RealWiringSample.cs](dsat_cal.UI/Acquisition/Real/RealWiringSample.cs)：真机接线**示例模板** `RealWiringSample.BuildOrchestrator(...)`，展示如何用 `DelegatingCameraSource`/`DelegatingImuSource`/`OpenCvCharucoPnpSolver`/`RealSceneCapture`/`RealRotaryStage` 组装采集编排，按 TODO 填 SDK 调用即可。

输入/输出每项字段与存储位置见 [数据字典与接口说明.md](数据字典与接口说明.md)。

> Step 0D 执行时（带 `--device-root/--device-id` 或 `--report`）**自动生成填好的出厂校准报告** `factory_verification/output/calibration_report_<时间戳>.md`（含设备号/内参/δ/ψ/0D 指标与放行判定）。界面执行 0D 亦自动产出，点界面『打开最新报告』可直接查看。

方案与台架设计见 [../校准台研制详细方案设计.md](../校准台研制详细方案设计.md)、[../校准方案（靶标板自定位）.md](../校准方案（靶标板自定位）.md)、[../校准台设计指南与步骤.md](../校准台设计指南与步骤.md)。

## 说明

- PnP/角点检测由采集端（相机 SDK + OpenCV）完成，结果以 JSON 喂入引擎；引擎只做解算/判据/统计/存储，故零 native 依赖、易测试、可独立部署。
- 现场简化算法（Step 0D 内 `ComputeSysOffset`）与 [../校准与测量流程.md](../校准与测量流程.md) Step 4–6 完全一致。
