using System;
using System.Collections.Generic;

namespace dsat_cal.Shared.Vision
{
    /// <summary>PnP 解算结果。</summary>
    public sealed class PnpResult
    {
        /// <summary>旋转向量（板系→相机系）。</summary>
        public double[] Rvec;
        /// <summary>平移向量 (mm)（板系→相机系）。</summary>
        public double[] Tvec;
        /// <summary>3×3 旋转矩阵（板系→相机系）。行=相机轴在板系，列=板轴在相机系。</summary>
        public double[,] R;
        /// <summary>重投影 RMS（px）。</summary>
        public double ReprojRms;
        /// <summary>角点数。</summary>
        public int PointCount;
        /// <summary>是否解算成功。</summary>
        public bool Ok;
        /// <summary>失败原因（Ok=false 时有效）。</summary>
        public string Message;
        /// <summary>使用的解算路径：平面单应 / 空间 DLT。</summary>
        public string Method;
        /// <summary>板是否被判为共面（厚度相对板幅可忽略）。</summary>
        public bool Planar;
    }

    /// <summary>
    /// PnP（Perspective-n-Point）位姿解算器。
    /// <para>输入：板系 3D 角点 + 图像像素角点 + 已知内参/畸变；输出：板系→相机系的旋转与平移。</para>
    /// <para><b>两条路径</b>（按 3D 点是否共面自动选择，并且两条都会试跑，取重投影 RMS 更小者）：</para>
    /// <list type="bullet">
    /// <item><b>平面靶标（ChArUco 板，本工程的主场景）</b>：单应法。板平面 → 图像存在单应 H，
    /// 而 H = K·[r₁ r₂ t]，故 r₁ = λK⁻¹h₁、r₂ = λK⁻¹h₂、r₃ = r₁×r₂、t = λK⁻¹h₃，
    /// λ 由 ‖r₁‖=‖r₂‖=1 定出。平面用一般 3D-DLT 会严重退化（深度方向不可解），故必须走这条路。</item>
    /// <item><b>非平面点集</b>：3D DLT 求初值 + Levenberg-Marquardt 精化。</item>
    /// </list>
    /// <para>两条路径最终都用 LM 最小化重投影误差精化，并输出重投影 RMS 供质量判据使用。</para>
    /// <para>约定（与 OpenCV 一致）：p_cam = R · p_board + t，故 R 的<b>列</b>是板轴在相机系的分量，<b>行</b>是相机轴在板系的分量。</para>
    /// </summary>
    public sealed class PnpSolver
    {
        /// <summary>最少角点数（低于此无法解算）。</summary>
        public int MinPoints = 4;

        /// <summary>LM 最大迭代次数。</summary>
        public int MaxIterations = 100;

        /// <summary>LM 收敛判据（参数增量范数）。</summary>
        public double ParameterTolerance = 1e-10;

        /// <summary>LM 收敛判据（目标函数相对下降量）。</summary>
        public double CostTolerance = 1e-12;

        /// <summary>
        /// 共面判定阈值：点到拟合平面的 RMS 距离 / 点云 RMS 半径。
        /// <para>用相对量而非绝对 mm，因为靶标板本身就是薄的（平整度 &lt;0.1 mm），
        /// 而板幅可达数百 mm，绝对阈值会误判。</para>
        /// </summary>
        public double PlanarToleranceRatio = 0.01;

        /// <summary>强制走平面单应路径（忽略共面判定）。</summary>
        public bool ForcePlanar;

        /// <summary>强制走空间 DLT 路径（忽略共面判定）。</summary>
        public bool ForceSpatial;

