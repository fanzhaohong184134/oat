# calibration_config.json 与 samples 样例 JSON 字段说明

> 适用版本：dsat_cal（校准台软件）。字段以 `src/shared/dsat_cal.Shared/Engine/Models.cs` 为准。
> 坐标约定：offset = **天底点（相机铅垂投影）→ 靶标原点** 的水平矢量 (E, N)，单位 mm；
> heading = 相机 X_cam（图像右）真方位 = AngleZ + D + ψ_offset。

---

## 一、calibration_config.json（校准最终产出）

**生成位置**：
- 真实源：`<设备根目录>\device_info\<设备号>\calibration_config.json`（设备根目录 = 程序安装目录，如 `C:\Program Files\dsat_cal`）
- 模拟源（载入模拟样例）：`samples\SIM_DEV\device_info\<设备号>\calibration_config.json`（演练自包含，避免写 Program Files 权限不足静默失败）

0A/0B/0C 每步在界面确认后写入，0D 通过后置 `Verified=true`。
**dsat 现场导入的就是这个文件**（导入时校验 Verified=true 才放行）。

### 1. 相机内参（Step 0A 写入）

| 字段 | 类型 | 含义 |
|---|---|---|
| `Fx` / `Fy` | double | 焦距（像素），x / y 方向 |
| `Cx` / `Cy` | double | 主点像素坐标 |
| `K1` / `K2` | double | 径向畸变系数 |
| `P1` / `P2` | double | 切向畸变系数 |
| `ImageWidth` / `ImageHeight` | int | 图像尺寸（像素） |

### 2. 标定量（0B / 0C 写入）

| 字段 | 类型 | 含义 |
|---|---|---|
| `NadirU` / `NadirV` | double | 天底点像素（铅垂线方案核心量，现场算法替代主点） |
| `DeltaPitch` / `DeltaRoll` | double | 安装角 δpitch / δroll（°，Step 0B） |
| `PsiOffset` | double | 航向偏置 ψ_offset（°，Step 0C） |
| `MagneticDeclination` | double | 磁偏角 D（°，东偏为正） |
| `AlphaBoard` | double | 靶标板 X 轴真方位（°，工装留痕） |
| `CrosshairSpacingMm` | double | 定制角标两十字中心间距（mm），>0 时用角标间距反推尺度替代 H。由 0D 综合验证通过时从 0D 输入的 Meta 同步写入 |
| `ScaleMmPerPixel` | double | 角标反推尺度（mm/px，对点方案核心参数）。0D 综合验证通过时从 0D 输入持久化；真实源首次采集需操作员在台基准量栏录入（角标点距mm ÷ 角标像素间距），之后复用 |

### 3. 完成标记（区分"未标定"与"值恰好为 0"）

| 字段 | 类型 | 含义 |
|---|---|---|
| `HasIntrinsics` | bool | Step 0A 已完成 |
| `HasMounting` | bool | Step 0B 已完成 |
| `HasHeading` | bool | Step 0C 已完成 |
| `Verified` | bool | Step 0D 已通过（**dsat 导入放行的前提**） |
| `VerifiedAtUtc` | string | 0D 通过时间（留痕，未通过时不落盘） |

### 4. 工装留痕（dsat 读取时忽略）

| 字段 | 类型 | 含义 |
|---|---|---|
| `DeviceId` | string | 设备号（如 AT1） |
| `CalibratedAtUtc` | string | 最近一次写入 config 的 UTC 时间 |
| `TargetBoardCertNo` / `TargetBoardCertExpiry` | string | 靶标板几何证书号 / 有效期至 |
| `AlphaBoardCertNo` / `AlphaBoardCertExpiry` | string | 板真方位 α_board 证书号 / 有效期至 |

> 对点方案：尺度由角标间距反推（无需激光测距 H），环境温湿度由 0D Meta 留痕，
> 故仅保留靶标板几何与板真方位两项证书。证书未录入时不写入文件。

