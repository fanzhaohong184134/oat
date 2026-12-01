using System;
using System.Collections.Generic;

namespace dsat_cal.Shared.Vision
{
    /// <summary>棋盘格标定结果。</summary>
    public sealed class CalibrationResult
    {
        public CameraIntrinsics Intrinsics;

        /// <summary>重投影 RMS（px，全部角点）。</summary>
        public double ReprojRms;

        /// <summary>每张图的 RMS。</summary>
        public double[] PerImageRms;

        /// <summary>参与解算的图像数。</summary>
        public int ImageCount;

        public bool Ok;
        public string Message;

        /// <summary>平均角点重投影误差（px）。</summary>
        public double MeanReprojError;

        /// <summary>是否出现退化（姿态过于相似等）。</summary>
        public bool Degenerate;

        /// <summary>标定过程中的诊断信息（阶段 A 初值、每阶段 RMS 等）。</summary>
        public string Diagnostics;
    }

    /// <summary>
    /// 棋盘格内参标定器（Zhang 法 / 张正友标定），零依赖纯 C# 实现。
    /// <para>三个阶段：</para>
    /// <list type="number">
    /// <item><b>阶段 A（线性）</b>：每图求单应 H = λ·K·[r₁ r₂ t]，用 ‖r₁‖=‖r₂‖、
    /// r₁·r₂=0 两个旋转约束构成关于绝对二次曲线 B = K⁻ᵀK⁻¹ 的线性方程组，
    /// 累加为 6×6 矩阵后取最小特征向量得 b，再由 b 解析反解 K。</item>
    /// <item><b>阶段 B（畸变与位姿）</b>：由单应反解每图位姿 → 用位姿与当前 K
    /// 线性拟合径向/切向畸变 → 用带畸变的 PnP 把每图位姿精化到亚像素一致。</item>
    /// <item><b>阶段 C（全局精化）</b>：对 8 个内参/畸变参数 + 每图 6 个位姿参数
    /// 做联合 Levenberg-Marquardt 最小化重投影误差，直到收敛。</item>
    /// </list>
    /// <para>输入：多张棋盘格图的 3D↔2D 角点对应 + 棋盘格几何。</para>
    /// </summary>
    public sealed class ZhangCalibrator
    {
        /// <summary>最少图像数（少于 3 无法解出稳定的 K）。</summary>
        public int MinImages = 3;

        /// <summary>每张图最少角点数。</summary>
        public int MinPointsPerImage = 4;

        /// <summary>阶段 C 最大外层迭代。</summary>
        public int MaxIterations = 100;

        /// <summary>是否在阶段 C 精化切向畸变 p1/p2（样本少时建议关闭，避免过拟合）。</summary>
        public bool RefineTangential = true;

        /// <summary>输出诊断信息（阶段 A 初值、各阶段 RMS）。</summary>
        public bool Verbose;

