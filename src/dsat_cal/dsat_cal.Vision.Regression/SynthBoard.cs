using System;
using System.Collections.Generic;
using dsat_cal.Shared.Vision;

namespace dsat_cal.Vision.Regression
{
    /// <summary>
    /// 合成棋盘格图像（把棋盘格按已知位姿渲染成灰度图），
    /// 供"角点检测 + 标定"端到端回归使用。
    /// <para><b>约定</b>：棋盘格有 cellsX × cellsY 个方格 ⇒ 内部 X 形交汇点
    /// （四格交点）共 (cellsX−1) × (cellsY−1) 个，
    /// 即检测器期望的 ExpectedCols × ExpectedRows。</para>
    /// <para>渲染用<b>板面单应的逆映射</b>逐像素判定所属方格，
    /// 避免逐格填充带来的边界覆盖伪影。</para>
    /// </summary>
    internal static class SynthBoard
    {
        public static void Render(byte[] gray, int width, int height,
                                  int cellsX, int cellsY, double squareMm,
                                  CameraIntrinsics k, double[,] R, double[] t,
                                  out List<double[]> junctionPix)
        {
            // 板面四角（外框）
            var boardCorners = new double[4][]
            {
                new[] { 0.0, 0.0, 0.0 },
                new[] { cellsX * squareMm, 0.0, 0.0 },
                new[] { cellsX * squareMm, cellsY * squareMm, 0.0 },
                new[] { 0.0, cellsY * squareMm, 0.0 }
            };
            var pix = new double[4][];
            for (int i = 0; i < 4; i++)
            {
                CameraModel.Project(boardCorners[i], R, t, k, out double u, out double v);
                pix[i] = new[] { u, v };
            }

            // 板面 → 图像的单应（4 点 DLT）
            var src = new double[4][];
            src[0] = new[] { 0.0, 0.0 };
            src[1] = new[] { 1.0, 0.0 };
            src[2] = new[] { 1.0, 1.0 };
            src[3] = new[] { 0.0, 1.0 };
            double[,] H = ComputeHomography4(src, pix);
            double[,] Hi = Linalg.Inv3(H);

            // 内部 X 形交汇点（去掉最外一圈）
            junctionPix = new List<double[]>();
            for (int r = 1; r <= cellsY - 1; r++)
                for (int c = 1; c <= cellsX - 1; c++)
                {
                    var p = new[] { c * squareMm, r * squareMm, 0.0 };
                    CameraModel.Project(p, R, t, k, out double u, out double v);
                    junctionPix.Add(new[] { u, v });
                }

            // 背景
            for (int i = 0; i < gray.Length; i++) gray[i] = 220;

            // 逐像素反投影：判定所属方格 → 填色
            int minX = (int)Math.Floor(Math.Min(Math.Min(pix[0][0], pix[1][0]), Math.Min(pix[2][0], pix[3][0])));
            int maxX = (int)Math.Ceiling(Math.Max(Math.Max(pix[0][0], pix[1][0]), Math.Max(pix[2][0], pix[3][0])));
            int minY = (int)Math.Floor(Math.Min(Math.Min(pix[0][1], pix[1][1]), Math.Min(pix[2][1], pix[3][1])));
            int maxY = (int)Math.Ceiling(Math.Max(Math.Max(pix[0][1], pix[1][1]), Math.Max(pix[2][1], pix[3][1])));
            if (minX < 0) minX = 0; if (minY < 0) minY = 0;
            if (maxX >= width) maxX = width - 1;
            if (maxY >= height) maxY = height - 1;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    var q = Linalg.MulVec3(Hi, new[] { x + 0.5, y + 0.5, 1.0 });
                    if (Math.Abs(q[2]) < 1e-12) continue;
                    double u = q[0] / q[2] * cellsX;   // 板面列坐标（以格为单位）
                    double v = q[1] / q[2] * cellsY;   // 板面行坐标

                    int ci = (int)Math.Floor(u);
                    int ri = (int)Math.Floor(v);
                    if (ci < 0 || ci >= cellsX || ri < 0 || ri >= cellsY) continue;

                    bool black = ((ri + ci) % 2) == 0;
                    gray[y * width + x] = black ? (byte)30 : (byte)235;
                }
            }

            // 3×3 均值模糊：模拟真实相机的镜头模糊与抗锯齿（否则边界是硬阶跃，
            // 二值检测器会在阶跃沿上大量误触发）
            Blur3x3(gray, width, height);
        }

        /// <summary>
        /// 判断棋盘格外框（板面四角）是否完整落在图像内（含安全边距）。
        /// <para>标定用的图像必须能看到<b>整块</b>棋盘格：若板的一角被画面裁掉，
        /// 真值角点落在画面外，检测器不可能凑出完整网格，该图应被丢弃。</para>
        /// </summary>
        public static bool BoardInsideImage(int cellsX, int cellsY, double squareMm,
                                            CameraIntrinsics k, double[,] R, double[] t,
                                            int width, int height, double margin)
        {
            var c = new double[4][]
            {
                new[] { 0.0, 0.0, 0.0 },
                new[] { cellsX * squareMm, 0.0, 0.0 },
                new[] { cellsX * squareMm, cellsY * squareMm, 0.0 },
                new[] { 0.0, cellsY * squareMm, 0.0 }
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

        /// <summary>4 点单应（DLT + 归一化）。</summary>
        internal static double[,] ComputeHomography4(double[][] src, double[][] dst)
        {
            int n = src.Length;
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

            var H = Linalg.Mul(Linalg.Inv3(Tdst), Linalg.Mul(Hn, Tsrc));
            if (Math.Abs(H[2, 2]) > 1e-18)
            {
                double s = 1.0 / H[2, 2];
                for (int i = 0; i < 3; i++) for (int j = 0; j < 3; j++) H[i, j] *= s;
            }
            return H;
        }
    }
}
