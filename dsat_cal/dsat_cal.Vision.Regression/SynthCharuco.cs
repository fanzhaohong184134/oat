using System;
using System.Collections.Generic;
using dsat_cal.Shared.Vision;
using OpenCvSharp;
using OpenCvSharp.Aruco;

namespace dsat_cal.Vision.Regression
{
    /// <summary>
    /// 合成 ChArUco 靶标板图像（把 14×9 方格 + ArUco marker 按已知位姿渲染成灰度图），
    /// 供"marker 检测 → 内角点装配 → 标定"端到端回归使用。
    /// <para><b>marker 位图</b>：直接取 OpenCV 官方 <c>Dictionary.GenerateImageMarker</c>
    /// （DICT_5X5_1000），保证与检测器解码用的位布局完全一致。</para>
    /// <para><b>渲染</b>：与 <see cref="SynthBoard"/> 相同，用板面单应的逆映射逐像素判定
    /// 所属方格与 marker 局部坐标，避免逐格填充的边界伪影；最后 3×3 模糊模拟抗锯齿。</para>
    /// </summary>
    internal static class SynthCharuco
    {
        /// <summary>渲染一帧 ChArUco 板灰度图。</summary>
        /// <param name="junctionPix">输出：全部内角点（X 形交汇点）的像素真值。</param>
        public static void Render(byte[] gray, int width, int height,
                                  CharucoBoard board, CameraIntrinsics k,
                                  double[,] R, double[] t,
                                  out List<double[]> junctionPix)
        {
            int cellsX = board.CellsX, cellsY = board.CellsY;
            double S = board.SquareMm;
            // OpenCV 的 markerLength = marker 含黑边的总边长（5×5 位码 + 2×1 位黑边 = 7×7 位图格）
            double markerTotalMm = board.MarkerMm;

            // 板面四角（外框，原点在板左上角）
            var boardCorners = new double[4][]
            {
                new[] { 0.0, 0.0, 0.0 },
                new[] { cellsX * S, 0.0, 0.0 },
                new[] { cellsX * S, cellsY * S, 0.0 },
                new[] { 0.0, cellsY * S, 0.0 }
            };
            var pix = new double[4][];
            for (int i = 0; i < 4; i++)
            {
                CameraModel.Project(boardCorners[i], R, t, k, out double u, out double v);
                pix[i] = new[] { u, v };
            }

            var src = new double[4][];
            src[0] = new[] { 0.0, 0.0 };
            src[1] = new[] { 1.0, 0.0 };
            src[2] = new[] { 1.0, 1.0 };
            src[3] = new[] { 0.0, 1.0 };
            double[,] H = SynthBoard.ComputeHomography4(src, pix);
            double[,] Hi = Linalg.Inv3(H);

            // 内角点像素真值（去掉最外一圈）
            junctionPix = new List<double[]>();
            for (int r = 1; r <= cellsY - 1; r++)
                for (int c = 1; c <= cellsX - 1; c++)
                {
                    var p = new[] { c * S, r * S, 0.0 };
                    CameraModel.Project(p, R, t, k, out double u, out double v);
                    junctionPix.Add(new[] { u, v });
                }

            // 预生成每个 marker 的位图（64 px，含黑边）+ 方格 → marker id 查表
            var idToCell = board.BuildIdToCell();
            var cellId = new int[cellsX, cellsY];
            for (int i = 0; i < cellsX; i++) for (int j = 0; j < cellsY; j++) cellId[i, j] = -1;
            var markerBmp = new Dictionary<int, byte[]>();
            var dict = CvAruco.GetPredefinedDictionary(PredefinedDictionaryName.Dict5X5_1000);
            const int BmpSize = 64;
            foreach (var kv in idToCell)
            {
                cellId[kv.Value.Col, kv.Value.Row] = kv.Key;
                using (var m = new Mat())
                {
                    dict.GenerateImageMarker(kv.Key, BmpSize, m);
                    var bmp = new byte[BmpSize * BmpSize];
                    for (int yy = 0; yy < BmpSize; yy++)
                        for (int xx = 0; xx < BmpSize; xx++)
                            bmp[yy * BmpSize + xx] = m.At<byte>(yy, xx);
                    markerBmp[kv.Key] = bmp;
                }
            }
            dict.Dispose();

            // 背景
            for (int i = 0; i < gray.Length; i++) gray[i] = 235;

            int minX = (int)Math.Floor(Math.Min(Math.Min(pix[0][0], pix[1][0]), Math.Min(pix[2][0], pix[3][0])));
            int maxX = (int)Math.Ceiling(Math.Max(Math.Max(pix[0][0], pix[1][0]), Math.Max(pix[2][0], pix[3][0])));
            int minY = (int)Math.Floor(Math.Min(Math.Min(pix[0][1], pix[1][1]), Math.Min(pix[2][1], pix[3][1])));
            int maxY = (int)Math.Ceiling(Math.Max(Math.Max(pix[0][1], pix[1][1]), Math.Max(pix[2][1], pix[3][1])));
            if (minX < 0) minX = 0; if (minY < 0) minY = 0;
            if (maxX >= width) maxX = width - 1;
            if (maxY >= height) maxY = height - 1;

            double half = markerTotalMm / 2.0;
            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var q = Linalg.MulVec3(Hi, new[] { x + 0.5, y + 0.5, 1.0 });
                    if (Math.Abs(q[2]) < 1e-12) continue;
                    double bx = q[0] / q[2] * cellsX * S;   // 板面坐标（mm，原点=板左上角）
                    double by = q[1] / q[2] * cellsY * S;

                    int ci = (int)Math.Floor(bx / S);
                    int ri = (int)Math.Floor(by / S);
                    if (ci < 0 || ci >= cellsX || ri < 0 || ri >= cellsY) continue;

                    // 方格中心（板面 mm）
                    double cx = ci * S + S / 2.0;
                    double cy = ri * S + S / 2.0;
                    double lx = bx - cx, ly = by - cy;

                    byte v;
                    if (Math.Abs(lx) <= half && Math.Abs(ly) <= half)
                    {
                        // 位于某 marker 方格内 → 查该方格的 marker id
                        int id = cellId[ci, ri];
                        if (id < 0) { gray[y * width + x] = 30; continue; }   // 黑格无 marker

                        byte[] bmp = markerBmp[id];
                        int px = (int)((lx + half) / markerTotalMm * BmpSize);
                        int py = (int)((ly + half) / markerTotalMm * BmpSize);
                        px = Math.Max(0, Math.Min(BmpSize - 1, px));
                        py = Math.Max(0, Math.Min(BmpSize - 1, py));
                        v = bmp[py * BmpSize + px];
                    }
                    else
                    {
                        bool black = ((ri + ci) % 2) == 0;
                        v = black ? (byte)30 : (byte)235;
                    }
                    gray[y * width + x] = v;
                }
            }