        /// <summary>
        /// 标定。
        /// </summary>
        /// <param name="objectPoints">每张图的棋盘格 3D 角点（板系，mm）；各图角点数可不同。</param>
        /// <param name="imagePoints">每张图对应的 2D 像素角点。</param>
        /// <param name="imageWidth">图像宽（px）。</param>
        /// <param name="imageHeight">图像高（px）。</param>
        public CalibrationResult Calibrate(IList<IList<double[]>> objectPoints,
                                           IList<IList<double[]>> imagePoints,
                                           int imageWidth, int imageHeight)
        {
            var res = new CalibrationResult();
            if (objectPoints == null || imagePoints == null)
            {
                res.Message = "输入为空。";
                return res;
            }
            int nImg = objectPoints.Count;
            if (nImg != imagePoints.Count)
            {
                res.Message = "图像组数与对应组数不一致。";
                return res;
            }
            if (nImg < MinImages)
            {
                res.Message = string.Format("图像数不足：{0} < {1}。", nImg, MinImages);
                return res;
            }

            var diag = new System.Text.StringBuilder();

            // ── 阶段 A：每图单应 + 旋转约束 → 绝对二次曲线 B → K ────
            var homographies = new double[nImg][];
            var M = new double[6, 6];              // 约束累加矩阵（对称）

            for (int i = 0; i < nImg; i++)
            {
                if (objectPoints[i].Count < MinPointsPerImage)
                {
                    res.Message = string.Format("第 {0} 张图角点数不足（{1}）。", i + 1, objectPoints[i].Count);
                    return res;
                }
                double[,] H;
                if (!ComputeHomography(objectPoints[i], imagePoints[i], out H))
                {
                    res.Message = string.Format("第 {0} 张图单应求解失败（点退化或共线）。", i + 1);
                    return res;
                }
                homographies[i] = ToRowMajor(H);

                // 约束 1：h1ᵀ·B·h2 = 0
                // 约束 2：h1ᵀ·B·h1 − h2ᵀ·B·h2 = 0
                // 注意约束 2 必须先把两个 v 相减再累加，
                // 不能分别累加 v_a·v_aᵀ 与 v_b·v_bᵀ（那等价于 |h1ᵀBh1|²+|h2ᵀBh2|²，约束错了）。
                Accumulate(M, ConstraintVector(H, 0, 1));
                Accumulate(M, Subtract(ConstraintVector(H, 0, 0), ConstraintVector(H, 1, 1)));
            }

            // 最小特征值对应的特征向量即 b（符号任意，闭式反解对整体符号/尺度不敏感）
            Linalg.JacobiEigen(M, out double[] eigVals, out double[,] eigVecs);
            var b = new double[6];
            for (int i = 0; i < 6; i++) b[i] = eigVecs[i, 0];

            diag.AppendFormat("约束矩阵特征值: {0}\r\n", string.Join(", ",
                Array.ConvertAll(eigVals, x => x.ToString("E3"))));
            diag.AppendFormat("b = [{0}]\r\n", string.Join(", ",
                Array.ConvertAll(b, x => x.ToString("E4"))));

            CameraIntrinsics k;
            if (!IntrinsicsFromB(b, imageWidth, imageHeight, out k))
            {
                res.Message = "由绝对二次曲线解内参失败（图像姿态过于相似或数据退化，请增加不同角度/距离的图）。";
                res.Diagnostics = diag.ToString();
                return res;
            }
            diag.AppendFormat("阶段A(线性): fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2}\r\n",
                k.Fx, k.Fy, k.Cx, k.Cy);

            // ── 阶段 B：位姿初值 + 线性畸变估计 + 带畸变 PnP 精化位姿 ──
            var poses = new double[nImg][];       // 每项 {r0,r1,r2, t0,t1,t2}
            for (int i = 0; i < nImg; i++)
            {
                double[] rvec, tvec;
                if (!PoseFromHomography(homographies[i], k, out rvec, out tvec))
                {
                    rvec = new[] { 0.0, 0.0, 0.0 };
                    tvec = new[] { 0.0, 0.0, -800.0 };
                }
                poses[i] = new[] { rvec[0], rvec[1], rvec[2], tvec[0], tvec[1], tvec[2] };
            }

            // 线性畸变估计（用当前 K + 当前位姿）
            var dist = new[] { 0.0, 0.0, 0.0, 0.0 };   // k1, k2, p1, p2
            dist = EstimateDistortion(objectPoints, imagePoints, k, poses, dist);
            diag.AppendFormat("阶段B(线性畸变): k1={0:F5} k2={1:F5} p1={2:F6} p2={3:F6}\r\n",
                dist[0], dist[1], dist[2], dist[3]);

            // 用带畸变的 PnP 精化每图位姿
            var kWithDist = k.Clone();
            kWithDist.K1 = dist[0]; kWithDist.K2 = dist[1];
            kWithDist.P1 = dist[2]; kWithDist.P2 = dist[3];

            var pnp = new PnpSolver { ForcePlanar = true };
            for (int i = 0; i < nImg; i++)
            {
                var pr = pnp.Solve(objectPoints[i], imagePoints[i], kWithDist);
                if (pr.Ok)
                    poses[i] = new[] { pr.Rvec[0], pr.Rvec[1], pr.Rvec[2], pr.Tvec[0], pr.Tvec[1], pr.Tvec[2] };
            }
            diag.AppendFormat("阶段B(位姿精化后 RMS)={0:F4} px\r\n", ComputeRms(objectPoints, imagePoints, thetaOf(kWithDist), poses));

            // ── 阶段 C：联合 LM（8 内参/畸变 + 每图 6 位姿）────────────
            var theta = new double[8];
            theta[0] = k.Fx; theta[1] = k.Fy; theta[2] = k.Cx; theta[3] = k.Cy;
            theta[4] = dist[0]; theta[5] = dist[1]; theta[6] = dist[2]; theta[7] = dist[3];

            var joint = new JointOptimizer
            {
                MaxIterations = MaxIterations,
                RefineTangential = RefineTangential
            };
            joint.Optimize(objectPoints, imagePoints, theta, poses);

            theta = joint.Parameters;
            poses = joint.Poses;
            diag.AppendFormat("阶段C(联合LM后 RMS)={0:F4} px\r\n", ComputeRms(objectPoints, imagePoints, theta, poses));

            var kFinal = new CameraIntrinsics
            {
                Fx = theta[0], Fy = theta[1], Cx = theta[2], Cy = theta[3],
                K1 = theta[4], K2 = theta[5], P1 = theta[6], P2 = theta[7],
                ImageWidth = imageWidth, ImageHeight = imageHeight
            };

            // ── 统计 ────────────────────────────────────────────────
            var perRms = new double[nImg];
            double sqAll = 0;
            int cntAll = 0;
            for (int i = 0; i < nImg; i++)
            {
                var rvec = new[] { poses[i][0], poses[i][1], poses[i][2] };
                var tvec = new[] { poses[i][3], poses[i][4], poses[i][5] };
                var R = CameraModel.Rodrigues(rvec);

                double s = 0;
                var pts = objectPoints[i];
                var ipts = imagePoints[i];
                for (int j = 0; j < pts.Count; j++)
                {
                    CameraModel.Project(pts[j], R, tvec, kFinal, out double u, out double v);
                    double du = ipts[j][0] - u, dv = ipts[j][1] - v;
                    s += du * du + dv * dv;
                    sqAll += du * du + dv * dv;
                    cntAll++;
                }
                perRms[i] = Math.Sqrt(s / Math.Max(1, pts.Count));
            }

            res.Intrinsics = kFinal;
            res.PerImageRms = perRms;
            res.ImageCount = nImg;
            res.ReprojRms = Math.Sqrt(sqAll / Math.Max(1, cntAll));
            res.MeanReprojError = res.ReprojRms;
            res.Degenerate = CheckDegenerate(objectPoints);
            res.Diagnostics = diag.ToString();
            res.Ok = true;
            res.Message = string.Format(
                "标定完成：{0} 图，RMS = {1:F4} px（fx={2:F2} fy={3:F2} cx={4:F2} cy={5:F2}, k1={6:F5} k2={7:F5} p1={8:F6} p2={9:F6}）。",
                nImg, res.ReprojRms, kFinal.Fx, kFinal.Fy, kFinal.Cx, kFinal.Cy,
                kFinal.K1, kFinal.K2, kFinal.P1, kFinal.P2);
            return res;
        }

        /// <summary>
        /// 用标准棋盘格几何（角点数 + 格边长）构造 3D 角点，并调用标定。
        /// </summary>
        /// <param name="imagePoints">每张图检测到的 2D 角点（顺序：行优先，行内从左到右）。</param>
        /// <param name="cornerCols">单行角点数。</param>
        /// <param name="cornerRows">单列角点数。</param>
        /// <param name="squareSizeMm">相邻角点间距（mm）。</param>
        public CalibrationResult CalibrateBoard(IList<IList<double[]>> imagePoints,
                                                int cornerCols, int cornerRows, double squareSizeMm,
                                                int imageWidth, int imageHeight)
        {
            var obj = new List<IList<double[]>>();
            var board = BuildBoardObjectPoints(cornerCols, cornerRows, squareSizeMm);
            for (int i = 0; i < imagePoints.Count; i++) obj.Add(board);
            return Calibrate(obj, imagePoints, imageWidth, imageHeight);
        }

