using System;
using System.Collections.Generic;

namespace dsat_cal.Shared.Vision
{
    /// <summary>棋盘格角点检测结果。</summary>
    public sealed class ChessboardDetection
    {
        /// <summary>检出的角点（行优先：行内从左到右）。</summary>
        public List<double[]> Corners = new List<double[]>();

        /// <summary>角点所在行数。</summary>
        public int Rows;

        /// <summary>角点所在列数。</summary>
        public int Cols;

        public bool Ok;
        public string Message;

        /// <summary>Harris 候选角点数（网格拟合前）。</summary>
        public int CandidateCount;

        /// <summary>通过"鞍点检验"的角点数（网格拟合前）。</summary>
        public int SaddleCount;

        /// <summary>环向跳变候选角点数（网格拟合前）。</summary>
        public int RingCount;

        /// <summary>二值对角候选角点数（网格拟合前）。</summary>
        public int BinaryCount;

        /// <summary>网格拟合的落格残差（px RMS）。</summary>
        public double LatticeResidualPx;

        /// <summary>按行列组织的角点网格（图像 → 行 → 点）。</summary>
        public List<List<double[]>> Grid = new List<List<double[]>>();

        /// <summary>
        /// 棋盘格相位（0 或 1）。
        /// <para>定义：方格 (r,c)（r=行、c=列，均为内角点网格的下标）为黑
        /// ⟺ (Phase + r + c) 为偶数。</para>
        /// <para>用途：棋盘格图案对 180° 旋转对称，单张图无法确定
        /// "grid[0][0] 对应板的哪个物理角点"；但<b>跨图</b>比较相位即可保证
        /// 所有图与 3D 模型的对应关系一致（见 ZhangCalibrator.CalibrateBoardAuto）。</para>
        /// </summary>
        public int BoardPhase;
    }

    /// <summary>
    /// 棋盘格角点检测器（纯 C#，零依赖）。
    /// <para>核心洞察：棋盘格<b>内角点</b>（四格交汇的 X 点）在灰度上具有
    /// <b>180° 旋转对称</b>——以该点为中心，任意方向上的两个对称点亮度相同；
    /// 而板的<b>外角点</b>（L 形）与<b>边点</b>（T 形）都不具备这个性质。</para>
    /// <para>流程：</para>
    /// <list type="number">
    /// <item><b>候选生成</b>：Harris 响应 + 非极大值抑制。</item>
    /// <item><b>鞍点筛选</b>：按 180° 对称性检验，剔除板的外角与边点。</item>
    /// <item><b>网格拟合</b>：凸包 → 面积最大的内接四边形（板的四角）→
    /// 单位方阵到图像的单应 → 候选点反投影到方阵坐标 → 就近分配到格点。</item>
    /// <item><b>亚像素精化</b>：最小化"对称点亮度差平方和"（180° 对称残差），
    /// 该目标在角点处取极小。</item>
    /// </list>
    /// <para>输出：按行优先排列的角点列表，可直接喂给 <see cref="ZhangCalibrator"/>。</para>
    /// </summary>
    public sealed class ChessboardDetector
    {
        /// <summary>期望的角点列数（内角点数，如 9×6 板为 9×6）。</summary>
        public int ExpectedCols;

        /// <summary>期望的角点行数（内角点数）。</summary>
        public int ExpectedRows;

        /// <summary>Harris 响应阈值相对最大值的比例。</summary>
        public double QualityLevel = 0.002;

        /// <summary>Harris 非极大值抑制窗口半径（像素）。</summary>
        public int NonMaxSuppressRadius = 4;

        /// <summary>鞍点检验的采样半径相对"候选点中位间距"的比例。</summary>
        public double SaddleSampleRatio = 0.30;

        /// <summary>鞍点检验的采样半径下限/上限（像素）。</summary>
        public double SaddleMinRadius = 3.0, SaddleMaxRadius = 16.0;

        /// <summary>鞍点检验：垂直方向采样展宽（像素）：跨过边缘取平均，消除硬边影响。</summary>
        public double SaddleSpread = 2.0;

        /// <summary>鞍点检验：对称点亮度差相对对比度的容许比例。</summary>
        public double SaddleSymmetryRatio = 0.55;

        /// <summary>鞍点检验：最小对比度（灰度级），低于此认为不是角点。</summary>
        public double SaddleMinContrast = 30.0;

        /// <summary>网格拟合：候选点到格点预测位置的最大允许距离（像素）。</summary>
        public double MaxCellError = 8.0;

        /// <summary>网格拟合：落格残差上限（px RMS），超过判为拟合失败。</summary>
        public double MaxLatticeResidual = 3.0;

        /// <summary>亚像素精化的采样半径（像素）。</summary>
        public int SubpixelRadius = 6;

        /// <summary>亚像素精化的最大位移（像素）。</summary>
        public double SubpixelMaxShift = 3.0;

        /// <summary>是否对检出的角点做亚像素精化。</summary>
        public bool RefineSubpixel = true;

        /// <summary>诊断：网格拟合失败时覆盖率最高的尝试值（0~1）。</summary>
        public double LastFailureCoverage;

        /// <summary>诊断：该次尝试的落格残差（px）。</summary>
        public double LastFailureResid;

        /// <summary>调试：打印 ICP 落格迭代信息（临时诊断用）。</summary>
        public static bool DebugLattice = false;

