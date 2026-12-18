# 生成 0A/0B/0C/0D 模拟样例输入（格式化输出，缩进 2 空格）
# 用途：无实物时在 dsat_cal「直接操作」中载入这些 JSON，跑通完整校准流程。
# 坐标约定(全工程唯一事实源，见 校准与测量流程.md §工程实现约定):
#   heading h = 相机 X_cam(图像右)真方位 = AngleZ + D + ψ_offset
#   板 X 轴真方位 α_board，图像角 θ_img = h − α_board  ⇒  h = α_board + θ_img
#   产品链: E = dx·sin h + dy·cos h ; N = dx·cos h − dy·sin h (矩阵自逆)
# 模拟真值: ψ_offset=12.34°, δpitch=0.0267°, δroll=-0.0163°, α_board=30°, D=-6.5°
$ErrorActionPreference = "Stop"
$dir = $PSScriptRoot
$d2r = [math]::PI/180.0
$utf8 = New-Object System.Text.UTF8Encoding($false)

$alpha = 30.0; $D = -6.5; $psiTrue = 12.34
$dpitch = 0.0267; $droll = -0.0163
# 真实相机分辨率 2588x1520：主点取中心，仿真天底点按 δ 换算
$fx=2200.0;$fy=2200.0;$cx=1294.0;$cy=760.0;$Hmm=400.0
$offE=10.0;$offN=5.0
$scale=0.2  # 40mm / 200px
$nadirU=[math]::Round($cx + $fx*[math]::Tan($droll*[math]::PI/180),2)
$nadirV=[math]::Round($cy + $fy*[math]::Tan($dpitch*[math]::PI/180),2)

function Write-Json($obj, $path) {
  # ConvertTo-Json 缩进 2 空格，与引擎输出格式一致
  $json = $obj | ConvertTo-Json -Depth 8
  [System.IO.File]::WriteAllText($path, $json, $utf8)
}

# ---- 0A：内参(模拟相机 fx=2200, 2588x1520) ----
Write-Json ([ordered]@{
  DeviceId = "AT1"
  Intrinsics = [ordered]@{
    Fx = 2200.0; Fy = 2200.0; Cx = 1294.0; Cy = 760.0
    K1 = -0.12; K2 = 0.03; P1 = 0.0; P2 = 0.0
    ImageWidth = 2588; ImageHeight = 1520
  }
  ReprojRms = 0.32
  RmsLimitPx = 0.5
}) "$dir\SIM_DEV\input\0A_input.json"

# ---- 0B：铅垂线会话安装角样本(天底点像素 = 主点 + f·tan(δ)，逐帧小幅抖动) ----
$noiseB = @(
  @(0.000, 0.000),
  @(0.010,-0.010),
  @(-0.010,0.020),
  @(0.005, 0.005),
  @(-0.005,-0.005),
  @(0.008,-0.012)
)
$samplesB = @()
foreach($n in $noiseB){
  $samplesB += [ordered]@{
    NadirUPx = [math]::Round($cx + $fx * [math]::Tan(($droll+$n[1]) * [math]::PI/180), 2)
    NadirVPx = [math]::Round($cy + $fy * [math]::Tan(($dpitch+$n[0]) * [math]::PI/180), 2)
  }
}
Write-Json ([ordered]@{
  DeviceId = "AT1"
  Intrinsics = [ordered]@{
    Fx = 2200.0; Fy = 2200.0; Cx = 1294.0; Cy = 760.0
    K1 = -0.12; K2 = 0.03; P1 = 0.0; P2 = 0.0
    ImageWidth = 2588; ImageHeight = 1520
  }
  Samples = $samplesB
  ToleranceDeg = 0.05
}) "$dir\SIM_DEV\input\0B_input.json"

# ---- 0C：8 方位航向样本(ψ_offset=12.34 真值 + 微小噪声) ----
$noise0C = @(0.00,0.02,-0.03,0.01,-0.02,0.03,-0.01,0.02)
$phis = 0,45,90,135,180,225,270,315
$samplesC = @()
for($i=0;$i -lt $phis.Count;$i++){
  $phi=$phis[$i]
  $angleZ=$phi
  # h = AngleZ + D + ψ_offset  ⇒  θ_img = h − α_board
  $h = $angleZ + $D + $psiTrue
  $theta = $h - $alpha + $noise0C[$i]
  $samplesC += [ordered]@{
    NominalAzimuthDeg = $phi
    ThetaImgBoardDeg = [math]::Round($theta,4)
    ImuAngleZDeg = $angleZ
  }
}
Write-Json ([ordered]@{
  DeviceId = "AT1"
  AlphaBoardDeg = $alpha
  MagneticDeclinationDeg = $D
  Samples = $samplesC
  ToleranceDeg = 0.1
  AzimuthCountMin = 8
}) "$dir\SIM_DEV\input\0C_input.json"