        /// <summary>
        /// 标定并自动消解棋盘格的<b>方向歧义</b>。
        /// <para>棋盘格图案本身对 180° 旋转（以及镜像）是对称的，
        /// 因此检测器给出的角点顺序在"行首是哪个物理角点"上有歧义，
        /// 而标定要求所有图与 3D 模型之间的<b>一一对应关系一致</b>。</para>
        /// <para>本方法对每张图独立搜索方向（0/1/180°/镜像等 8 种），
        /// 用"该图与当前内参模型的单应一致性"打分，
        /// 选出全局 RMS 最小的一致组合 —— 错的方向会导致 RMS 显著变大。</para>
        /// <param name="grids">每张图的角点网格：图像 → 行 → 点。</param>
        /// <param name="cornerCols">单行角点数。</param>
        /// <param name="cornerRows">单列角点数。</param>
        /// <param name="squareSizeMm">相邻角点间距（mm）。</param>
        /// <param name="outVariants">输出每张图选中的方向变体编号。</param>
        public CalibrationResult CalibrateBoardAuto(IList<List<List<double[]>>> grids,
                                                    int cornerCols, int cornerRows, double squareSizeMm,
                                                    int imageWidth, int imageHeight,
                                                    out int[] outVariants)
        {
            outVariants = null;
            if (grids == null || grids.Count == 0)
            {
                var empty = new CalibrationResult();
                empty.Message = "输入为空。";
                return empty;
            }

            // 阶段 1：先用所有图的"原始方向"标一次，得到内参初值
            var obj = new List<IList<double[]>>();
            var board = BuildBoardObjectPoints(cornerCols, cornerRows, squareSizeMm);
            int globalVariant = 0;
            for (int i = 0; i < grids.Count; i++) obj.Add(board);

            var flat0 = new List<IList<double[]>>();
            for (int i = 0; i < grids.Count; i++) flat0.Add(Flatten(grids[i]));

            var init = Calibrate(obj, flat0, imageWidth, imageHeight);
            bool hasInit = init.Ok;

            // 阶段 1b：全局方向搜索
            //   棋盘格图案对 180° 旋转对称，若整批图的朝向恰好与 3D 模型相反，
            //   线性求 K 会失败或精度极差。此处对 8 种"全局统一"方向各标一次，
            //   取 RMS 最小者。
            if (!hasInit)
            {
                for (int v = 1; v < 8; v++)
                {
                    var trial = new List<IList<double[]>>();
                    for (int i = 0; i < grids.Count; i++)
                        trial.Add(Flatten(TransformGrid(grids[i], v)));

                    var r = Calibrate(obj, trial, imageWidth, imageHeight);
                    if (!r.Ok) continue;

                    if (!hasInit || r.ReprojRms < init.ReprojRms)
                    {
                        init = r;
                        hasInit = true;
                        globalVariant = v;
                    }
                }
            }

            // 阶段 2：逐图选择方向变体
            //   打分：优先用内参模型（更准）；若初始标定失败，
            //   退而用纯几何自洽性（平行四边形射影不变性质）。
            var variants = new int[grids.Count];
            for (int i = 0; i < grids.Count; i++)
            {
                var scores = new double[8];
                double bestScore = double.MaxValue;
                int bestVariant = globalVariant;
                for (int v = 0; v < 8; v++)
                {
                    var g = TransformGrid(grids[i], v);
                    double score = hasInit
                        ? LatticeConsistency(init.Intrinsics, board, g)
                        : GeometricConsistency(grid: g);
                    scores[v] = score;
                    if (score < bestScore) { bestScore = score; bestVariant = v; }
                }
                variants[i] = bestVariant;
                if (Verbose)
                    Console.WriteLine("  [变体] 图{0}: best={1} scores=[{2}]", i + 1, bestVariant,
                        string.Join(", ", Array.ConvertAll(scores, x => x.ToString("F2"))));
            }

            // 阶段 3：用选定的方向重新标定
            var flat = new List<IList<double[]>>();
            for (int i = 0; i < grids.Count; i++)
                flat.Add(Flatten(TransformGrid(grids[i], variants[i])));

            var res = Calibrate(obj, flat, imageWidth, imageHeight);
            outVariants = variants;

            res.Diagnostics = string.Format("各图方向变体: [{0}]\r\n{1}",
                string.Join(",", Array.ConvertAll(variants, x => x.ToString())),
                res.Diagnostics ?? "");
            return res;
        }

        /// <summary>
        /// 标定并利用棋盘格的<b>明暗相位</b>消解跨图方向歧义（推荐入口）。
        /// <para>棋盘格图案对 180° 旋转对称，检测器单张图无法判断
        /// "grid[0][0] 对应板的哪个物理角点"。但当内角点行数+列数为奇数时，
        /// 这两种朝向测得的相位恰好相反（见 <see cref="ChessboardDetection.BoardPhase"/>），
        /// 因此可对全部图做相位多数表决：与基准相位不同的图旋转 180°，
        /// 从而保证所有图与 3D 模型的一一对应关系一致。</para>
        /// </summary>
        /// <param name="grids">每张图的角点网格：图像 → 行 → 点。</param>
        /// <param name="boardPhases">每张图的相位（0/1，来自检测器；缺失用 -1）。</param>
        public CalibrationResult CalibrateBoardAuto(IList<List<List<double[]>>> grids,
                                                    IList<int> boardPhases,
                                                    int cornerCols, int cornerRows, double squareSizeMm,
                                                    int imageWidth, int imageHeight,
                                                    out int[] outVariants)
        {
            outVariants = null;
            if (grids == null || grids.Count == 0)
            {
                var empty = new CalibrationResult();
                empty.Message = "输入为空。";
                return empty;
            }

            int votes0 = 0, votes1 = 0;
            if (boardPhases != null && boardPhases.Count == grids.Count)
            {
                for (int i = 0; i < boardPhases.Count; i++)
                {
                    if (boardPhases[i] == 0) votes0++;
                    else if (boardPhases[i] == 1) votes1++;
                }
            }

            var normGrids = new List<List<List<double[]>>>(grids.Count);
            int majority = 0, flips = 0;
            bool hasPhases = votes0 + votes1 > 0;
            if (hasPhases)
            {
                majority = votes0 >= votes1 ? 0 : 1;
                for (int i = 0; i < grids.Count; i++)
                {
                    bool flip = boardPhases[i] >= 0 && boardPhases[i] != majority;
                    if (flip) flips++;
                    normGrids.Add(flip ? TransformGrid(grids[i], 3) : grids[i]);
                }
            }
            else
            {
                for (int i = 0; i < grids.Count; i++) normGrids.Add(grids[i]);
            }

            // 有相位信息时，180° 歧义已由相位表决消解，且检测器的 CanonicalizeByGeometry
            // 已保证 grid[0][0] 为图像左上、列朝 +x、行朝 +y，与板模型 (X右, Y下) 一致。
            // 此时无需再做方向变体搜索（变体 0/1/2/3 对规则网格的单应拟合残差相同，
            // 搜索会任意挑一个，导致各图方向不一致），直接标定即可。
            if (hasPhases)
            {
                var obj = new List<IList<double[]>>();
                var board = BuildBoardObjectPoints(cornerCols, cornerRows, squareSizeMm);
                for (int i = 0; i < normGrids.Count; i++) obj.Add(board);

                var flat = new List<IList<double[]>>();
                for (int i = 0; i < normGrids.Count; i++) flat.Add(Flatten(normGrids[i]));

                var phaseRes = Calibrate(obj, flat, imageWidth, imageHeight);
                outVariants = new int[normGrids.Count];   // 全部为 0（已规范化）

                phaseRes.Diagnostics = string.Format(
                    "相位表决: 0×{0} / 1×{1} → 基准相位 {2}，翻转 180° {3} 张（跳过变体搜索）\r\n{4}",
                    votes0, votes1, majority, flips, phaseRes.Diagnostics ?? "");
                return phaseRes;
            }

            var res = CalibrateBoardAuto(normGrids, cornerCols, cornerRows, squareSizeMm,
                                         imageWidth, imageHeight, out outVariants);

            res.Diagnostics = string.Format(
                "相位表决: 0×{0} / 1×{1} → 基准相位 {2}，翻转 180° {3} 张\r\n{4}",
                votes0, votes1, majority, flips, res.Diagnostics ?? "");
            return res;
        }

