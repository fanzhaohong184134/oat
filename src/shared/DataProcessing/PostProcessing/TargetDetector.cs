using System;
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

                // 圆形检测
                var circle = DetectCircleOnGray(gray, w, h, scale, image.Width / 2.0, image.Height / 2.0);
                // 十字形检测
                var crosshair = DetectCrosshairOnGray(gray, w, h, scale, image.Width / 2.0, image.Height / 2.0);

                // 取评分更高的结果
                if (circle.Detected && crosshair.Detected)
                    return circle.Score >= crosshair.Score ? circle : crosshair;
                if (circle.Detected) return circle;
                if (crosshair.Detected) return crosshair;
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
        /// 检测十字形角标中心（现场地面标志）。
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
        /// 边缘中点法：粗十字中心梯度≈0（在线条中间），梯度在线条边缘最强。
        /// 沿中心行累加 |gx| 找竖条左右边缘峰 → x 中心 = 两峰中点；
        /// 沿中心列累加 |gy| 找横条上下边缘峰 → y 中心 = 两峰中点。
        /// 兼容细十字（边缘峰紧邻中心）与粗十字（边缘峰远离中心）。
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
            // 取中心行附近多行的平均，减少噪声
            int scanY0 = cy0 + (cy1 - cy0) / 4;
            int scanY1 = cy0 + 3 * (cy1 - cy0) / 4;
            float[] colSumGx = new float[w];
            for (int y = scanY0; y < scanY1; y++)
                for (int x = cx0; x < cx1; x++)
                    colSumGx[x] += Math.Abs(gx[y * w + x]) * invMax;

            // 找两个最强峰（左边缘 + 右边缘）
            int peak1X = -1, peak2X = -1;
            float peak1Val = 0, peak2Val = 0;
            int minSep = 6; // 两峰最小间距（避免同一边缘的多个梯度峰）
            for (int x = cx0 + 2; x < cx1 - 2; x++)
            {
                if (colSumGx[x] > peak1Val)
                {
                    peak2Val = peak1Val; peak2X = peak1X;
                    peak1Val = colSumGx[x]; peak1X = x;
                }
                else if (colSumGx[x] > peak2Val && Math.Abs(x - peak1X) > minSep)
                {
                    peak2Val = colSumGx[x]; peak2X = x;
                }
            }
            // 若只找到一个峰，尝试在另一侧找次峰
            if (peak2X < 0)
            {
                for (int x = cx0 + 2; x < cx1 - 2; x++)
                {
                    if (Math.Abs(x - peak1X) <= minSep) continue;
                    if (colSumGx[x] > peak2Val) { peak2Val = colSumGx[x]; peak2X = x; }
                }
            }

            // ---- 找横条上下边缘：沿中心列累加 |gy|，找两个最强峰 ----
            int scanX0 = cx0 + (cx1 - cx0) / 4;
            int scanX1 = cx0 + 3 * (cx1 - cx0) / 4;
            float[] rowSumGy = new float[h];
            for (int x = scanX0; x < scanX1; x++)
                for (int y = cy0; y < cy1; y++)
                    rowSumGy[y] += Math.Abs(gy[y * w + x]) * invMax;

            int peak1Y = -1, peak2Y = -1;
            float peak1YVal = 0, peak2YVal = 0;
            for (int y = cy0 + 2; y < cy1 - 2; y++)
            {
                if (rowSumGy[y] > peak1YVal)
                {
                    peak2YVal = peak1YVal; peak2Y = peak1Y;
                    peak1YVal = rowSumGy[y]; peak1Y = y;
                }
                else if (rowSumGy[y] > peak2YVal && Math.Abs(y - peak1Y) > minSep)
                {
                    peak2YVal = rowSumGy[y]; peak2Y = y;
                }
            }
            if (peak2Y < 0)
            {
                for (int y = cy0 + 2; y < cy1 - 2; y++)
                {
                    if (Math.Abs(y - peak1Y) <= minSep) continue;
                    if (rowSumGy[y] > peak2YVal) { peak2YVal = rowSumGy[y]; peak2Y = y; }
                }
            }

            // 评估：需要两个方向都找到边缘峰
            if (peak1X < 0 || peak2X < 0 || peak1Y < 0 || peak2Y < 0)
                return null;

            float centerX = (peak1X + peak2X) * 0.5f;
            float centerY = (peak1Y + peak2Y) * 0.5f;
            float armLen = (Math.Abs(peak2X - peak1X) + Math.Abs(peak2Y - peak1Y)) * 0.5f;

            // 评分：边缘梯度强度（归一化到 [0,1]）× 对称度（两边缘距离相近 = 对称）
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