# ---- 0D：8 方位 × 每方位 3 帧综合验证 ----
# 与 0B 样例保持一致(δpitch/δroll)，使 0D 的 σ_rot/绝对偏差只反映像素噪声
$noiseU  = @(0.00,0.10,-0.08,0.05,-0.06,0.09,-0.04,0.07)  # 方位级像素噪声
$noiseU2 = @(0.03,-0.05,0.06,-0.04,0.05,-0.06,0.04,-0.03)  # 方位内第2帧噪声
$noiseU3 = @(-0.02,0.04,-0.03,0.07,-0.05,0.02,-0.06,0.05) # 方位内第3帧噪声
$frames = @()
for($i=0;$i -lt $phis.Count;$i++){
  $phi=$phis[$i]
  $angleZ=$phi
  $h = ($angleZ + $D + $psiTrue)*$d2r
  # 产品链矩阵自逆: dx = E·sin h + N·cos h ; dy = E·cos h − N·sin h
  $dx = [math]::Sin($h)*$offE + [math]::Cos($h)*$offN
  $dy = [math]::Cos($h)*$offE - [math]::Sin($h)*$offN
  # 倾斜相机的实测像素 = 目标位移 − H·tan(倾角)（产品链会把它 +H·tan 补偿回来）
  $dxm = $dx - $Hmm*[math]::Tan($dpitch*$d2r)
  $dym = $dy - $Hmm*[math]::Tan($droll*$d2r)
  $theta = ($angleZ + $D + $psiTrue) - $alpha
  # 每个方位 3 帧，帧间像素噪声不同（均值逼近真值）
  $us = @($noiseU[$i], $noiseU2[$i], $noiseU3[$i])
  for($f=0;$f -lt 3;$f++){
    # 对点方案：u = NadirU + dxm / scale（替代 PnP 的 cx + dxm*fx/H）
    $u = $nadirU + $dxm/$scale + $us[$f]
    $v = $nadirV + $dym/$scale + ($us[$f]*0.5)
    $frames += [ordered]@{
      NominalAzimuthDeg = $phi
      UCorrPx = [math]::Round($u,4)
      VCorrPx = [math]::Round($v,4)
      H_mm = 400.0
      ImuAngleXDeg = 0.0
      ImuAngleYDeg = 0.0
      ImuAngleZDeg = $angleZ
      ThetaImgBoardDeg = [math]::Round($theta,4)
    }
  }
}
Write-Json ([ordered]@{
  DeviceId = "AT1"
  Intrinsics = [ordered]@{
    Fx = 2200.0; Fy = 2200.0; Cx = 1294.0; Cy = 760.0
    K1 = -0.12; K2 = 0.03; P1 = 0.0; P2 = 0.0
    ImageWidth = 2588; ImageHeight = 1520
  }
  DeltaPitch = $dpitch
  DeltaRoll = $droll
  PsiOffsetDeg = $psiTrue
  MagneticDeclinationDeg = $D
  AlphaBoardDeg = $alpha
  ScaleMmPerPixel = $scale
  NadirU = $nadirU
  NadirV = $nadirV
  Frames = $frames
  # 外部真值(必选)：各方位 offset 真值 = 模拟真值(带证书留痕)
  ExternalTruths = @(
    @{ NominalAzimuthDeg = 0;   TruthE_mm = $offE; TruthN_mm = $offN; CertNo = "SIM-TS-2026-01" }
    @{ NominalAzimuthDeg = 90;  TruthE_mm = $offE; TruthN_mm = $offN; CertNo = "SIM-TS-2026-01" }
    @{ NominalAzimuthDeg = 180; TruthE_mm = $offE; TruthN_mm = $offN; CertNo = "SIM-TS-2026-01" }
    @{ NominalAzimuthDeg = 270; TruthE_mm = $offE; TruthN_mm = $offN; CertNo = "SIM-TS-2026-01" }
  )
  SigmaRotLimit_mm = 0.3
  AbsDevLimit_mm = 0.3
  PredictedErrRef_mm = 1.0
  Meta = [ordered]@{
    CameraSerial = "SIM-CAM-0001"
    LensModel = "SIM-LENS-12mm"
    BoardId = "SIM-BOARD-001"
    CrosshairSpacingMm = 40.0
    CrossArmMm = 6.0
    TemperatureC = 25.0
    HumidityPct = 45.0
    Operator = "模拟演练"
  }
}) "$dir\SIM_DEV\input\0D_input.json"

Write-Output "0A/0B/0C/0D samples regenerated (formatted)"