        /// <summary>把二维网格展平为行优先点列。</summary>
        private static IList<double[]> Flatten(List<List<double[]>> grid)
        {
            var flat = new List<double[]>();
            for (int r = 0; r < grid.Count; r++) flat.AddRange(grid[r]);
            return flat;
        }

        /// <summary>
        /// 用内参模型 + 3D 棋盘格 + 检测到的 2D 角点，
        /// 算"单应一致性"残差（px RMS）：把 3D 角点投到图像的最小二乘单应残差。
        /// 方向正确的图残差小，方向错误的残差大。
        /// </summary>
        private static double LatticeConsistency(CameraIntrinsics k, IList<double[]> board,
                                                  List<List<double[]>> grid)
        {
            var flat = Flatten(grid);
            if (flat.Count != board.Count) return double.MaxValue;

            // 由 K 构造板面 → 图像的"理想"映射：先用单应拟合 3D→2D
            // 直接用板面坐标 (X,Y,0) 的 DLT 求单应 H（板面是平面，3D 退化为 2D）
            var src2 = new List<double[]>();
            foreach (var p in board) src2.Add(new[] { p[0], p[1], 0.0 });

            double[,] H;
            if (!ComputeHomography(src2, flat, out H)) return double.MaxValue;

            double s = 0;
            for (int i = 0; i < flat.Count; i++)
            {
                var q = Linalg.MulVec3(H, new[] { src2[i][0], src2[i][1], 1.0 });
                if (Math.Abs(q[2]) < 1e-12) return double.MaxValue;
                double dx = q[0] / q[2] - flat[i][0];
                double dy = q[1] / q[2] - flat[i][1];
                s += dx * dx + dy * dy;
            }
            return Math.Sqrt(s / flat.Count);
        }

        /// <summary>
        /// 纯几何自洽性打分（不依赖内参）：
        /// 棋盘格内角点构成矩形网格，网格 4 角在图像上是<b>平行四边形的射影像</b>，
        /// 满足"对角线交点按相同比分割两条对角线"的射影不变性质。
        /// <para>判据：两条对角线的交点参数 t₁（沿 p00→pRC）与 t₂（沿 p0C→pR0），
        /// 对仿射情形有 t₁ + t₂ = 1；透视下会有偏差，但正确方向偏差最小。</para>
        /// </summary>
        private static double GeometricConsistency(List<List<double[]>> grid)
        {
            int nR = grid.Count;
            int nC = grid[0].Count;
            if (nR < 2 || nC < 2) return double.MaxValue;

            var p00 = grid[0][0];
            var p0C = grid[0][nC - 1];
            var pR0 = grid[nR - 1][0];
            var pRC = grid[nR - 1][nC - 1];

            double ix, iy;
            if (!LineIntersect(p00, pRC, p0C, pR0, out ix, out iy)) return double.MaxValue;

            double t1 = ParamOf(p00, pRC, ix, iy);
            double t2 = ParamOf(p0C, pR0, ix, iy);

            return Math.Abs(t1 - (1.0 - t2));
        }

        private static bool LineIntersect(double[] a, double[] b, double[] c, double[] d,
                                          out double x, out double y)
        {
            double rx = b[0] - a[0], ry = b[1] - a[1];
            double sx = d[0] - c[0], sy = d[1] - c[1];
            double den = rx * sy - ry * sx;
            if (Math.Abs(den) < 1e-12) { x = 0; y = 0; return false; }
            double t = ((c[0] - a[0]) * sy - (c[1] - a[1]) * sx) / den;
            x = a[0] + t * rx;
            y = a[1] + t * ry;
            return true;
        }

        private static double ParamOf(double[] a, double[] b, double x, double y)
        {
            double dx = b[0] - a[0], dy = b[1] - a[1];
            double len = Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-12) return 0;
            return Math.Sqrt((x - a[0]) * (x - a[0]) + (y - a[1]) * (y - a[1])) / len;
        }

