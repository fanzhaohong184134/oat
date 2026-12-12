using System;
using dsat.DataProcessing.Calibration;

namespace dsat.DataProcessing.PostProcessing
{
    /// <summary>
    /// 配置/数据不足以完成偏移解算时抛出，供 UI 明确提示而不是静默输出 0。
    /// </summary>
    public class OffsetCalculationException : Exception
    {
        public OffsetCalculationException(string message) : base(message) { }
    }

    public static class OffsetCalculator
    {
        private const double MinFocalAbs = 1e-9;
        private const double DefaultHeightMm = 400.0;

        /// <summary>
        /// 校验运行前配置是否足以解算偏移（内参 + 高度或角标尺度）。不满足则抛异常，避免"静默零偏移"。
        /// </summary>
        public static void EnsureSolvable(CalibrationConfig config)
        {
            if (config == null)
                throw new OffsetCalculationException("校准配置为空，无法解算偏移。");

            if (!DistortionCorrector.HasUsableIntrinsics(config))
                throw new OffsetCalculationException(
                    "相机内参缺失(Fx/Fy 为 0)，无法解算偏移。请先在『导入出厂校准』中导入完成 0A 的 calibration_config.json。");

            // H 已废弃：现场用天底点(NadirU/NadirV) + 角标尺度(CrosshairSpacingMm)替代
            bool hasNadir = Math.Abs(config.NadirU) > 0 || Math.Abs(config.NadirV) > 0;
            bool hasCrosshair = Math.Abs(config.CrosshairSpacingMm) > 0;
            if (!hasNadir && !hasCrosshair)
                throw new OffsetCalculationException(
                    "未做铅垂线标定(NadirU/NadirV 为 0)且未设置角标间距(CrosshairSpacingMm 为 0)，偏移结果将恒为 0。请用铅垂线标定或设置角标参数。");
        }

        /// <summary>
        /// 相机系 → ENU 的水平变换。
        /// 坐标约定: heading = 相机 X_cam(图像右)相对真北的方位角;
        /// X_cam 在 ENU = (sin h, cos h, 0), Y_cam = (cos h, −sin h, 0)。
        /// 故 E = dx·sin h + dy·cos h, N = dx·cos h − dy·sin h。
        /// (与 dsat_cal.Engine.Steps.ComputeSysOffset 保持一致。)
        /// </summary>
        public static void Calculate(SyncedFrame frame, CalibrationConfig config, out double deltaE, out double deltaN)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            EnsureSolvable(config);

            // 靶标中心（去畸变后理想像素）。检测失败/不可用时不得参与解算。
            if (!frame.TargetUsable)
                throw new OffsetCalculationException("该帧未检测到有效靶标中心，不能参与偏移解算。");

            Calculate(frame, config, frame.TargetU, frame.TargetV, out deltaE, out deltaN);
        }

        /// <summary>
        /// 指定靶标像素坐标解算（坐标应已去畸变）。
        /// </summary>
        public static void Calculate(SyncedFrame frame, CalibrationConfig config, double u, double v,
            out double deltaE, out double deltaN)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            EnsureSolvable(config);
            if (frame.InterpolatedImu == null)
                throw new OffsetCalculationException("该帧缺少同步的 IMU 数据，不能参与偏移解算。");

            double fx = SafeFocal(config.Fx, "Fx");
            double fy = SafeFocal(config.Fy, "Fy");
            // 铅垂线方案：用天底点替代主点
            double cx = Safe(config.NadirU) > 0 ? Safe(config.NadirU) : Safe(config.Cx);
            double cy = Safe(config.NadirV) > 0 ? Safe(config.NadirV) : Safe(config.Cy);
            double inputU = Safe(u);
            double inputV = Safe(v);

            // H 已从配置移除：此 legacy 重载暂用默认高度兜底（倾角修正量级小）；
            // 正式链路走带 scaleMmPerPixel 的重载（现场由角标像素间距反推尺度）。
            double H = DefaultHeightMm;
            double dx = (inputU - cx) / fx * H;
            double dy = (inputV - cy) / fy * H;

