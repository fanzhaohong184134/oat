using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace dsat.DataProcessing.PostProcessing
{
    /// <summary>
    /// 靶标中心检测结果。
    /// </summary>
    public sealed class TargetDetectionResult
    {
        public bool Detected { get; set; }
        public double U { get; set; }
        public double V { get; set; }
        public double Radius { get; set; }
        public double Score { get; set; }
    }

    /// <summary>
    /// 靶标检测器：支持圆形靶标与十字形角标两种模式。
    /// 对应《校准与测量流程》Step 4「靶标检测」：对每帧图像检出靶标中心原始像素坐标。
    /// 像素访问统一走 LockBits，避免 GetPixel 的逐像素 GDI+ 调用开销。
    ///
    /// 定制圆形靶标（圆圈 + 圆周 N/E/S/W 四个小十字标记，两组十字连线交于圆心）：
    /// 两阶段检测——
    ///   粗（960 尺度）：暗标记连通域 + 直径投票（四标记共圆 → 圆心 + 半径）；
    ///   细（全分辨率裁剪）：径向对称优化（沿各射线求环带墨迹径向质心，使各方向半径方差最小）。
    /// 细定位亚像素且对阈值不敏感；旧十字边缘法保留为兜底（兼容其他靶标类型）。
    /// </summary>
    public static class TargetDetector
    {
        private const int DetectMaxSide = 960;
        private const double MinScore = 0.52;
        private const double MinCrossScore = 0.40;

        /// <summary>
        /// 检测图像中的靶标中心（自动选择圆形或十字形）。
        /// 失败时返回 Detected=false，U/V 回退为图像中心（不参与解算，仅用于标注兜底）。
        /// </summary>
        public static TargetDetectionResult Detect(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image");

            // 单次缩放解码，两种检测共用同一张缩略图
            double scale = 1.0;
            int w = image.Width;
            int h = image.Height;
            if (Math.Max(w, h) > DetectMaxSide)
            {
                scale = DetectMaxSide / (double)Math.Max(w, h);
                w = Math.Max(64, (int)Math.Round(image.Width * scale));
                h = Math.Max(64, (int)Math.Round(image.Height * scale));
            }

            using (var small = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(image, 0, 0, w, h);

                byte[] gray = BuildGrayAveraged(small);

                // 定制圆形靶标：四标记粗定位 + 全分辨率径向对称细定位
                var mark = DetectMarkTarget(image, gray, w, h, scale, image.Width / 2.0, image.Height / 2.0);
                if (mark.Detected) return mark;

                // 兜底：旧十字边缘法（兼容其他靶标类型）
                var crosshair = DetectCrosshairOnGray(gray, w, h, scale, image.Width / 2.0, image.Height / 2.0);
                if (crosshair.Detected) return crosshair;

                var circle = DetectCircleOnGray(gray, w, h, scale, image.Width / 2.0, image.Height / 2.0);
                return circle; // 都没检测到，返回默认
            }
        }

        /// <summary>
        /// 检测圆形靶标中心（接受已缩放的灰度数组，避免重复解码）。
        /// </summary>
        public static TargetDetectionResult DetectCircle(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image");
            var result = new TargetDetectionResult { U = image.Width / 2.0, V = image.Height / 2.0 };

            double scale = 1.0;
            int w = image.Width, h = image.Height;
            if (Math.Max(w, h) > DetectMaxSide)
            {
                scale = DetectMaxSide / (double)Math.Max(w, h);
                w = Math.Max(64, (int)Math.Round(image.Width * scale));
                h = Math.Max(64, (int)Math.Round(image.Height * scale));
            }

            using (var small = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(image, 0, 0, w, h);
                byte[] gray = BuildGrayAveraged(small);
                return DetectCircleOnGray(gray, w, h, scale, result.U, result.V);
            }
        }

        // ------------------------------------------------------------------
        // 定制圆形靶标：四标记粗定位 + 径向对称细定位
        // ------------------------------------------------------------------

        private sealed class MarkBlob
        {
            public int Area;
            public int MinX, MinY, MaxX, MaxY;
            public double CX, CY;
        }

        /// <summary>
        /// 暗标记连通域：面积与边界框限制在小十字标记量级，
        /// 排除圆环弧段（面积大）与纸纹噪声（面积小）。
        /// </summary>
        private static List<MarkBlob> FindMarkBlobs(byte[] gray, int w, int h, int th,
            int x0, int x1, int y0, int y1)
        {
            var blobs = new List<MarkBlob>();
            var visited = new bool[w * h];
            var stack = new int[w * h];
            for (int y = Math.Max(1, y0); y < Math.Min(h - 1, y1); y++)
                for (int x = Math.Max(1, x0); x < Math.Min(w - 1, x1); x++)
                {
                    int i = y * w + x;
                    if (visited[i] || gray[i] >= th) continue;

                    int sp = 0, area = 0;
                    long sx = 0, sy = 0;
                    int minX = x, maxX = x, minY = y, maxY = y;
                    stack[sp++] = i; visited[i] = true;
                    while (sp > 0)
                    {
                        int p = stack[--sp];
                        int px = p % w, py = p / w;
                        area++; sx += px; sy += py;
                        if (px < minX) minX = px; if (px > maxX) maxX = px;
                        if (py < minY) minY = py; if (py > maxY) maxY = py;
                        for (int k = 0; k < 4; k++)
                        {
                            int nx = px + (k == 0 ? 1 : k == 1 ? -1 : 0);
                            int ny = py + (k == 2 ? 1 : k == 3 ? -1 : 0);
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                            int np = ny * w + nx;
                            if (gray[np] >= th) continue;
                            if (!visited[np]) { visited[np] = true; stack[sp++] = np; }
                        }
                    }

                    if (area < 15 || area > 400) continue;
                    int bw = maxX - minX + 1, bh = maxY - minY + 1;
                    if (bw < 8 || bh < 8 || bw > 40 || bh > 40) continue;
                    blobs.Add(new MarkBlob
                    {
                        Area = area,
                        MinX = minX, MinY = minY, MaxX = maxX, MaxY = maxY,
                        CX = (double)sx / area,
                        CY = (double)sy / area
                    });
                }
            return blobs;
        }

        /// <summary>
        /// 直径投票：圆周上四个标记两两组成两条直径，圆心 = 直径对端点中点。
        /// 对每对标记，检查其余标记是否落在以其为圆心、半径为其间距一半的圆上；
        /// 投票最多的对即直径对，圆心 = 该对端点与内点标记的总质心。
        /// </summary>
        private static bool FindMarkCenter(List<MarkBlob> blobs, double tol,
            out double cx, out double cy, out double radius, out int inliers)
        {
            cx = cy = radius = 0; inliers = 0;
            if (blobs.Count < 4) return false;

            double bestScore = -1, bx = 0, by = 0, br = 0, mx = 0, my = 0;
            int mcnt = 0;
            for (int i = 0; i < blobs.Count; i++)
                for (int j = i + 1; j < blobs.Count; j++)
                {
                    double midx = (blobs[i].CX + blobs[j].CX) / 2, midy = (blobs[i].CY + blobs[j].CY) / 2;
                    double r = Math.Sqrt((blobs[i].CX - blobs[j].CX) * (blobs[i].CX - blobs[j].CX)
                                       + (blobs[i].CY - blobs[j].CY) * (blobs[i].CY - blobs[j].CY)) / 2;
                    if (r < 15 || r > 150) continue;

                    int votes = 0;
                    double sx = 0, sy = 0;
                    for (int k = 0; k < blobs.Count; k++)
                    {
                        if (k == i || k == j) continue;
                        double d = Math.Sqrt((blobs[k].CX - midx) * (blobs[k].CX - midx)
                                           + (blobs[k].CY - midy) * (blobs[k].CY - midy));
                        if (Math.Abs(d - r) <= tol) { votes++; sx += blobs[k].CX; sy += blobs[k].CY; }
                    }
                    if (votes > bestScore)
                    {
                        bestScore = votes; bx = midx; by = midy; br = r;
                        mx = sx; my = sy; mcnt = votes;
                    }
                }

            if (bestScore < 1) return false;
            // 圆心 = 直径对端点中点与内点标记的总质心（四个标记对称分布 → 质心即圆心）
            cx = (bx + mx / Math.Max(1, mcnt)) / 2;
            cy = (by + my / Math.Max(1, mcnt)) / 2;
            radius = br;
            inliers = (int)bestScore + 2;
            return true;
        }

        /// <summary>
        /// 定制圆形靶标检测：粗（四标记）→ 细（径向对称）。
        /// </summary>
        private static TargetDetectionResult DetectMarkTarget(Bitmap image, byte[] grayS, int sw, int sh,
            double scale, double fallbackU, double fallbackV)
        {
            var result = new TargetDetectionResult { U = fallbackU, V = fallbackV };

            // ---- 粗：阈值阶梯（应对曝光差异），四标记定位 ----
            double ccx = 0, ccy = 0, cr = 0;
            int inliers = 0;
            var blobs = new List<MarkBlob>();
            bool coarseOk = false;
            foreach (int thS in new[] { 70, 85, 100, 115 })
            {
                blobs = FindMarkBlobs(grayS, sw, sh, thS,
                    sw / 4, sw * 3 / 4, sh / 4, sh * 3 / 4);
                if (FindMarkCenter(blobs, 10, out ccx, out ccy, out cr, out inliers))
                {
                    coarseOk = true;
                    break;
                }
            }
            if (!coarseOk) return result;

            // ---- 细：全分辨率裁剪 + 径向对称优化 ----
            double R = cr / scale;                       // 粗半径（全分辨率像素）
            int pad = (int)Math.Ceiling((cr + 60) / scale);
            int fx0 = Math.Max(0, (int)Math.Round(ccx / scale) - pad);
            int fy0 = Math.Max(0, (int)Math.Round(ccy / scale) - pad);
            int fx1 = Math.Min(image.Width, (int)Math.Round(ccx / scale) + pad);
            int fy1 = Math.Min(image.Height, (int)Math.Round(ccy / scale) + pad);
            if (fx1 - fx0 < 60 || fy1 - fy0 < 60) return result;

            byte[] grayF;
            int cw, ch;
            using (var crop = image.Clone(new Rectangle(fx0, fy0, fx1 - fx0, fy1 - fy0), PixelFormat.Format24bppRgb))
            {
                grayF = BuildGrayAveraged(crop);
                cw = crop.Width; ch = crop.Height;
            }

            double bx = pad, by = pad;   // 圆心在裁剪内的相对坐标（初始 = 裁剪中心）
            double bestVar = double.MaxValue;
            for (int iter = 0; iter < 3; iter++)
            {
                double step = iter == 0 ? 4 : iter == 1 ? 1 : 0.25;
                double prevX = bx, prevY = by;
                for (double oy = by - 2 * step; oy <= by + 2 * step + 1e-9; oy += step)
                    for (double ox = bx - 2 * step; ox <= bx + 2 * step + 1e-9; ox += step)
                    {
                        double v = RayRadiusVariance(grayF, cw, ch, ox, oy, R);
                        if (v < bestVar) { bestVar = v; bx = ox; by = oy; }
                    }
                if (bx == prevX && by == prevY) break;
            }

            if (bestVar >= double.MaxValue) return result;

            result.Detected = true;
            result.U = fx0 + bx;
            result.V = fy0 + by;
            result.Radius = R;
            // 评分：径向方差越小越圆（实测方差 65~130 → 映射 [0,1]）
            result.Score = Math.Max(0.1, Math.Min(1.0, 1.0 - (bestVar - 40) / 150.0));
            return result;
        }

        /// <summary>
        /// 径向对称目标：沿 72 条射线求环带墨迹的径向质心 r_c(θ)，
        /// 返回 r_c 的方差。圆心正确时各方向半径一致（方差最小）。
        /// 软权重（背景−灰度）按射线自适应，对阈值/曝光不敏感。
        /// </summary>
        private static double RayRadiusVariance(byte[] gray, int w, int h, double cxx, double cyy, double R)
        {
            const int Rays = 72;
            var rc = new double[Rays];
            int cnt = 0;
            int r0 = (int)Math.Round(R);
            for (int a = 0; a < Rays; a++)
            {
                double ang = a * 2 * Math.PI / Rays;
                double dx = Math.Cos(ang), dy = Math.Sin(ang);

                // 背景估计：环外 [R+55, R+95]
                int nBg = 0, bgSum = 0;
                for (int r = r0 + 55; r <= r0 + 95; r += 2)
                {
                    int px = (int)Math.Round(cxx + r * dx), py = (int)Math.Round(cyy + r * dy);
                    if (px < 0 || py < 0 || px >= w || py >= h) continue;
                    bgSum += gray[py * w + px]; nBg++;
                }
                double bg = nBg > 0 ? (double)bgSum / nBg : 128;
                if (bg < 40) bg = 128;

                // 环带 [R-45, R+45] 内墨迹的径向质心
                double sw = 0, sr = 0;
                for (int r = r0 - 45; r <= r0 + 45; r++)
                {
                    int px = (int)Math.Round(cxx + r * dx), py = (int)Math.Round(cyy + r * dy);
                    if (px < 0 || py < 0 || px >= w || py >= h) continue;
                    double wgt = bg - gray[py * w + px];
                    if (wgt <= 0) continue;
                    sw += wgt; sr += wgt * r;
                }
                if (sw > 30) rc[cnt++] = sr / sw;
            }
            if (cnt < Rays / 2) return double.MaxValue;

            double med = 0;
            for (int i = 0; i < cnt; i++) med += rc[i];
            med /= cnt;
            double var = 0;
            for (int i = 0; i < cnt; i++) var += (rc[i] - med) * (rc[i] - med);
            return var / cnt;
        }

        // ------------------------------------------------------------------
        // 兜底：十字形角标（旧边缘中点法，兼容其他靶标类型）
        // ------------------------------------------------------------------

        private static TargetDetectionResult DetectCircleOnGray(byte[] gray, int w, int h, double scale, double fallbackU, double fallbackV)
        {
            var result = new TargetDetectionResult { U = fallbackU, V = fallbackV };
            int threshold = OtsuThreshold(gray, w, h);

            CircleCandidate dark = FindBestCircle(gray, w, h, threshold, true);
            CircleCandidate light = FindBestCircle(gray, w, h, threshold, false);
            CircleCandidate winner = PickBetter(dark, light);

            if (winner == null || winner.Score < MinScore)
                return result;

            double invScale = 1.0 / scale;
            result.Detected = true;
            result.U = winner.CenterX * invScale;
            result.V = winner.CenterY * invScale;
            result.Radius = winner.Radius * invScale;
            result.Score = winner.Score;
            return result;
        }

        private sealed class CircleCandidate
        {
            public float CenterX;
            public float CenterY;
            public float Radius;
            public float Score;
        }

        private static CircleCandidate PickBetter(CircleCandidate a, CircleCandidate b)
        {
            if (a == null) return b;
            if (b == null) return a;
            return a.Score >= b.Score ? a : b;
        }

        private static CircleCandidate FindBestCircle(byte[] gray, int w, int h, int threshold, bool darkTarget)
        {
            int n = w * h;
            bool[] mask = new bool[n];
            for (int i = 0; i < n; i++)
            {
                byte g = gray[i];
                mask[i] = darkTarget ? (g < threshold) : (g > threshold);
            }

            bool[] visited = new bool[n];
            int minArea = Math.Max(120, n / 1800);
            int maxArea = n / 8;   // 靶标不应超过 1/8 画面面积
            const int minPerimeter = 20;

            CircleCandidate best = null;
            var stack = new int[n];
            int[] dx = { 1, -1, 0, 0 };
            int[] dy = { 0, 0, 1, -1 };

            for (int y = 1; y < h - 1; y++)
            {
                int rowStart = y * w;
                for (int x = 1; x < w - 1; x++)
                {
                    int p0 = rowStart + x;
                    if (visited[p0] || !mask[p0]) continue;

                    int area = 0;
                    long sumX = 0, sumY = 0;
                    int minX = x, maxX = x, minY = y, maxY = y;
                    int perimeter = 0;

                    int sp = 0;
                    stack[sp++] = p0;
                    visited[p0] = true;

                    while (sp > 0)
                    {
                        int p = stack[--sp];
                        int px = p % w;
                        int py = p / w;
                        area++;
                        sumX += px;
                        sumY += py;
                        if (px < minX) minX = px;
                        if (px > maxX) maxX = px;
                        if (py < minY) minY = py;
                        if (py > maxY) maxY = py;

                        bool boundary = false;
                        for (int k = 0; k < 4; k++)
                        {
                            int nx = px + dx[k];
                            int ny = py + dy[k];
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h)
                            {
                                boundary = true;
                                continue;
                            }
                            int np = ny * w + nx;
                            if (!mask[np])
                            {
                                boundary = true;
                                continue;
                            }
                            if (!visited[np])
                            {
                                visited[np] = true;
                                stack[sp++] = np;
                            }
                        }
                        if (boundary) perimeter++;
                    }

                    if (area < minArea || area > maxArea || perimeter < minPerimeter)
                        continue;

                    float bw = maxX - minX + 1;
                    float bh = maxY - minY + 1;
                    if (bw < 8 || bh < 8)
                        continue;

                    float ratio = bw / bh;
                    float ratioScore = 1f - Math.Min(1f, Math.Abs(ratio - 1f));
                    if (ratioScore < 0.72f)
                        continue;

                    float fill = area / (bw * bh);
                    float fillScore = 1f - Math.Min(1f, Math.Abs(fill - 0.785f) / 0.5f);

                    float circularity = (float)(4.0 * Math.PI * area / ((double)perimeter * perimeter));
                    float circScore = Math.Max(0f, Math.Min(1f, circularity));

                    float score = circScore * 0.52f + ratioScore * 0.28f + fillScore * 0.20f;

                    if (best == null || score > best.Score)
                    {
                        best = new CircleCandidate
                        {
                            CenterX = (float)sumX / area,
                            CenterY = (float)sumY / area,
                            Radius = (float)Math.Sqrt(area / Math.PI),
                            Score = score
                        };
                    }
                }
            }

            return best;
        }

        /// <summary>用 LockBits 一次性取灰度（BT.601 加权），按一维数组索引 y*w+x。</summary>
        private static byte[] BuildGrayAveraged(Bitmap bmp)
        {
            int w = bmp.Width;
            int h = bmp.Height;
            byte[] gray = new byte[w * h];

            Rectangle rect = new Rectangle(0, 0, w, h);
            BitmapData data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
            try
            {
                int stride = data.Stride;
                IntPtr scan0 = data.Scan0;
                int bytes = Math.Abs(stride) * h;
                byte[] buffer = new byte[bytes];
                System.Runtime.InteropServices.Marshal.Copy(scan0, buffer, 0, bytes);

                for (int y = 0; y < h; y++)
                {
                    int srcRow = y * stride;
                    int dstRow = y * w;
                    for (int x = 0; x < w; x++)
                    {
                        int si = srcRow + x * 3; // BGR
                        int b = buffer[si];
                        int g = buffer[si + 1];
                        int r = buffer[si + 2];
                        gray[dstRow + x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
                    }
                }
            }
            finally
            {
                bmp.UnlockBits(data);
            }

            return gray;
        }

        /// <summary>
        /// 检测十字形角标中心（现场地面标志，兜底路径）。
        /// 算法：Sobel 梯度 → 找水平/垂直梯度最强点 → 评分（梯度强度 + 对称性 + 十字形度）。
        /// </summary>
        public static TargetDetectionResult DetectCrosshair(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image");
            var result = new TargetDetectionResult { U = image.Width / 2.0, V = image.Height / 2.0 };

            double scale = 1.0;
            int w = image.Width, h = image.Height;
            if (Math.Max(w, h) > DetectMaxSide)
            {
                scale = DetectMaxSide / (double)Math.Max(w, h);
                w = Math.Max(64, (int)Math.Round(image.Width * scale));
                h = Math.Max(64, (int)Math.Round(image.Height * scale));
            }

            using (var small = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(image, 0, 0, w, h);
                byte[] gray = BuildGrayAveraged(small);
                return DetectCrosshairOnGray(gray, w, h, scale, result.U, result.V);
            }
        }

        private static TargetDetectionResult DetectCrosshairOnGray(byte[] gray, int w, int h, double scale, double fallbackU, double fallbackV)
        {
            var result = new TargetDetectionResult { U = fallbackU, V = fallbackV };
            var hit = FindCrosshairCenter(gray, w, h);
            if (hit == null || hit.Score < MinCrossScore)
                return result;

            double invScale = 1.0 / scale;
            result.Detected = true;
            result.U = hit.CenterX * invScale;
            result.V = hit.CenterY * invScale;
            result.Radius = hit.ArmLen * invScale;
            result.Score = hit.Score;
            return result;
        }

        private sealed class CrosshairHit
        {
            public float CenterX;
            public float CenterY;
            public float ArmLen;
            public float Score;
        }

        /// <summary>
        /// 边缘中点法（兜底）：粗十字中心梯度≈0（在线条中间），梯度在线条边缘最强。
        /// 沿中心行累加 |gx| 找竖条左右边缘峰 → x 中心 = 两峰中点；
        /// 沿中心列累加 |gy| 找横条上下边缘峰 → y 中心 = 两峰中点。
        /// </summary>
        private static CrosshairHit FindCrosshairCenter(byte[] gray, int w, int h)
        {
            int n = w * h;
            // Sobel 梯度
            float[] gx = new float[n];
            float[] gy = new float[n];
            float maxGrad = 0;

            for (int y = 1; y < h - 1; y++)
            {
                int row = y * w;
                for (int x = 1; x < w - 1; x++)
                {
                    int i = row + x;
                    int sx = gray[i - w - 1] + 2 * gray[i - 1] + gray[i + w - 1]
                           - gray[i - w + 1] - 2 * gray[i + 1] - gray[i + w + 1];
                    int sy = gray[i - w - 1] + 2 * gray[i - w] + gray[i - w + 1]
                       - gray[i + w - 1] - 2 * gray[i + w] - gray[i + w + 1];
                    float mag = (float)Math.Sqrt(sx * sx + sy * sy);
                    gx[i] = sx;
                    gy[i] = sy;
                    if (mag > maxGrad) maxGrad = mag;
                }
            }

            if (maxGrad < 1f) return null;
            float invMax = 1f / maxGrad;

            // 中心区域
            int cx0 = w / 4, cx1 = w * 3 / 4;
            int cy0 = h / 4, cy1 = h * 3 / 4;

            // ---- 找竖条左右边缘：沿中心行累加 |gx|，找两个最强峰 ----
            int scanY0 = cy0 + (cy1 - cy0) / 4;
            int scanY1 = cy0 + 3 * (cy1 - cy0) / 4;
            float[] colSumGx = new float[w];
            for (int y = scanY0; y < scanY1; y++)
                for (int x = cx0; x < cx1; x++)
                    colSumGx[x] += Math.Abs(gx[y * w + x]) * invMax;

            const int minSep = 4, maxSep = 50;
            var peaksX = CollectPeaks(colSumGx, cx0, cx1, minSep);
            int peak1X, peak2X; float peak1Val, peak2Val;
            if (!BestPair(peaksX, minSep, maxSep, out peak1X, out peak1Val, out peak2X, out peak2Val))
                return null;

            // ---- 找横条上下边缘：沿中心列累加 |gy|，配对规则同上 ----
            int scanX0 = cx0 + (cx1 - cx0) / 4;
            int scanX1 = cx0 + 3 * (cx1 - cx0) / 4;
            float[] rowSumGy = new float[h];
            for (int x = scanX0; x < scanX1; x++)
                for (int y = cy0; y < cy1; y++)
                    rowSumGy[y] += Math.Abs(gy[y * w + x]) * invMax;

            var peaksY = CollectPeaks(rowSumGy, cy0, cy1, minSep);
            int peak1Y, peak2Y; float peak1YVal, peak2YVal;
            if (!BestPair(peaksY, minSep, maxSep, out peak1Y, out peak1YVal, out peak2Y, out peak2YVal))
                return null;

            // 亚像素精化：抛物线插值峰位
            peak1X = RefinePeak(colSumGx, peak1X); peak2X = RefinePeak(colSumGx, peak2X);
            peak1Y = RefinePeak(rowSumGy, peak1Y); peak2Y = RefinePeak(rowSumGy, peak2Y);

            float centerX = (peak1X + peak2X) * 0.5f;
            float centerY = (peak1Y + peak2Y) * 0.5f;
            float armLen = (Math.Abs(peak2X - peak1X) + Math.Abs(peak2Y - peak1Y)) * 0.5f;

            // 评分：边缘梯度强度（归一化到 [0,1]）× 对称度
            float xSym = 1f - Math.Min(1f, Math.Abs((peak2X - centerX) - (centerX - peak1X)) / (armLen + 1f));
            float ySym = 1f - Math.Min(1f, Math.Abs((peak2Y - centerY) - (centerY - peak1Y)) / (armLen + 1f));
            int scanLenX = Math.Max(1, scanY1 - scanY0);   // x 峰累加行数
            int scanLenY = Math.Max(1, scanX1 - scanX0);   // y 峰累加列数
            float edgeStrength = (peak1Val + peak2Val) / (2f * scanLenX)
                              + (peak1YVal + peak2YVal) / (2f * scanLenY);
            edgeStrength *= 0.5f;   // 两方向均值，归一化到 [0,1]
            float score = edgeStrength * 0.5f + (xSym + ySym) * 0.25f + Math.Min(armLen / 40f, 1f) * 0.25f;

            if (score < MinCrossScore) return null;

            return new CrosshairHit
            {
                CenterX = centerX,
                CenterY = centerY,
                ArmLen = armLen,
                Score = score
            };
        }

        private sealed class Peak { public int Pos; public float Val; }

        /// <summary>收集轮廓的局部极大峰（±minSep 非极大抑制）。</summary>
        private static List<Peak> CollectPeaks(float[] profile, int x0, int x1, int minSep)
        {
            var peaks = new List<Peak>();
            for (int x = x0 + 2; x < x1 - 2; x++)
            {
                if (profile[x] <= 0.01f) continue;
                bool isMax = profile[x] >= profile[x - 1] && profile[x] >= profile[x + 1]
                          && profile[x] >= profile[x - minSep] && profile[x] >= profile[x + minSep];
                if (isMax) peaks.Add(new Peak { Pos = x, Val = profile[x] });
            }
            return peaks;
        }

        /// <summary>在 [minSep, maxSep] 间距内找最强峰对（两峰取 min 强度——两边缘都要强）。</summary>
        private static bool BestPair(List<Peak> peaks, int minSep, int maxSep,
            out int bestA, out float bestAVal, out int bestB, out float bestBVal)
        {
            bestA = bestB = -1; bestAVal = bestBVal = 0;
            float bestScore = 0;
            for (int i = 0; i < peaks.Count; i++)
                for (int j = i + 1; j < peaks.Count; j++)
                {
                    int sep = Math.Abs(peaks[j].Pos - peaks[i].Pos);
                    if (sep < minSep || sep > maxSep) continue;
                    float s = Math.Min(peaks[i].Val, peaks[j].Val);
                    if (s > bestScore)
                    {
                        bestScore = s;
                        bestA = peaks[i].Pos; bestAVal = peaks[i].Val;
                        bestB = peaks[j].Pos; bestBVal = peaks[j].Val;
                    }
                }
            return bestA >= 0;
        }

        /// <summary>抛物线插值亚像素峰位精化。</summary>
        private static int RefinePeak(float[] profile, int x)
        {
            if (x <= 0 || x >= profile.Length - 1) return x;
            float a = profile[x - 1], b = profile[x], c = profile[x + 1];
            float denom = a - 2f * b + c;
            if (Math.Abs(denom) < 1e-6f) return x;
            float off = 0.5f * (a - c) / denom;
            if (float.IsNaN(off) || off < -1f || off > 1f) return x;
            return x + (int)Math.Round(off);
        }

        private static int OtsuThreshold(byte[] gray, int w, int h)
        {
            int[] hist = new int[256];
            int total = w * h;
            for (int i = 0; i < total; i++)
                hist[gray[i]]++;

            double sum = 0;
            for (int i = 0; i < 256; i++) sum += i * hist[i];

            double sumB = 0;
            int wB = 0;
            int wF;
            double maxVar = 0;
            int threshold = 127;

            for (int t = 0; t < 256; t++)
            {
                wB += hist[t];
                if (wB == 0) continue;
                wF = total - wB;
                if (wF == 0) break;

                sumB += t * hist[t];
                double mB = sumB / wB;
                double mF = (sum - sumB) / wF;
                double varBetween = (double)wB * wF * (mB - mF) * (mB - mF);

                if (varBetween > maxVar)
                {
                    maxVar = varBetween;
                    threshold = t;
                }
            }
            return threshold;
        }
    }
}