            Blur3x3(gray, width, height);
        }

        /// <summary>判断 ChArUco 板外框是否完整落在图像内（含安全边距）。</summary>
        public static bool BoardInsideImage(CharucoBoard board, CameraIntrinsics k,
                                           double[,] R, double[] t, int width, int height, double margin)
        {
            var c = new double[4][]
            {
                new[] { 0.0, 0.0, 0.0 },
                new[] { board.CellsX * board.SquareMm, 0.0, 0.0 },
                new[] { board.CellsX * board.SquareMm, board.CellsY * board.SquareMm, 0.0 },
                new[] { 0.0, board.CellsY * board.SquareMm, 0.0 }
            };
            for (int i = 0; i < 4; i++)
            {
                CameraModel.Project(c[i], R, t, k, out double u, out double v);
                if (u < margin || u > width - margin || v < margin || v > height - margin)
                    return false;
            }
            return true;
        }

        /// <summary>3×3 均值模糊（原地）。</summary>
        private static void Blur3x3(byte[] gray, int width, int height)
        {
            var tmp = new byte[gray.Length];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int sum = 0, cnt = 0;
                    for (int dy = -1; dy <= 1; dy++)
                    {
                        int yy = y + dy;
                        if (yy < 0 || yy >= height) continue;
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx;
                            if (xx < 0 || xx >= width) continue;
                            sum += gray[yy * width + xx];
                            cnt++;
                        }
                    }
                    tmp[y * width + x] = (byte)(sum / cnt);
                }
            }
            Array.Copy(tmp, gray, gray.Length);
        }
    }
}