        /// <summary>
        /// 棋盘格角点网格的方向变换：
        /// <list type="bullet">
        /// <item>0 = 恒等</item>
        /// <item>1 = 水平翻转</item>
        /// <item>2 = 垂直翻转</item>
        /// <item>3 = 180° 旋转</item>
        /// <item>4 = 转置</item>
        /// <item>5 = 转置 + 水平翻转</item>
        /// <item>6 = 转置 + 垂直翻转</item>
        /// <item>7 = 转置 + 180° 旋转</item>
        /// </list>
        /// </summary>
        private static List<List<double[]>> TransformGrid(List<List<double[]>> grid, int variant)
        {
            int nR = grid.Count;
            int nC = nR > 0 ? grid[0].Count : 0;

            bool transpose = variant >= 4;
            bool flipH = (variant == 1) || (variant == 5) || (variant == 7);
            bool flipV = (variant == 2) || (variant == 6) || (variant == 7);
            if (variant == 3) { flipH = true; flipV = true; }

            var outGrid = new List<List<double[]>>();
            int outR = transpose ? nC : nR;
            int outC = transpose ? nR : nC;

            for (int i = 0; i < outR; i++)
            {
                var row = new List<double[]>();
                for (int j = 0; j < outC; j++)
                {
                    int si = transpose ? j : i;
                    int sj = transpose ? i : j;
                    if (flipH) sj = nC - 1 - sj;
                    if (flipV) si = nR - 1 - si;
                    row.Add(grid[si][sj]);
                }
                outGrid.Add(row);
            }
            return outGrid;
        }

        /// <summary>
        /// 构造标准棋盘格的 3D 角点（原点在第一个角点，X 沿列、Y 沿行、Z=0）。
        /// </summary>
        public static IList<double[]> BuildBoardObjectPoints(int cornerCols, int cornerRows, double squareSizeMm)
        {
            var pts = new List<double[]>();
            for (int r = 0; r < cornerRows; r++)
                for (int c = 0; c < cornerCols; c++)
                    pts.Add(new[] { c * squareSizeMm, r * squareSizeMm, 0.0 });
            return pts;
        }

        // ────────────────────────────────────────────────────────────
        // 阶段 A 辅助
        // ────────────────────────────────────────────────────────────
        private static void Accumulate(double[,] M, double[] v)
        {
            for (int i = 0; i < 6; i++)
                for (int j = 0; j < 6; j++)
                    M[i, j] += v[i] * v[j];
        }

        /// <summary>向量相减。</summary>
        private static double[] Subtract(double[] a, double[] b)
        {
            var r = new double[a.Length];
            for (int i = 0; i < a.Length; i++) r[i] = a[i] - b[i];
            return r;
        }

        private static double[] ToRowMajor(double[,] m)
        {
            return new[]
            {
                m[0, 0], m[0, 1], m[0, 2],
                m[1, 0], m[1, 1], m[1, 2],
                m[2, 0], m[2, 1], m[2, 2]
            };
        }

        /// <summary>
        /// 由单应 H 计算约束方程的 v 向量。
        /// <para>B = K⁻ᵀK⁻¹ 的元素按 (b11, b12, b13, b22, b23, b33) 排布（对称，只取上三角）。</para>
        /// <para>约束 v·b = 0，其中 v = [hᵢₓhⱼₓ, hᵢₓhⱼᵧ+hᵢᵧhⱼₓ,
        /// hᵢₓhⱼz+hᵢz hⱼₓ, hᵢᵧhⱼᵧ, hᵢᵧhⱼz+hᵢz hⱼᵧ, hᵢz hⱼz]。</para>
        /// <para>注意 b13 的系数是 (x,z) 交叉项、b22 的系数是 (y,y) 项，
        /// 两者位置不能互换——写错会让解出的焦距完全失真。</para>
        /// </summary>
        private static double[] ConstraintVector(double[,] H, int i, int j)
        {
            double[] h1 = { H[0, 0], H[1, 0], H[2, 0] };
            double[] h2 = { H[0, 1], H[1, 1], H[2, 1] };
            double[] h3 = { H[0, 2], H[1, 2], H[2, 2] };
            double[] a = (i == 0) ? h1 : (i == 1 ? h2 : h3);
            double[] b = (j == 0) ? h1 : (j == 1 ? h2 : h3);

            return new[]
            {
                a[0] * b[0],
                a[0] * b[1] + a[1] * b[0],
                a[0] * b[2] + a[2] * b[0],
                a[1] * b[1],
                a[1] * b[2] + a[2] * b[1],
                a[2] * b[2]
            };
        }

        /// <summary>
        /// 由 b = [b11, b12, b13, b22, b23, b33]（B = K⁻ᵀK⁻¹ 的上三角，整体可乘任意尺度）反解内参。
        /// <para>由 B = K⁻ᵀK⁻¹ 的结构（γ=0 的针孔模型）：</para>
        /// <code>
        /// b11 = s/fx² ,  b12 = 0 ,  b13 = −s·cx/fx² = −cx·b11
        /// b22 = s/fy² ,  b23 = −s·cy/fy² = −cy·b22
        /// b33 = s·(cx²/fx² + cy²/fy² + 1)
        /// </code>
        /// <para>⇒ cx = −b13/b11，cy = −b23/b22，s = b33 − b11·cx² − b22·cy²，
        /// fx = √(s/b11)，fy = √(s/b22)。</para>
        /// <para><b>尺度不变</b>：b 整体乘常数 k 时，cx/cy 不变、s 与 b11 同乘 k，
        /// 故 s/b11 与 s/b22 不变 —— 最小特征向量任意归一化都不影响结果，
        /// 也不受特征向量符号翻转影响。</para>
        /// </summary>
        private static bool IntrinsicsFromB(double[] b, int w, int h, out CameraIntrinsics k)
        {
            k = null;
            double b11 = b[0], b12 = b[1], b13 = b[2];
            double b22 = b[3], b23 = b[4], b33 = b[5];

            if (Math.Abs(b11) < 1e-20 || Math.Abs(b22) < 1e-20) return false;

            double cx = -b13 / b11;
            double cy = -b23 / b22;

            // s = b33 − b11·cx² − b22·cy²
            double s = b33 - b11 * cx * cx - b22 * cy * cy;

            double fx2 = s / b11;
            double fy2 = s / b22;
            if (double.IsNaN(fx2) || double.IsNaN(fy2)) return false;
            if (fx2 <= 0 || fy2 <= 0) return false;

            double fx = Math.Sqrt(fx2);
            double fy = Math.Sqrt(fy2);

            // 合理性检查：焦距应在图像尺寸的合理倍数内，主点应在图像内
            double diag = Math.Sqrt((double)w * w + (double)h * h);
            if (fx > 20 * diag || fy > 20 * diag) return false;
            if (cx < -w || cx > 2.0 * w || cy < -h || cy > 2.0 * h) return false;

            k = new CameraIntrinsics
            {
                Fx = fx, Fy = fy, Cx = cx, Cy = cy,
                ImageWidth = w, ImageHeight = h
            };
            return true;
        }

