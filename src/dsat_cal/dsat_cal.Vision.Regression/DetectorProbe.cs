using System;
using System.Collections.Generic;
using dsat_cal.Shared.Vision;

namespace dsat_cal.Vision.Regression
{
    /// <summary>临时诊断：检测网格与真值的方向变体对应关系 + 标定退化定位。</summary>
    internal static class DetectorProbe
    {
        public static void Run()
        {
            const int cellsX = 10, cellsY = 7;
            const int cols = cellsX - 1, rows = cellsY - 1;
            const double squareMm = 20.0;
            const int W = 900, H = 700;

            var trueK = new CameraIntrinsics
            {
                Fx = 1000, Fy = 1005, Cx = W / 2.0 - 12.0, Cy = H / 2.0 + 8.0,
                ImageWidth = W, ImageHeight = H
            };

            var det = new ChessboardDetector { ExpectedCols = cols, ExpectedRows = rows };
            var rnd = new Random(555);

            var allGrids = new List<List<List<double[]>>>();
            var allPhases = new List<int>();

            Console.WriteLine("每张图：检测网格与真值的最优方向变体");
            for (int i = 0; i < 15; i++)
            {
                double ax = (rnd.NextDouble() - 0.5) * 0.45;
                double ay = (rnd.NextDouble() - 0.5) * 0.45;
                double az = (rnd.NextDouble() - 0.5) * 0.45;
                double inPlane = (rnd.NextDouble() - 0.5) * 0.85;
                double dist = 420.0 + rnd.NextDouble() * 300.0;
                double tx = (rnd.NextDouble() - 0.5) * 120.0;
                double ty = (rnd.NextDouble() - 0.5) * 90.0;

                var R = Linalg.Mul(
                    CameraModel.Rodrigues(new[] { ax, ay, az }),
                    CameraModel.Rodrigues(new[] { 0, 0, inPlane }));
                var t = new[] { tx, ty, dist };

                var gray = new byte[W * H];
                List<double[]> junctions;
                SynthBoard.Render(gray, W, H, cellsX, cellsY, squareMm, trueK, R, t, out junctions);

                ChessboardDetector.DebugLattice = true;
                var d = det.Detect(gray, W, H);
                ChessboardDetector.DebugLattice = false;
                if (!d.Ok) { Console.WriteLine("  图{0}: 检测失败", i + 1); continue; }

                allGrids.Add(d.Grid);
                allPhases.Add(d.BoardPhase);

                var truthGrid = new List<List<double[]>>();
                for (int r = 0; r < rows; r++)
                {
                    var row = new List<double[]>();
                    for (int c = 0; c < cols; c++) row.Add(junctions[r * cols + c]);
                    truthGrid.Add(row);
                }

                int bestV = -1, bestDr = 0, bestDc = 0;
                double bestErr = double.MaxValue;

                for (int v = 0; v < 8; v++)
                {
                    var g = Transform(d.Grid, v);
                    for (int dr = -2; dr <= 2; dr++)
                    {
                        for (int dc = -2; dc <= 2; dc++)
                        {
                            double err = 0;
                            int n = 0;
                            for (int r = 0; r < rows && r < g.Count; r++)
                            {
                                int tr = r + dr;
                                if (tr < 0 || tr >= truthGrid.Count) continue;
                                for (int c = 0; c < cols && c < g[r].Count; c++)
                                {
                                    int tc = c + dc;
                                    if (tc < 0 || tc >= truthGrid[0].Count) continue;
                                    double dx = g[r][c][0] - truthGrid[tr][tc][0];
                                    double dy = g[r][c][1] - truthGrid[tr][tc][1];
                                    err += dx * dx + dy * dy;
                                    n++;
                                }
                            }
                            if (n == 0) continue;
                            err = Math.Sqrt(err / n);
                            if (err < bestErr) { bestErr = err; bestV = v; bestDr = dr; bestDc = dc; }
                        }
                    }
                }

                Console.WriteLine("  图{0}: 变体={1} 偏移=({2},{3}) 误差={4:F2}px  面内={5:F1}° 距离={6:F0} 相位={7} 残差={8:F2} 候选(H{9}/S{10}/R{11}/B{12})",
                    i + 1, bestV, bestDr, bestDc, bestErr, inPlane * 180.0 / Math.PI, dist, d.BoardPhase,
                    d.LatticeResidualPx, d.CandidateCount, d.SaddleCount, d.RingCount, d.BinaryCount);

                var g0 = d.Grid;
                double minx = double.MaxValue, maxx = double.MinValue, miny = double.MaxValue, maxy = double.MinValue;
                for (int r = 0; r < g0.Count; r++)
                    for (int c = 0; c < g0[r].Count; c++)
                    {
                        minx = Math.Min(minx, g0[r][c][0]); maxx = Math.Max(maxx, g0[r][c][0]);
                        miny = Math.Min(miny, g0[r][c][1]); maxy = Math.Max(maxy, g0[r][c][1]);
                    }
                Console.WriteLine("        检测网格包围盒: x[{0:F0},{1:F0}] y[{2:F0},{3:F0}]  (行距{4:F1} 列距{5:F1})",
                    minx, maxx, miny, maxy, (maxy - miny) / (rows - 1), (maxx - minx) / (cols - 1));
                Console.WriteLine("        真值(J)包围盒:   x[{0:F0},{1:F0}] y[{2:F0},{3:F0}]  (行距{4:F1} 列距{5:F1})",
                    MinX(junctions), MaxX(junctions), MinY(junctions), MaxY(junctions),
                    (MaxY(junctions) - MinY(junctions)) / (rows - 1), (MaxX(junctions) - MinX(junctions)) / (cols - 1));

                Console.WriteLine("        检测四角: (0,0)=({0:F0},{1:F0}) (0,{2})=({3:F0},{4:F0}) ({5},0)=({6:F0},{7:F0}) ({5},{2})=({8:F0},{9:F0})",
                    g0[0][0][0], g0[0][0][1], cols - 1, g0[0][cols - 1][0], g0[0][cols - 1][1], rows - 1,
                    g0[rows - 1][0][0], g0[rows - 1][0][1], g0[rows - 1][cols - 1][0], g0[rows - 1][cols - 1][1]);
                Console.WriteLine("        真值四角: (0,0)=({0:F0},{1:F0}) (0,{2})=({3:F0},{4:F0}) ({5},0)=({6:F0},{7:F0}) ({5},{2})=({8:F0},{9:F0})",
                    truthGrid[0][0][0], truthGrid[0][0][1], cols - 1, truthGrid[0][cols - 1][0], truthGrid[0][cols - 1][1], rows - 1,
                    truthGrid[rows - 1][0][0], truthGrid[rows - 1][0][1], truthGrid[rows - 1][cols - 1][0], truthGrid[rows - 1][cols - 1][1]);
            }

            // ── 标定退化定位 ──────────────────────────────────────
            Console.WriteLine();
            Console.WriteLine("— 标定实验 —");
            var board = ZhangCalibrator.BuildBoardObjectPoints(cols, rows, squareMm);
            var cal = new ZhangCalibrator();

            TryCalibrate("全部 15 张（原始朝向）", allGrids, null, board, cal, W, H);

            // 排除可疑图（3 = 图8，12 = 图13，0-based）
            var subset = new List<List<List<double[]>>>();
            for (int i = 0; i < allGrids.Count; i++)
                if (i != 7 && i != 12) subset.Add(allGrids[i]);
            TryCalibrate("排除 图8/图13（13 张）", subset, null, board, cal, W, H);

            TryCalibrate("仅 图8", new List<List<List<double[]>>> { allGrids[7] }, null, board, cal, W, H);
            TryCalibrate("仅 图13", new List<List<List<double[]>>> { allGrids[12] }, null, board, cal, W, H);
        }

