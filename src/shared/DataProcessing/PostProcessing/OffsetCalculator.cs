using System;
using dsat.DataProcessing.Calibration;

namespace dsat.DataProcessing.PostProcessing
{
    public static class OffsetCalculator
    {
        private const double MinFocalAbs = 1e-9;

        /// <summary>
        /// 相机系 → ENU 的水平变换。
        /// 坐标约定: heading = 相机 X_cam(图像右)相对真北的方位角;
        /// X_cam 在 ENU = (sin h, cos h, 0), Y_cam = (cos h, −sin h, 0)。
        /// 故 E = dx·sin h + dy·cos h, N = dx·cos h − dy·sin h。
        /// (与 CalibrationEngine.Steps.ComputeSysOffset 保持一致。)
        /// </summary>
        public static void Calculate(SyncedFrame frame, CalibrationConfig config, out double deltaE, out double deltaN)
        {
            Calculate(frame, config, config.Cx, config.Cy, out deltaE, out deltaN);
        }

        public static void Calculate(SyncedFrame frame, CalibrationConfig config, double u, double v, out double deltaE, out double deltaN)
        {
            double fx = SafeFocal(config.Fx);
            double fy = SafeFocal(config.Fy);
            double cx = Safe(config.Cx);
            double cy = Safe(config.Cy);
            double H = Safe(config.HeightH);
            double inputU = Safe(u);
            double inputV = Safe(v);

            double dx = (inputU - cx) / fx * H;
            double dy = (inputV - cy) / fy * H;

            // 倾角修正: pitch 与图像右方(X_cam)对应 → 用 IMU AngleY; roll 与图像下方(Y_cam)对应 → 用 IMU AngleX。
            // 约定与 CalibrationEngine.Steps.ComputeSysOffset 一致。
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

        private static double SafeFocal(double focal)
        {
            if (double.IsNaN(focal) || double.IsInfinity(focal) || Math.Abs(focal) < MinFocalAbs)
                return 1.0;
            return focal;
        }
    }
}

