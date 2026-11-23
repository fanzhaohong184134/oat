# 生成 0C/0D 样例输入(成员按字母序，保证 DataContractJsonSerializer 兼容)
# 坐标约定(全工程唯一事实源，见 校准与测量流程.md §工程实现约定):
#   heading h = 相机 X_cam(图像右)真方位 = AngleZ + D + ψ_offset
#   板 X 轴真方位 α_board，图像角 θ_img = h − α_board  ⇒  h = α_board + θ_img
#   产品链: E = dx·sin h + dy·cos h ; N = dx·cos h − dy·sin h (矩阵自逆)
$ErrorActionPreference = "Stop"
$dir = $PSScriptRoot
$d2r = [math]::PI/180.0

# ---- 0C ----
$alpha = 30.0; $D = -6.5; $psiTrue = 12.34
$noise0C = @(0.00,0.02,-0.03,0.01,-0.02,0.03,-0.01,0.02)
$sb = New-Object System.Text.StringBuilder
[void]$sb.Append('{"AlphaBoardDeg":30.0,"DeviceId":"AT1","MagneticDeclinationDeg":-6.5,"Samples":[')
$phis = 0,45,90,135,180,225,270,315
for($i=0;$i -lt $phis.Count;$i++){
  $phi=$phis[$i]
  $angleZ=$phi
  # h = AngleZ + D + ψ_offset  ⇒  θ_img = h − α_board
  $h = $angleZ + $D + $psiTrue
  $theta = $h - $alpha + $noise0C[$i]
  if($i -gt 0){[void]$sb.Append(',')}
  [void]$sb.Append('{"ImuAngleZDeg":'+$angleZ+',"NominalAzimuthDeg":'+$phi+',"ThetaImgBoardDeg":'+([math]::Round($theta,4))+'}')
}
[void]$sb.Append('],"ToleranceDeg":0.1}')
[System.IO.File]::WriteAllText("$dir\0C_input.json",$sb.ToString(),(New-Object System.Text.UTF8Encoding($false)))

# ---- 0D ----
# 与 0B 样例保持一致(δpitch/δroll)，使 0D 闭合偏差只反映像素噪声
$fx=2200.0;$fy=2200.0;$cx=1224.0;$cy=1024.0;$Hmm=400.0
$dpitch=0.0267;$droll=-0.0163
$E=10.0;$N=5.0
$noiseU = @(0.00,0.10,-0.08,0.05,-0.06,0.09,-0.04,0.07)  # 像素级小噪声
$sb2 = New-Object System.Text.StringBuilder
[void]$sb2.Append('{"AlphaBoardDeg":30.0,"ClosureLimit_mm":0.5,"ClosureMeanLimit_mm":0.3,"DeltaPitch":'+$dpitch+',"DeltaRoll":'+$droll+',"DeviceId":"AT1","Frames":[')
$first=$true
for($i=0;$i -lt $phis.Count;$i++){
  $phi=$phis[$i]
  $angleZ=$phi
  $h = ($angleZ + $D + $psiTrue)*$d2r
  # 产品链矩阵自逆: dx = E·sin h + N·cos h ; dy = E·cos h − N·sin h
  $dx = [math]::Sin($h)*$E + [math]::Cos($h)*$N
  $dy = [math]::Cos($h)*$E - [math]::Sin($h)*$N
  # 倾斜相机的实测像素 = 目标位移 − H·tan(倾角)（产品链会把它 +H·tan 补偿回来）
  $dxm = $dx - $Hmm*[math]::Tan($dpitch*$d2r)
  $dym = $dy - $Hmm*[math]::Tan($droll*$d2r)
  $u = $cx + $dxm*$fx/$Hmm + $noiseU[$i]
  $v = $cy + $dym*$fy/$Hmm
  $theta = ($angleZ + $D + $psiTrue) - $alpha
  if(-not $first){[void]$sb2.Append(',')}; $first=$false
  [void]$sb2.Append('{"H_mm":400.0,"ImuAngleXDeg":0.0,"ImuAngleYDeg":0.0,"ImuAngleZDeg":'+$angleZ+',"NominalAzimuthDeg":'+$phi+',"OffsetPnpE_mm":10.0,"OffsetPnpN_mm":5.0,"ThetaImgBoardDeg":'+([math]::Round($theta,4))+',"UCorrPx":'+([math]::Round($u,4))+',"VCorrPx":'+([math]::Round($v,4))+'}')
}
[void]$sb2.Append('],"Intrinsics":{"Cx":1224.0,"Cy":1024.0,"Fx":2200.0,"Fy":2200.0,"ImageHeight":2048,"ImageWidth":2448,"K1":0.0,"K2":0.0,"P1":0.0,"P2":0.0},"MagneticDeclinationDeg":-6.5,"PsiOffsetDeg":12.34,"SigmaRotLimit_mm":0.3}')
[System.IO.File]::WriteAllText("$dir\0D_input.json",$sb2.ToString(),(New-Object System.Text.UTF8Encoding($false)))

Write-Output "0C/0D samples regenerated"
