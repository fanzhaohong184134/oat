using System;

namespace dsat_cal.Shared.Vision
{
    /// <summary>
    /// 相机内参 + 畸变模型（Brown-Conrady），与 OpenCV 约定完全一致。
    /// 内参：X_cam = 图像右，Y_cam = 图像下，Z_cam = 光轴向前（X×Y=Z）。
    /// <para><b>畸变统一为 4 参数（K1, K2, P1, P2），不含 K3。</b>
    /// 0A 标定与 PnP 解算共用同一 <see cref="CameraModel.Distort"/>，保证两侧口径一致。</para>
    /// </summary>
    public sealed class CameraIntrinsics
    {
        public double Fx, Fy, Cx, Cy;
        public double K1, K2, P1, P2;   // 径向 k1,k2 + 切向 p1,p2（4 参数，无 k3）
        public int ImageWidth, ImageHeight;

        public CameraIntrinsics Clone()
        {
            return new CameraIntrinsics
            {
                Fx = Fx, Fy = Fy, Cx = Cx, Cy = Cy,
                K1 = K1, K2 = K2, P1 = P1, P2 = P2,
                ImageWidth = ImageWidth, ImageHeight = ImageHeight
            };
        }

        /// <summary>3×3 内参矩阵 K。</summary>
        public double[,] Matrix3()
        {
            return new double[,]
            {
                { Fx,  0.0, Cx },
                { 0.0, Fy,  Cy },
                { 0.0, 0.0, 1.0 }
            };
        }
    }

    /// <summary>
    /// 投影模型：把板系 3D 点投到图像像素。
    /// <para>针孔：x = X/Z, y = Y/Z；畸变（Brown-Conrady）：</para>
    /// <code>
    /// r² = x² + y²
    /// x'' = x(1 + k1r² + k2r⁴) + 2p1·x·y + p2·(r² + 2x²)
    /// y'' = y(1 + k1r² + k2r⁴) + p1·(r² + 2x²) + 2p2·x·y
    /// u = fx·x'' + cx,  v = fy·y'' + cy
    /// </code>
    /// </summary>
    public static class CameraModel
    {
        /// <summary>板系 3D 点 → 图像像素（带畸变）。</summary>
        public static void Project(double[] p3, double[,] r, double[] t, CameraIntrinsics k,
                                  out double u, out double v)
        {
            var pc = Linalg.MulVec3(r, p3);
            pc[0] += t[0]; pc[1] += t[1]; pc[2] += t[2];

            if (Math.Abs(pc[2]) < 1e-12) { u = double.NaN; v = double.NaN; return; }

            double x = pc[0] / pc[2];
            double y = pc[1] / pc[2];
            Distort(x, y, k, out x, out y);

            u = k.Fx * x + k.Cx;
            v = k.Fy * y + k.Cy;
        }

        /// <summary>板系 3D 点 → 图像像素（零畸变，用于取"校正后靶心像素"）。</summary>
        public static void ProjectUndistorted(double[] p3, double[,] r, double[] t, CameraIntrinsics k,
                                              out double u, out double v)
        {
            var pc = Linalg.MulVec3(r, p3);
            pc[0] += t[0]; pc[1] += t[1]; pc[2] += t[2];
            if (Math.Abs(pc[2]) < 1e-12) { u = double.NaN; v = double.NaN; return; }
            u = k.Fx * (pc[0] / pc[2]) + k.Cx;
            v = k.Fy * (pc[1] / pc[2]) + k.Cy;
        }

        /// <summary>
        /// 对归一化坐标施加 Brown-Conrady 畸变（原地输出）。
        /// <para><b>统一畸变模型：4 参数（k1, k2, p1, p2），不含 k3。</b></para>
        /// <para>0A 标定(ZhangCalibrator)与 PnP 解算(PnpSolver)的重投影/残差都经本方法，
        /// 保证"标定用的畸变"与"解算用的畸变"完全一致，杜绝"标定五参数、解算四参数"的隐性偏差。
        /// 公式（与 OpenCV 4 参数约定一致）：</para>
        /// <code>
        /// r² = x² + y²
        /// radial = 1 + k1·r² + k2·r⁴
        /// x'' = x·radial + 2p1·x·y + p2·(r² + 2x²)
        /// y'' = y·radial + p1·(r² + 2x²) + 2p2·x·y
        /// </code>
        /// </summary>
        public static void Distort(double x, double y, CameraIntrinsics k, out double xd, out double yd)
        {
            double r2 = x * x + y * y;
            double radial = 1.0 + k.K1 * r2 + k.K2 * r2 * r2;
            double xy = x * y;
            xd = x * radial + 2.0 * k.P1 * xy + k.P2 * (r2 + 2.0 * x * x);
            yd = y * radial + k.P1 * (r2 + 2.0 * x * x) + 2.0 * k.P2 * xy;
        }

