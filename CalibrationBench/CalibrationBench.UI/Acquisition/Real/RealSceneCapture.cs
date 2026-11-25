using System;

namespace CalibrationBench.UI.Acquisition.Real
{
    /// <summary>
    /// 真实场景采集：组合 相机抓帧 + ChArUco/PnP + IMU 读数 → AcqFrame。
    /// 本类逻辑(PnP 位姿 → offset/H/姿态/方位 换算)为完整实现；
    /// 底层三个 IO 由 ICameraSource/ICharucoPnpSolver/IImuSource 提供。
    /// </summary>
    public sealed class RealSceneCapture : ISceneCapture, IDisposable
    {
        private const double R2D = 180.0 / Math.PI;
        private readonly ICameraSource _camera;
        private readonly ICharucoPnpSolver _pnp;
        private readonly IImuSource _imu;
        private readonly CameraIntrinsics _k;
        private bool _opened;

        /// <summary>板真方位 α_board(°)。用于把 PnP 的板系结果转到 ENU，并反算相机 X 轴真方位。</summary>
        private readonly double _alphaBoardDeg;

        public RealSceneCapture(ICameraSource camera, ICharucoPnpSolver pnp, IImuSource imu,
                                CameraIntrinsics intrinsics, double alphaBoardDeg = 0.0)
        {
            _camera = camera; _pnp = pnp; _imu = imu; _k = intrinsics; _alphaBoardDeg = alphaBoardDeg;
        }

        private void EnsureOpen()
        {
            if (_opened) return;
            _camera.Open(); _imu.Open(); _opened = true;
        }