        /// <summary>
        /// 在灰度图上检测棋盘格角点。
        /// </summary>
        /// <param name="gray">灰度数据，长度 = width × height，行优先。</param>
        /// <param name="width">图像宽。</param>
        /// <param name="height">图像高。</param>
        public ChessboardDetection Detect(byte[] gray, int width, int height)
        {
            var res = new ChessboardDetection();
            if (gray == null || width < 16 || height < 16 || gray.Length < width * height)
            {
                res.Message = "灰度图尺寸非法。";
                return res;
            }
            if (ExpectedCols < 2 || ExpectedRows < 2)
            {
                res.Message = "未指定棋盘格尺寸（ExpectedCols / ExpectedRows）。";
                return res;
            }

            // ── 1. 候选角点：两种生成器，取能拟合出网格的那一路 ─────────
            var cand = FindHarrisCorners(gray, width, height);
            res.CandidateCount = cand.Count;
            if (cand.Count < 4)
            {
                res.Message = string.Format("角点候选过少（{0} 个）。", cand.Count);
                return res;
            }

            double radius = EstimateSampleRadius(cand);

            if (DebugLattice)
                Console.WriteLine("      [saddle] nnSpacing={0:F2} → r={1:F2} (ratio={2})",
                    radius, Math.Max(SaddleMinRadius, Math.Min(SaddleMaxRadius, radius * SaddleSampleRatio)), SaddleSampleRatio);

            var ringCands = FindRingTransitionCorners(gray, width, height);
            var binaryCands = FindBinaryDiagonalCorners(gray, width, height);
            res.RingCount = ringCands.Count;
            res.BinaryCount = binaryCands.Count;

            // 把三路候选合并后统一做 X 形交汇检验：
            //   环向跳变法<b>覆盖完整</b>（所有内角点都能触发），但会在板的
            //   外边界上产生大量伪点；二值对角法与 Harris 法较"干净"但可能
            //   漏检。合并后再用尺度自适应的"对角 X"判据统一筛选，
            //   既完整又干净——这是网格拟合能锁准晶格的关键。
            var allCands = new List<double[]>(cand);
            allCands.AddRange(ringCands);
            allCands.AddRange(binaryCands);
            allCands = MergeNearby(allCands, 3.0);

            var saddles = new List<double[]>();
            foreach (var p in allCands)
                if (IsSaddle(gray, width, height, p, radius)) saddles.Add(p);
            res.SaddleCount = saddles.Count;

            List<List<double[]>> grid = null;
            double resid = double.MaxValue;

            // 优先只用"通过 X 检验的干净候选"（saddles）拟合。
            // 环向跳变 / 二值候选集在板的四周与边界上含<b>大量伪点</b>，
            // 密集伪点会让"错位的晶格"也拿到满覆盖率（每个格点附近总能
            // 找到一个伪点），评分随之失效 —— 故仅在干净候选不足时才启用。
            var trials = new List<List<double[]>>();
            if (saddles.Count >= ExpectedCols * ExpectedRows / 2) trials.Add(saddles);
            else
            {
                if (ringCands.Count >= ExpectedCols * ExpectedRows / 2) trials.Add(ringCands);
                if (binaryCands.Count >= ExpectedCols * ExpectedRows / 2) trials.Add(binaryCands);
            }

            foreach (var t in trials)
            {
                double r;
                var g = FitGrid(t, out r);
                if (g == null) continue;
                if (grid == null || r < resid) { grid = g; resid = r; }
            }

            // 干净候选拟合不出网格时，再退回含伪点的大候选集
            if (grid == null)
            {
                foreach (var t in new[] { ringCands, binaryCands })
                {
                    if (t.Count < ExpectedCols * ExpectedRows / 2) continue;
                    double r;
                    var g = FitGrid(t, out r);
                    if (g == null) continue;
                    if (grid == null || r < resid) { grid = g; resid = r; }
                }
            }

            if (grid == null)
            {
                res.Message = string.Format(
                    "角点无法拟合为 {0}×{1} 的规则棋盘格网格（Harris {2} / 鞍点 {3} / 环跳变 {4} / 二值 {5}）。",
                    ExpectedRows, ExpectedCols, cand.Count, saddles.Count, ringCands.Count, binaryCands.Count);
                return res;
            }
            res.LatticeResidualPx = resid;

            // ── 4. 亚像素精化 ──────────────────────────────────────
            if (RefineSubpixel)
            {
                for (int r = 0; r < grid.Count; r++)
                    for (int c = 0; c < grid[r].Count; c++)
                        grid[r][c] = RefineCorner(gray, width, height, grid[r][c]);
            }

            // ── 5. 规范朝向（图像几何）────────────────────────────────
            //    使 grid[0][0] 为图像中最上方的角、列沿 +x、行沿 +y。
            //    注意：棋盘格图案对 180° 旋转对称，此处<b>不</b>用黑白奇偶消歧
            //    （"哪个物理角点"取决于拍摄时板怎么摆），而是把奇偶信息
            //    作为 <see cref="BoardPhase"/> 输出，由标定器做跨图一致性判定。
            grid = CanonicalizeByGeometry(grid);

            // 棋盘格相位：m(r,c) = 黑 ⟺ (Phase + r + c) 为偶数
            res.BoardPhase = MeasurePhase(gray, width, height, grid);

            for (int r = 0; r < grid.Count; r++)
                for (int c = 0; c < grid[r].Count; c++)
                    res.Corners.Add(grid[r][c]);

            res.Grid = grid;

            res.Rows = grid.Count;
            res.Cols = grid.Count > 0 ? grid[0].Count : 0;
            res.Ok = true;
            res.Message = string.Format("检测到棋盘格内角点 {0}×{1}（共 {2} 个，落格残差 {3:F3} px）。",
                res.Rows, res.Cols, res.Corners.Count, resid);
            return res;
        }

        /// <summary>
        /// 在灰度图上检测棋盘格角点（BGR8 输入，内部转灰度）。
        /// </summary>
        public ChessboardDetection DetectBgr(byte[] bgr, int width, int height)
        {
            return Detect(ToGray(bgr, width, height), width, height);
        }

        // ────────────────────────────────────────────────────────────
        // Harris 角点
        // ────────────────────────────────────────────────────────────
        private List<double[]> FindHarrisCorners(byte[] gray, int width, int height)
        {
            var gx = new double[width * height];
            var gy = new double[width * height];
            for (int y = 1; y < height - 1; y++)
            {
                for (int x = 1; x < width - 1; x++)
                {
                    int i = y * width + x;
                    double p00 = gray[i - width - 1], p01 = gray[i - width], p02 = gray[i - width + 1];
                    double p10 = gray[i - 1], p12 = gray[i + 1];
                    double p20 = gray[i + width - 1], p21 = gray[i + width], p22 = gray[i + width + 1];

                    gx[i] = ((p02 + 2 * p12 + p22) - (p00 + 2 * p10 + p20)) * 0.125;
                    gy[i] = ((p20 + 2 * p21 + p22) - (p00 + 2 * p01 + p02)) * 0.125;
                }
            }

            int w2 = width * 2;
            var a = new double[w2 * height * 2];
            var b = new double[w2 * height * 2];
            var c = new double[w2 * height * 2];

            for (int y = 1; y < height - 1; y++)
            {
                for (int x = 1; x < width - 1; x++)
                {
                    double sxx = 0, sxy = 0, syy = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int row = (y + dy) * width;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int i = row + x + dx;
                            double ix = gx[i], iy = gy[i];
                            sxx += ix * ix;
                            sxy += ix * iy;
                            syy += iy * iy;
                        }
                    }
                    int o = (y + 1) * w2 + (x + 1);
                    a[o] = sxx; b[o] = sxy; c[o] = syy;
                }
            }

            const double kHarris = 0.04;
            double maxR = 0;
            var resp = new double[w2 * height * 2];
            for (int y = 1; y < height - 1; y++)
            {
                for (int x = 1; x < width - 1; x++)
                {
                    int o = (y + 1) * w2 + (x + 1);
                    double det = a[o] * c[o] - b[o] * b[o];
                    double tr = a[o] + c[o];
                    double r = det - kHarris * tr * tr;
                    resp[o] = r;
                    if (r > maxR) maxR = r;
                }
            }
            if (maxR <= 0) return new List<double[]>();

            double thresh = maxR * QualityLevel;
            int rad = NonMaxSuppressRadius;
            var cand = new List<double[]>();
            for (int y = rad; y < height - rad; y++)
            {
                for (int x = rad; x < width - rad; x++)
                {
                    int o = (y + 1) * w2 + (x + 1);
                    double r = resp[o];
                    if (r < thresh) continue;

                    bool isMax = true;
                    for (int dy = -rad; dy <= 1 && isMax; dy++)
                    {
                        for (int dx = -rad; dx <= 1; dx++)
                        {
                            if (dx == 0 && dy == 0) continue;
                            if (resp[(y + dy + 1) * w2 + (x + dx + 1)] > r) { isMax = false; break; }
                        }
                    }
                    if (isMax) cand.Add(new[] { (double)x, (double)y });
                }
            }