        /// <summary>
        /// 解算 PnP。
        /// </summary>
        /// <param name="objectPoints">板系 3D 角点，每点 3 个分量 (mm)。</param>
        /// <param name="imagePoints">对应图像像素，每点 2 个分量 (px)。</param>
        /// <param name="intrinsics">内参与畸变。</param>
        public PnpResult Solve(IList<double[]> objectPoints, IList<double[]> imagePoints, CameraIntrinsics intrinsics)
        {
            var res = new PnpResult();
            if (objectPoints == null || imagePoints == null)
            {
                res.Message = "输入为空。";
                return res;
            }
            int n = objectPoints.Count;
            if (n != imagePoints.Count)
            {
                res.Message = "3D 点数与 2D 点数不一致。";
                return res;
            }
            if (n < MinPoints)
            {
                res.Message = string.Format("角点数不足：{0} < {1}。", n, MinPoints);
                return res;
            }
            if (intrinsics == null || intrinsics.Fx <= 0 || intrinsics.Fy <= 0)
            {
                res.Message = "内参非法（fx/fy 必须为正）。";
                return res;
            }

            // ── 1. 共面判定 ──────────────────────────────────────────
            bool planar = IsPlanar(objectPoints);
            res.Planar = planar;

            // ── 2. 求初值：两条路径都试，谁的初值好谁胜出 ────────────
            var candidates = new List<double[]>();   // 每项：{rvec0, rvec1, rvec2, t0, t1, t2}
            var candidateNames = new List<string>();

            if (!ForceSpatial)
            {
                double[] rvec, tvec;
                if (SolvePlanarHomography(objectPoints, imagePoints, intrinsics, out rvec, out tvec))
                {
                    candidates.Add(Concat(rvec, tvec));
                    candidateNames.Add("平面单应");
                }
            }
            if (!ForcePlanar)
            {
                double[] rvec, tvec;
                if (SolveSpatialDlt(objectPoints, imagePoints, intrinsics, out rvec, out tvec))
                {
                    candidates.Add(Concat(rvec, tvec));
                    candidateNames.Add("空间 DLT");
                }
            }

            if (candidates.Count == 0)
            {
                res.Message = "初值求解失败（点退化、共线或共面单应不可解）。";
                return res;
            }

            // ── 3. LM 精化（每个初值多起点，取全局最优）──────────────
            LMResult best = null;
            for (int c = 0; c < candidates.Count; c++)
            {
                var lm = RefineBest(objectPoints, imagePoints, intrinsics, candidates[c]);
                if (lm == null || lm.Parameters == null) continue;
                if (best == null || lm.Cost < best.Cost)
                {
                    best = lm;
                    res.Method = candidateNames[c] + " + LM";
                }
            }

            if (best == null)
            {
                res.Message = "LM 精化失败。";
                return res;
            }

            var bestParams = best.Parameters;
            var rvecF = new[] { bestParams[0], bestParams[1], bestParams[2] };
            var tvecF = new[] { bestParams[3], bestParams[4], bestParams[5] };

            var R = CameraModel.Rodrigues(rvecF);
            res.Rvec = rvecF;
            res.Tvec = tvecF;
            res.R = R;
            res.PointCount = n;
            res.ReprojRms = ComputeRms(objectPoints, imagePoints, intrinsics, R, tvecF);
            res.Ok = true;
            res.Message = string.Format("解算成功（{0}）：{1} 点，重投影 RMS = {2:F4} px。",
                res.Method, n, res.ReprojRms);
            return res;
        }

        private static double[] Concat(double[] a, double[] b)
        {
            return new[] { a[0], a[1], a[2], b[0], b[1], b[2] };
        }

        // ────────────────────────────────────────────────────────────
        // 共面判定：PCA 求最小特征值方向 → 点到拟合平面的 RMS 距离，
        // 与点云 RMS 半径相比得到相对厚度。
        // ────────────────────────────────────────────────────────────
        private bool IsPlanar(IList<double[]> obj)
        {
            int n = obj.Count;
            if (n < 3) return false;

            var c = new double[3];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < 3; j++) c[j] += obj[i][j];
            for (int j = 0; j < 3; j++) c[j] /= n;

            // 点云 RMS 半径
            double sumR2 = 0;
            for (int i = 0; i < n; i++)
            {
                double s = 0;
                for (int j = 0; j < 3; j++) { double d = obj[i][j] - c[j]; s += d * d; }
                sumR2 += s;
            }
            double scale = Math.Sqrt(sumR2 / n);
            if (scale < 1e-9) return false;

