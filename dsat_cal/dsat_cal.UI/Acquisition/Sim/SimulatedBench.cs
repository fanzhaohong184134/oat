using System;

namespace dsat_cal.UI.Acquisition
{
    /// <summary>
    /// 模拟数据源：按已知真值(ψ_offset/δ/α_board/offset/H)几何合成一帧，叠加噪声。
    /// 用于无硬件时跑通完整采集→解算链路。真实驱动实现 IRotaryStage/ISceneCapture 替换本类。
    /// </summary>
    public sealed class SimulatedBench : IRotaryStage, ISceneCapture
    {
        private const double D2R = Math.PI / 180.0;
        private readonly AcquisitionSettings _s;
        private readonly Random _rnd = new Random(12345);
        private double _az;

        public SimulatedBench(AcquisitionSettings s) { _s = s; }

        // ---- IRotaryStage ----
        public void MoveTo(double azimuthDeg) { _az = azimuthDeg; }
        public void Lock() { }
        public void Unlock() { }
        public bool IsSettled() { return true; }
        public double CurrentAzimuthDeg { get { return _az; } }

        private double N(double sigma) { return (_rnd.NextDouble() * 2 - 1) * sigma; }

        // ---- ISceneCapture ----
        /// <remarks>
        /// 按真实几何合成: 与 RealSceneCapture 同构, 保证模拟链与真实链约定一致
        /// (否则 0D 在模拟下通过也说明不了真机通过)。
        ///   约定: heading = 相机 X_cam(图像右)真方位 = AngleZ + D + ψ_offset;
        ///   板真方位 α_board; 板 X 轴在图像中的方位 θ_img = 相机X轴方位 − α_board。
        ///   offset_pnp = 目标相对相机的 ENU 位移。
        /// </remarks>
        public AcqFrame Capture(double nominalAzimuthDeg)
        {
            double fx = 2200, fy = 2200, cx = 1224, cy = 1024;
            double angleZ = nominalAzimuthDeg + N(_s.SimNoiseDeg);
            double angleX = 0 + N(_s.SimNoiseDeg);      // 近铅垂
            double angleY = 0 + N(_s.SimNoiseDeg);
            double heading = angleZ + _s.SimDeclinationDeg + _s.SimPsiOffsetDeg; // 相机 X 轴真方位
            double h = heading * D2R;

            // 天底点(相机铅垂投影) → 目标 的 ENU 位移 (E, N) 固定 → 相机水平轴分量
            // 产品链: E = dx·sin h + dy·cos h ; N = dx·cos h − dy·sin h ; 该矩阵自逆(M²=I)
            double E = _s.SimOffsetE_mm, Nn = _s.SimOffsetN_mm;
            double dxTarget = E * Math.Sin(h) + Nn * Math.Cos(h);
            double dyTarget = E * Math.Cos(h) - Nn * Math.Sin(h);

            // 相机真实倾角(相对 IMU): 光轴朝 +X_cam(图像右)倾 = pitch; 朝 +Y_cam(图像下)倾 = roll
            double pitchTrue = angleY + _s.SimDeltaPitchDeg;
            double rollTrue = angleX + _s.SimDeltaRollDeg;

            // 倾斜相机下, 主点对应的地面落点是光轴落点而非天底点:
            //   实测像素位移 ≈ 天底点→目标 位移 − H·tan(倾角)
            // (产品链用 +H·tan(pitch+δpitch) 把它补偿回来, 故此处的仿真必须含该项。)
            double dxMeasured = dxTarget - _s.SimH_mm * Math.Tan(pitchTrue * D2R);
            double dyMeasured = dyTarget - _s.SimH_mm * Math.Tan(rollTrue * D2R);

            double u = cx + dxMeasured * fx / _s.SimH_mm + N(_s.SimNoisePx);
            double v = cy + dyMeasured * fy / _s.SimH_mm + N(_s.SimNoisePx);

            // 板 X 轴相对相机 X 轴的方位(逆时针为正) = 相机X轴方位 − 板真方位
            double thetaImg = heading - _s.SimAlphaBoardDeg + N(_s.SimNoiseDeg);

            return new AcqFrame
            {
                ThetaImgBoardDeg = thetaImg,
                // offset_pnp = 天底点 → 目标 的 ENU 位移(与产品链同量纲同方向)
                OffsetPnpE_mm = E + N(0.02),
                OffsetPnpN_mm = Nn + N(0.02),
                H_mm = _s.SimH_mm,
                PitchCamDeg = pitchTrue + N(_s.SimNoiseDeg * 0.3),
                RollCamDeg = rollTrue + N(_s.SimNoiseDeg * 0.3),
                UCorrPx = u,
                VCorrPx = v,
                // 模拟链无真实重投影，给一个远低于阈值的稳定值，保证丢帧判据不误触发
                ReprojRms = 0.05,
                PointCount = 54,
                ImuAngleXDeg = angleX,
                ImuAngleYDeg = angleY,
                ImuAngleZDeg = angleZ
            };
        }

        // ---- 铅垂线会话(0B) ----
        /// <summary>
        /// 铅垂线方案：设备铅垂 ⇒ 天底点像素 = 主点 + fx·tan(δ_roll) / fy·tan(δ_pitch)，叠加像素噪声。
        /// </summary>
        public AcqFrame CaptureNadir()
        {
            double fx = 2200, fy = 2200, cx = 1224, cy = 1024;
            return new AcqFrame
            {
                NadirUPx = cx + fx * Math.Tan(_s.SimDeltaRollDeg * D2R) + N(_s.SimNoisePx),
                NadirVPx = cy + fy * Math.Tan(_s.SimDeltaPitchDeg * D2R) + N(_s.SimNoisePx),
                ReprojRms = 0.05,
                PointCount = 0
            };
        }
    }
}
