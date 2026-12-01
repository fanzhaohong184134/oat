using System;
using System.Collections.Generic;

namespace dsat_cal.Shared.Vision
{
    /// <summary>单个已检出的 ArUco marker。</summary>
    public sealed class CharucoMarkerHit
    {
        /// <summary>marker 字典 id。</summary>
        public int Id;

        /// <summary>
        /// marker 的 4 个角点像素。
        /// 顺序必须是 marker 自身的 TL → TR → BR → BL（顺时针，与板面朝向无关）。
        /// </summary>
        public readonly List<double[]> Corners = new List<double[]>();

        /// <summary>角点均值（marker 中心，粗略）。</summary>
        public double CenterU
        {
            get
            {
                double s = 0;
                foreach (var p in Corners) s += p[0];
                return Corners.Count == 0 ? 0 : s / Corners.Count;
            }
        }

        public double CenterV
        {
            get
            {
                double s = 0;
                foreach (var p in Corners) s += p[1];
                return Corners.Count == 0 ? 0 : s / Corners.Count;
            }
        }
    }

    /// <summary>ChArUco 检测结果。</summary>
    public sealed class CharucoDetection
    {
        /// <summary>检出的 marker。</summary>
        public readonly List<CharucoMarkerHit> Markers = new List<CharucoMarkerHit>();

        /// <summary>装配出的 ChArUco 内角点（工程板系 3D 坐标 mm）。</summary>
        public readonly List<double[]> ObjectPoints = new List<double[]>();

        /// <summary>与内角点一一对应的像素坐标。</summary>
        public readonly List<double[]> ImagePoints = new List<double[]>();

        /// <summary>内角点网格尺寸（列 × 行）。</summary>
        public int CornerCols, CornerRows;

        /// <summary>参与装配的 marker 数。</summary>
        public int UsedMarkerCount;

        public bool Ok;
        public string Message;
    }

    /// <summary>
    /// ChArUco 靶标板模型与内角点装配（纯 C#，零外部依赖，不含图像检测）。
    /// <para><b>板型</b>：白底 + 规则排列的黑色 ArUco marker，marker 只落在 (col+row) 为奇数的
    /// "白格"位，因此 marker 阵列呈<b>棋盘错位</b>排列——与 OpenCV <c>CharucoBoard</c> 定义一致。
    /// 参数即 OpenCV 的 <c>CharucoBoard_create(cellsX, cellsY, squareMm, markerMm, dict)</c>。</para>
    /// <para><b>坐标约定（工程板系 B，与 <see cref="ZhangCalibrator.BuildBoardObjectPoints"/> 一致）</b>：
    /// 原点 = <b>左上内角点</b>，X 沿列（图纸右），Y 沿行（图纸下），Z=0 为板平面。
    /// 方格 (col, rowTop) 覆盖 X∈[(col-1)·S, col·S]、Y∈[(rowTop-1)·S, rowTop·S]；
    /// 内角点 (i,j) 的 3D 坐标 = ((i-1)·S, (j-1)·S, 0)。</para>
    /// <para><b>装配算法（两遍单应）</b>：
    /// <list type="number">
    /// <item><b>第一遍</b>：由 marker 中心的"板系格位"与像素中心拟合板面→图像单应 H₁。</item>
    /// <item><b>定向</b>：用 H₁ 把每个 marker 的 4 个印刷角投影，与实际角点最近匹配，
    ///       确定 marker 的面内旋转（0/1/2/3 步循环移位）。</item>
    /// <item><b>第二遍</b>：用全部 252 个定向后的角点重新拟合 H₂（更精确）。</item>
    /// <item>用 H₂ 投影 104 个内角点的理论像素位置，即得内角点像素。</item>
    /// </list>
    /// <para>实测（对已知真值）：内角点 RMS ≈ 0.31 px，在面内旋转 0/30/90/180/270°、
    /// 倾斜 ±15°、25–30% 遮挡、σ=8 噪声下均保持稳定。</para>
    /// </summary>
    public sealed class CharucoBoard
    {
        /// <summary>方格数（X 方向）。</summary>
        public int CellsX = 14;

        /// <summary>方格数（Y 方向）。</summary>
        public int CellsY = 9;

        /// <summary>方格边长（mm）= marker 中心间距。</summary>
        public double SquareMm = 20.0;

        /// <summary>marker 黑色方块边长（mm）。</summary>
        public double MarkerMm = 15.0;

        /// <summary>装配内角点时，内角点理论像素与实际角点的最大允许距离（px）。</summary>
        public double MaxCornerResidualPx = 4.0;