            ApplyTiltAndRotation(frame, config, H, ref dx, ref dy, out deltaE, out deltaN);
        }

        /// <summary>
        /// 指定靶标像素坐标 + 角标尺度解算（坐标应已去畸变）。
        /// 角标尺度(mm/px)由两十字中心间距反推，替代 H/fx 的角色。
        /// </summary>
        public static void Calculate(SyncedFrame frame, CalibrationConfig config, double u, double v,
            double scaleMmPerPixel, out double deltaE, out double deltaN)
        {
            if (frame == null) throw new ArgumentNullException("frame");
            EnsureSolvable(config);
            if (frame.InterpolatedImu == null)
                throw new OffsetCalculationException("该帧缺少同步的 IMU 数据，不能参与偏移解算。");
            if (Math.Abs(scaleMmPerPixel) < 1e-9)
                throw new OffsetCalculationException("角标尺度为 0，无法解算偏移。");

            double fx = SafeFocal(config.Fx, "Fx");
            double fy = SafeFocal(config.Fy, "Fy");
            double cx = Safe(config.NadirU) > 0 ? Safe(config.NadirU) : Safe(config.Cx);
            double cy = Safe(config.NadirV) > 0 ? Safe(config.NadirV) : Safe(config.Cy);
            double inputU = Safe(u);
            double inputV = Safe(v);

            // 角标方案：scale 直接给出 mm/px，替代 H/fx
            double dx = (inputU - cx) * scaleMmPerPixel;
            double dy = (inputV - cy) * scaleMmPerPixel;

            // 倾角修正：H 已从配置移除，用默认值近似（倾角修正量级小，误差影响有限）
            double H = DefaultHeightMm;
            ApplyTiltAndRotation(frame, config, H, ref dx, ref dy, out deltaE, out deltaN);
        }

        /// <summary>
        /// 共享的倾角修正 + heading 旋转 + ENU 变换。
        /// </summary>
        private static void ApplyTiltAndRotation(SyncedFrame frame, CalibrationConfig config,
            double H, ref double dx, ref double dy, out double deltaE, out double deltaN)
        {
            // 倾角修正: pitch 与图像右方(X_cam)对应 → 用 IMU AngleY; roll 与图像下方(Y_cam)对应 → 用 IMU AngleX。
            // 约定与 dsat_cal.Engine.Steps.ComputeSysOffset 一致。
            double pitchDeg = Safe(frame.InterpolatedImu.AngleY) + Safe(config.DeltaPitch);
            double rollDeg = Safe(frame.InterpolatedImu.AngleX) + Safe(config.DeltaRoll);
            double pitchRad = pitchDeg * Math.PI / 180.0;
            double rollRad = rollDeg * Math.PI / 180.0;
            dx += H * Math.Tan(pitchRad);
            dy += H * Math.Tan(rollRad);

            double psiTrue = Safe(frame.InterpolatedImu.AngleZ) + Safe(config.MagneticDeclination);
            double headingRad = (psiTrue + Safe(config.PsiOffset)) * Math.PI / 180.0;

            deltaE = dx * Math.Sin(headingRad) + dy * Math.Cos(headingRad);
            deltaN = dx * Math.Cos(headingRad) - dy * Math.Sin(headingRad);

            deltaE = Safe(deltaE);
            deltaN = Safe(deltaN);
        }

        private static double Safe(double value)
        {
            return (double.IsNaN(value) || double.IsInfinity(value)) ? 0.0 : value;
        }

        private static double SafeFocal(double focal, string name)
        {
            if (double.IsNaN(focal) || double.IsInfinity(focal) || Math.Abs(focal) < MinFocalAbs)
                throw new OffsetCalculationException(
                    string.Format("相机内参 {0} 无效({1})，无法解算偏移。请检查 0A 标定结果。", name, focal));
            return focal;
        }
    }
}
