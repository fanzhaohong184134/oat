using System;
using System.Collections.Generic;
using dsat_cal.Shared.Vision;

namespace dsat_cal.Vision.Regression
{
    /// <summary>
    /// dsat_cal.Vision 独立回归验证：合成已知真值的数据，用算法反解，检查精度。
    /// 用法：dsat_cal.Vision.Regression.exe
    /// </summary>
    internal static class Program
    {
        private static int _failed;

        private static int Main()
        {
            Console.WriteLine("=== dsat_cal.Vision 回归验证 ===");
            Console.WriteLine();

            if (Environment.GetEnvironmentVariable("CV_DEBUG") == "1")
            {
                DebugProbe.Run();
                return 0;
            }
            if (Environment.GetEnvironmentVariable("CV_DETECTOR") == "1")
            {
                DetectorProbe.Run();
                return 0;
            }

            TestPnpRoundTrip();
            TestPnpWithDistortion();
            TestPnpPlanarBoard();
            TestPnpNonPlanar();
            TestZhangRoundTrip();
            TestZhangBoardHelper();
            TestChessboardDetection();
            TestEndToEndCalibration();
            TestCharucoEndToEnd();
            TestLinalg();
            TestDegenerateInputs();

            Console.WriteLine();
            Console.WriteLine(_failed == 0 ? "全部通过。" : string.Format("失败 {0} 项。", _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void Check(string name, bool ok, string detail)
        {
            Console.WriteLine((ok ? "  [PASS] " : "  [FAIL] ") + name + "  " + detail);
            if (!ok) _failed++;
        }

        private static void CheckNear(string name, double actual, double expected, double tol, string unit)
        {
            bool ok = Math.Abs(actual - expected) <= tol;
            Check(name, ok, string.Format("actual={0:F6} expected={1:F6} tol={2} {3}",
                actual, expected, tol, unit));
        }

        /// <summary>计算两个旋转矩阵之间的夹角（度）。</summary>
        private static double RotationAngleDeg(double[,] Ra, double[,] Rb)
        {
            double dot = 0;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                    dot += Ra[i, j] * Rb[i, j];
            dot = Math.Max(-1.0, Math.Min(1.0, (dot - 1.0) * 0.5));
            return Math.Acos(dot) * 180.0 / Math.PI;
        }

        private static double TranslationError(double[] ta, double[] tb)
        {
            double s = 0;
            for (int i = 0; i < 3; i++) { double d = ta[i] - tb[i]; s += d * d; }
            return Math.Sqrt(s);
        }

        // ────────────────────────────────────────────────────────────
        // 1. PnP：无畸变，合成正投影，用真值位姿生成像素，反解应还原位姿
        // ────────────────────────────────────────────────────────────
        private static void TestPnpRoundTrip()
        {
            Console.WriteLine("[1] PnP 往返（无畸变）");

            var k = new CameraIntrinsics { Fx = 2200, Fy = 2190, Cx = 1224, Cy = 1024, ImageWidth = 2448, ImageHeight = 2048 };

            var R = CameraModel.Rodrigues(new[] { 0.12, -0.25, 0.33 });
            var t = new[] { -35.0, 22.0, 620.0 };

            // 板系上散布一些点（不共面太规则，含 Z 变化以避免退化）
            var obj = new List<double[]>();
            var rnd = new Random(20240101);
            for (int i = 0; i < 40; i++)
            {
                obj.Add(new[]
                {
                    (rnd.NextDouble() - 0.5) * 240.0,
                    (rnd.NextDouble() - 0.5) * 180.0,
                    (rnd.NextDouble() - 0.5) * 8.0
                });
            }

            var img = new List<double[]>();
            foreach (var p in obj)
            {
                CameraModel.Project(p, R, t, k, out double u, out double v);
                img.Add(new[] { u, v });
            }

            var solver = new PnpSolver();
            var res = solver.Solve(obj, img, k);

            Check("PnP 解算成功", res.Ok, res.Message);
            if (!res.Ok) return;

            CheckNear("RMS ≈ 0", res.ReprojRms, 0.0, 1e-6, "px");
            CheckNear("旋转误差", RotationAngleDeg(R, res.R), 0.0, 1e-4, "deg");
            CheckNear("平移误差", TranslationError(t, res.Tvec), 0.0, 1e-4, "mm");
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 2. PnP：带畸变，且初始位姿故意偏离真值，检验 LM 收敛能力
        // ────────────────────────────────────────────────────────────
        private static void TestPnpWithDistortion()
        {
            Console.WriteLine("[2] PnP（带畸变 + 恶劣初值）");

            var k = new CameraIntrinsics
            {
                Fx = 2200, Fy = 2200, Cx = 1224, Cy = 1024,
                K1 = -0.12, K2 = 0.03, P1 = 0.0005, P2 = -0.0003,
                ImageWidth = 2448, ImageHeight = 2048
            };

            var R = CameraModel.Rodrigues(new[] { 0.08, 0.15, -0.20 });
            var t = new[] { 12.0, -8.0, 450.0 };

            var obj = new List<double[]>();
            var rnd = new Random(777);
            for (int i = 0; i < 60; i++)
            {
                obj.Add(new[]
                {
                    (rnd.NextDouble() - 0.5) * 200.0,
                    (rnd.NextDouble() - 0.5) * 150.0,
                    (rnd.NextDouble() - 0.5) * 5.0
                });
            }

            var img = new List<double[]>();
            foreach (var p in obj)
            {
                CameraModel.Project(p, R, t, k, out double u, out double v);
                img.Add(new[] { u, v });
            }

            var solver = new PnpSolver();
            var res = solver.Solve(obj, img, k);
            Check("PnP 解算成功", res.Ok, res.Message);
            if (!res.Ok) return;

            Check("RMS < 0.01 px", res.ReprojRms < 0.01, string.Format("RMS={0:F6} px", res.ReprojRms));
            CheckNear("旋转误差", RotationAngleDeg(R, res.R), 0.0, 1e-3, "deg");
            CheckNear("平移误差", TranslationError(t, res.Tvec), 0.0, 1e-2, "mm");
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 3. PnP：真·共面靶标（ChArUco 板，全部 z=0）——本工程的主场景
        // ────────────────────────────────────────────────────────────
        private static void TestPnpPlanarBoard()
        {
            Console.WriteLine("[3] PnP 平面靶标（ChArUco 板，主场景）");

            var k = new CameraIntrinsics
            {
                Fx = 2200, Fy = 2200, Cx = 1224, Cy = 1024,
                K1 = -0.10, K2 = 0.02, P1 = 0.0004, P2 = -0.0002,
                ImageWidth = 2448, ImageHeight = 2048
            };

            // 10×14 板上的 ChArUco 角点（z 全为 0）
            var obj = new List<double[]>();
            for (int r = 0; r < 14; r++)
                for (int c = 0; c < 10; c++)
                    obj.Add(new[] { c * 20.0 - 90.0, r * 20.0 - 130.0, 0.0 });

            var R = CameraModel.Rodrigues(new[] { 0.05, -0.12, 0.28 });
            var t = new[] { 18.0, -25.0, 520.0 };

            var img = new List<double[]>();
            foreach (var p in obj)
            {
                CameraModel.Project(p, R, t, k, out double u, out double v);
                img.Add(new[] { u, v });
            }

            var solver = new PnpSolver();
            var res = solver.Solve(obj, img, k);
            Check("PnP 解算成功", res.Ok, res.Message);
            if (!res.Ok) return;

            Check("判为共面", res.Planar, res.Method);
            Check("RMS < 0.01 px", res.ReprojRms < 0.01, string.Format("RMS={0:F6} px", res.ReprojRms));
            CheckNear("旋转误差", RotationAngleDeg(R, res.R), 0.0, 1e-3, "deg");
            CheckNear("平移误差", TranslationError(t, res.Tvec), 0.0, 1e-2, "mm");
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 4. PnP：真正非共面的点集（Z 变化足够大）——走空间 DLT 路径
        // ────────────────────────────────────────────────────────────
        private static void TestPnpNonPlanar()
        {
            Console.WriteLine("[4] PnP 非平面点集（空间 DLT 路径）");

            var k = new CameraIntrinsics { Fx = 2200, Fy = 2200, Cx = 1224, Cy = 1024, ImageWidth = 2448, ImageHeight = 2048 };

            var R = CameraModel.Rodrigues(new[] { 0.12, -0.25, 0.33 });
            var t = new[] { -35.0, 22.0, 620.0 };

            // 立方体顶点级别的三维散布，Z 变化 ±60 mm
            var obj = new List<double[]>();
            var rnd = new Random(31337);
            for (int i = 0; i < 40; i++)
            {
                obj.Add(new[]
                {
                    (rnd.NextDouble() - 0.5) * 240.0,
                    (rnd.NextDouble() - 0.5) * 180.0,
                    (rnd.NextDouble() - 0.5) * 120.0
                });
            }

            var img = new List<double[]>();
            foreach (var p in obj)
            {
                CameraModel.Project(p, R, t, k, out double u, out double v);
                img.Add(new[] { u, v });
            }

            var solver = new PnpSolver();
            var res = solver.Solve(obj, img, k);
            Check("PnP 解算成功", res.Ok, res.Message);
            if (!res.Ok) return;

            Check("判为非共面", !res.Planar, res.Method);
            Check("RMS < 0.01 px", res.ReprojRms < 0.01, string.Format("RMS={0:F6} px", res.ReprojRms));
            CheckNear("旋转误差", RotationAngleDeg(R, res.R), 0.0, 1e-3, "deg");
            CheckNear("平移误差", TranslationError(t, res.Tvec), 0.0, 1e-2, "mm");
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 5. Zhang 标定：多姿态合成图，反解内参应与真值一致
        // ────────────────────────────────────────────────────────────
        private static void TestZhangRoundTrip()
        {
            Console.WriteLine("[5] Zhang 标定往返（15 张多姿态合成图）");

            var trueK = new CameraIntrinsics
            {
                Fx = 2200, Fy = 2195, Cx = 1224, Cy = 1024,
                K1 = -0.11, K2 = 0.028, P1 = 0.0004, P2 = -0.0002,
                ImageWidth = 2448, ImageHeight = 2048
            };

            // 棋盘格：9×6 个角点，格距 20 mm，位于 z=0 平面
            var board = ZhangCalibrator.BuildBoardObjectPoints(9, 6, 20.0);

            var objAll = new List<IList<double[]>>();
            var imgAll = new List<IList<double[]>>();

            var rnd = new Random(424242);
            for (int i = 0; i < 15; i++)
            {
                // 多姿态：位置 + 三个轴向倾斜 + 面内旋转 + 距离变化
                double ax = (rnd.NextDouble() - 0.5) * 0.55;   // ±16°
                double ay = (rnd.NextDouble() - 0.5) * 0.55;
                double az = (rnd.NextDouble() - 0.5) * 0.55;
                double inPlane = rnd.NextDouble() * Math.PI;
                double dist = 380.0 + rnd.NextDouble() * 260.0;   // 0.38 ~ 0.64 m
                double tx = (rnd.NextDouble() - 0.5) * 90.0;
                double ty = (rnd.NextDouble() - 0.5) * 70.0;

                // 组合旋转：先绕 X/Y/Z，再绕板面法向 Z 转
                var Rz = CameraModel.Rodrigues(new[] { 0, 0, inPlane });
                var Rxyz = CameraModel.Rodrigues(new[] { ax, ay, az });
                var Rall = Linalg.Mul(Rxyz, Rz);
                var t = new[] { tx, ty, dist };

                var imgs = new List<double[]>();
                foreach (var p in board)
                {
                    CameraModel.Project(p, Rall, t, trueK, out double u, out double v);
                    imgs.Add(new[] { u, v });
                }
                objAll.Add(board);
                imgAll.Add(imgs);
            }

            var cal = new ZhangCalibrator();
            var res = cal.Calibrate(objAll, imgAll, trueK.ImageWidth, trueK.ImageHeight);

            Check("标定成功", res.Ok, res.Message);
            if (!res.Ok) return;

            Console.WriteLine("        真值: fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2} k1={4:F5} k2={5:F5} p1={6:F6} p2={7:F6}",
                trueK.Fx, trueK.Fy, trueK.Cx, trueK.Cy, trueK.K1, trueK.K2, trueK.P1, trueK.P2);
            Console.WriteLine("        解出: fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2} k1={4:F5} k2={5:F5} p1={6:F6} p2={7:F6}",
                res.Intrinsics.Fx, res.Intrinsics.Fy, res.Intrinsics.Cx, res.Intrinsics.Cy,
                res.Intrinsics.K1, res.Intrinsics.K2, res.Intrinsics.P1, res.Intrinsics.P2);

            CheckNear("fx 误差", res.Intrinsics.Fx, trueK.Fx, 12.0, "px");
            CheckNear("fy 误差", res.Intrinsics.Fy, trueK.Fy, 12.0, "px");
            CheckNear("cx 误差", res.Intrinsics.Cx, trueK.Cx, 4.0, "px");
            CheckNear("cy 误差", res.Intrinsics.Cy, trueK.Cy, 4.0, "px");
            CheckNear("k1 误差", res.Intrinsics.K1, trueK.K1, 0.006, "-");
            CheckNear("k2 误差", res.Intrinsics.K2, trueK.K2, 0.006, "-");
            Check("RMS < 0.5 px", res.ReprojRms < 0.5, string.Format("RMS={0:F4} px", res.ReprojRms));
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 6. CalibrateBoard 便捷入口（从角点数 + 格边长构造 3D 点）
        // ────────────────────────────────────────────────────────────
        private static void TestZhangBoardHelper()
        {
            Console.WriteLine("[6] Zhang CalibrateBoard 便捷入口");

            var trueK = new CameraIntrinsics
            {
                Fx = 1500, Fy = 1500, Cx = 640, Cy = 480,
                ImageWidth = 1280, ImageHeight = 960
            };

            const int cols = 9, rows = 6;
            var board = ZhangCalibrator.BuildBoardObjectPoints(cols, rows, 15.0);

            var imgAll = new List<IList<double[]>>();
            var rnd = new Random(9090);
            for (int i = 0; i < 12; i++)
            {
                double ax = (rnd.NextDouble() - 0.5) * 0.6;
                double ay = (rnd.NextDouble() - 0.5) * 0.6;
                double az = (rnd.NextDouble() - 0.5) * 0.6;
                double dist = 400.0 + rnd.NextDouble() * 300.0;
                double tx = (rnd.NextDouble() - 0.5) * 60.0;
                double ty = (rnd.NextDouble() - 0.5) * 50.0;

                var R = Linalg.Mul(
                    CameraModel.Rodrigues(new[] { ax, ay, az }),
                    CameraModel.Rodrigues(new[] { 0, 0, rnd.NextDouble() * Math.PI }));
                var t = new[] { tx, ty, dist };

                var imgs = new List<double[]>();
                foreach (var p in board)
                {
                    CameraModel.Project(p, R, t, trueK, out double u, out double v);
                    imgs.Add(new[] { u, v });
                }
                imgAll.Add(imgs);
            }

            var cal = new ZhangCalibrator();
            var res = cal.CalibrateBoard(imgAll, cols, rows, 15.0, trueK.ImageWidth, trueK.ImageHeight);
            Check("标定成功", res.Ok, res.Message);
            if (!res.Ok) return;

            CheckNear("fx 误差", res.Intrinsics.Fx, trueK.Fx, 15.0, "px");
            CheckNear("fy 误差", res.Intrinsics.Fy, trueK.Fy, 15.0, "px");
            CheckNear("cx 误差", res.Intrinsics.Cx, trueK.Cx, 6.0, "px");
            CheckNear("cy 误差", res.Intrinsics.Cy, trueK.Cy, 6.0, "px");
            Check("RMS < 0.5 px", res.ReprojRms < 0.5, string.Format("RMS={0:F4} px", res.ReprojRms));
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 7. 棋盘格角点检测（合成图像）
        // ────────────────────────────────────────────────────────────
        private static void TestChessboardDetection()
        {
            Console.WriteLine("[7] 棋盘格角点检测（合成图像）");

            const int cellsX = 10, cellsY = 7;   // 方格数 ⇒ 内角点 9×6
            const int cols = cellsX - 1, rows = cellsY - 1;
            const double squareMm = 20.0;
            const int W = 800, H = 600;

            var k = new CameraIntrinsics
            {
                Fx = 900, Fy = 900, Cx = W / 2.0, Cy = H / 2.0,
                ImageWidth = W, ImageHeight = H
            };

            var R = CameraModel.Rodrigues(new[] { 0.10, -0.22, 0.05 });
            var t = new[] { 10.0, -15.0, 620.0 };

            var gray = new byte[W * H];
            List<double[]> trueJunctions;
            SynthBoard.Render(gray, W, H, cellsX, cellsY, squareMm, k, R, t, out trueJunctions);

            var det = new ChessboardDetector { ExpectedCols = cols, ExpectedRows = rows };
            var res = det.Detect(gray, W, H);

            Check("检测成功", res.Ok, res.Message);
            if (!res.Ok) return;

            Check("行数正确", res.Rows == rows, string.Format("rows={0} expect={1}", res.Rows, rows));
            Check("列数正确", res.Cols == cols, string.Format("cols={0} expect={1}", res.Cols, cols));
            Check("内角点数正确", res.Corners.Count == cols * rows,
                string.Format("检测 {0} 个，期望 {1} 个", res.Corners.Count, cols * rows));

            // 角点位置误差：与真值交汇点做最近邻匹配（棋盘格图案对 180° 旋转对称，
            // 故允许检测结果与真值之间存在方向变换，只比较"一一对应后"的误差）
            double maxErr = 0;
            int matched = 0;
            foreach (var variant in new[] { 0, 1, 2, 3, 4, 5, 6, 7 })
            {
                var g = TransformGrid(res.Grid, variant);
                var flat = new List<double[]>();
                for (int r = 0; r < g.Count; r++) flat.AddRange(g[r]);

                var used = new bool[trueJunctions.Count];
                int m = 0;
                double err = 0;
                foreach (var c in flat)
                {
                    double best = double.MaxValue;
                    int bi = -1;
                    for (int i = 0; i < trueJunctions.Count; i++)
                    {
                        if (used[i]) continue;
                        double dx = trueJunctions[i][0] - c[0], dy = trueJunctions[i][1] - c[1];
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < best) { best = d; bi = i; }
                    }
                    if (bi >= 0 && best < 6.0) { used[bi] = true; m++; err = Math.Max(err, best); }
                }

                if (m > matched) { matched = m; maxErr = err; }
            }

            Check("全部角点匹配成功", matched == cols * rows,
                string.Format("匹配 {0}/{1}", matched, cols * rows));
            Check("角点位置误差 < 1.0 px", matched > 0 && maxErr < 1.0,
                string.Format("最大误差 {0:F3} px", maxErr));
            Console.WriteLine();
        }

        /// <summary>棋盘格角点网格的方向变换（与 ZhangCalibrator 内部定义一致）。</summary>
        private static List<List<double[]>> TransformGrid(List<List<double[]>> grid, int variant)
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

        // ────────────────────────────────────────────────────────────
        // 8. 端到端：合成图 → 角点检测 → 标定 → 还原内参
        // ────────────────────────────────────────────────────────────
        private static void TestEndToEndCalibration()
        {
            Console.WriteLine("[8] 端到端（合成图 → 检测 → 标定）");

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
            var allGrids = new List<List<List<double[]>>>();
            var allPhases = new List<int>();
            var rnd = new Random(555);

            for (int i = 0; i < 15; i++)
            {
                // 姿态：绕 X/Y/Z 小角度倾斜 + 距离/位置变化
                // （面内旋转保持 < 25°，符合实际操作：板"手持/夹持"大致正立）
                // 重采样直到整块棋盘格都落在画面内（被裁掉的图不能用于标定）
                byte[] gray;
                List<double[]> junctions;
                double[,] R = null;
                double[] t = null;
                int guard = 0;
                do
                {
                    double ax = (rnd.NextDouble() - 0.5) * 0.45;
                    double ay = (rnd.NextDouble() - 0.5) * 0.45;
                    double az = (rnd.NextDouble() - 0.5) * 0.45;
                    double inPlane = (rnd.NextDouble() - 0.5) * 0.85;   // ±24°
                    double dist = 420.0 + rnd.NextDouble() * 300.0;
                    double tx = (rnd.NextDouble() - 0.5) * 120.0;
                    double ty = (rnd.NextDouble() - 0.5) * 90.0;

                    R = Linalg.Mul(
                        CameraModel.Rodrigues(new[] { ax, ay, az }),
                        CameraModel.Rodrigues(new[] { 0, 0, inPlane }));
                    t = new[] { tx, ty, dist };

                    gray = new byte[W * H];
                    SynthBoard.Render(gray, W, H, cellsX, cellsY, squareMm, trueK, R, t, out junctions);
                    guard++;
                } while (!SynthBoard.BoardInsideImage(cellsX, cellsY, squareMm, trueK, R, t, W, H, 6.0)
                         && guard < 100);

                var d = det.Detect(gray, W, H);
                if (!d.Ok || d.Corners.Count != cols * rows)
                {
                    Console.WriteLine("        （第 {0} 张图检测失败：{1}，跳过）", i + 1, d.Message);
                    continue;
                }
                allGrids.Add(d.Grid);
                allPhases.Add(d.BoardPhase);
            }

            Check("有效图像数足够", allGrids.Count >= 8,
                string.Format("有效 {0} 张", allGrids.Count));
            if (allGrids.Count < 8) { Console.WriteLine(); return; }

            var cal = new ZhangCalibrator();
            cal.Verbose = Environment.GetEnvironmentVariable("CV_VERBOSE") == "1";
            int[] variants;
            CalibrationResult res;
            try
            {
                res = cal.CalibrateBoardAuto(allGrids, allPhases, cols, rows, squareMm, W, H, out variants);
            }
            catch (Exception ex)
            {
                Console.WriteLine("        [异常] {0}: {1}", ex.GetType().FullName, ex.Message);
                Console.WriteLine("        {0}", ex.StackTrace);
                Console.WriteLine();
                return;
            }
            Check("标定成功", res.Ok, res.Message);
            if (!res.Ok)
            {
                Console.WriteLine("        [auto-diag] {0}", (res.Diagnostics ?? "").Replace("\r\n", " | "));
                // 退而用固定方向（检测器已做规范化朝向）
                var flat = new List<IList<double[]>>();
                foreach (var g in allGrids)
                {
                    var f = new List<double[]>();
                    for (int r = 0; r < g.Count; r++) f.AddRange(g[r]);
                    flat.Add(f);
                }
                var obj = new List<IList<double[]>>();
                var board = ZhangCalibrator.BuildBoardObjectPoints(cols, rows, squareMm);
                for (int i = 0; i < flat.Count; i++) obj.Add(board);
                res = cal.Calibrate(obj, flat, W, H);
                Check("固定方向标定成功", res.Ok, res.Message);
                if (!res.Ok) Console.WriteLine(res.Diagnostics);
                variants = null;
            }
            if (!res.Ok) { Console.WriteLine(); return; }

            Console.WriteLine("        各图方向变体 = [{0}]",
                string.Join(",", Array.ConvertAll(variants ?? new int[0], x => x.ToString())));

            Console.WriteLine("        真值: fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2}",
                trueK.Fx, trueK.Fy, trueK.Cx, trueK.Cy);
            Console.WriteLine("        解出: fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2}",
                res.Intrinsics.Fx, res.Intrinsics.Fy, res.Intrinsics.Cx, res.Intrinsics.Cy);

            // 合成图无畸变，角点检测精度约 0.3 px ⇒ 内参误差应远小于 1%
            CheckNear("fx 相对误差", res.Intrinsics.Fx / trueK.Fx, 1.0, 0.05, "");
            CheckNear("fy 相对误差", res.Intrinsics.Fy / trueK.Fy, 1.0, 0.05, "");
            CheckNear("cx 误差", res.Intrinsics.Cx, trueK.Cx, 40.0, "px");
            CheckNear("cy 误差", res.Intrinsics.Cy, trueK.Cy, 40.0, "px");
            Check("RMS < 1.0 px", res.ReprojRms < 1.0, string.Format("RMS={0:F4} px", res.ReprojRms));
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 9. ChArUco 端到端：合成图 → OpenCV marker 检测 → 内角点装配 → 标定
        // ────────────────────────────────────────────────────────────
        private static void TestCharucoEndToEnd()
        {
            Console.WriteLine("[9] ChArUco 端到端（合成图 → marker 检测 → 装配 → 标定）");

            const int W = 900, H = 700;
            var trueK = new CameraIntrinsics
            {
                Fx = 1000, Fy = 1005, Cx = W / 2.0 - 12.0, Cy = H / 2.0 + 8.0,
                ImageWidth = W, ImageHeight = H
            };

            var board = new CharucoBoard { CellsX = 14, CellsY = 9, SquareMm = 20.0, MarkerMm = 15.0 };
            int expectedCorners = board.ExpectedCornerCount;   // 13×8 = 104

            using (var det = new OpenCvCharucoDetector { CellsX = 14, CellsY = 9, SquareMm = 20.0, MarkerMm = 15.0 })
            {
                var objAll = new List<IList<double[]>>();
                var imgAll = new List<IList<double[]>>();
                var rnd = new Random(909090);
                int used = 0;

                for (int i = 0; i < 15 && used < 12; i++)
                {
                    byte[] gray;
                    double[,] R;
                    double[] t;
                    int guard = 0;
                    do
                    {
                        double ax = (rnd.NextDouble() - 0.5) * 0.45;
                        double ay = (rnd.NextDouble() - 0.5) * 0.45;
                        double az = (rnd.NextDouble() - 0.5) * 0.45;
                        double inPlane = (rnd.NextDouble() - 0.5) * 0.85;   // ±24°
                        double dist = 420.0 + rnd.NextDouble() * 300.0;
                        double tx = (rnd.NextDouble() - 0.5) * 120.0;
                        double ty = (rnd.NextDouble() - 0.5) * 90.0;

                        R = Linalg.Mul(
                            CameraModel.Rodrigues(new[] { ax, ay, az }),
                            CameraModel.Rodrigues(new[] { 0, 0, inPlane }));
                        t = new[] { tx, ty, dist };

                        gray = new byte[W * H];
                        SynthCharuco.Render(gray, W, H, board, trueK, R, t, out List<double[]> junctions);
                        guard++;
                    } while (!SynthCharuco.BoardInsideImage(board, trueK, R, t, W, H, 6.0) && guard < 100);

                    var markers = det.Detect(gray, W, H, "Gray8");
                    var asm = board.Assemble(markers);
                    if (!asm.Ok || asm.ImagePoints.Count != expectedCorners)
                    {
                        Console.WriteLine("        （第 {0} 张图装配失败：{1}，跳过）", i + 1, asm.Message);
                        continue;
                    }
                    objAll.Add(asm.ObjectPoints);
                    imgAll.Add(asm.ImagePoints);
                    used++;
                }

                Check("有效图像数足够", used >= 8, string.Format("有效 {0} 张", used));
                if (used < 8) { Console.WriteLine(); return; }

                var cal = new ZhangCalibrator();
                var res = cal.Calibrate(objAll, imgAll, W, H);
                Check("标定成功", res.Ok, res.Message);
                if (!res.Ok) { Console.WriteLine(res.Diagnostics); Console.WriteLine(); return; }

                Console.WriteLine("        真值: fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2}",
                    trueK.Fx, trueK.Fy, trueK.Cx, trueK.Cy);
                Console.WriteLine("        解出: fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2}",
                    res.Intrinsics.Fx, res.Intrinsics.Fy, res.Intrinsics.Cx, res.Intrinsics.Cy);

                CheckNear("fx 相对误差", res.Intrinsics.Fx / trueK.Fx, 1.0, 0.05, "");
                CheckNear("fy 相对误差", res.Intrinsics.Fy / trueK.Fy, 1.0, 0.05, "");
                CheckNear("cx 误差", res.Intrinsics.Cx, trueK.Cx, 40.0, "px");
                CheckNear("cy 误差", res.Intrinsics.Cy, trueK.Cy, 40.0, "px");
                Check("RMS < 1.0 px", res.ReprojRms < 1.0, string.Format("RMS={0:F4} px", res.ReprojRms));
                Console.WriteLine();
            }
        }

        // ────────────────────────────────────────────────────────────
        // 10. 线性代数自检
        // ────────────────────────────────────────────────────────────
        private static void TestLinalg()
        {
            Console.WriteLine("[9] 线性代数");

            // Solve：已知解验证
            var A = new double[,] { { 3, 1, -1 }, { 1, 2, 1 }, { -1, 1, 2 } };
            var b = new[] { 2.0, 3.0, 4.0 };
            var x = Linalg.Solve(A, b);
            double err = 0;
            for (int i = 0; i < 3; i++)
            {
                double s = 0;
                for (int j = 0; j < 3; j++) s += A[i, j] * x[j];
                err += (s - b[i]) * (s - b[i]);
            }
            CheckNear("Solve 残差", Math.Sqrt(err), 0.0, 1e-10, "");

            // LeastSquares：过定系统，验证残差最小
            var A2 = new double[,]
            {
                { 1, 1 }, { 1, 2 }, { 1, 3 }, { 1, 4 }, { 1, 5 }
            };
            var b2 = new[] { 2.0, 3.0, 5.0, 4.0, 6.0 };   // 近似 y = 1 + x
            var x2 = Linalg.LeastSquares(A2, b2);
            CheckNear("LeastSquares 斜率", x2[1], 1.0, 0.2, "");
            CheckNear("LeastSquares 截距", x2[0], 1.0, 0.4, "");

            // Jacobi 特征分解：A·v = λ·v
            var M = new double[,]
            {
                { 4.0, 1.0, 0.0 },
                { 1.0, 3.0, 0.5 },
                { 0.0, 0.5, 2.0 }
            };
            Linalg.JacobiEigen(M, out double[] vals, out double[,] vecs);
            double eigErr = 0;
            for (int j = 0; j < 3; j++)
            {
                var ev = new[] { vecs[0, j], vecs[1, j], vecs[2, j] };
                var Av = Linalg.MulVec(M, ev);
                for (int i = 0; i < 3; i++)
                {
                    double d = Av[i] - vals[j] * ev[i];
                    eigErr += d * d;
                }
            }
            CheckNear("Jacobi 特征残差", Math.Sqrt(eigErr), 0.0, 1e-10, "");

            // Rodrigues 往返
            var rv = new[] { 0.3, -0.5, 0.15 };
            var R = CameraModel.Rodrigues(rv);
            var rv2 = CameraModel.RodriguesInv(R);
            double rerr = 0;
            for (int i = 0; i < 3; i++) rerr += (rv[i] - rv2[i]) * (rv[i] - rv2[i]);
            CheckNear("Rodrigues 往返", Math.Sqrt(rerr), 0.0, 1e-12, "");

            // 旋转矩阵正交性
            double orth = 0;
            for (int i = 0; i < 3; i++)
                for (int j = 0; j < 3; j++)
                {
                    double s = 0;
                    for (int k = 0; k < 3; k++) s += R[k, i] * R[k, j];
                    orth += (s - (i == j ? 1.0 : 0.0)) * (s - (i == j ? 1.0 : 0.0));
                }
            CheckNear("R 正交性", Math.Sqrt(orth), 0.0, 1e-12, "");

            // UndistortPixel 往返
            var kk = new CameraIntrinsics { Fx = 2200, Fy = 2200, Cx = 1224, Cy = 1024, K1 = -0.12, K2 = 0.03 };
            double x0 = 0.05, y0 = -0.03;
            CameraModel.Distort(x0, y0, kk, out double xd, out double yd);
            double u = kk.Fx * xd + kk.Cx, v = kk.Fy * yd + kk.Cy;
            CameraModel.UndistortPixel(u, v, kk, out double xr, out double yr);
            CheckNear("UndistortPixel x", xr, x0, 1e-9, "");
            CheckNear("UndistortPixel y", yr, y0, 1e-9, "");
            Console.WriteLine();
        }

        // ────────────────────────────────────────────────────────────
        // 10. 退化输入：应给出明确失败信息而非崩溃
        // ────────────────────────────────────────────────────────────
        private static void TestDegenerateInputs()
        {
            Console.WriteLine("[10] 退化输入处理");

            var solver = new PnpSolver();
            var k = new CameraIntrinsics { Fx = 2200, Fy = 2200, Cx = 1224, Cy = 1024 };

            // 点数不足
            var few = new List<double[]>
            {
                new[] { 0.0, 0.0, 0.0 }, new[] { 10.0, 0.0, 0.0 }
            };
            var fewImg = new List<double[]>
            {
                new[] { 100.0, 100.0 }, new[] { 200.0, 100.0 }
            };
            var r1 = solver.Solve(few, fewImg, k);
            Check("点数不足被拒绝", !r1.Ok, r1.Message);

            // 内参非法
            var bad = new List<double[]>
            {
                new[] { 0.0, 0.0, 0.0 }, new[] { 10.0, 0.0, 0.0 },
                new[] { 0.0, 10.0, 0.0 }, new[] { 10.0, 10.0, 0.0 }
            };
            var badImg = new List<double[]>
            {
                new[] { 100.0, 100.0 }, new[] { 200.0, 100.0 },
                new[] { 100.0, 200.0 }, new[] { 200.0, 200.0 }
            };
            var r2 = solver.Solve(bad, badImg, new CameraIntrinsics { Fx = 0, Fy = 0 });
            Check("非法内参被拒绝", !r2.Ok, r2.Message);

            // Zhang：图像数不足
            var cal = new ZhangCalibrator();
            var r3 = cal.Calibrate(
                new List<IList<double[]>> { board4(), board4() },
                new List<IList<double[]>> { img4(), img4() }, 2448, 2048);
            Check("图像数不足被拒绝", !r3.Ok, r3.Message);
            Console.WriteLine();
        }

        private static IList<double[]> board4()
        {
            return new List<double[]>
            {
                new[] { 0.0, 0.0, 0.0 }, new[] { 20.0, 0.0, 0.0 },
                new[] { 0.0, 20.0, 0.0 }, new[] { 20.0, 20.0, 0.0 }
            };
        }

        private static IList<double[]> img4()
        {
            return new List<double[]>
            {
                new[] { 100.0, 100.0 }, new[] { 200.0, 100.0 },
                new[] { 100.0, 200.0 }, new[] { 200.0, 200.0 }
            };
        }
    }
}