            return MergeNearby(cand, 3.0);
        }

        /// <summary>合并相距过近的候选点（同一角点常引起一簇响应）。</summary>
        private static List<double[]> MergeNearby(List<double[]> pts, double radius)
        {
            var merged = new List<double[]>();
            foreach (var p in pts)
            {
                bool absorbed = false;
                for (int i = 0; i < merged.Count; i++)
                {
                    double dx = merged[i][0] - p[0], dy = merged[i][1] - p[1];
                    if (dx * dx + dy * dy <= radius * radius) { absorbed = true; break; }
                }
                if (!absorbed) merged.Add(p);
            }
            return merged;
        }

        // ────────────────────────────────────────────────────────────
        // 二值环向跳变候选
        // ────────────────────────────────────────────────────────────
        /// <summary>
        /// 第二路候选生成：二值图上找 <b>X 形交汇点</b>（四格交汇）。
        /// <para><b>原理</b>：棋盘格内角点处，中心像素的 4 个<b>正交</b>邻居
        /// （上/下/左/右）中有 2 个与其同色、2 个异色；而 4 个<b>对角</b>邻居
        /// 中与中心同色的恰好是 2 个（对角同色）。</para>
        /// <para>等价判据：8 邻域环上，中心的<b>正交</b>邻居里同色数为 2，
        /// 且<b>对角</b>邻居里同色数为 2。边点（T 形）与外角（L 形）不满足。</para>
        /// <para>相比"2×2 严格对角模式"，本方法对<b>亚像素偏移不敏感</b>
        /// （不要求交汇点正好落在像素角上），检出率显著更高。</para>
        /// </summary>
        private static List<double[]> FindRingTransitionCorners(byte[] gray, int width, int height)
        {
            var bin = OtsuBinarize(gray, width, height);

            var cand = new List<double[]>();
            for (int y = 1; y < height - 1; y++)
            {
                for (int x = 1; x < width - 1; x++)
                {
                    int i = y * width + x;
                    bool c = bin[i];

                    // 4 个正交邻居
                    bool up = bin[i - width];
                    bool dn = bin[i + width];
                    bool lf = bin[i - 1];
                    bool rt = bin[i + 1];
                    // 4 个对角邻居
                    bool d0 = bin[i - width - 1];   // 左上
                    bool d1 = bin[i - width + 1];   // 右上
                    bool d2 = bin[i + width + 1];   // 右下
                    bool d3 = bin[i + width - 1];   // 左下

                    int orthSame = (up == c ? 1 : 0) + (dn == c ? 1 : 0) + (lf == c ? 1 : 0) + (rt == c ? 1 : 0);
                    int diagSame = (d0 == c ? 1 : 0) + (d1 == c ? 1 : 0) + (d2 == c ? 1 : 0) + (d3 == c ? 1 : 0);

                    // X 形交汇：正交 2 同 2 异，且对角 2 同 2 异
                    if (orthSame == 2 && diagSame == 2)
                        cand.Add(new[] { (double)x, (double)y });
                }
            }
            return MergeNearby(cand, 3.0);
        }

        /// <summary>
        /// 第三路候选生成：Otsu 二值化后扫描 2×2 邻域，
        /// 命中"对角棋盘"模式（两暗两亮且各自在对角）即记一个候选。
        /// <para>该模式在棋盘格<b>内部</b>唯一出现（板的外角是 L 形、边点是 T 形，
        /// 都不满足），因此检出率高；但要求像素级对齐，故与环向跳变法互补。</para>
        /// </summary>
        private static List<double[]> FindBinaryDiagonalCorners(byte[] gray, int width, int height)
        {
            var bin = OtsuBinarize(gray, width, height);

            var cand = new List<double[]>();
            for (int y = 0; y < height - 1; y++)
            {
                for (int x = 0; x < width - 1; x++)
                {
                    int i = y * width + x;
                    bool a = bin[i];             // 左上
                    bool b = bin[i + 1];         // 右上
                    bool c = bin[i + width];     // 左下
                    bool d = bin[i + width + 1]; // 右下

                    // 对角棋盘：a == d 且 b == c 且 a != b
                    if (a == d && b == c && a != b)
                        cand.Add(new[] { x + 1.0, y + 1.0 });
                }
            }
            return MergeNearby(cand, 3.0);
        }

        /// <summary>Otsu 全局阈值二值化（true = 暗）。</summary>
        private static bool[] OtsuBinarize(byte[] gray, int width, int height)
        {
            var hist = new int[256];
            for (int i = 0; i < width * height; i++) hist[gray[i]]++;

            int total = width * height;
            double sumAll = 0;
            for (int t = 0; t < 256; t++) sumAll += t * hist[t];

            double sumB = 0, wB = 0, bestVar = -1;
            int bestT = 128;

            for (int t = 0; t < 256; t++)
            {
                wB += hist[t];
                if (wB == 0) continue;
                double wF = total - wB;
                if (wF <= 0) break;

                sumB += t * hist[t];
                double mB = sumB / wB;
                double mF = (sumAll - sumB) / wF;
                double varBetween = wB * wF * (mB - mF) * (mB - mF);

                if (varBetween > bestVar) { bestVar = varBetween; bestT = t; }
            }

            var bin = new bool[width * height];
            for (int i = 0; i < width * height; i++) bin[i] = gray[i] <= bestT;
            return bin;
        }

        /// <summary>用候选点的中位最近邻距离估计采样半径。</summary>
        private static double EstimateSampleRadius(List<double[]> pts)
        {
            var nn = new List<double>();
            for (int i = 0; i < pts.Count; i++)
            {
                double best = double.MaxValue;
                for (int j = 0; j < pts.Count; j++)
                {
                    if (i == j) continue;
                    double dx = pts[i][0] - pts[j][0], dy = pts[i][1] - pts[j][1];
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d < best) best = d;
                }
                if (best < double.MaxValue) nn.Add(best);
            }
            if (nn.Count == 0) return 4.0;
            nn.Sort();
            double med = nn[nn.Count / 2];
            // 允许的上限取到 ~80px：棋盘格在图中每个方格可达数十像素，
            // 采样半径需随方格尺寸缩放（r ≈ 0.3 × 方格边长），
            // 过小的半径会落在角点模糊过渡带内，导致 X 检验不稳定。
            return Math.Max(2.0, Math.Min(80.0, med));
        }

        // ────────────────────────────────────────────────────────────
        // 鞍点检验：180° 旋转对称
        // ────────────────────────────────────────────────────────────
        /// <summary>
        /// 判断候选点是否为棋盘格内角点（X 形交汇）。
        /// <para><b>判据</b>：以候选点为心，在半径 r（≈0.35 个方格）处采样
        /// 四个象限点 q₁(+r,+r)、q₂(+r,−r)、q₃(−r,−r)、q₄(−r,+r)。
        /// 棋盘格内角点处，<b>同一条对角线上的两点落在同色格子里</b>
        /// （q₁≈q₃、q₂≈q₄），而两条对角线之间异色。板的<b>外角</b>（L 形）、
        /// <b>边点</b>（T 形）以及板外边界上的伪点都不满足（其对角两点分属
        /// 不同色域，q₁ 与 q₃ 差异大）。</para>
        /// <para>该判据比"180° 旋转对称"更强：后者只需存在若干个对称方向即可
        /// 通过，板外边界点（沿边界方向对称）会误通过。</para>
        /// </summary>
        private bool IsSaddle(byte[] gray, int width, int height, double[] p, double nnSpacing)
        {
            double r = Math.Max(SaddleMinRadius, Math.Min(SaddleMaxRadius, nnSpacing * SaddleSampleRatio));
            double spread = Math.Max(1.0, Math.Min(SaddleSpread, r * 0.4));

            double q1 = QuadSample(gray, width, height, p[0] + r, p[1] + r, spread);
            double q2 = QuadSample(gray, width, height, p[0] + r, p[1] - r, spread);
            double q3 = QuadSample(gray, width, height, p[0] - r, p[1] - r, spread);
            double q4 = QuadSample(gray, width, height, p[0] - r, p[1] + r, spread);
            if (!IsValid(q1) || !IsValid(q2) || !IsValid(q3) || !IsValid(q4)) return false;

            double minV = Math.Min(Math.Min(q1, q2), Math.Min(q3, q4));
            double maxV = Math.Max(Math.Max(q1, q2), Math.Max(q3, q4));
            double contrast = maxV - minV;
            if (contrast < SaddleMinContrast) return false;

            // 同对角线两点应同色；两条对角线之间应异色
            double diag1 = Math.Abs(q1 - q3);
            double diag2 = Math.Abs(q2 - q4);
            return diag1 <= SaddleSymmetryRatio * contrast && diag2 <= SaddleSymmetryRatio * contrast;
        }

        /// <summary>以 (x,y) 为中心做小方窗平均采样（抗噪、抗离焦模糊）。</summary>
        private static double QuadSample(byte[] gray, int width, int height, double x, double y, double spread)
        {
            double s = 0; int n = 0;
            for (int i = -1; i <= 1; i++)
            {
                for (int j = -1; j <= 1; j++)
                {
                    double v = SampleBilinear(gray, width, height, x + i * spread * 0.5, y + j * spread * 0.5);
                    if (!IsValid(v)) continue;
                    s += v; n++;
                }
            }
            if (n == 0) return double.NaN;
            return s / n;
        }

        /// <summary>
        /// 测量棋盘格相位：方格 (r,c) 为黑 ⟺ (Phase + r + c) 为偶数。
        /// <para>做法：采样内角点 (r,c) 的"(+行,+列)方向"的方格（即方格 (r,c)），
        /// 判其明暗；沿行/列取多个样本做多数表决以抗噪。</para>
        /// </summary>
        private static int MeasurePhase(byte[] gray, int width, int height, List<List<double[]>> grid)
        {
            int nR = grid.Count;
            int nC = grid[0].Count;
            if (nR < 1 || nC < 1) return 0;

            double level = OtsuLevel(gray);
            int darkVotes = 0, votes = 0;

            // 取网格内若干角点，采样其 (+行,+列) 方格
            int stepR = Math.Max(1, nR / 3);
            int stepC = Math.Max(1, nC / 3);
            for (int r = 0; r < nR; r += stepR)
            {
                for (int c = 0; c < nC; c += stepC)
                {
                    double v = SampleCell(gray, width, height, grid, r, c);
                    if (double.IsNaN(v)) continue;
                    votes++;
                    if (v < level) darkVotes++;
                }
            }

            if (votes == 0) return 0;

            // 多数表决：暗格占多数 ⇒ 相位 0（因 (0+0+0) 偶数为黑）
            bool isDark = darkVotes * 2 > votes;
            return isDark ? 0 : 1;
        }

        /// <summary>
        /// 采样内角点 (r,c) 的"(+行,+列)方向"的方格灰度。
        /// 返回 NaN 表示采样失败。
        /// </summary>
        private static double SampleCell(byte[] gray, int width, int height,
                                        List<List<double[]>> grid, int r, int c)
        {
            int nR = grid.Count;
            int nC = grid[0].Count;
            if (r < 0 || r >= nR || c < 0 || c >= nC) return double.NaN;

            var p = grid[r][c];

            // 列方向（右）与行方向（下）
            double dCx, dCy, dRx, dRy;
            if (c + 1 < nC) { dCx = grid[r][c + 1][0] - p[0]; dCy = grid[r][c + 1][1] - p[1]; }
            else { dCx = p[0] - grid[r][c - 1][0]; dCy = p[1] - grid[r][c - 1][1]; }

            if (r + 1 < nR) { dRx = grid[r + 1][c][0] - p[0]; dRy = grid[r + 1][c][1] - p[1]; }
            else { dRx = p[0] - grid[r - 1][c][0]; dRy = p[1] - grid[r - 1][c][1]; }

            // 沿 (+列,+行) 走约 0.4 格，落在方格 (r,c) 内部
            double ox = dCx * 0.40 + dRx * 0.40;
            double oy = dCy * 0.40 + dRy * 0.40;

            return SampleBilinear(gray, width, height, p[0] + ox, p[1] + oy);
        }

        /// <summary>
        /// 按图像几何规范朝向：使 grid[0][0] 为图像中最上方的角，列沿 +x、行沿 +y。
        /// </summary>
        private static List<List<double[]>> CanonicalizeByGeometry(List<List<double[]>> grid)
        {
            int nR = grid.Count;
            int nC = grid[0].Count;

            // 四个角的 y 值
            double y00 = grid[0][0][1];
            double y0C = grid[0][nC - 1][1];
            double yR0 = grid[nR - 1][0][1];
            double yRC = grid[nR - 1][nC - 1][1];

            // 找出 y 最小的角 → 目标左上角
            int bestCorner = 0;
            double bestY = y00;
            if (y0C < bestY) { bestY = y0C; bestCorner = 1; }
            if (yRC < bestY) { bestY = yRC; bestCorner = 2; }
            if (yR0 < bestY) { bestY = yR0; bestCorner = 3; }

            // 目标左上角在当前网格中的位置：
            //   corner 0 = (0,0)   1 = (0,nC-1)   2 = (nR-1,nC-1)   3 = (nR-1,0)
            List<List<double[]>> g = grid;

            switch (bestCorner)
            {
                case 1:  // 当前 (0,nC-1) 应为新 (0,0)：水平翻转
                    g = FlipH(g);
                    break;
                case 2:  // 当前 (nR-1,nC-1) 应为新 (0,0)：180° 旋转
                    g = Rotate180(g);
                    break;
                case 3:  // 当前 (nR-1,0) 应为新 (0,0)：垂直翻转
                    g = FlipV(g);
                    break;
            }

            // 再检查列方向是否朝 +x、行方向是否朝 +y
            double cx = g[0][1][0] - g[0][0][0];
            double ry = g[1][0][1] - g[0][0][1];

            // 若列方向朝 -x（cx<0）或行方向朝上（ry<0），再翻转相应方向
            bool needFlipH = cx < 0;
            bool needFlipV = ry < 0;   // 行方向应朝下（+y），若朝上则翻转

            if (needFlipH) g = FlipH(g);
            if (needFlipV) g = FlipV(g);

            return g;
        }


        /// <summary>Otsu 全局阈值（0~255），用于区分棋盘格黑格 / 白格。</summary>
        private static double OtsuLevel(byte[] gray)
        {
            var hist = new int[256];
            for (int i = 0; i < gray.Length; i++) hist[gray[i]]++;

            int total = gray.Length;
            double sumAll = 0;
            for (int t = 0; t < 256; t++) sumAll += t * hist[t];

            double sumB = 0, wB = 0, bestVar = -1;
            int bestT = 128;

            for (int t = 0; t < 256; t++)
            {
                wB += hist[t];
                if (wB == 0) continue;
                double wF = total - wB;
                if (wF <= 0) break;

                sumB += t * hist[t];
                double mB = sumB / wB;
                double mF = (sumAll - sumB) / wF;
                double varBetween = wB * wF * (mB - mF) * (mB - mF);

                if (varBetween > bestVar) { bestVar = varBetween; bestT = t; }
            }
            return bestT;
        }

        private static List<List<double[]>> FlipH(List<List<double[]>> g)
        {
            var r = new List<List<double[]>>();
            for (int i = 0; i < g.Count; i++)
            {
                var row = new List<double[]>();
                for (int j = g[i].Count - 1; j >= 0; j--) row.Add(g[i][j]);
                r.Add(row);
            }
            return r;
        }

        private static List<List<double[]>> FlipV(List<List<double[]>> g)
        {
            var r = new List<List<double[]>>();
            for (int i = g.Count - 1; i >= 0; i--)
                r.Add(new List<double[]>(g[i]));
            return r;
        }

        private static List<List<double[]>> Rotate180(List<List<double[]>> g)
        {
            var r = new List<List<double[]>>();
            for (int i = g.Count - 1; i >= 0; i--)
            {
                var row = new List<double[]>();
                for (int j = g[i].Count - 1; j >= 0; j--) row.Add(g[i][j]);
                r.Add(row);
            }
            return r;
        }

        /// <summary>
        /// 沿方向 (dx,dy) 与其反向各取一组（垂直展宽后平均）的采样值。
        /// </summary>
        private bool SampleSymmetric(byte[] gray, int width, int height, double[] p,
                                     double r, double spread, double dx, double dy, double nx, double ny,
                                     out double vPlus, out double vMinus)
        {
            vPlus = 0; vMinus = 0;

            double a1 = SampleBilinear(gray, width, height,
                p[0] + r * dx + spread * nx, p[1] + r * dy + spread * ny);
            double a2 = SampleBilinear(gray, width, height,
                p[0] + r * dx - spread * nx, p[1] + r * dy - spread * ny);
            double b1 = SampleBilinear(gray, width, height,
                p[0] - r * dx + spread * nx, p[1] - r * dy + spread * ny);
            double b2 = SampleBilinear(gray, width, height,
                p[0] - r * dx - spread * nx, p[1] - r * dy - spread * ny);

            if (!IsValid(a1) || !IsValid(a2) || !IsValid(b1) || !IsValid(b2)) return false;

            vPlus = 0.5 * (a1 + a2);
            vMinus = 0.5 * (b1 + b2);
            return true;
        }

        private static bool IsValid(double v)
        {
            return !double.IsNaN(v) && !double.IsInfinity(v);
        }

        // ────────────────────────────────────────────────────────────
        // 网格拟合
        // ────────────────────────────────────────────────────────────
        /// <summary>
        /// 把内角点拟合成行列规则网格。
        /// <para>① 求板的四角初值：<b>PCA 主方向极值法</b>（抗离群点）
        /// 与<b>凸包最大内接四边形</b>两种候选；
        /// ② 由四角求单位方阵 → 图像的单应 H；
        /// ③ 每个候选点用 H⁻¹ 反投影到方阵坐标 → 取整得格点索引；
        /// ④ <b>ICP 迭代</b>：用落格的格点重建四角 → 重算 H → 重新落格，
        /// 直至收敛（这一步把离群点的影响消掉）；
        /// ⑤ 四角的 4 种旋转 × 2 种绕向逐一试算，取落格残差最小的一种。</para>
        /// </summary>
        private List<List<double[]>> FitGrid(List<double[]> cand, out double resid)
        {
            resid = double.MaxValue;

            var quads = new List<double[][]>();

            // 候选点的"局部格点密度"滤波：真内角点周围有若干间距≈1格的近邻，
            // 而板外边界上的伪候选点沿直线分布、近邻数少。用滤波后的"芯"
            // 估计板的四角，可避免初始四边形被边界伪点撑大约 1 个方格。
            var core = FilterLatticeCore(cand);
            if (core.Count >= 8)
            {
                var corePca = PcaExtremeQuad(core);
                if (corePca != null) quads.Add(corePca);
                var coreDiag = DiagonalExtremeQuad(core);
                if (coreDiag != null) quads.Add(coreDiag);
            }

            // 候选 1：PCA 主方向极值（抗离群点）
            var pcaQuad = PcaExtremeQuad(cand);
            if (pcaQuad != null) quads.Add(pcaQuad);

            // 候选 2：对角极值（矩形四角的正确取法）
            var diagQuad = DiagonalExtremeQuad(cand);
            if (diagQuad != null) quads.Add(diagQuad);

            // 候选 3：凸包最大内接四边形
            var hull = ConvexHull(cand);
            if (hull.Count >= 4)
            {
                var mq = MaxAreaQuad(hull);
                if (mq != null) quads.Add(mq);
            }

            if (quads.Count == 0) return null;

            List<List<double[]>> best = null;
            double bestResid = double.MaxValue;
            double bestScore = double.MaxValue;

            foreach (var q in quads)
            {
                var ordered = OrderQuad(q);

                for (int rot = 0; rot < 4; rot++)
                {
                    for (int mirror = 0; mirror < 2; mirror++)
                    {
                        var corners = new double[4][];
                        for (int i = 0; i < 4; i++)
                        {
                            int idx = (rot + i) % 4;
                            corners[i] = mirror == 0 ? ordered[idx] : ordered[(4 - idx) % 4];
                        }

                        double r, cov;
                        var grid = AssignToLatticeIterative(cand, corners, out r, out cov);
                        if (grid == null)
                        {
                            // 诊断：记录覆盖率最高的那次失败
                            if (cov > LastFailureCoverage)
                            {
                                LastFailureCoverage = cov;
                                LastFailureResid = r;
                            }
                            continue;
                        }

                        // 评分：覆盖率优先（越高越好），其次落格残差
                        double score = (1.0 - cov) * 1000.0 + r;
                        if (score < bestScore) { bestScore = score; best = grid; bestResid = r; }
                    }
                }
            }

            if (best == null || bestResid > MaxLatticeResidual) return null;

            resid = bestResid;

            // 行/列数必须与期望一致（允许转置）
            if (best.Count == ExpectedRows && best[0].Count == ExpectedCols) return best;
            if (best.Count == ExpectedCols && best[0].Count == ExpectedRows)
            {
                var t = new List<List<double[]>>();
                for (int c = 0; c < best[0].Count; c++)
                {
                    var row = new List<double[]>();
                    for (int r = 0; r < best.Count; r++) row.Add(best[r][c]);
                    t.Add(row);
                }
                return t;
            }
            return null;
        }

        /// <summary>
        /// 候选点的"局部格点密度"滤波：真内角点周围存在若干间距≈1格的近邻，
        /// 而板外边界上的伪候选点沿直线分布、近邻数少。
        /// <para>近邻间距取候选点<b>最近邻距离的中位数</b>（≈ 1 个方格），
        /// 判据用"距离落在 [0.7s, 1.4s] 的近邻数 ≥ 3"，对整体旋转不敏感。</para>
        /// </summary>
        private static List<double[]> FilterLatticeCore(List<double[]> cand)
        {
            int n = cand.Count;
            if (n < 8) return cand;

            var nn = new List<double>();
            for (int i = 0; i < n; i++)
            {
                double best = double.MaxValue;
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    double dx = cand[i][0] - cand[j][0], dy = cand[i][1] - cand[j][1];
                    double d = dx * dx + dy * dy;
                    if (d < best) best = d;
                }
                nn.Add(Math.Sqrt(best));
            }
            nn.Sort();
            double s = nn[nn.Count / 2];
            if (s <= 1e-6) return cand;

            double lo = 0.7 * s, hi = 1.4 * s;
            var core = new List<double[]>();
            for (int i = 0; i < n; i++)
            {
                int deg = 0;
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    double dx = cand[i][0] - cand[j][0], dy = cand[i][1] - cand[j][1];
                    double d = Math.Sqrt(dx * dx + dy * dy);
                    if (d >= lo && d <= hi) { deg++; if (deg >= 3) break; }
                }
                if (deg >= 3) core.Add(cand[i]);
            }
            return core;
        }

        /// <summary>
        /// ICP 迭代落格：
        /// <list type="number">
        /// <item>用初值四角求单应 H；</item>
        /// <item>把候选点按 H⁻¹ 反投影落到格点，每格取离预测位置最近者；</item>
        /// <item>用落格结果<b>重新最小二乘拟合 H</b>（这一步是关键：
        /// 只靠 4 个角点无法纠正初值误差，全局拟合可以）；</item>
        /// <item>重复直到 H 收敛。</item>
        /// </list>
        /// </summary>
        private List<List<double[]>> AssignToLatticeIterative(List<double[]> cand, double[][] corners,
                                                             out double resid, out double coverage)
        {
            resid = double.MaxValue;
            coverage = 0;

            // 初值单应：单位方阵 → 图像四角
            var src0 = new double[4][];
            src0[0] = new[] { 0.0, 0.0 };
            src0[1] = new[] { 1.0, 0.0 };
            src0[2] = new[] { 1.0, 1.0 };
            src0[3] = new[] { 0.0, 1.0 };
            double[,] H;
            if (!ComputeHomography4(src0, corners, out H)) return null;

            if (DebugLattice)
                Console.WriteLine("      [lattice] 初值四角 TL=({0:F0},{1:F0}) TR=({2:F0},{3:F0}) BR=({4:F0},{5:F0}) BL=({6:F0},{7:F0}) cand={8}",
                    corners[0][0], corners[0][1], corners[1][0], corners[1][1],
                    corners[2][0], corners[2][1], corners[3][0], corners[3][1], cand.Count);

            int nCols = ExpectedCols, nRows = ExpectedRows;
            var grid = new List<List<double[]>>();

            for (int iter = 0; iter < 12; iter++)
            {
                double[,] Hi = Linalg.Inv3(H);
                if (Hi == null) return null;

                // ① 落格
                var byCell = new List<double[]>[nRows, nCols];
                for (int i = 0; i < nRows; i++)
                    for (int j = 0; j < nCols; j++)
                        byCell[i, j] = new List<double[]>();

                foreach (var p in cand)
                {
                    var q = Linalg.MulVec3(Hi, new[] { p[0], p[1], 1.0 });
                    if (Math.Abs(q[2]) < 1e-12) continue;
                    double gs = q[0] / q[2] * (nCols - 1);
                    double gt = q[1] / q[2] * (nRows - 1);
                    int i = (int)Math.Round(gt);
                    int j = (int)Math.Round(gs);
                    if (i < 0 || i >= nRows || j < 0 || j >= nCols) continue;
                    double ds = gs - j, dt = gt - i;
                    if (Math.Sqrt(ds * ds + dt * dt) > 0.45) continue;
                    byCell[i, j].Add(p);
                }

                // ② 每格取最近的候选
                var chosen = new double[nRows, nCols][];
                double sumSq = 0;
                int cnt = 0;
                grid = new List<List<double[]>>();

                for (int i = 0; i < nRows; i++)
                {
                    var row = new List<double[]>();
                    for (int j = 0; j < nCols; j++)
                    {
                        double su = (double)j / (nCols - 1);
                        double tv = (double)i / (nRows - 1);
                        var pred = Linalg.MulVec3(H, new[] { su, tv, 1.0 });
                        if (Math.Abs(pred[2]) < 1e-12) return null;
                        double px = pred[0] / pred[2];
                        double py = pred[1] / pred[2];

                        double best = double.MaxValue;
                        double[] bestPt = null;
                        foreach (var p in byCell[i, j])
                        {
                            double dx = p[0] - px, dy = p[1] - py;
                            double d = Math.Sqrt(dx * dx + dy * dy);
                            if (d < best) { best = d; bestPt = p; }
                        }

                        if (bestPt == null || best > MaxCellError)
                        {
                            row.Add(new[] { px, py });    // 缺格：用预测位置占位
                        }
                        else
                        {
                            chosen[i, j] = bestPt;
                            sumSq += best * best; cnt++;
                            row.Add(bestPt);
                        }
                    }
                    grid.Add(row);
                }

                coverage = (double)cnt / (nRows * nCols);
                resid = cnt > 0 ? Math.Sqrt(sumSq / cnt) : double.MaxValue;

                if (DebugLattice && (iter == 0 || iter == 11))
                    Console.WriteLine("      [lattice] iter{0}: cov={1:F3} resid={2:F2} cnt={3}",
                        iter, coverage, resid, cnt);

                // ③ 用落格结果重新拟合 H（全局最小二乘）
                if (cnt < 6) return null;

                var srcPts = new List<double[]>();
                var dstPts = new List<double[]>();
                for (int i = 0; i < nRows; i++)
                    for (int j = 0; j < nCols; j++)
                    {
                        if (chosen[i, j] == null) continue;
                        srcPts.Add(new[] { (double)j / (nCols - 1), (double)i / (nRows - 1) });
                        dstPts.Add(chosen[i, j]);
                    }

                double[,] Hnew;
                if (!ComputeHomographyPoints(srcPts, dstPts, out Hnew)) return null;

                // ④ 收敛判据：两个单应作用到四角，看位移
                double move = 0;
                for (int c = 0; c < 4; c++)
                {
                    double su = (c == 1 || c == 2) ? 1.0 : 0.0;
                    double tv = (c >= 2) ? 1.0 : 0.0;
                    var pa = Linalg.MulVec3(H, new[] { su, tv, 1.0 });
                    var pb = Linalg.MulVec3(Hnew, new[] { su, tv, 1.0 });
                    if (Math.Abs(pa[2]) < 1e-12 || Math.Abs(pb[2]) < 1e-12) return null;
                    double ax = pa[0] / pa[2], ay = pa[1] / pa[2];
                    double bx = pb[0] / pb[2], by = pb[1] / pb[2];
                    move += Math.Abs(ax - bx) + Math.Abs(ay - by);
                }
                H = Hnew;
                if (move < 1e-4) break;
            }

            if (coverage < 0.75) return null;

            return grid;
        }

        /// <summary>
        /// 用"对角方向极值"取板的四角：把点集投影到两条最接近正交的主轴上，
        /// 取 (+,+) / (+,−) / (−,−) / (−,+) 四个象限的极值点。
        /// <para>对被透视变换的矩形板，四个角恰好分处四个象限，
        /// 故此法比 PCA 极值更准。</para>
        /// </summary>
        private static double[][] DiagonalExtremeQuad(List<double[]> pts)
        {
            int n = pts.Count;
            if (n < 4) return null;

            double cx = 0, cy = 0;
            foreach (var p in pts) { cx += p[0]; cy += p[1]; }
            cx /= n; cy /= n;

            // 用 PCA 得到两条主轴（近似板的两条边方向）
            double sxx = 0, sxy = 0, syy = 0;
            foreach (var p in pts)
            {
                double dx = p[0] - cx, dy = p[1] - cy;
                sxx += dx * dx; sxy += dx * dy; syy += dy * dy;
            }
            sxx /= n; sxy /= n; syy /= n;

            double tr = sxx + syy;
            double det = sxx * syy - sxy * sxy;
            double disc = Math.Sqrt(Math.Max(0.0, tr * tr / 4.0 - det));

            double e1x, e1y;
            if (Math.Abs(sxy) > 1e-12) { e1x = (tr / 2.0 + disc) - syy; e1y = sxy; }
            else { e1x = sxx >= syy ? 1.0 : 0.0; e1y = sxx >= syy ? 0.0 : 1.0; }
            double nl = Math.Sqrt(e1x * e1x + e1y * e1y);
            if (nl < 1e-12) return null;
            e1x /= nl; e1y /= nl;
            double e2x = -e1y, e2y = e1x;

            double[] q = { double.MinValue, double.MinValue, double.MinValue, double.MinValue };
            double[] r = { double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue };
            double[][] pQ = new double[4][];
            double[][] pR = new double[4][];

            foreach (var p in pts)
            {
                double dx = p[0] - cx, dy = p[1] - cy;
                double a = dx * e1x + dy * e1y;
                double b = dx * e2x + dy * e2y;

                if (a > 0 && b > 0) { if (a + b > q[0]) { q[0] = a + b; pQ[0] = p; } if (a - b < r[0]) { r[0] = a - b; pR[0] = p; } }
                else if (a > 0) { if (a - b > q[1]) { q[1] = a - b; pQ[1] = p; } if (a + b < r[1]) { r[1] = a + b; pR[1] = p; } }
                else if (b > 0) { if (b - a > q[2]) { q[2] = b - a; pQ[2] = p; } if (-a - b < r[2]) { r[2] = -a - b; pR[2] = p; } }
                else { if (-a - b > q[3]) { q[3] = -a - b; pQ[3] = p; } if (b - a < r[3]) { r[3] = b - a; pR[3] = p; } }
            }

            if (pQ[0] == null || pQ[1] == null || pQ[2] == null || pQ[3] == null) return null;
            if (pR[0] == null || pR[1] == null || pR[2] == null || pR[3] == null) return null;

            return new[] { pQ[0], pR[0], pQ[2], pR[2] };
        }

        /// <summary>
        /// 用 PCA 主方向的极值点取板的四角：对主方向 e1 取最大/最小投影点，
        /// 对次方向 e2 取最大/最小投影点。抗离群点能力优于凸包最大四边形。
        /// </summary>
        private static double[][] PcaExtremeQuad(List<double[]> pts)
        {
            int n = pts.Count;
            if (n < 4) return null;

            double cx = 0, cy = 0;
            foreach (var p in pts) { cx += p[0]; cy += p[1]; }
            cx /= n; cy /= n;

            double sxx = 0, sxy = 0, syy = 0;
            foreach (var p in pts)
            {
                double dx = p[0] - cx, dy = p[1] - cy;
                sxx += dx * dx; sxy += dx * dy; syy += dy * dy;
            }
            sxx /= n; sxy /= n; syy /= n;

            // 2×2 对称阵特征分解
            double tr = sxx + syy;
            double det = sxx * syy - sxy * sxy;
            double disc = Math.Sqrt(Math.Max(0.0, tr * tr / 4.0 - det));
            double l1 = tr / 2.0 + disc;

            double e1x, e1y;
            if (Math.Abs(sxy) > 1e-12) { e1x = l1 - syy; e1y = sxy; }
            else { e1x = sxx >= syy ? 1.0 : 0.0; e1y = sxx >= syy ? 0.0 : 1.0; }
            double nl = Math.Sqrt(e1x * e1x + e1y * e1y);
            if (nl < 1e-12) return null;
            e1x /= nl; e1y /= nl;
            double e2x = -e1y, e2y = e1x;

            double max1 = double.MinValue, min1 = double.MaxValue;
            double max2 = double.MinValue, min2 = double.MaxValue;
            double[] pMax1 = null, pMin1 = null, pMax2 = null, pMin2 = null;

            foreach (var p in pts)
            {
                double dx = p[0] - cx, dy = p[1] - cy;
                double a = dx * e1x + dy * e1y;
                double b = dx * e2x + dy * e2y;

                if (a > max1) { max1 = a; pMax1 = p; }
                if (a < min1) { min1 = a; pMin1 = p; }
                if (b > max2) { max2 = b; pMax2 = p; }
                if (b < min2) { min2 = b; pMin2 = p; }
            }

            if (pMax1 == null || pMin1 == null || pMax2 == null || pMin2 == null) return null;
            return new[] { pMax1, pMin1, pMax2, pMin2 };
        }

        /// <summary>由板的四角把候选点分配到格点，并给出落格残差（像素 RMS）。</summary>
        private List<List<double[]>> AssignToLattice(List<double[]> cand, double[][] corners,
                                                      out double resid, out double coverage, bool allowMissing)
        {
            resid = double.MaxValue;
            coverage = 0;

            // 单位方阵 (0,0),(1,0),(1,1),(0,1) → 图像四角
            var src = new double[4][];
            src[0] = new[] { 0.0, 0.0 };
            src[1] = new[] { 1.0, 0.0 };
            src[2] = new[] { 1.0, 1.0 };
            src[3] = new[] { 0.0, 1.0 };
            double[,] H;
            if (!ComputeHomography4(src, corners, out H)) return null;

            double[,] Hi = Linalg.Inv3(H);
            if (Hi == null) return null;

            int nCols = ExpectedCols, nRows = ExpectedRows;
            if (nCols < 2 || nRows < 2) return null;

            // 每个候选点 → 格点索引
            var byCell = new List<double[]>[nRows, nCols];
            for (int i = 0; i < nRows; i++)
                for (int j = 0; j < nCols; j++)
                    byCell[i, j] = new List<double[]>();

            foreach (var p in cand)
            {
                var q = Linalg.MulVec3(Hi, new[] { p[0], p[1], 1.0 });
                if (Math.Abs(q[2]) < 1e-12) continue;
                double s = q[0] / q[2];
                double t = q[1] / q[2];

                double gs = s * (nCols - 1);
                double gt = t * (nRows - 1);
                int i = (int)Math.Round(gt);
                int j = (int)Math.Round(gs);
                if (i < 0 || i >= nRows || j < 0 || j >= nCols) continue;

                double ds = gs - j, dt = gt - i;
                if (Math.Sqrt(ds * ds + dt * dt) > 0.45) continue;

                byCell[i, j].Add(p);
            }

            // 每个格点取"离该格点预测位置最近"的候选
            var grid = new List<List<double[]>>();
            double sumSq = 0;
            int cnt = 0;
            int missing = 0;

            for (int i = 0; i < nRows; i++)
            {
                var row = new List<double[]>();
                for (int j = 0; j < nCols; j++)
                {
                    double su = (double)j / (nCols - 1);
                    double tv = (double)i / (nRows - 1);
                    var pred = Linalg.MulVec3(H, new[] { su, tv, 1.0 });
                    if (Math.Abs(pred[2]) < 1e-12) return null;
                    double px = pred[0] / pred[2];
                    double py = pred[1] / pred[2];

                    double best = double.MaxValue;
                    double[] bestPt = null;
                    foreach (var p in byCell[i, j])
                    {
                        double dx = p[0] - px, dy = p[1] - py;
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < best) { best = d; bestPt = p; }
                    }

                    if (bestPt == null || best > MaxCellError)
                    {
                        // 该格点没有可信候选：用预测位置占位（ICP 阶段允许）
                        if (!allowMissing) return null;
                        missing++;
                        row.Add(new[] { px, py });
                        continue;
                    }

                    sumSq += best * best; cnt++;
                    row.Add(bestPt);
                }
                grid.Add(row);
            }

            resid = cnt > 0 ? Math.Sqrt(sumSq / cnt) : double.MaxValue;
            coverage = (double)cnt / (nRows * nCols);

            return grid;
        }

        /// <summary>Andrew monotone chain 凸包。</summary>
        private static List<double[]> ConvexHull(List<double[]> pts)
        {
            var p = new List<double[]>(pts);
            p.Sort((a, b) => a[0] != b[0] ? a[0].CompareTo(b[0]) : a[1].CompareTo(b[1]));

            if (p.Count < 3) return p;

            var hull = new List<double[]>();
            foreach (var pt in p)
            {
                while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], pt) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(pt);
            }
            int lower = hull.Count;
            for (int i = p.Count - 2; i >= 0; i--)
            {
                while (hull.Count > lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p[i]) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(p[i]);
            }
            hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        private static double Cross(double[] o, double[] a, double[] b)
        {
            return (a[0] - o[0]) * (b[1] - o[1]) - (a[1] - o[1]) * (b[0] - o[0]);
        }

        /// <summary>凸包中选面积最大的四边形（板的四角）。</summary>
        private static double[][] MaxAreaQuad(List<double[]> hull)
        {
            int h = hull.Count;
            if (h < 4) return null;
            if (h > 30) h = 30;

            double bestArea = 0;
            double[][] best = null;

            for (int i = 0; i < h - 3; i++)
                for (int j = i + 1; j < h - 2; j++)
                    for (int k = j + 1; k < h - 1; k++)
                        for (int l = k + 1; l < h; l++)
                        {
                            double a = QuadArea(hull[i], hull[j], hull[k], hull[l]);
                            if (a > bestArea) { bestArea = a; best = new[] { hull[i], hull[j], hull[k], hull[l] }; }
                        }

            return best;
        }

        private static double QuadArea(double[] a, double[] b, double[] c, double[] d)
        {
            return Math.Abs(Cross(a, b, c)) + Math.Abs(Cross(a, c, d));
        }

        /// <summary>把四点排成一致绕向的顺序。</summary>
        private static double[][] OrderQuad(double[][] quad)
        {
            double cx = 0, cy = 0;
            foreach (var q in quad) { cx += q[0]; cy += q[1]; }
            cx /= 4; cy /= 4;

            var arr = (double[][])quad.Clone();
            Array.Sort(arr, (p, q) =>
            {
                double ap = Math.Atan2(p[1] - cy, p[0] - cx);
                double aq = Math.Atan2(q[1] - cy, q[0] - cx);
                return ap.CompareTo(aq);
            });
            return arr;
        }

        /// <summary>4 点单应（DLT + 归一化）。</summary>
        private static bool ComputeHomography4(double[][] src, double[][] dst, out double[,] H)
        {
            return ComputeHomographyPoints(src, dst, out H);
        }

        /// <summary>
        /// N 点单应（DLT + Hartley 归一化），src/dst 为等长的二维点列。
        /// </summary>
        private static bool ComputeHomographyPoints(IList<double[]> src, IList<double[]> dst, out double[,] H)
        {
            H = null;
            int n = src.Count;
            if (n != dst.Count || n < 4) return false;

            double sx = 0, sy = 0, dx = 0, dy = 0;
            for (int i = 0; i < n; i++) { sx += src[i][0]; sy += src[i][1]; dx += dst[i][0]; dy += dst[i][1]; }
            sx /= n; sy /= n; dx /= n; dy /= n;

            double sd = 0, dd = 0;
            for (int i = 0; i < n; i++)
            {
                sd += Math.Sqrt((src[i][0] - sx) * (src[i][0] - sx) + (src[i][1] - sy) * (src[i][1] - sy));
                dd += Math.Sqrt((dst[i][0] - dx) * (dst[i][0] - dx) + (dst[i][1] - dy) * (dst[i][1] - dy));
            }
            sd /= n; dd /= n;
            if (sd < 1e-12 || dd < 1e-12) return false;

            double ss = Math.Sqrt(2.0) / sd;
            double ds = Math.Sqrt(2.0) / dd;

            var A = new double[2 * n, 9];
            for (int i = 0; i < n; i++)
            {
                double X = (src[i][0] - sx) * ss, Y = (src[i][1] - sy) * ss;
                double u = (dst[i][0] - dx) * ds, v = (dst[i][1] - dy) * ds;

                A[2 * i, 0] = X; A[2 * i, 1] = Y; A[2 * i, 2] = 1;
                A[2 * i, 3] = 0; A[2 * i, 4] = 0; A[2 * i, 5] = 0;
                A[2 * i, 6] = -u * X; A[2 * i, 7] = -u * Y; A[2 * i, 8] = -u;

                A[2 * i + 1, 0] = 0; A[2 * i + 1, 1] = 0; A[2 * i + 1, 2] = 0;
                A[2 * i + 1, 3] = X; A[2 * i + 1, 4] = Y; A[2 * i + 1, 5] = 1;
                A[2 * i + 1, 6] = -v * X; A[2 * i + 1, 7] = -v * Y; A[2 * i + 1, 8] = -v;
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
            var h = new double[9];
            for (int i = 0; i < 9; i++) h[i] = vecs[i, 0];

            var Hn = new double[,]
            {
                { h[0], h[1], h[2] },
                { h[3], h[4], h[5] },
                { h[6], h[7], h[8] }
            };

            var Tsrc = new double[,] { { ss, 0, -ss * sx }, { 0, ss, -ss * sy }, { 0, 0, 1 } };
            var Tdst = new double[,] { { ds, 0, -ds * dx }, { 0, ds, -ds * dy }, { 0, 0, 1 } };

            var TdstInv = Linalg.Inv3(Tdst);
            if (TdstInv == null) return false;
            // H = Tdst⁻¹ · Hn · Tsrc（src/dst 各自先归一化，再反归一化）
            H = Linalg.Mul(TdstInv, Linalg.Mul(Hn, Tsrc));

            if (Math.Abs(H[2, 2]) > 1e-18)
            {
                double s = 1.0 / H[2, 2];
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) H[i, j] *= s;
            }
            return true;
        }

        // ────────────────────────────────────────────────────────────
        // 亚像素精化
        // ────────────────────────────────────────────────────────────
        /// <summary>
        /// 亚像素精化：cornerSubPix 梯度结构张量法 + 对称残差精修。
        /// <para>先用 cornerSubPix 快速收敛到梯度结构张量极值点（粗），
        /// 再用 180° 对称残差做坐标下降精修（细）—— 对称残差在角点处
        /// 取极小，可纠正 cornerSubPix 在模糊下的系统偏差。</para>
        /// </summary>
        private double[] RefineCorner(byte[] gray, int width, int height, double[] p)
        {
            // 第一步：cornerSubPix 粗收敛
            double cx = p[0], cy = p[1];
            int win = 2;

            for (int iter = 0; iter < 5; iter++)
            {
                double sxx = 0, sxy = 0, syy = 0;
                double bx = 0, by = 0;

                for (int dy = -win; dy <= win; dy++)
                {
                    for (int dx = -win; dx <= win; dx++)
                    {
                        double x = cx + dx, y = cy + dy;
                        double gx = GradientX(gray, width, height, x, y);
                        double gy = GradientY(gray, width, height, x, y);
                        if (double.IsNaN(gx) || double.IsNaN(gy)) continue;

                        sxx += gx * gx;
                        sxy += gx * gy;
                        syy += gy * gy;

                        double rx = x - cx, ry = y - cy;
                        bx += (gx * rx + gy * ry) * gx;
                        by += (gx * rx + gy * ry) * gy;
                    }
                }

                double det = sxx * syy - sxy * sxy;
                if (Math.Abs(det) < 1e-20) break;

                double dispX = (syy * bx - sxy * by) / det;
                double dispY = (sxx * by - sxy * bx) / det;

                if (Math.Sqrt(dispX * dispX + dispY * dispY) > SubpixelMaxShift)
                {
                    double s = SubpixelMaxShift / Math.Sqrt(dispX * dispX + dispY * dispY);
                    dispX *= s; dispY *= s;
                }

                cx += dispX; cy += dispY;

                if (Math.Sqrt(dispX * dispX + dispY * dispY) < 1e-4) break;
            }

            // 第二步：对称残差精修（坐标下降）
            double[] best = new[] { cx, cy };
            double bestE = SymmetryResidual(gray, width, height, best);
            if (double.IsNaN(bestE)) return best;

            double step = 0.25;
            double[][] dirs =
            {
                new[] { 1.0, 0.0 }, new[] { 0.0, 1.0 },
                new[] { 0.7071, 0.7071 }, new[] { 0.7071, -0.7071 }
            };

            for (int iter = 0; iter < 30 && step > 0.005; iter++)
            {
                bool improved = false;
                foreach (var dir in dirs)
                {
                    var cand = new[] { best[0] + dir[0] * step, best[1] + dir[1] * step };
                    if (Dist(cand, p) > SubpixelMaxShift) continue;

                    double e = SymmetryResidual(gray, width, height, cand);
                    if (double.IsNaN(e)) continue;
                    if (e < bestE) { bestE = e; best = cand; improved = true; }
                }
                if (!improved) step *= 0.5;
            }
            return best;
        }

        /// <summary>180° 对称残差（4 组相对方向）。</summary>
        private double SymmetryResidual(byte[] gray, int width, int height, double[] p)
        {
            double r = SubpixelRadius;
            double spread = Math.Max(1.0, r * 0.3);
            double e = 0;

            for (int i = 0; i < 4; i++)
            {
                double a = i * Math.PI / 4.0;
                double dx = Math.Cos(a), dy = Math.Sin(a);
                double nx = -dy, ny = dx;

                double vp, vm;
                if (!SampleSymmetric(gray, width, height, p, r, spread, dx, dy, nx, ny, out vp, out vm))
                    return double.NaN;

                double d = vp - vm;
                e += d * d;
            }
            return e;
        }

        /// <summary>x 方向梯度（中心差分 + 双线性插值）。</summary>
        private static double GradientX(byte[] gray, int width, int height, double x, double y)
        {
            double vp = SampleBilinear(gray, width, height, x + 1.0, y);
            double vm = SampleBilinear(gray, width, height, x - 1.0, y);
            if (double.IsNaN(vp) || double.IsNaN(vm)) return double.NaN;
            return vp - vm;
        }

        /// <summary>y 方向梯度（中心差分 + 双线性插值）。</summary>
        private static double GradientY(byte[] gray, int width, int height, double x, double y)
        {
            double vp = SampleBilinear(gray, width, height, x, y + 1.0);
            double vm = SampleBilinear(gray, width, height, x, y - 1.0);
            if (double.IsNaN(vp) || double.IsNaN(vm)) return double.NaN;
            return vp - vm;
        }

        private static double Dist(double[] a, double[] b)
        {
            double dx = a[0] - b[0], dy = a[1] - b[1];
            return Math.Sqrt(dx * dx + dy * dy);
        }

        /// <summary>双线性采样（越界返回 NaN 表示无效）。</summary>
        private static double SampleBilinear(byte[] gray, int width, int height, double x, double y)
        {
            if (x < 0 || y < 0 || x >= width - 1 || y >= height - 1) return double.NaN;
            int x0 = (int)x, y0 = (int)y;
            double fx = x - x0, fy = y - y0;

            double v00 = gray[y0 * width + x0];
            double v10 = gray[y0 * width + x0 + 1];
            double v01 = gray[(y0 + 1) * width + x0];
            double v11 = gray[(y0 + 1) * width + x0 + 1];

            return v00 * (1 - fx) * (1 - fy) + v10 * fx * (1 - fy)
                 + v01 * (1 - fx) * fy + v11 * fx * fy;
        }

        // ────────────────────────────────────────────────────────────
        // 工具
        // ────────────────────────────────────────────────────────────
        /// <summary>BGR8 → 灰度（ITU-R BT.601 加权）。</summary>
        public static byte[] ToGray(byte[] bgr, int width, int height)
        {
            var g = new byte[width * height];
            int need = width * height * 3;
            if (bgr == null || bgr.Length < need)
            {
                if (bgr != null)
                    for (int i = 0; i < g.Length && i < bgr.Length; i++) g[i] = bgr[i];
                return g;
            }
            for (int i = 0, j = 0; i < g.Length; i++, j += 3)
            {
                int b = bgr[j], gg = bgr[j + 1], r = bgr[j + 2];
                g[i] = (byte)((r * 77 + gg * 150 + b * 29) >> 8);
            }
            return g;
        }
    }
}