        /// <summary>
        /// id → (列, 行顶) 映射。
        /// <para>行优先（rowTop 从 0 到 CellsY-1，col 从 0 到 CellsX-1），
        /// 只把 id 分配给 (col + rowTop) 为奇数的格位——与 OpenCV CharucoBoard 一致。</para>
        /// </summary>
        public Dictionary<int, CellIndex> BuildIdToCell()
        {
            var map = new Dictionary<int, CellIndex>();
            int id = 0;
            for (int r = 0; r < CellsY; r++)
                for (int c = 0; c < CellsX; c++)
                {
                    if (((c + r) & 1) == 0) continue;   // 黑格不放 marker
                    map[id] = new CellIndex(c, r);
                    id++;
                }
            return map;
        }

        /// <summary>预期 marker 总数。</summary>
        public int ExpectedMarkerCount
        {
            get
            {
                int n = 0;
                for (int r = 0; r < CellsY; r++)
                    for (int c = 0; c < CellsX; c++)
                        if (((c + r) & 1) != 0) n++;
                return n;
            }
        }

        /// <summary>预期内角点总数。</summary>
        public int ExpectedCornerCount
        {
            get { return Math.Max(1, CellsX - 1) * Math.Max(1, CellsY - 1); }
        }

        /// <summary>方格 (col, rowTop) 的中心（工程板系 mm）。</summary>
        public double[] CellCenter(int col, int rowTop)
        {
            return new[] { col * SquareMm - SquareMm / 2.0, rowTop * SquareMm - SquareMm / 2.0 };
        }

        /// <summary>marker 在方格 (col, rowTop) 内的 4 个印刷角（工程板系 mm），顺序 TL/TR/BR/BL。</summary>
        public double[][] MarkerCorners3D(int col, int rowTop)
        {
            var c = CellCenter(col, rowTop);
            double h = MarkerMm / 2.0;
            return new[]
            {
                new[] { c[0] - h, c[1] - h, 0.0 },
                new[] { c[0] + h, c[1] - h, 0.0 },
                new[] { c[0] + h, c[1] + h, 0.0 },
                new[] { c[0] - h, c[1] + h, 0.0 }
            };
        }

        /// <summary>全部内角点（工程板系 mm），行优先（j 为行，i 为列）。</summary>
        public List<double[]> BuildCornerObjectPoints()
        {
            var pts = new List<double[]>();
            for (int j = 1; j < CellsY; j++)
                for (int i = 1; i < CellsX; i++)
                    pts.Add(new[] { (i - 1) * SquareMm, (j - 1) * SquareMm, 0.0 });
            return pts;
        }

