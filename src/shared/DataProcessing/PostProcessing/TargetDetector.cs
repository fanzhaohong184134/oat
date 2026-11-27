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
    /// 靶标（圆形靶标/靶心）中心检测器。
    /// 对应《校准与测量流程》Step 4「靶标检测」：对每帧图像检出靶标中心原始像素坐标。
    /// 像素访问统一走 LockBits，避免 GetPixel 的逐像素 GDI+ 调用开销。
    /// </summary>
    public static class TargetDetector
    {
        private const int DetectMaxSide = 960;
        private const double MinScore = 0.52;

        /// <summary>
        /// 检测图像中的靶标中心。
        /// 失败时返回 Detected=false，U/V 回退为图像中心（不参与解算，仅用于标注兜底）。
        /// </summary>
        public static TargetDetectionResult Detect(Bitmap image)
        {
            if (image == null) throw new ArgumentNullException("image");

            var result = new TargetDetectionResult
            {
                U = image.Width / 2.0,
                V = image.Height / 2.0
            };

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
            int maxArea = n / 2;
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
                    score += Math.Min(0.2f, area / (float)n);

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