### 5. 现场算法参数

| 字段 | 类型 | 含义 |
|---|---|---|
| `GThreshold` | double | 陀螺稳态判据（角速度阈值） |
| `OmegaThreshold` | double | 陀螺稳态判据（阈值 °/s） |
| `MinStableFrames` | int | 稳态最少帧数 |

---

## 二、samples 样例输入（0A/0B/0C/0D_input.json）

无实物演练用：主界面「载入模拟样例」把 `samples\SIM_DEV\input\0X_input.json` 载入对应步骤。
执行后的输出归档在 `samples\SIM_DEV\device_info\<设备号>\factory_verification\input|output\`。

### 1. 0A_input.json（相机内参）

| 字段 | 含义 |
|---|---|
| `DeviceId` | 设备号 |
| `Intrinsics` | 内参对象（同 config 内参各字段） |
| `ReprojRms` | 重投影 RMS（px），<0 表示未提供 |
| `RmsLimitPx` | 合格阈值（默认 0.5 px） |

### 2. 0B_input.json（天底点标定）

| 字段 | 含义 |
|---|---|
| `DeviceId` | 设备号 |
| `Intrinsics` | 内参（0A 产出）：δ 由天底点像素换算 |
| `Samples[]` | 逐帧样本：`NadirUPx`/`NadirVPx` 天底点像素 |
| `ToleranceDeg` | 各次相对均值最大偏差合格阈值（默认 0.05°） |

### 3. 0C_input.json（航向）

| 字段 | 含义 |
|---|---|
| `DeviceId` | 设备号 |
| `AlphaBoardDeg` | 板真方位（°） |
| `MagneticDeclinationDeg` | 磁偏角 D（°） |
| `Samples[]` | 每方位一条（该方位多帧已平均）：`NominalAzimuthDeg` 名义方位（仅记录）、`ThetaImgBoardDeg` 图像中板 X_B 相对相机 X 轴方位、`ImuAngleZDeg` IMU 航向（磁北） |
| `ToleranceDeg` | 最大残差合格阈值（默认 0.1°） |
| `AzimuthCountMin` | 方位数下限（默认 8） |

### 4. 0D_input.json（综合验证）

顶层：

| 字段 | 含义 |
|---|---|
| `DeviceId` | 设备号 |
| `Intrinsics` | 内参（实际解算以 config 覆盖后为准） |
| `DeltaPitch` / `DeltaRoll` | 安装角（同上） |
| `PsiOffsetDeg` | ψ_offset（同上） |
| `MagneticDeclinationDeg` | D（同上） |
| `AlphaBoardDeg` | 板真方位（同上） |
| `ScaleMmPerPixel` | 角标反推尺度（mm/px），对点方案核心参数 |
| `NadirU` / `NadirV` | 天底点像素（0B 产出，对点方案做原点，实际解算以 config 覆盖后为准） |
| `Frames[]` | 逐帧验证样本（见下） |
| `ExternalTruths[]` | 外部真值抽样（必选，缺失则不放行） |
| `SigmaRotLimit_mm` | σ_rot 合格阈值（默认 0.3 mm） |
| `AbsDevLimit_mm` | 绝对偏差合格阈值（默认 0.3 mm） |
| `PredictedErrRef_mm` | 预测误差参考线（默认 1.0 mm，仅展示不入放行） |
| `Meta` | 采集元数据（留痕不参与解算，见下） |

`Frames[]` 每帧：

| 字段 | 含义 |
|---|---|
| `NominalAzimuthDeg` | 名义方位（分组键） |
| `UCorrPx` / `VCorrPx` | 畸变校正后靶心像素 u / v |
| `H_mm` | 相机到板面高度 |
| `ImuAngleXDeg` / `ImuAngleYDeg` / `ImuAngleZDeg` | IMU roll / pitch / yaw（磁北） |
| `ThetaImgBoardDeg` | 板 X_B 轴相对相机 X 轴方位（°，逆时针为正） |

`ExternalTruths[]` 每条：

| 字段 | 含义 |
|---|---|
| `NominalAzimuthDeg` | 对应方位（与 Frames 的名义方位匹配） |
| `TruthE_mm` / `TruthN_mm` | 外部仪器实测 offset 东向 / 北向（mm） |
| `CertNo` | 外部测量证书号（留痕） |

`Meta`（采集元数据）：

| 字段 | 含义 |
|---|---|
| `CameraSerial` | 相机序列号 |
| `LensModel` | 镜头型号 |
| `BoardId` | 靶标板编号 |
| `CrosshairSpacingMm` / `CrossArmMm` | 角标十字点距 / 长宽（mm，出厂定制） |
| `TemperatureC` / `HumidityPct` | 环境温度 / 湿度 |
| `Operator` | 操作员 |

---

## 三、samples 样例输出（0X_output.json，执行后生成）

### 1. 0A_output.json

| 字段 | 含义 |
|---|---|
| `Passed` | 是否合格 |
| `Message` | 结论文字 |
| `Intrinsics` | 确认后的内参对象 |
| `ReprojRms` | 重投影 RMS（px） |
| `RmsLimitPx` | 回显当次实际阈值（报告判据列取此值） |

### 2. 0B_output.json

| 字段 | 含义 |
|---|---|
| `Passed` / `Message` | 同上 |
| `DeltaPitch` / `DeltaRoll` | 稳健均值安装角（°） |
| `NadirU` / `NadirV` | 天底点像素均值（现场算法交付量） |
| `MaxDeviationDeg` | 各次相对均值最大偏差（°） |
| `SampleCount` | 样本数 |
| `ToleranceDeg` | 回显当次实际阈值 |

### 3. 0C_output.json

| 字段 | 含义 |
|---|---|
| `Passed` / `Message` | 同上 |
| `PsiOffsetDeg` | 圆均值 ψ_offset（°） |
| `ResidualDeg` | 最大残差（°） |
| `PerAzimuth[]` | 每方位明细：`NominalAzimuthDeg`、`PsiOffsetDeg`（该方位反算值）、`ResidualDeg`（相对总均值残差） |
| `AzimuthCount` | 参与解算的方位数 |
| `ToleranceDeg` / `AzimuthCountMin` | 回显当次实际阈值 / 方位数下限 |

### 4. 0D_output.json

| 字段 | 含义 |
|---|---|
| `Passed` / `Message` | 放行结论文字（如「σ_rot=0.011mm(阈0.30), 预测=0.195mm(参考线1.00), 绝对偏差max=0.010mm/4工位(阈0.30) (放行)」） |
| `SigmaRot_mm` | 旋转一致性散布（8 方位 offset_sys 到质心 RMS 距离） |
| `PredictedErr_mm` | 计入 δψ 余量的预测最终误差（参考项，不入放行） |
| `PerAzimuth[]` | 每方位明细：`NominalAzimuthDeg`、`FrameCount`、`OffsetSysE_mm`/`OffsetSysN_mm`（产品链解算）、`MagHeadingErrDeg`（磁航向误差）、`HasTruth`、`TruthE_mm`/`TruthN_mm`、`AbsDevE_mm`/`AbsDevN_mm`/`AbsDev_mm`（相对真值偏差，仅 HasTruth=true 有效） |
| `SigmaRotLimit_mm` / `PredictedErrRef_mm` | 回显当次实际 σ_rot 阈值 / 预测参考线 |
| `ExternalTruthCount` | 参与比对的外部真值工位数 |
| `MaxAbsDev_mm` / `MeanAbsDev_mm` | 最大 / 平均绝对偏差（mm） |
| `AbsDevLimit_mm` | 回显当次实际绝对偏差阈值 |

> 归档：执行 0D 后输入/输出会归档到 `device_info\<设备号>\input|output\0D_input/output_<时间戳>.json`（设备目录扁平：下仅 input/output/config）。