        /// <summary>
        /// 计算 3D→2D 的单应矩阵（4 点以上，DLT + Hartley 归一化）。
        /// 返回的 H 作用于<b>原始</b> 3D 坐标（mm）与<b>原始</b> 像素坐标，
        /// 因此满足 H = μ·K·[r₁ r₂ t]，可直接用于 Zhang 的旋转约束。
        /// </summary>
        private static bool ComputeHomography(IList<double[]> obj, IList<double[]> img, out double[,] H)
        {
            H = null;
            int n = obj.Count;
            if (n < 4) return false;

            // 归一化 3D：平移到质心并按平均距离缩放
            var c3 = new double[3];
            for (int i = 0; i < n; i++)
                for (int k = 0; k < 3; k++) c3[k] += obj[i][k];
            for (int k = 0; k < 3; k++) c3[k] /= n;

            double d3 = 0;
            for (int i = 0; i < n; i++)
            {
                double s = 0;
                for (int k = 0; k < 3; k++) { double d = obj[i][k] - c3[k]; s += d * d; }
                d3 += Math.Sqrt(s);
            }
            d3 /= n;
            if (d3 < 1e-12) return false;
            double s3 = Math.Sqrt(3.0) / d3;

            // 归一化 2D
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

            // 构造 2n×9 矩阵
            // 注意：板面点 Z=0，必须以 (X, Y, 1) 作为源齐次坐标参与 DLT，
            // 否则 T3 的质心平移（乘 Z）会消失，导致 DLT 源与反归一化源不一致，
            // 拟合出的单应整体错一个源空间平移。
            var A = new double[2 * n, 9];
            for (int i = 0; i < n; i++)
            {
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

            // SVD 替代：求 AᵀA 的最小特征值特征向量
            var ata = Linalg.Mul(Linalg.Transpose(A), A);
            Linalg.JacobiEigen(ata, out double[] vals, out double[,] vecs);
            var hn = new[] { vecs[0, 0], vecs[1, 0], vecs[2, 0], vecs[3, 0], vecs[4, 0], vecs[5, 0], vecs[6, 0], vecs[7, 0], vecs[8, 0] };

            // 反归一化：H = T2⁻¹ · Hn · T3
            var Hm = new double[,]
            {
                { hn[0], hn[1], hn[2] },
                { hn[3], hn[4], hn[5] },
                { hn[6], hn[7], hn[8] }
            };
            var t2inv = Linalg.Inv3(T2);
            if (t2inv == null) return false;
            H = Linalg.Mul(t2inv, Linalg.Mul(Hm, T3));

            // 归一化到 H[2,2]=1
            if (Math.Abs(H[2, 2]) > 1e-18)
            {
                double s = 1.0 / H[2, 2];
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) H[i, j] *= s;
            }
            return true;
        }

        /// <summary>
        /// 由单应 H 与内参 K 反解位姿（r1 = λK⁻¹h1, r2 = λK⁻¹h2, r3 = r1×r2, t = λK⁻¹h3）。
        /// </summary>
        private static bool PoseFromHomography(double[] Hr, CameraIntrinsics k, out double[] rvec, out double[] tvec)
        {
            rvec = null; tvec = null;
            var H = new double[3, 3];
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    H[i, j] = Hr[i * 3 + j];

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

            double lambda = 2.0 / (n1 + n2);
            var r1 = new[] { lambda * k1[0], lambda * k1[1], lambda * k1[2] };
            var r2 = new[] { lambda * k2[0], lambda * k2[1], lambda * k2[2] };
            var t = new[] { lambda * k3[0], lambda * k3[1], lambda * k3[2] };

            // 深度符号：板必须在相机前方。
            // 相机系 Z = R 第 3 行 · P + t_z；R 第 3 行 = (r₁[2], r₂[2], r₃[2])。
            var r3 = Linalg.Cross(r1, r2);
            double depth = r1[2] + r2[2] + r3[2] + t[2];
            if (depth < 0)
            {
                for (int i = 0; i < 3; i++) { r1[i] = -r1[i]; r2[i] = -r2[i]; t[i] = -t[i]; }
                r3 = Linalg.Cross(r1, r2);
            }

            // 正交化
            double nn1 = Linalg.Norm(r1);
            if (nn1 < 1e-12) return false;
            for (int i = 0; i < 3; i++) r1[i] /= nn1;
            double dot = Linalg.Dot(r2, r1);
            for (int i = 0; i < 3; i++) r2[i] -= dot * r1[i];
            double nn2 = Linalg.Norm(r2);
            if (nn2 < 1e-12) return false;
            for (int i = 0; i < 3; i++) r2[i] /= nn2;
            r3 = Linalg.Cross(r1, r2);

            var R = new double[3, 3];
            for (int i = 0; i < 3; i++) { R[i, 0] = r1[i]; R[i, 1] = r2[i]; R[i, 2] = r3[i]; }

            rvec = CameraModel.RodriguesInv(R);
            tvec = t;
            return true;
        }