        private static void TryCalibrate(string label, List<List<List<double[]>>> grids, List<int> phases,
                                         IList<double[]> board, ZhangCalibrator cal, int W, int H)
        {
            var flat = new List<IList<double[]>>();
            foreach (var g in grids)
            {
                var f = new List<double[]>();
                for (int r = 0; r < g.Count; r++) f.AddRange(g[r]);
                flat.Add(f);
            }
            var obj = new List<IList<double[]>>();
            for (int i = 0; i < grids.Count; i++) obj.Add(board);

            int[] variants;
            CalibrationResult res;
            if (phases != null)
                res = cal.CalibrateBoardAuto(grids, phases, board.Count > 0 ? 9 : 9, 6, 20.0, W, H, out variants);
            else
            {
                res = cal.Calibrate(obj, flat, W, H);
                variants = null;
            }

            Console.WriteLine("  [{0}] Ok={1}  {2}", label, res.Ok, res.Message);
            if (res.Ok)
                Console.WriteLine("        fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2} RMS={4:F4}",
                    res.Intrinsics.Fx, res.Intrinsics.Fy, res.Intrinsics.Cx, res.Intrinsics.Cy, res.ReprojRms);
            else if (!string.IsNullOrEmpty(res.Diagnostics))
                Console.WriteLine("        {0}", res.Diagnostics.Replace("\r\n", " | "));
        }

        private static double MinX(List<double[]> p) { double m = double.MaxValue; foreach (var q in p) m = Math.Min(m, q[0]); return m; }
        private static double MaxX(List<double[]> p) { double m = double.MinValue; foreach (var q in p) m = Math.Max(m, q[0]); return m; }
        private static double MinY(List<double[]> p) { double m = double.MaxValue; foreach (var q in p) m = Math.Min(m, q[1]); return m; }
        private static double MaxY(List<double[]> p) { double m = double.MinValue; foreach (var q in p) m = Math.Max(m, q[1]); return m; }

        private static List<List<double[]>> Transform(List<List<double[]>> grid, int variant)
        {
            int nR = grid.Count;
            int nC = grid[0].Count;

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
    }
}