            // PCA：最小特征向量即法向（协方差用均值形式，与上面的 RMS 半径同量纲）
            var cov = new double[3, 3];
            for (int i = 0; i < n; i++)
            {
                var d = new[] { obj[i][0] - c[0], obj[i][1] - c[1], obj[i][2] - c[2] };
                for (int r = 0; r < 3; r++)
                    for (int j = 0; j < 3; j++)
                        cov[r, j] += d[r] * d[j];
            }
            for (int r = 0; r < 3; r++)
                for (int j = 0; j < 3; j++)
                    cov[r, j] /= n;
            Linalg.JacobiEigen(cov, out double[] vals, out double[,] vecs);
            // 最小特征值对应法向方向，其平方根即点到平面的 RMS 距离
            double rmsDist = Math.Sqrt(Math.Max(0.0, vals[0]));
            return rmsDist <= PlanarToleranceRatio * scale;
        }

        // ────────────────────────────────────────────────────────────
        // 平面靶标：单应法
        //   H = K·[r₁ r₂ t]（差一个整体尺度）⇒ r₁ = λK⁻¹h₁、r₂ = λK⁻¹h₂、
        //   r₃ = r₁×r₂、t = λK⁻¹h₃，λ 由 ‖r₁‖=‖r₂‖=1 定出。
        // ────────────────────────────────────────────────────────────
        private bool SolvePlanarHomography(IList<double[]> obj, IList<double[]> img, CameraIntrinsics k,
                                           out double[] rvec, out double[] tvec)
        {
            rvec = null; tvec = null;

            // ① 求板平面 → 图像的单应 H
            double[,] H;
            if (!ComputeHomographyToImage(obj, img, out H)) return false;

            var Kinv = Linalg.Inv3(k.Matrix3());
            if (Kinv == null) return false;

            var h1 = new[] { H[0, 0], H[1, 0], H[2, 0] };
            var h2 = new[] { H[0, 1], H[1, 1], H[2, 1] };
            var h3 = new[] { H[0, 2], H[1, 2], H[2, 2] };

            var k1 = Linalg.MulVec3(Kinv, h1);
            var k2 = Linalg.MulVec3(Kinv, h2);
            var k3 = Linalg.MulVec3(Kinv, h3);

            double n1 = Linalg.Norm(k1);
            double n2 = Linalg.Norm(k2);
            if (n1 < 1e-12 || n2 < 1e-12) return false;

            // ② λ 使 ‖r₁‖=‖r₂‖=1
            double lambda = 2.0 / (n1 + n2);

            var r1 = new[] { lambda * k1[0], lambda * k1[1], lambda * k1[2] };
            var r2 = new[] { lambda * k2[0], lambda * k2[1], lambda * k2[2] };
            var t = new[] { lambda * k3[0], lambda * k3[1], lambda * k3[2] };

            // ③ 深度符号：所有点必须在相机前方。
            //    注意只能把 (r₁,r₂,t) 一起取反、r₃ 保持 r₁×r₂ 不变——
            //    若把整个 R 取反会得到 det=-1 的反射矩阵，不是合法旋转。
            var r3 = Linalg.Cross(r1, r2);
            if (DepthSum(r1, r2, r3, t, obj) < 0)
            {
                for (int i = 0; i < 3; i++) { r1[i] = -r1[i]; r2[i] = -r2[i]; t[i] = -t[i]; }
            }

            // ④ 正交化（保持右手系）
            OrthonormalizeTriple(r1, r2, r3);
            var R = new double[3, 3];
            for (int i = 0; i < 3; i++) { R[i, 0] = r1[i]; R[i, 1] = r2[i]; R[i, 2] = r3[i]; }

            rvec = CameraModel.RodriguesInv(R);
            tvec = t;
            return true;
        }