        /// <summary>
        /// 线性畸变估计（Zhang 论文的畸变估计步骤）：
        /// 用当前 K 与当前位姿算出每个角点的理想归一化坐标 (x,y)，
        /// 与实测归一化坐标 (u−cx)/fx 做差，解 Brown-Conrady 的线性方程组。
        /// </summary>
        private static double[] EstimateDistortion(IList<IList<double[]>> obj, IList<IList<double[]>> img,
                                                   CameraIntrinsics k, double[][] poses, double[] init)
        {
            var rows = new List<double[]>();
            var rhs = new List<double>();

            for (int i = 0; i < obj.Count; i++)
            {
                var R = CameraModel.Rodrigues(new[] { poses[i][0], poses[i][1], poses[i][2] });
                var t = new[] { poses[i][3], poses[i][4], poses[i][5] };

                for (int j = 0; j < obj[i].Count; j++)
                {
                    var pc = Linalg.MulVec3(R, obj[i][j]);
                    pc[0] += t[0]; pc[1] += t[1]; pc[2] += t[2];
                    if (Math.Abs(pc[2]) < 1e-9) continue;

                    double x = pc[0] / pc[2];
                    double y = pc[1] / pc[2];
                    double r2 = x * x + y * y;

                    double xm = (img[i][j][0] - k.Cx) / k.Fx;
                    double ym = (img[i][j][1] - k.Cy) / k.Fy;

                    // xm − x = x·k1·r² + x·k2·r⁴ + 2xy·p1 + (r²+2x²)·p2
                    // ym − y = y·k1·r² + y·k2·r⁴ + (r²+2x²)·p1 + 2xy·p2
                    rows.Add(new[] { x * r2, x * r2 * r2, 2.0 * x * y, r2 + 2.0 * x * x });
                    rhs.Add(xm - x);
                    rows.Add(new[] { y * r2, y * r2 * r2, r2 + 2.0 * x * x, 2.0 * x * y });
                    rhs.Add(ym - y);
                }
            }

            if (rows.Count < 4) return init;

            int m = rows.Count, n = 4;
            var A = new double[m, n];
            for (int i = 0; i < m; i++)
                for (int j = 0; j < n; j++)
                    A[i, j] = rows[i][j];
            var b = rhs.ToArray();

            var sol = Linalg.LeastSquares(A, b);
            if (sol == null) return init;

            // 畸变量级护栏：超出物理合理范围说明线性模型不适用，退回零畸变
            if (Math.Abs(sol[0]) > 1.0 || Math.Abs(sol[1]) > 1.0 ||
                Math.Abs(sol[2]) > 0.05 || Math.Abs(sol[3]) > 0.05)
                return new[] { 0.0, 0.0, 0.0, 0.0 };

            return new[] { sol[0], sol[1], sol[2], sol[3] };
        }

        /// <summary>
        /// 退化检查：各图板法向过于接近时内参不可解（相机光轴几乎平行）。
        /// </summary>
        private static bool CheckDegenerate(IList<IList<double[]>> obj)
        {
            var dirs = new List<double[]>();
            for (int i = 0; i < obj.Count; i++)
            {
                if (obj[i].Count < 4) continue;
                var c3 = new double[3];
                for (int j = 0; j < obj[i].Count; j++)
                    for (int k = 0; k < 3; k++) c3[k] += obj[i][j][k];
                for (int k = 0; k < 3; k++) c3[k] /= obj[i].Count;

                // 板法向 = 板内两主方向叉积
                double sxx = 0.0, sxy = 0.0, sxz = 0.0;
                double syy = 0.0, syz = 0.0;
                for (int j = 0; j < obj[i].Count; j++)
                {
                    double ax = obj[i][j][0] - c3[0];
                    double ay = obj[i][j][1] - c3[1];
                    double az = obj[i][j][2] - c3[2];
                    sxx += ax * ax; sxy += ax * ay; sxz += ax * az;
                    syy += ay * ay; syz += ay * az;
                }
                // 最小特征值对应的法向：用叉积法近似（取两个主方向）
                var n1 = new[] { sxx, sxy, sxz };
                var n2 = new[] { sxy, syy, syz };
                var normal = Linalg.Cross(n1, n2);
                double len = Linalg.Norm(normal);
                if (len < 1e-12) continue;
                dirs.Add(Linalg.Normalize(normal));
            }
            if (dirs.Count < 2) return true;

            double maxAng = 0;
            for (int a = 0; a < dirs.Count; a++)
                for (int b = a + 1; b < dirs.Count; b++)
                {
                    double d = Math.Abs(Linalg.Dot(dirs[a], dirs[b]));
                    if (d > 1) d = 1;
                    double ang = Math.Acos(d) * 180.0 / Math.PI;
                    if (ang > maxAng) maxAng = ang;
                }
            return maxAng < 5.0;   // 所有姿态几乎平行 → 退化
        }

        /// <summary>用给定内参/畸变与每图位姿计算整体重投影 RMS（px）。</summary>
        private static double ComputeRms(IList<IList<double[]>> obj, IList<IList<double[]>> img,
                                        double[] theta, double[][] poses)
        {
            var k = BuildIntrinsics(theta);
            double s = 0;
            int cnt = 0;
            for (int i = 0; i < obj.Count; i++)
            {
                var R = CameraModel.Rodrigues(new[] { poses[i][0], poses[i][1], poses[i][2] });
                var t = new[] { poses[i][3], poses[i][4], poses[i][5] };
                for (int j = 0; j < obj[i].Count; j++)
                {
                    CameraModel.Project(obj[i][j], R, t, k, out double u, out double v);
                    double du = img[i][j][0] - u, dv = img[i][j][1] - v;
                    s += du * du + dv * dv;
                    cnt++;
                }
            }
            return Math.Sqrt(s / Math.Max(1, cnt));
        }

        private static CameraIntrinsics BuildIntrinsics(double[] p)
        {
            return new CameraIntrinsics
            {
                Fx = p[0], Fy = p[1], Cx = p[2], Cy = p[3],
                K1 = p[4], K2 = p[5], P1 = p[6], P2 = p[7]
            };
        }

        /// <summary>内参对象 → 8 维参数向量。</summary>
        private static double[] thetaOf(CameraIntrinsics k)
        {
            return new[] { k.Fx, k.Fy, k.Cx, k.Cy, k.K1, k.K2, k.P1, k.P2 };
        }

        // ────────────────────────────────────────────────────────────
        // 阶段 C：联合 LM
        // ────────────────────────────────────────────────────────────
        /// <summary>
        /// 联合 LM：参数向量 p = [fx,fy,cx,cy,k1,k2,p1,p2, 每图 rvec(3)+tvec(3)]。
        /// <para>雅可比按"全局参数列"与"每图位姿列"分开求：
        /// 全局参数影响所有图（需全量残差重算），位姿参数只影响本图
        /// （只重算本图残差）——比朴素做法快一个数量级。</para>
        /// </summary>
        private sealed class JointOptimizer
        {
            public int MaxIterations = 100;
            public bool RefineTangential = true;

            public double[] Parameters;
            public double[][] Poses;

            private const int GlobalCount = 8;