        /// <summary>像素 → 归一化坐标（不做畸变逆解）。</summary>
        public static void Unproject(double u, double v, CameraIntrinsics k, out double x, out double y)
        {
            x = (u - k.Cx) / k.Fx;
            y = (v - k.Cy) / k.Fy;
        }

        /// <summary>
        /// 畸变逆解（迭代法）：给定带畸变像素求归一化坐标。
        /// OpenCV 的 undistortPoints 用 5 次不动点迭代；此处同思路，收敛判据取 1e-12。
        /// </summary>
        public static void UndistortPixel(double u, double v, CameraIntrinsics k, out double x, out double y)
        {
            double x0 = (u - k.Cx) / k.Fx;
            double y0 = (v - k.Cy) / k.Fy;
            x = x0; y = y0;

            for (int it = 0; it < 20; it++)
            {
                Distort(x, y, k, out double xd, out double yd);
                double ex = xd - x0;
                double ey = yd - y0;
                if (ex * ex + ey * ey < 1e-24) break;
                // 固定点迭代：x ← x + (理想 − 畸变)
                x -= ex;
                y -= ey;
            }
        }

        /// <summary>
        /// Rodrigues：旋转向量 → 3×3 旋转矩阵。
        /// </summary>
        public static double[,] Rodrigues(double[] rvec)
        {
            double x = rvec[0], y = rvec[1], z = rvec[2];
            double th = Math.Sqrt(x * x + y * y + z * z);
            var R = new double[3, 3];
            if (th < 1e-12)
            {
                // 一阶近似：小角度下 R ≈ I + [r]×
                R[0, 0] = 1; R[0, 1] = -z; R[0, 2] = y;
                R[1, 0] = z; R[1, 1] = 1; R[1, 2] = -x;
                R[2, 0] = -y; R[2, 1] = x; R[2, 2] = 1;
                return R;
            }
            double kx = x / th, ky = y / th, kz = z / th;
            double c = Math.Cos(th), s = Math.Sin(th), v = 1 - c;
            R[0, 0] = c + kx * kx * v; R[0, 1] = kx * ky * v - kz * s; R[0, 2] = kx * kz * v + ky * s;
            R[1, 0] = ky * kx * v + kz * s; R[1, 1] = c + ky * ky * v; R[1, 2] = ky * kz * v - kx * s;
            R[2, 0] = kz * kx * v - ky * s; R[2, 1] = kz * ky * v + kx * s; R[2, 2] = c + kz * kz * v;
            return R;
        }

        /// <summary>
        /// 3×3 旋转矩阵 → 旋转向量（与 Rodrigues 互逆）。
        /// </summary>
        public static double[] RodriguesInv(double[,] R)
        {
            double cosT = (R[0, 0] + R[1, 1] + R[2, 2] - 1.0) * 0.5;
            if (cosT > 1.0) cosT = 1.0;
            if (cosT < -1.0) cosT = -1.0;
            double th = Math.Acos(cosT);

            if (th < 1e-12)
            {
                // 小角度：R ≈ I + [r]×  ⇒  r = (R[2,1]−R[1,2], R[0,2]−R[2,0], R[1,0]−R[0,1])/2
                return new[]
                {
                    0.5 * (R[2, 1] - R[1, 2]),
                    0.5 * (R[0, 2] - R[2, 0]),
                    0.5 * (R[1, 0] - R[0, 1])
                };
            }

            double sinT = Math.Sin(th);
            double k = th / (2.0 * sinT);
            return new[]
            {
                k * (R[2, 1] - R[1, 2]),
                k * (R[0, 2] - R[2, 0]),
                k * (R[1, 0] - R[0, 1])
            };
        }
    }
}