        public AcqFrame Capture(double nominalAzimuthDeg)
        {
            EnsureOpen();
            var img = _camera.Grab();
            var p = _pnp.Solve(img, _k);
            if (!p.Ok) throw new InvalidOperationException("PnP 失败：" + (p.Message ?? "角点不足/离焦/板出视场。"));
            var imu = _imu.ReadLatest();

            // R: 靶标系→相机系 (solvePnP: p_cam = R*p_board + t)
            double[,] R = Rodrigues(p.Rvec);
            double[] t = p.Tvec;

            // 相机光心在靶标系: C_B = -R^T * t
            // C_B 是"相机相对板原点"的板系分量, 需转到 ENU 并取负(得到"天底点→板原点")。
            double[] Cb = MulT(R, new[] { -t[0], -t[1], -t[2] });

            // 板系 B(OpenCV ChArUco 约定): X_B = 图纸右, Y_B = 图纸下(俯视为 X_B 顺时针 90°),
            // Z_B = 出纸面方向。板平放地面(打印面朝上)、相机俯视 ⇒ Z_B 竖直向下(−U)。
            double ab = _alphaBoardDeg / R2D;
            double xbE = Math.Sin(ab), xbN = Math.Cos(ab);
            double ybE = Math.Cos(ab), ybN = -Math.Sin(ab);
            // 相机高度: C_B[2] = 相机沿 Z_B(向下) 的分量 = −H
            double Hmm = -Cb[2];
            // 天底点(相机铅垂投影) → 目标(板原点) 在 ENU 的矢量
            double offsetE = -(Cb[0] * xbE + Cb[1] * ybE);
            double offsetN = -(Cb[0] * xbN + Cb[1] * ybN);

            // R 的行 = 相机轴在板系的分量; 列 = 板轴在相机系的分量。
            // 板 X 轴(1,0,0)在相机系 = R 第一列 → 图像方位(v 向下取负→数学系)
            // theta_img = 板 X 轴相对相机 X 轴(图像右)的方位, 逆时针为正
            double vx0 = R[0, 0], vx1 = R[1, 0];
            double thetaImg = Math.Atan2(-vx1, vx0) * R2D;

            // 相机光轴 Z_cam 在板系 = R 第 3 行 (R[2,0], R[2,1], R[2,2])
            double zx = R[2, 0], zy = R[2, 1], zz = R[2, 2];
            // 光轴方向在 ENU 的水平分量: e = zx·X_B + zy·Y_B (Z_B 竖直, 无水平贡献)
            double eE = zx * xbE + zy * ybE;
            double eN = zx * xbN + zy * ybN;

            // 相机 X 轴在板系 = R 第 1 行 → ENU 水平分量
            double cxe = R[0, 0] * xbE + R[0, 1] * ybE;
            double cxn = R[0, 0] * xbN + R[0, 1] * ybN;
            // 相机 Y 轴在板系 = R 第 2 行 → ENU 水平分量
            double cye = R[1, 0] * xbE + R[1, 1] * ybE;
            double cyn = R[1, 0] * xbN + R[1, 1] * ybN;
            double nrmX = Math.Sqrt(cxe * cxe + cxn * cxn);
            double nrmY = Math.Sqrt(cye * cye + cyn * cyn);
            if (nrmX < 1e-9) nrmX = 1e-9;
            if (nrmY < 1e-9) nrmY = 1e-9;
            double x0E = cxe / nrmX, x0N = cxn / nrmX;   // 相机 X 轴水平单位向量
            double y0E = cye / nrmY, y0N = cyn / nrmY;   // 相机 Y 轴水平单位向量

            // 相机光轴倾角(相对铅垂)分解到相机自身水平轴:
            //   正值 = 光轴朝 +X_cam(图像右)/+Y_cam(图像下) 倾 —— 与产品链倾斜修正同约定
            // zz = Z_cam·Z_B = 光轴沿铅垂向下(−U)方向的分量 ≈ cos(倾角)
            double pitchCam = Math.Atan2(eE * x0E + eN * x0N, zz) * R2D;
            double rollCam = Math.Atan2(eE * y0E + eN * y0N, zz) * R2D;

            return new AcqFrame
            {
                ThetaImgBoardDeg = thetaImg,
                OffsetPnpE_mm = offsetE,
                OffsetPnpN_mm = offsetN,
                H_mm = Hmm,
                PitchCamDeg = pitchCam,
                RollCamDeg = rollCam,
                UCorrPx = p.OriginU,
                VCorrPx = p.OriginV,
                ReprojRms = p.ReprojRms,
                PointCount = p.PointCount,
                ImuAngleXDeg = imu.AngleXDeg,
                ImuAngleYDeg = imu.AngleYDeg,
                ImuAngleZDeg = imu.AngleZDeg
            };
        }

        // Rodrigues: 旋转向量 → 3x3 旋转矩阵
        private static double[,] Rodrigues(double[] r)
        {
            double x = r[0], y = r[1], z = r[2];
            double th = Math.Sqrt(x * x + y * y + z * z);
            var R = new double[3, 3];
            if (th < 1e-12) { R[0, 0] = R[1, 1] = R[2, 2] = 1; return R; }
            double kx = x / th, ky = y / th, kz = z / th;
            double c = Math.Cos(th), s = Math.Sin(th), v = 1 - c;
            R[0, 0] = c + kx * kx * v; R[0, 1] = kx * ky * v - kz * s; R[0, 2] = kx * kz * v + ky * s;
            R[1, 0] = ky * kx * v + kz * s; R[1, 1] = c + ky * ky * v; R[1, 2] = ky * kz * v - kx * s;
            R[2, 0] = kz * kx * v - ky * s; R[2, 1] = kz * ky * v + kx * s; R[2, 2] = c + kz * kz * v;
            return R;
        }

        // R^T * v
        private static double[] MulT(double[,] R, double[] v)
        {
            return new[]
            {
                R[0,0]*v[0] + R[1,0]*v[1] + R[2,0]*v[2],
                R[0,1]*v[0] + R[1,1]*v[1] + R[2,1]*v[2],
                R[0,2]*v[0] + R[1,2]*v[1] + R[2,2]*v[2]
            };
        }

        public void Dispose() { _camera?.Dispose(); _imu?.Dispose(); }
    }
}
