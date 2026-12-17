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
        /// Sobel 梯度 + 十字形评分：找水平/垂直梯度最强且对称的交叉点。
        /// 支持"两个十字连起来"靶标——收集多个十字候选，取质心作为靶心。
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
                    // Sobel X
                    int sx = gray[i - w - 1] + 2 * gray[i - 1] + gray[i + w - 1]
                           - gray[i - w + 1] - 2 * gray[i + 1] - gray[i + w + 1];
                    // Sobel Y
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

            // 在图像中心区域搜索（十字靶标一般在画面中央附近）
            int cx0 = w / 4, cx1 = w * 3 / 4;
            int cy0 = h / 4, cy1 = h * 3 / 4;

            // 收集所有十字候选（局部极大值 + 非极大抑制）
            var candidates = new System.Collections.Generic.List<CrosshairHit>();
            const float suppressRadius = 12f; // 非极大抑制半径（缩略图像素）

            for (int y = cy0; y < cy1; y += 2)
            {
                for (int x = cx0; x < cx1; x += 2)
                {
                    int i = y * w + x;
                    float hGrad = Math.Abs(gx[i]) * invMax;
                    float vGrad = Math.Abs(gy[i]) * invMax;

                    // 十字形需要水平+垂直梯度都强
                    if (hGrad < 0.15f || vGrad < 0.15f) continue;

                    float armH = MeasureArm(gray, gx, gy, w, h, x, y, true, invMax);
                    float armV = MeasureArm(gray, gx, gy, w, h, x, y, false, invMax);
                    if (armH < 8 || armV < 8) continue;

                    float minArm = Math.Min(armH, armV);
                    float maxArm = Math.Max(armH, armV);
                    float symmetry = 1f - Math.Min(1f, (maxArm - minArm) / (maxArm + 1f));

                    float crossScore = (hGrad + vGrad) * 0.5f * symmetry * 0.6f
                                     + Math.Min(minArm / 40f, 1f) * 0.4f;

                    // 非极大抑制：与已有候选距离过近则跳过
                    bool suppressed = false;
                    foreach (var c in candidates)
                    {
                        float dx = c.CenterX - x, dy = c.CenterY - y;
                        if (dx * dx + dy * dy < suppressRadius * suppressRadius)
                        {
                            suppressed = true;
                            break;
                        }
                    }
                    if (suppressed) continue;

                    candidates.Add(new CrosshairHit
                    {
                        CenterX = x,
                        CenterY = y,
                        ArmLen = (armH + armV) * 0.5f,
                        Score = crossScore
                    });
                }
            }

            if (candidates.Count == 0) return null;

            // 按评分排序
            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));

            // 取前 2 个候选：若两个十字连在一起，靶心 = 两十字中心的中点
            if (candidates.Count >= 2)
            {
                var c0 = candidates[0];
                var c1 = candidates[1];
                // 两个十字应水平或垂直对齐（连在一起）
                float dx = Math.Abs(c0.CenterX - c1.CenterX);
                float dy = Math.Abs(c0.CenterY - c1.CenterY);
                bool aligned = dx < 4f || dy < 4f; // 近似水平或垂直对齐
                if (aligned)
                {
                    // 靶心 = 两十字中点；评分 = 两候选评分均值
                    return new CrosshairHit
                    {
                        CenterX = (c0.CenterX + c1.CenterX) * 0.5f,
                        CenterY = (c0.CenterY + c1.CenterY) * 0.5f,
                        ArmLen = (c0.ArmLen + c1.ArmLen) * 0.5f,
                        Score = (c0.Score + c1.Score) * 0.5f
                    };
                }
            }

            // 单个十字：直接返回
            return candidates[0];
        }

        /// <summary>
        /// 从中心沿指定方向测量梯度臂长（梯度持续显著的像素数）。
        /// </summary>
        private static float MeasureArm(byte[] gray, float[] gx, float[] gy,
            int w, int h, int cx, int cy, bool horizontal, float invMax)
        {
            float len = 0;
            int step = horizontal ? 1 : w;

            // 正方向
            for (int d = 1; d < Math.Max(w, h) / 2; d++)
            {
                int x = cx + (horizontal ? d : 0);
                int y = cy + (horizontal ? 0 : d);
                if (x < 0 || x >= w || y < 0 || y >= h) break;
                int i = y * w + x;
                float grad = horizontal ? Math.Abs(gy[i]) : Math.Abs(gx[i]);
                if (grad * invMax < 0.08f) break;
                len++;
            }
            // 负方向
            for (int d = 1; d < Math.Max(w, h) / 2; d++)
            {
                int x = cx - (horizontal ? d : 0);
                int y = cy - (horizontal ? d : 0);
                if (x < 0 || x >= w || y < 0 || y >= h) break;
                int i = y * w + x;
                float grad = horizontal ? Math.Abs(gy[i]) : Math.Abs(gx[i]);
                if (grad * invMax < 0.08f) break;
                len++;
            }
            return len;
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