        /// <summary>
        /// 求所有点在相机系下的深度之和（正 = 在前方）。
        /// 相机系 Z 分量 = R 第 3 行 · P + t_z，其中 R 第 3 行 = (r₃×r₁)ᵀ 等价于
        /// 板法向 r₃ 在相机系的方向；此处直接用 R 的第三行（由 r₁,r₂ 叉乘得到）。
        /// </summary>
        private static double DepthSum(double[] r1, double[] r2, double[] r3, double[] t, IList<double[]> obj)
        {
            // R 的第三行 = (r₁ × r₃, r₂ × r₃, r₃ × r₃)ᵀ 的第 3 行：
            // R[2,:] = (r₁×r₂)ᵀ 的行向量分量。直接构造：
            var row2 = new[] { r1[0], r2[0], r3[0] };   // 占位，稍后替换
            // 正确算法：R 的列是 r₁,r₂,r₃ ⇒ R 的第 3 行 = (r₃[0], r₃[1], r₃[2]) 的对应行，
            // 即 R[2,0]=r₃[0]? 不对。R[i,j] = 第 j 列的第 i 分量 ⇒ R[2,j] = rⱼ[2]。
            // 所以 R 第 3 行 = (r₁[2], r₂[2], r₃[2])。
            double sum = 0;
            for (int i = 0; i < obj.Count; i++)
            {
                sum += r1[2] * obj[i][0] + r2[2] * obj[i][1] + r3[2] * obj[i][2] + t[2];
            }
            return sum;
        }

        /// <summary>
        /// 对 (r₁,r₂,r₃) 做正交化（Gram-Schmidt + 右手系修正），就地修改。
        /// </summary>
        private static void OrthonormalizeTriple(double[] r1, double[] r2, double[] r3)
        {
            double n1 = Linalg.Norm(r1);
            if (n1 < 1e-12) return;
            for (int i = 0; i < 3; i++) r1[i] /= n1;

            double dot = Linalg.Dot(r2, r1);
            for (int i = 0; i < 3; i++) r2[i] -= dot * r1[i];
            double n2 = Linalg.Norm(r2);
            if (n2 < 1e-12) return;
            for (int i = 0; i < 3; i++) r2[i] /= n2;

            // r₃ = r₁×r₂ 保证 det=+1
            var c = Linalg.Cross(r1, r2);
            for (int i = 0; i < 3; i++) r3[i] = c[i];
        }

        // ────────────────────────────────────────────────────────────
        // 非平面点集：3D DLT
        //   只对 3D 点做 Hartley 归一化（2D 侧用行归一化保证条件数），
        //   解出后在反归一化时必须把平移还原回原始毫米尺度。
        // ────────────────────────────────────────────────────────────
        private bool SolveSpatialDlt(IList<double[]> obj, IList<double[]> img, CameraIntrinsics k,
                                     out double[] rvec, out double[] tvec)
        {
            rvec = null; tvec = null;
            int n = obj.Count;

            // ── Hartley 归一化 3D ────────────────────────────────────
            var c3 = new double[3];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < 3; j++) c3[j] += obj[i][j];
            for (int j = 0; j < 3; j++) c3[j] /= n;
            double d3 = 0;
            for (int i = 0; i < n; i++)
            {
                double s = 0;
                for (int j = 0; j < 3; j++) { double d = obj[i][j] - c3[j]; s += d * d; }
                d3 += Math.Sqrt(s);
            }
            d3 /= n;
            if (d3 < 1e-12) return false;
            double s3 = Math.Sqrt(3.0) / d3;

