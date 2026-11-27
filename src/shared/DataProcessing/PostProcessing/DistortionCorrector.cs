using System;
using dsat.DataProcessing.Calibration;

namespace dsat.DataProcessing.PostProcessing
{
    /// <summary>
    /// Brown-Conrady 畸变校正（去畸变）。
    /// 对应《校准与测量流程》Step 4 第 4 步：把靶标原始像素 (u_raw, v_raw) 校正为 (u_corr, v_corr)。
    ///
    /// 前向模型（归一化理想坐标 → 含畸变坐标）：
    ///   r² = x² + y²
    ///   x_d = x(1 + k1·r² + k2·r⁴) + 2·p1·x·y + p2·(r² + 2·x²)
    ///   y_d = y(1 + k1·r² + k2·r⁴) + p1·(r² + 2·y²) + 2·p2·x·y
    /// 去畸变需求逆解（含畸变坐标 → 理想坐标），用不动点迭代反演。
    /// </summary>
    public static class DistortionCorrector
    {
        private const int MaxIterations = 8;
        private const double ConvergenceEps = 1e-12;
        public const double MinFocalAbs = 1e-9;

        /// <summary>
        /// 判断配置是否具备可用内参（去畸变与像素→位移都依赖它）。
        /// </summary>
        public static bool HasUsableIntrinsics(CalibrationConfig config)
        {
            if (config == null) return false;
            return Math.Abs(config.Fx) > MinFocalAbs && Math.Abs(config.Fy) > MinFocalAbs;
        }

        /// <summary>
        /// 判断配置是否具备畸变系数（全 0 视为未标定畸变，直接原样返回）。
        /// </summary>
        public static bool HasDistortionModel(CalibrationConfig config)
        {
            if (config == null) return false;
            return Math.Abs(config.K1) > 1e-15 || Math.Abs(config.K2) > 1e-15
                || Math.Abs(config.P1) > 1e-15 || Math.Abs(config.P2) > 1e-15;
        }

        /// <summary>对单点做去畸变，返回理想（无畸变）像素坐标。</summary>
        public static void Undistort(CalibrationConfig config, double uRaw, double vRaw,
            out double uCorr, out double vCorr)
        {
            uCorr = uRaw;
            vCorr = vRaw;
            if (!HasUsableIntrinsics(config) || !HasDistortionModel(config))
                return;
            if (double.IsNaN(uRaw) || double.IsInfinity(uRaw) ||
                double.IsNaN(vRaw) || double.IsInfinity(vRaw))
                return;

            double fx = config.Fx, fy = config.Fy;
            double cx = config.Cx, cy = config.Cy;

            // 含畸变的归一化坐标
            double xd = (uRaw - cx) / fx;
            double yd = (vRaw - cy) / fy;

            // 以含畸变坐标作为初值，迭代反演前向模型
            double x = xd;
            double y = yd;
            for (int i = 0; i < MaxIterations; i++)
            {
                double x2 = x * x;
                double y2 = y * y;
                double r2 = x2 + y2;
                double radial = 1.0 + config.K1 * r2 + config.K2 * r2 * r2;
                double dx = 2.0 * config.P1 * x * y + config.P2 * (r2 + 2.0 * x2);
                double dy = config.P1 * (r2 + 2.0 * y2) + 2.0 * config.P2 * x * y;

                double nx = (xd - dx) / radial;
                double ny = (yd - dy) / radial;

                bool converged = Math.Abs(nx - x) < ConvergenceEps && Math.Abs(ny - y) < ConvergenceEps;
                x = nx;
                y = ny;
                if (converged) break;
            }

            double u = x * fx + cx;
            double v = y * fy + cy;
            if (double.IsNaN(u) || double.IsInfinity(u) || double.IsNaN(v) || double.IsInfinity(v))
                return;

            uCorr = u;
            vCorr = v;
        }
    }
}