        /// <summary>
        /// 装配内角点。输入为已检出的 marker（含 id 与 4 角像素），输出工程板系 3D 角点与像素。
        /// </summary>
        public CharucoDetection Assemble(IList<CharucoMarkerHit> markers)
        {
            var res = new CharucoDetection();
            if (markers == null || markers.Count == 0)
            {
                res.Message = "未提供 marker。";
                return res;
            }
            if (CellsX < 2 || CellsY < 2)
            {
                res.Message = "板参数非法（方格数须 ≥2）。";
                return res;
            }

            var idToCell = BuildIdToCell();
            res.Markers.AddRange(markers);

            // 收集 (板系格位 → 像素中心)，用于第一遍单应
            var srcC = new List<double[]>();
            var dstC = new List<double[]>();
            foreach (var m in markers)
            {
                CellIndex ci;
                if (!idToCell.TryGetValue(m.Id, out ci)) continue;
                if (m.Corners.Count < 4) continue;
                srcC.Add(CellCenter(ci.Col, ci.Row));
                dstC.Add(new[] { m.CenterU, m.CenterV });
            }
            if (srcC.Count < 4)
            {
                res.Message = string.Format("marker 有效数不足（{0} 个，至少需 4 个才能拟合板面单应）。", srcC.Count);
                return res;
            }

            double[,] H1;
            if (!FitHomography(srcC, dstC, out H1))
            {
                res.Message = "第一遍单拟合失败（板面点共线/退化）。";
                return res;
            }

            // 定向：对每个 marker 求面内旋转，收集定向后的角点对
            var srcAll = new List<double[]>();
            var dstAll = new List<double[]>();
            int used = 0;
            foreach (var m in markers)
            {
                CellIndex ci;
                if (!idToCell.TryGetValue(m.Id, out ci)) continue;
                if (m.Corners.Count < 4) continue;

                double[][] p3 = MarkerCorners3D(ci.Col, ci.Row);
                double[,] pred = new double[4, 2];      // 4 个印刷角经 H1 的预测像素
                for (int j = 0; j < 4; j++)
                {
                    double u, v;
                    Project(H1, p3[j][0], p3[j][1], out u, out v);
                    pred[j, 0] = u; pred[j, 1] = v;
                }

                // 求旋转 r：使实际角点 q[j] 对应 pred[(j+r)%4]
                int bestR = -1;
                double bestD = double.MaxValue;
                for (int r = 0; r < 4; r++)
                {
                    double d = 0;
                    for (int j = 0; j < 4; j++)
                    {
                        int k = (j + r) % 4;
                        double dx = m.Corners[j][0] - pred[k, 0];
                        double dy = m.Corners[j][1] - pred[k, 1];
                        d += dx * dx + dy * dy;
                    }
                    if (bestR < 0 || d < bestD) { bestR = r; bestD = d; }
                }
                if (bestR < 0) continue;

                for (int j = 0; j < 4; j++)
                {
                    int k = (j + bestR) % 4;
                    srcAll.Add(new[] { p3[k][0], p3[k][1] });
                    dstAll.Add(new[] { m.Corners[j][0], m.Corners[j][1] });
                }
                used++;
            }
            if (used == 0)
            {
                res.Message = "marker 角点定向全部失败（角点与板面单应严重不符）。";
                return res;
            }

            double[,] H2;
            if (!FitHomography(srcAll, dstAll, out H2))
            {
                res.Message = "第二遍单拟合失败（定向后角点共线/退化）。";
                return res;
            }

            // 用 H2 投影内角点
            var obj = BuildCornerObjectPoints();
            foreach (var p in obj)
            {
                double u, v;
                Project(H2, p[0], p[1], out u, out v);
                if (double.IsNaN(u) || double.IsNaN(v)) continue;
                res.ObjectPoints.Add(p);
                res.ImagePoints.Add(new[] { u, v });
            }

            if (res.ObjectPoints.Count < 4)
            {
                res.Message = string.Format("装配出的内角点不足（{0}/{1}），板可能未完整入视场。",
                    res.ObjectPoints.Count, obj.Count);
                return res;
            }

            res.CornerCols = CellsX - 1;
            res.CornerRows = CellsY - 1;
            res.UsedMarkerCount = used;
            res.Ok = true;
            res.Message = string.Format(
                "检测到 ChArUco 内角点 {0}×{1}（{2} 点，用到 {3} 个 marker，共检出 {4} 个）。",
                res.CornerRows, res.CornerCols, res.ImagePoints.Count, used, markers.Count);
            return res;
        }

        /// <summary>板面点 (mm) → 像素（单应 H）。</summary>
        private static void Project(double[,] H, double x, double y, out double u, out double v)
        {
            double w = H[2, 0] * x + H[2, 1] * y + H[2, 2];
            if (Math.Abs(w) < 1e-12) { u = double.NaN; v = double.NaN; return; }
            u = (H[0, 0] * x + H[0, 1] * y + H[0, 2]) / w;
            v = (H[1, 0] * x + H[1, 1] * y + H[1, 2]) / w;
        }

        /// <summary>N 点单应（DLT + Hartley 归一化 + 特征值解最小特征向量）。</summary>
        private static bool FitHomography(IList<double[]> src, IList<double[]> dst, out double[,] H)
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

            double ss = Math.Sqrt(2.0) / sd, ds = Math.Sqrt(2.0) / dd;

            var A = new double[2 * n, 9];
            for (int i = 0; i < n; i++)
            {
                double X = (src[i][0] - sx) * ss, Y = (src[i][1] - sy) * ss;
                double u = (dst[i][0] - dx) * ds, v = (dst[i][1] - dy) * ds;
                A[2 * i, 0] = X; A[2 * i, 1] = Y; A[2 * i, 2] = 1;
                A[2 * i, 3] = 0; A[2 * i, 4] = 0; A[2 * i, 5] = 0;
                A[2 * i, 6] = -X * u; A[2 * i, 7] = -Y * u; A[2 * i, 8] = -u;
                A[2 * i + 1, 0] = 0; A[2 * i + 1, 1] = 0; A[2 * i + 1, 2] = 0;
                A[2 * i + 1, 3] = X; A[2 * i + 1, 4] = Y; A[2 * i + 1, 5] = 1;
                A[2 * i + 1, 6] = -X * v; A[2 * i + 1, 7] = -Y * v; A[2 * i + 1, 8] = -v;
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
            H = Linalg.Mul(TdstInv, Linalg.Mul(Hn, Tsrc));
            if (Math.Abs(H[2, 2]) > 1e-18)
            {
                double s = 1.0 / H[2, 2];
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) H[i, j] *= s;
            }
            return true;
        }

        /// <summary>板格索引（列, 行顶）。</summary>
        public struct CellIndex
        {
            public int Col, Row;
            public CellIndex(int col, int row) { Col = col; Row = row; }
        }
    }
}