            public void Optimize(IList<IList<double[]>> obj, IList<IList<double[]>> img,
                                 double[] theta0, double[][] poses0)
            {
                int nImg = obj.Count;
                Parameters = (double[])theta0.Clone();
                Poses = new double[nImg][];
                for (int i = 0; i < nImg; i++) Poses[i] = (double[])poses0[i].Clone();

                int np = GlobalCount + 6 * nImg;
                int rows = 0;
                for (int i = 0; i < nImg; i++) rows += 2 * obj[i].Count;

                // 各图在残差向量中的行偏移
                var rowOffset = new int[nImg + 1];
                for (int i = 0; i < nImg; i++) rowOffset[i + 1] = rowOffset[i] + 2 * obj[i].Count;

                double cost = Cost(obj, img, Parameters, Poses);
                double lambda = 1e-3;

                for (int iter = 0; iter < MaxIterations; iter++)
                {
                    var J = new double[rows, np];
                    var res = new double[rows];
                    FillResiduals(obj, img, Parameters, Poses, res);

                    // ① 全局参数列（8 列）：全量重算
                    for (int j = 0; j < GlobalCount; j++)
                    {
                        double h = 1e-7 * Math.Max(1.0, Math.Abs(Parameters[j]));
                        var pp = (double[])Parameters.Clone();
                        pp[j] += h;
                        var rp = new double[rows];
                        FillResiduals(obj, img, pp, Poses, rp);
                        for (int i = 0; i < rows; i++) J[i, j] = (rp[i] - res[i]) / h;
                    }

                    // ② 每图位姿列（6 列/图）：只重算本图残差
                    for (int v = 0; v < nImg; v++)
                    {
                        int off = GlobalCount + 6 * v;
                        for (int j = 0; j < 6; j++)
                        {
                            double h = 1e-7 * Math.Max(1.0, Math.Abs(Poses[v][j]));
                            var pv = (double[])Poses[v].Clone();
                            pv[j] += h;
                            var rp = new double[2 * obj[v].Count];
                            FillResidualsForView(obj[v], img[v], Parameters, pv, rp);
                            int r0 = rowOffset[v];
                            for (int i = 0; i < rp.Length; i++) J[r0 + i, off + j] = (rp[i] - res[r0 + i]) / h;
                        }
                    }

                    if (!RefineTangential)
                    {
                        for (int i = 0; i < rows; i++) { J[i, 6] = 0; J[i, 7] = 0; }
                    }

                    // 正规方程
                    var jtj = new double[np, np];
                    var jtr = new double[np];
                    for (int a = 0; a < np; a++)
                    {
                        for (int b = a; b < np; b++)
                        {
                            double s = 0;
                            for (int i = 0; i < rows; i++) s += J[i, a] * J[i, b];
                            jtj[a, b] = s; jtj[b, a] = s;
                        }
                        double s2 = 0;
                        for (int i = 0; i < rows; i++) s2 += J[i, a] * res[i];
                        jtr[a] = s2;
                    }

                    bool improved = false;
                    for (int attempt = 0; attempt < 12; attempt++)
                    {
                        var damped = (double[,])jtj.Clone();
                        for (int a = 0; a < np; a++) damped[a, a] += lambda * Math.Max(jtj[a, a], 1e-12);

                        var rhs = new double[np];
                        for (int a = 0; a < np; a++) rhs[a] = -jtr[a];

                        var delta = Linalg.Solve(damped, rhs);
                        if (delta == null) { lambda *= 10; continue; }

                        var thetaNew = (double[])Parameters.Clone();
                        for (int a = 0; a < GlobalCount; a++) thetaNew[a] += delta[a];
                        var posesNew = new double[nImg][];
                        for (int v = 0; v < nImg; v++)
                        {
                            var pv = (double[])Poses[v].Clone();
                            int off = GlobalCount + 6 * v;
                            for (int a = 0; a < 6; a++) pv[a] += delta[off + a];
                            posesNew[v] = pv;
                        }

                        double costNew = Cost(obj, img, thetaNew, posesNew);
                        if (costNew < cost)
                        {
                            double dcost = cost - costNew;
                            Parameters = thetaNew;
                            Poses = posesNew;
                            cost = costNew;
                            lambda = Math.Max(lambda * 0.3, 1e-12);
                            improved = true;

                            if (cost > 0 && dcost / cost < 1e-12) return;
                            break;
                        }
                        lambda *= 10;
                        if (lambda > 1e12) break;
                    }
                    if (!improved) break;
                }
            }

            private static void FillResiduals(IList<IList<double[]>> obj, IList<IList<double[]>> img,
                                              double[] theta, double[][] poses, double[] res)
            {
                int idx = 0;
                for (int i = 0; i < obj.Count; i++)
                {
                    int n = 2 * obj[i].Count;
                    var sub = new double[n];
                    FillResidualsForView(obj[i], img[i], theta, poses[i], sub);
                    for (int j = 0; j < n; j++) res[idx++] = sub[j];
                }
            }

            private static void FillResidualsForView(IList<double[]> obj, IList<double[]> img,
                                                     double[] theta, double[] pose, double[] res)
            {
                var k = BuildIntrinsics(theta);
                var R = CameraModel.Rodrigues(new[] { pose[0], pose[1], pose[2] });
                var t = new[] { pose[3], pose[4], pose[5] };
                for (int j = 0; j < obj.Count; j++)
                {
                    CameraModel.Project(obj[j], R, t, k, out double u, out double v);
                    res[2 * j] = img[j][0] - u;
                    res[2 * j + 1] = img[j][1] - v;
                }
            }

            private static double Cost(IList<IList<double[]>> obj, IList<IList<double[]>> img,
                                       double[] theta, double[][] poses)
            {
                var k = BuildIntrinsics(theta);
                double c = 0;
                for (int i = 0; i < obj.Count; i++)
                {
                    var R = CameraModel.Rodrigues(new[] { poses[i][0], poses[i][1], poses[i][2] });
                    var t = new[] { poses[i][3], poses[i][4], poses[i][5] };
                    for (int j = 0; j < obj[i].Count; j++)
                    {
                        CameraModel.Project(obj[i][j], R, t, k, out double u, out double v);
                        double du = img[i][j][0] - u, dv = img[i][j][1] - v;
                        c += du * du + dv * dv;
                    }
                }
                return 0.5 * c;
            }
        }
    }
}