            // ── 构造 2n×12 齐次方程组 A·w = 0 ──────────────────────
            // w = [r11,r12,r13, r21,r22,r23, r31,r32,r33, t1,t2,t3]
            int cols = 12;
            var A = new double[2 * n, cols];
            for (int i = 0; i < n; i++)
            {
                double px = (obj[i][0] - c3[0]) * s3;
                double py = (obj[i][1] - c3[1]) * s3;
                double pz = (obj[i][2] - c3[2]) * s3;
                double u = img[i][0];
                double v = img[i][1];

                // u·(r₃·P + t₃) − (r₁·P + t₁) = 0
                A[2 * i, 0] = px; A[2 * i, 1] = py; A[2 * i, 2] = pz;
                A[2 * i, 6] = -u * px; A[2 * i, 7] = -u * py; A[2 * i, 8] = -u * pz;
                A[2 * i, 9] = 1.0; A[2 * i, 11] = -u;

                // v·(r₃·P + t₃) − (r₂·P + t₂) = 0
                A[2 * i + 1, 3] = px; A[2 * i + 1, 4] = py; A[2 * i + 1, 5] = pz;
                A[2 * i + 1, 6] = -v * px; A[2 * i + 1, 7] = -v * py; A[2 * i + 1, 8] = -v * pz;
                A[2 * i + 1, 10] = 1.0; A[2 * i + 1, 11] = -v;
            }

            // 行归一化（改善条件数）
            for (int r = 0; r < 2 * n; r++)
            {
                double s = 0;
                for (int c = 0; c < cols; c++) s += A[r, c] * A[r, c];
                s = Math.Sqrt(s);
                if (s < 1e-12) return false;
                for (int c = 0; c < cols; c++) A[r, c] /= s;
            }

            var ata = Linalg.Mul(Linalg.Transpose(A), A);
            Linalg.JacobiEigen(ata, out double[] eigVals, out double[,] eigVecs);
            var w = new double[cols];
            for (int c = 0; c < cols; c++) w[c] = eigVecs[c, 0];

            var Rm = new double[3, 3];
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    Rm[r, c] = w[r * 3 + c];
            var tv = new[] { w[9], w[10], w[11] };

            // 齐次解的符号不定：旋转矩阵行列式必须为 +1，据此定符号
            if (Linalg.Det3(Rm) < 0)
            {
                for (int r = 0; r < 3; r++)
                    for (int c = 0; c < 3; c++) Rm[r, c] = -Rm[r, c];
                for (int i = 0; i < 3; i++) tv[i] = -tv[i];
            }

            // 定尺度：R 各行模长应相等（真值 1）
            double scale = 0;
            for (int r = 0; r < 3; r++)
            {
                double s = 0;
                for (int c = 0; c < 3; c++) s += Rm[r, c] * Rm[r, c];
                scale += Math.Sqrt(s);
            }
            scale /= 3.0;
            if (scale < 1e-12) return false;
            for (int r = 0; r < 3; r++)
                for (int c = 0; c < 3; c++)
                    Rm[r, c] /= scale;
            for (int i = 0; i < 3; i++) tv[i] /= scale;

            // 反归一化：归一化坐标下 p' = s3·(p − c3)，故
            //   p_cam = R·p + t  ⇒  t = tv/s3 − R·c3
            var t = new double[3];
            for (int i = 0; i < 3; i++) t[i] = tv[i] / s3;
            for (int i = 0; i < 3; i++)
                t[i] -= Rm[i, 0] * c3[0] + Rm[i, 1] * c3[1] + Rm[i, 2] * c3[2];

            var Rortho = Orthonormalize(Rm);
            if (Rortho == null) return false;

