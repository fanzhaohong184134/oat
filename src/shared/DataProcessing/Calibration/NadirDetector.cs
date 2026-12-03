using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace dsat.DataProcessing.Calibration
{
    /// <summary>
    /// 铅垂线天底点检测器：从图像中定位铅垂线的像素位置。
    /// 铅垂线在图像中表现为一条从边缘延伸到天底点的直线（或弧线），
    /// 天底点是铅垂线与图像中心的最近点。
    /// 算法：Sobel 梯度 → 沿梯度方向追踪 → 找到梯度汇聚点（天底点）。
    /// </summary>
    public static class NadirDetector
    {
        /// <summary>
        /// 检测图像中的天底点（铅垂线汇聚点）。
        /// 返回像素坐标 (u, v)；失败返回 false。
        /// </summary>
        public static bool TryDetect(Bitmap image, out double u, out double v)
        {
            u = image.Width / 2.0;
            v = image.Height / 2.0;

            if (image == null) return false;

            // 缩放
            double scale = 1.0;
            int w = image.Width, h = image.Height;
            if (Math.Max(w, h) > 960)
            {
                scale = 960.0 / Math.Max(w, h);
                w = Math.Max(64, (int)Math.Round(image.Width * scale));
                h = Math.Max(64, (int)Math.Round(image.Height * scale));
            }

            byte[] gray;
            using (var small = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(image, 0, 0, w, h);
                gray = BuildGray(small);
            }

            // Sobel 梯度
            float[] gx = new float[w * h];
            float[] gy = new float[w * h];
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

            if (maxGrad < 1f) return false;
            float invMax = 1f / maxGrad;

            // 在图像中心区域搜索天底点
            int cx0 = w / 4, cx1 = w * 3 / 4;
            int cy0 = h / 4, cy1 = h * 3 / 4;

            double bestScore = 0;
            double bestU = 0, bestV = 0;

            for (int y = cy0; y < cy1; y += 2)
            {
                for (int x = cx0; x < cx1; x += 2)
                {
                    int i = y * w + x;
                    float hGrad = Math.Abs(gx[i]) * invMax;
                    float vGrad = Math.Abs(gy[i]) * invMax;

                    // 天底点附近梯度方向应指向中心（梯度汇聚）
                    float gradMag = (float)Math.Sqrt(hGrad * hGrad + vGrad * vGrad);
                    if (gradMag < 0.1f) continue;

                    // 评分：梯度方向指向中心 + 梯度强度
                    float dx = x - w / 2.0f;
                    float dy = y - h / 2.0f;
                    float dist = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 1f) dist = 1f;

                    float dirX = gx[i] / (float)Math.Sqrt(gx[i] * gx[i] + gy[i] * gy[i] + 1e-6f);
                    float dirY = gy[i] / (float)Math.Sqrt(gx[i] * gx[i] + gy[i] * gy[i] + 1e-6f);

                    // 梯度方向与到中心方向的一致性
                    float cosAngle = (dirX * dx + dirY * dy) / dist;
                    float consistency = Math.Max(0, cosAngle);

                    float score = gradMag * consistency;

                    if (score > bestScore)
                    {
                        bestScore = score;
                        bestU = x;
                        bestV = y;
                    }
                }
            }

            if (bestScore < 0.1f) return false;

            double invScale = 1.0 / scale;
            u = bestU * invScale;
            v = bestV * invScale;
            return true;
        }

        /// <summary>
        /// 在图像上标注天底点（用于向导可视化）。
        /// </summary>
        public static Bitmap DrawNadir(Bitmap image, double u, double v)
        {
            var bmp = new Bitmap(image);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                // 天底点十字
                g.DrawLine(new Pen(Color.Red, 2), (float)u - 12, (float)v, (float)u + 12, (float)v);
                g.DrawLine(new Pen(Color.Red, 2), (float)u, (float)v - 12, (float)u, (float)v + 12);
                g.DrawEllipse(new Pen(Color.Red, 2), (float)u - 6, (float)v - 6, 12, 12);
            }
            return bmp;
        }

        private static byte[] BuildGray(Bitmap bmp)
        {
            int w = bmp.Width, h = bmp.Height;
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
                        int si = srcRow + x * 3;
                        int b = buffer[si], g = buffer[si + 1], r = buffer[si + 2];
                        gray[dstRow + x] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
                    }
                }
            }
            finally { bmp.UnlockBits(data); }
            return gray;
        }
    }
}