            rvec = CameraModel.RodriguesInv(Rortho);
            tvec = t;
            return true;
        }

        // ────────────────────────────────────────────────────────────
        // 板平面 → 图像 的单应（DLT + Hartley 归一化）
        // ────────────────────────────────────────────────────────────
        private static bool ComputeHomographyToImage(IList<double[]> obj, IList<double[]> img, out double[,] H)
        {
            H = null;
            int n = obj.Count;
            if (n < 4) return false;

            // 3D 归一化（平移到质心 + 尺度归一）
            var c3 = new double[3];
            for (int i = 0; i < n; i++)
                for (int j = 0; j < 3; j++) c3[j] += obj[i][j];
            for (int j = 0; j < 3; j++) c3[j] /= n;
            double d3 = 0;
            for (int i = 0; i < n; i++)
            {
                double s = 0;
                for (int j = 0; j < 3; j++) { double d = obj[i][j] - c3[j]; s += d * d; }
                d3 += Math.Sqrt(s);
            }
            d3 /= n;
            if (d3 < 1e-12) return false;
            double s3 = Math.Sqrt(3.0) / d3;

            // 2D 归一化
            double cx2 = 0, cy2 = 0;
            for (int i = 0; i < n; i++) { cx2 += img[i][0]; cy2 += img[i][1]; }
            cx2 /= n; cy2 /= n;
            double d2 = 0;
            for (int i = 0; i < n; i++)
            {
                double dx = img[i][0] - cx2, dy = img[i][1] - cy2;
                d2 += Math.Sqrt(dx * dx + dy * dy);
            }
            d2 /= n;
            if (d2 < 1e-12) return false;
            double s2 = Math.Sqrt(2.0) / d2;

            var T3 = new double[,] { { s3, 0, -s3 * c3[0] }, { 0, s3, -s3 * c3[1] }, { 0, 0, 1 } };
            var T2 = new double[,] { { s2, 0, -s2 * cx2 }, { 0, s2, -s2 * cy2 }, { 0, 0, 1 } };

            var A = new double[2 * n, 9];
            for (int i = 0; i < n; i++)
            {
                // 板面点 Z=0：以 (X, Y, 1) 作为源齐次坐标参与 DLT，
                // 保证 DLT 源与反归一化 T3·(X,Y,1) 一致（否则质心平移丢失，H 错位）。
                var pn = Linalg.MulVec3(T3, new[] { obj[i][0], obj[i][1], 1.0 });
                var qn = Linalg.MulVec3(T2, new[] { img[i][0], img[i][1], 1.0 });

                A[2 * i, 0] = pn[0]; A[2 * i, 1] = pn[1]; A[2 * i, 2] = 1;
                A[2 * i, 3] = 0; A[2 * i, 4] = 0; A[2 * i, 5] = 0;
                A[2 * i, 6] = -pn[0] * qn[0]; A[2 * i, 7] = -pn[1] * qn[0]; A[2 * i, 8] = -qn[0];

                A[2 * i + 1, 0] = 0; A[2 * i + 1, 1] = 0; A[2 * i + 1, 2] = 0;
                A[2 * i + 1, 3] = pn[0]; A[2 * i + 1, 4] = pn[1]; A[2 * i + 1, 5] = 1;
                A[2 * i + 1, 6] = -pn[0] * qn[1]; A[2 * i + 1, 7] = -pn[1] * qn[1]; A[2 * i + 1, 8] = -qn[1];
            }

            // 行归一化（改善条件数）
            for (int r = 0; r < 2 * n; r++)
            {
                double s = 0;
                for (int c = 0; c < 9; c++) s += A[r, c] * A[r, c];
                s = Math.Sqrt(s);
                if (s < 1e-12) return false;
                for (int c = 0; c < 9; c++) A[r, c] /= s;
            }

            var ata = Linalg.Mul(Linalg.Transpose(A), A);
            Linalg.JacobiEigen(ata, out double[] vals, out double[,] vecs);
            var hn = new double[9];
            for (int c = 0; c < 9; c++) hn[c] = vecs[c, 0];

            var Hm = new double[,]
            {
                { hn[0], hn[1], hn[2] },
                { hn[3], hn[4], hn[5] },
                { hn[6], hn[7], hn[8] }
            };
            var t2inv = Linalg.Inv3(T2);
            if (t2inv == null) return false;
            H = Linalg.Mul(t2inv, Linalg.Mul(Hm, T3));

            if (Math.Abs(H[2, 2]) > 1e-18)
            {
                double s = 1.0 / H[2, 2];
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) H[i, j] *= s;
            }
            return true;
        }

        // ────────────────────────────────────────────────────────────
        // LM 精化
        // ────────────────────────────────────────────────────────────
        private LMResult RefineBest(IList<double[]> obj, IList<double[]> img, CameraIntrinsics k,
                                    double[] p0)
        {
            var seeds = new List<double[]>();
            seeds.Add((double[])p0.Clone());

            // 旋转扰动种子（覆盖 ±10°，绕三个轴）
            double[][] axes =
            {
                new[] { 1.0, 0.0, 0.0 }, new[] { 0.0, 1.0, 0.0 }, new[] { 0.0, 0.0, 1.0 }
            };
            foreach (var ax in axes)
            {
                for (double ang = -0.18; ang <= 0.181; ang += 0.18)
                {
                    if (Math.Abs(ang) < 1e-9) continue;
                    var Rseed = Linalg.Mul(
                        CameraModel.Rodrigues(new[] { ax[0] * ang, ax[1] * ang, ax[2] * ang }),
                        CameraModel.Rodrigues(new[] { p0[0], p0[1], p0[2] }));
                    var rs = CameraModel.RodriguesInv(Rseed);
                    seeds.Add(new[] { rs[0], rs[1], rs[2], p0[3], p0[4], p0[5] });
                }
            }

            // 深度尺度扰动种子
            for (double s = 0.6; s <= 1.81; s += 0.4)
                seeds.Add(new[] { p0[0], p0[1], p0[2], p0[3], p0[4], p0[5] * s });

            LMResult best = null;
            for (int i = 0; i < seeds.Count; i++)
            {
                var lm = Refine(obj, img, k, seeds[i]);
                if (lm == null || lm.Parameters == null) continue;
                if (best == null || lm.Cost < best.Cost) best = lm;
            }
            return best;
        }

        private sealed class LMResult
        {
            public double[] Parameters;
            public double Cost;
        }

        /// <summary>
        /// Levenberg-Marquardt 精化：最小化 Σᵢ ‖π(K,D,R,t,Pᵢ) − pᵢ‖²。
        /// 参数化：p = [rvec(3), tvec(3)]；用数值 Jacobian。
        /// </summary>
        private LMResult Refine(IList<double[]> obj, IList<double[]> img, CameraIntrinsics k, double[] p0)
        {
            int n = obj.Count;
            int np = 6;
            var p = (double[])p0.Clone();

            double cost = ComputeCost(obj, img, k, p);
            double lambda = 1e-3;

            for (int iter = 0; iter < MaxIterations; iter++)
            {
                var J = new double[2 * n, np];
                var res = new double[2 * n];
                FillResiduals(obj, img, k, p, res);

                for (int j = 0; j < np; j++)
                {
                    double h = 1e-7 * Math.Max(1.0, Math.Abs(p[j]));
                    var pp = (double[])p.Clone();
                    pp[j] += h;
                    var rp = new double[2 * n];
                    FillResiduals(obj, img, k, pp, rp);
                    for (int i = 0; i < 2 * n; i++) J[i, j] = (rp[i] - res[i]) / h;
                }

                var jtj = new double[np, np];
                var jtr = new double[np];
                for (int a = 0; a < np; a++)
                {
                    for (int b2 = a; b2 < np; b2++)
                    {
                        double s = 0;
                        for (int i = 0; i < 2 * n; i++) s += J[i, a] * J[i, b2];
                        jtj[a, b2] = s; jtj[b2, a] = s;
                    }
                    double s2 = 0;
                    for (int i = 0; i < 2 * n; i++) s2 += J[i, a] * res[i];
                    jtr[a] = s2;
                }

                bool improved = false;
                for (int attempt = 0; attempt < 15; attempt++)
                {
                    var damped = (double[,])jtj.Clone();
                    for (int a = 0; a < np; a++) damped[a, a] += lambda * Math.Max(jtj[a, a], 1e-12);

                    var rhs = new double[np];
                    for (int a = 0; a < np; a++) rhs[a] = -jtr[a];

                    var delta = Linalg.Solve(damped, rhs);
                    if (delta == null) { lambda *= 10; continue; }

                    var pNew = new double[np];
                    for (int a = 0; a < np; a++) pNew[a] = p[a] + delta[a];

                    double costNew = ComputeCost(obj, img, k, pNew);
                    if (costNew < cost)
                    {
                        double dcost = cost - costNew;
                        p = pNew;
                        cost = costNew;
                        lambda = Math.Max(lambda * 0.3, 1e-12);
                        improved = true;

                        double dnorm = 0;
                        for (int a = 0; a < np; a++) dnorm += delta[a] * delta[a];
                        dnorm = Math.Sqrt(dnorm);
                        double rel = cost > 0 ? dcost / cost : dcost;
                        if (dnorm < ParameterTolerance || rel < CostTolerance)
                            return new LMResult { Parameters = p, Cost = cost };
                        break;
                    }
                    lambda *= 10;
                    if (lambda > 1e14) break;
                }
                if (!improved) break;
            }

            return new LMResult { Parameters = p, Cost = cost };
        }

        /// <summary>计算残差向量（观测 − 投影），长度 2n。</summary>
        private static void FillResiduals(IList<double[]> obj, IList<double[]> img, CameraIntrinsics k,
                                          double[] p, double[] res)
        {
            var R = CameraModel.Rodrigues(new[] { p[0], p[1], p[2] });
            var t = new[] { p[3], p[4], p[5] };
            for (int i = 0; i < obj.Count; i++)
            {
                CameraModel.Project(obj[i], R, t, k, out double u, out double v);
                res[2 * i] = img[i][0] - u;
                res[2 * i + 1] = img[i][1] - v;
            }
        }

        /// <summary>目标函数值 = 0.5 · Σ ‖残差‖²。</summary>
        private static double ComputeCost(IList<double[]> obj, IList<double[]> img, CameraIntrinsics k,
                                          double[] p)
        {
            var R = CameraModel.Rodrigues(new[] { p[0], p[1], p[2] });
            var t = new[] { p[3], p[4], p[5] };
            double c = 0;
            for (int i = 0; i < obj.Count; i++)
            {
                CameraModel.Project(obj[i], R, t, k, out double u, out double v);
                double du = img[i][0] - u, dv = img[i][1] - v;
                c += du * du + dv * dv;
            }
            return 0.5 * c;
        }

        /// <summary>对 3×3 矩阵做极分解的正交化（最近正交矩阵）。</summary>
        private static double[,] Orthonormalize(double[,] R)
        {
            // 极分解 R = U·Σ·Vᵀ，最近正交矩阵 Q = U·Vᵀ = R·V·Λ^(-1/2)·Vᵀ
            var m = Linalg.Mul(Linalg.Transpose(R), R);
            Linalg.JacobiEigen(m, out double[] vals, out double[,] vecs);

            var tmp = Linalg.Mul(R, vecs);
            for (int j = 0; j < 3; j++)
            {
                double v = vals[j];
                double s = v > 1e-18 ? 1.0 / Math.Sqrt(v) : 0.0;
                for (int i = 0; i < 3; i++) tmp[i, j] *= s;
            }
            var result = Linalg.Mul(tmp, Linalg.Transpose(vecs));

            if (Linalg.Det3(result) < 0)
                for (int i = 0; i < 3; i++) result[i, 2] = -result[i, 2];
            return result;
        }

        /// <summary>重投影 RMS（px）。</summary>
        public static double ComputeRms(IList<double[]> obj, IList<double[]> img, CameraIntrinsics k,
                                        double[,] R, double[] t)
        {
            double s = 0;
            for (int i = 0; i < obj.Count; i++)
            {
                CameraModel.Project(obj[i], R, t, k, out double u, out double v);
                double du = img[i][0] - u, dv = img[i][1] - v;
                s += du * du + dv * dv;
            }
            return Math.Sqrt(s / Math.Max(1, obj.Count));
        }

        /// <summary>供调试用：打印 3×3 矩阵。</summary>
        public static string Format3x3(double[,] a)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < 3; i++)
            {
                sb.Append("[");
                for (int j = 0; j < 3; j++) sb.AppendFormat("{0,10:F5} ", a[i, j]);
                sb.AppendLine("]");
            }
            return sb.ToString();
        }
    }
}
