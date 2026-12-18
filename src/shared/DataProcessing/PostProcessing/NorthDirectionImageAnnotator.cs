using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Text;
using System.Collections.Generic;
using dsat.DataProcessing.Calibration;

namespace dsat.DataProcessing.PostProcessing
{
    public sealed class NorthDirectionImageAnnotatorResult
    {
        public int SuccessCount { get; set; }
        public int FailedCount { get; set; }
        public string OutputDirectory { get; set; }
        public string ManifestCsvPath { get; set; }
    }

    public static class NorthDirectionImageAnnotator
    {
        public static NorthDirectionImageAnnotatorResult AnnotateFrames(
            System.Collections.Generic.IEnumerable<SyncedFrame> frames,
            CalibrationConfig config,
            string outputDirectory,
            bool drawDetectedCircleOutline,
            bool metadataOnlyMode)
        {
            if (frames == null) throw new ArgumentNullException("frames");
            if (config == null) throw new ArgumentNullException("config");
            if (string.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentNullException("outputDirectory");

            Directory.CreateDirectory(outputDirectory);
            var result = new NorthDirectionImageAnnotatorResult { OutputDirectory = outputDirectory };
            var csv = new StringBuilder();
            csv.AppendLine("index,timestamp,file_name,source_path,output_path,north_deg,origin_x,origin_y,circle_detected,status,message");
            int rowIndex = 0;

            foreach (var frame in frames)
            {
                try
                {
                    if (frame == null || frame.Camera == null || frame.InterpolatedImu == null)
                    {
                        result.FailedCount++;
                        csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "{0},,,,,,,,,FAIL,Invalid frame or missing camera/imu data", rowIndex++));
                        continue;
                    }

                    string src = frame.Camera.FilePath;
                    if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
                    {
                        result.FailedCount++;
                        csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "{0},{1},\"{2}\",\"{3}\",,,,,FAIL,Source image not found", rowIndex++,
                            frame.Camera.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                            EscapeCsv(frame.Camera.FileName),
                            EscapeCsv(src ?? string.Empty)));
                        continue;
                    }

                    using (var original = new Bitmap(src))
                    using (var canvas = new Bitmap(original.Width, original.Height, PixelFormat.Format24bppRgb))
                    using (var g = Graphics.FromImage(canvas))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(original, 0, 0, original.Width, original.Height);

                        PointF origin;
                        float detectedRadius;
                        bool circleDetected = ResolveTargetOrigin(frame, original, out origin, out detectedRadius);

                        // 真北在图像中的方位角(自图像右轴 X_cam 逆时针为正, 图像上方为正)
                        //   heading = AngleZ + D + ψ_offset  (与 OffsetCalculator 同一约定)
                        double northDeg = NormalizeDegrees(frame.InterpolatedImu.AngleZ + config.MagneticDeclination + config.PsiOffset);
                        // 天底点(0B 铅垂线标定结果，像素)：从靶心画方向线指向天底点并标记
                        bool hasNadir = Math.Abs(config.NadirU) > 0 && Math.Abs(config.NadirV) > 0;
                        if (!metadataOnlyMode)
                        {
                            DrawNorthArrow(g, canvas.Width, canvas.Height, northDeg, origin, detectedRadius, circleDetected, drawDetectedCircleOutline, config.NadirU, config.NadirV, hasNadir);
                        }

                        string outputPath = GetOutputPath(outputDirectory, frame.Camera.FileName, result.SuccessCount);
                        // 单次编码：编码为 JPEG 字节，手工插入 EXIF，再落盘。
                        SaveJpegWithNorthMetadata(canvas, outputPath, northDeg, origin, circleDetected, metadataOnlyMode);
                        result.SuccessCount++;

                        csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                            "{0},{1},\"{2}\",\"{3}\",\"{4}\",{5:F3},{6:F1},{7:F1},{8},OK,",
                            rowIndex++,
                            frame.Camera.Timestamp.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture),
                            EscapeCsv(frame.Camera.FileName),
                            EscapeCsv(src),
                            EscapeCsv(outputPath),
                            northDeg,
                            origin.X,
                            origin.Y,
                            circleDetected ? "Y" : "N"));
                    }
                }
                catch
                {
                    result.FailedCount++;
                    csv.AppendLine(string.Format(CultureInfo.InvariantCulture,
                        "{0},,,,,,,,,FAIL,Unexpected error during image annotation", rowIndex++));
                }
            }

            result.ManifestCsvPath = Path.Combine(
                outputDirectory,
                "north_direction_manifest_" + DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture) + ".csv");
            File.WriteAllText(result.ManifestCsvPath, csv.ToString(), Encoding.UTF8);

            return result;
        }

        /// <summary>
        /// 取得靶标原点：优先用已解算帧里的去畸变靶心；否则回退图像中心（仅用于标注）。
        /// </summary>
        private static bool ResolveTargetOrigin(SyncedFrame frame, Bitmap original, out PointF origin, out float radius)
        {
            if (frame.TargetDetected)
            {
                origin = new PointF((float)frame.TargetURaw, (float)frame.TargetVRaw);
                radius = (float)frame.TargetRadiusRaw;
                return true;
            }

            origin = new PointF(original.Width / 2f, original.Height / 2f);
            radius = Math.Max(18f, Math.Min(original.Width, original.Height) * 0.05f);
            return false;
        }

        private static void DrawNorthArrow(Graphics g, int width, int height, double northDeg, PointF origin, float detectedRadius, bool circleDetected, bool drawDetectedCircleOutline, double nadirU, double nadirV, bool hasNadir)
        {
            float cx = origin.X;
            float cy = origin.Y;
            float radius = Math.Max(30f, Math.Min(width, height) * 0.18f);
            // 图像角 rad: 自图像右轴逆时针(图像上方为正) ⇒ rad=0 指向图像右, rad=90° 指向图像上
            double rad = northDeg * Math.PI / 180.0;
            float tipX = cx + (float)(radius * Math.Cos(rad));
            float tipY = cy - (float)(radius * Math.Sin(rad));

            using (var halo = new Pen(Color.FromArgb(180, 0, 0, 0), 7f))
            using (var pen = new Pen(Color.FromArgb(245, 24, 24), 4f))
            using (var ring = new Pen(Color.FromArgb(210, 255, 255, 255), 2f))
            using (var brush = new SolidBrush(Color.FromArgb(245, 24, 24)))
            using (var font = new Font("Microsoft YaHei UI", Math.Max(11f, Math.Min(width, height) * 0.03f), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var textBrush = new SolidBrush(Color.White))
            {
                // Origin ring: circle center if detected, otherwise image center fallback.
                g.DrawEllipse(ring, cx - 6f, cy - 6f, 12f, 12f);
                // 标定中心标记：贯穿整图的十字中间线（水平+垂直中线经过靶心延伸到图像边缘），四端带方向标志
                using (var crossHalo = new Pen(Color.FromArgb(210, 255, 255, 255), 5f))
                using (var crossPen = new Pen(Color.FromArgb(245, 24, 24), 2.5f))
                {
                    // 水平中线：从左边缘到右边缘，经过靶心
                    g.DrawLine(crossHalo, 0f, cy, width, cy);
                    g.DrawLine(crossPen, 0f, cy, width, cy);
                    // 垂直中线：从上边缘到下边缘，经过靶心
                    g.DrawLine(crossHalo, cx, 0f, cx, height);
                    g.DrawLine(crossPen, cx, 0f, cx, height);

                    // 四端方向标志：图像边缘处画小三角箭头 + N/E/S/W 标签
                    float arrowSz = Math.Max(10f, Math.Min(width, height) * 0.02f);
                    // 上端=N（图像顶部）
                    DrawDirMarker(g, brush, textBrush, font, crossHalo, crossPen, cx, 0f, 0, -1, "N", arrowSz, width, height);
                    // 下端=S（图像底部）
                    DrawDirMarker(g, brush, textBrush, font, crossHalo, crossPen, cx, height, 0, 1, "S", arrowSz, width, height);
                    // 左端=W（图像左边缘）
                    DrawDirMarker(g, brush, textBrush, font, crossHalo, crossPen, 0f, cy, -1, 0, "W", arrowSz, width, height);
                    // 右端=E（图像右边缘）
                    DrawDirMarker(g, brush, textBrush, font, crossHalo, crossPen, width, cy, 1, 0, "E", arrowSz, width, height);
                }
                if (circleDetected && drawDetectedCircleOutline)
                {
                    float rr = Math.Max(10f, Math.Min(400f, detectedRadius));
                    // 圆形靶标：画圆轮廓
                    using (var cp = new Pen(Color.FromArgb(180, 255, 208, 0), 2f))
                    {
                        g.DrawEllipse(cp, cx - rr, cy - rr, rr * 2f, rr * 2f);
                    }
                }

                // 天底点：从靶心出发的方向线指向天底点，端点标记"天底"
                if (hasNadir && nadirU > 0 && nadirV > 0 && nadirU < width && nadirV < height)
                {
                    float nx = (float)nadirU, ny = (float)nadirV;
                    using (var nHalo = new Pen(Color.FromArgb(200, 255, 255, 255), 5f))
                    using (var nLine = new Pen(Color.FromArgb(70, 110, 220), 2.5f))
                    using (var nDot = new SolidBrush(Color.FromArgb(70, 110, 220)))
                    using (var nRing = new Pen(Color.FromArgb(255, 255, 255), 2f))
                    {
                        g.DrawLine(nHalo, cx, cy, nx, ny);
                        g.DrawLine(nLine, cx, cy, nx, ny);
                        g.DrawEllipse(nRing, nx - 8f, ny - 8f, 16f, 16f);
                        g.FillEllipse(nDot, nx - 5f, ny - 5f, 10f, 10f);

                        string nLabel = "天底";
                        var nLabelSize = g.MeasureString(nLabel, font);
                        float ntx = nx + 12f, nty = ny - nLabelSize.Height - 2f;
                        if (ntx + nLabelSize.Width > width - 4f) ntx = nx - 12f - nLabelSize.Width;
                        if (nty < 2f) nty = 2f;
                        g.FillRectangle(new SolidBrush(Color.FromArgb(140, 0, 0, 0)), ntx - 2f, nty - 1f, nLabelSize.Width + 4f, nLabelSize.Height + 2f);
                        g.DrawString(nLabel, font, textBrush, ntx, nty);
                    }
                }
                g.DrawLine(halo, cx, cy, tipX, tipY);
                g.DrawLine(pen, cx, cy, tipX, tipY);

                var ux = tipX - cx;
                var uy = tipY - cy;
                var len = (float)Math.Sqrt(ux * ux + uy * uy);
                if (len < 1f) len = 1f;
                ux /= len;
                uy /= len;

                float arrowSize = Math.Max(10f, radius * 0.16f);
                var leftX = tipX - arrowSize * ux + arrowSize * 0.55f * uy;
                var leftY = tipY - arrowSize * uy - arrowSize * 0.55f * ux;
                var rightX = tipX - arrowSize * ux - arrowSize * 0.55f * uy;
                var rightY = tipY - arrowSize * uy + arrowSize * 0.55f * ux;
                g.FillPolygon(brush, new[]
                {
                    new PointF(tipX, tipY),
                    new PointF(leftX, leftY),
                    new PointF(rightX, rightY)
                });

                string label = "N " + northDeg.ToString("F1", CultureInfo.InvariantCulture) + "°";
                var labelSize = g.MeasureString(label, font);
                float tx = tipX + 6f;
                float ty = tipY - labelSize.Height - 4f;
                if (tx + labelSize.Width > width - 4f) tx = width - labelSize.Width - 4f;
                if (ty < 2f) ty = 2f;

                using (var bg = new SolidBrush(Color.FromArgb(140, 0, 0, 0)))
                {
                    g.FillRectangle(bg, tx - 2f, ty - 1f, labelSize.Width + 4f, labelSize.Height + 2f);
                }
                g.DrawString(label, font, textBrush, tx, ty);
            }
        }

        /// <summary>
        /// 在十字中间线端点（图像边缘）绘制方向标志：白色小圆底 + 红色小三角箭头（指向端外方向）+ N/E/S/W 标签。
        /// </summary>
        private static void DrawDirMarker(Graphics g, SolidBrush brush, SolidBrush textBrush, Font font,
            Pen haloPen, Pen linePen, float x, float y, float dx, float dy, string label, float arrowSz, int width, int height)
        {
            // 端点小圆底（白晕 + 红圈），让方向标志在图像边缘醒目
            g.DrawEllipse(haloPen, x - arrowSz, y - arrowSz, arrowSz * 2f, arrowSz * 2f);
            g.DrawEllipse(linePen, x - arrowSz, y - arrowSz, arrowSz * 2f, arrowSz * 2f);

            // 小三角箭头：指向端外方向 (dx,dy)
            float len = (float)Math.Sqrt(dx * dx + dy * dy);
            if (len < 1e-6f) return;
            float ux = dx / len, uy = dy / len;
            // 箭头基点在端点向内缩进一点，尖端在端点外侧
            float baseX = x - ux * arrowSz * 0.6f, baseY = y - uy * arrowSz * 0.6f;
            float tipX = x + ux * arrowSz * 0.9f, tipY = y + uy * arrowSz * 0.9f;
            // 垂直方向偏移
            float px = -uy, py = ux;
            g.FillPolygon(brush, new[]
            {
                new PointF(tipX, tipY),
                new PointF(baseX + px * arrowSz * 0.5f, baseY + py * arrowSz * 0.5f),
                new PointF(baseX - px * arrowSz * 0.5f, baseY - py * arrowSz * 0.5f),
            });

            // 标签 N/E/S/W：放在端点内侧，避免被图像边界裁掉
            var labelSize = g.MeasureString(label, font);
            float lx = x - ux * (arrowSz + labelSize.Width + 6f) - labelSize.Width * 0.5f * (dx != 0 ? 1 : 0);
            float ly = y - uy * (arrowSz + labelSize.Height + 6f) - labelSize.Height * 0.5f * (dy != 0 ? 1 : 0);
            // 简化：按方向贴边放置
            if (dy < 0) { lx = x - labelSize.Width * 0.5f; ly = y + arrowSz + 4f; }        // 上端：标签在下方
            else if (dy > 0) { lx = x - labelSize.Width * 0.5f; ly = y - arrowSz - labelSize.Height - 4f; } // 下端：标签在上方
            else if (dx < 0) { lx = x + arrowSz + 4f; ly = y - labelSize.Height * 0.5f; }   // 左端：标签在右方
            else { lx = x - arrowSz - labelSize.Width - 4f; ly = y - labelSize.Height * 0.5f; } // 右端：标签在左方
            // 防止标签越界
            lx = Math.Max(2f, Math.Min(width - labelSize.Width - 2f, lx));
            ly = Math.Max(2f, Math.Min(height - labelSize.Height - 2f, ly));
            using (var bg = new SolidBrush(Color.FromArgb(150, 0, 0, 0)))
            {
                g.FillRectangle(bg, lx - 2f, ly - 1f, labelSize.Width + 4f, labelSize.Height + 2f);
            }
            g.DrawString(label, font, textBrush, lx, ly);
        }

        /// <summary>
        /// 单次 JPEG 编码：把画布编码为 JPEG 字节 → 手工插入 EXIF APP1(UserComment) 段 → 落盘。
        /// 说明：GDI+ 的 SetPropertyItem 只有在源图已含 EXIF APP1 段时才会真正写入，
        /// 对纯编码产生的 JPEG 会被静默丢弃，因此这里直接构造最小 EXIF 段插入。
        /// </summary>
        private static void SaveJpegWithNorthMetadata(Bitmap canvas, string outputPath,
            double northDeg, PointF origin, bool circleDetected, bool metadataOnlyMode)
        {
            byte[] jpeg = EncodeJpeg(canvas);
            byte[] withExif = TryInsertExifUserComment(jpeg, northDeg, origin, circleDetected, metadataOnlyMode);
            File.WriteAllBytes(outputPath, withExif ?? jpeg);
        }

        private static byte[] EncodeJpeg(Bitmap bitmap)
        {
            var codec = JpegCodec;
            using (var ms = new MemoryStream())
            {
                if (codec != null)
                {
                    try
                    {
                        using (var quality = new EncoderParameters(1))
                        {
                            quality.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
                            bitmap.Save(ms, codec, quality);
                        }
                    }
                    catch
                    {
                        ms.SetLength(0);
                        bitmap.Save(ms, ImageFormat.Jpeg);
                    }
                }
                else
                {
                    bitmap.Save(ms, ImageFormat.Jpeg);
                }
                return ms.ToArray();
            }
        }

        /// <summary>
        /// 在 JPEG 的 SOI(FF D8) 之后插入一个最小 EXIF APP1 段，仅含 UserComment(0x9286)。
        /// 任何异常/非法输入会回退返回 null，调用方写原始 JPEG。
        /// </summary>
        private static byte[] TryInsertExifUserComment(byte[] jpegBytes,
            double northDeg, PointF origin, bool circleDetected, bool metadataOnlyMode)
        {
            try
            {
                if (jpegBytes == null || jpegBytes.Length < 4
                    || jpegBytes[0] != 0xFF || jpegBytes[1] != 0xD8)
                    return null;

                string payload = string.Format(CultureInfo.InvariantCulture,
                    "NorthDirectionDeg={0:F3};OriginX={1:F1};OriginY={2:F1};CircleDetected={3};MetadataOnly={4}",
                    northDeg, origin.X, origin.Y,
                    circleDetected ? "Y" : "N",
                    metadataOnlyMode ? "Y" : "N");
                // UserComment 规范："ASCII\0\0\0" 字符集前缀 + 正文。
                byte[] comment = Encoding.ASCII.GetBytes("ASCII\0\0\0" + payload);
                if (comment.Length > 60000) return null;

                // TIFF header(8) + IFD0(2 count + 12 entry + 4 next) = 26 → UserComment 数据起始偏移。
                const int tiffHeaderLen = 8;
                const int ifd0Len = 2 + 12 + 4;
                int dataOffset = tiffHeaderLen + ifd0Len;
                int tiffLen = dataOffset + comment.Length;

                // APP1 段：FF E1 + 长度(含长度字段自身, 不含 marker) + "Exif\0\0" + TIFF
                int app1PayloadLen = 2 + 6 + tiffLen;
                int app1TotalLen = 2 + app1PayloadLen; // marker(2) + payload

                byte[] exif = new byte[app1TotalLen];
                int p = 0;
                exif[p++] = 0xFF; exif[p++] = 0xE1;
                exif[p++] = (byte)((app1PayloadLen >> 8) & 0xFF);
                exif[p++] = (byte)(app1PayloadLen & 0xFF);
                // "Exif\0\0"
                exif[p++] = (byte)'E'; exif[p++] = (byte)'x'; exif[p++] = (byte)'i'; exif[p++] = (byte)'f';
                exif[p++] = 0; exif[p++] = 0;

                // TIFF header：小端，magic 42，IFD0 偏移 8
                exif[p++] = (byte)'I'; exif[p++] = (byte)'I';
                exif[p++] = 0x2A; exif[p++] = 0x00;
                exif[p++] = 0x08; exif[p++] = 0x00; exif[p++] = 0x00; exif[p++] = 0x00;

                // IFD0：1 个条目
                exif[p++] = 0x01; exif[p++] = 0x00;
                // Tag = 0x9286 (UserComment), Type = 7 (UNDEFINED), Count = comment.Length
                exif[p++] = 0x86; exif[p++] = 0x92;
                exif[p++] = 0x07; exif[p++] = 0x00;
                WriteLeInt(exif, ref p, comment.Length);
                // ValueOffset 指向 TIFF 起始后的 comment 数据
                WriteLeInt(exif, ref p, dataOffset);
                // next IFD = 0
                WriteLeInt(exif, ref p, 0);

                // UserComment 数据
                Buffer.BlockCopy(comment, 0, exif, p, comment.Length);

                // 组装：SOI(2) + APP1 + 原 JPEG 剩余部分
                byte[] output = new byte[2 + exif.Length + (jpegBytes.Length - 2)];
                output[0] = 0xFF; output[1] = 0xD8;
                Buffer.BlockCopy(exif, 0, output, 2, exif.Length);
                Buffer.BlockCopy(jpegBytes, 2, output, 2 + exif.Length, jpegBytes.Length - 2);
                return output;
            }
            catch
            {
                return null;
            }
        }

        private static void WriteLeInt(byte[] buf, ref int p, int value)
        {
            buf[p++] = (byte)(value & 0xFF);
            buf[p++] = (byte)((value >> 8) & 0xFF);
            buf[p++] = (byte)((value >> 16) & 0xFF);
            buf[p++] = (byte)((value >> 24) & 0xFF);
        }

        private static string GetOutputPath(string outputDir, string originalFileName, int index)
        {
            string baseName = string.IsNullOrWhiteSpace(originalFileName)
                ? "frame_" + index.ToString("D4", CultureInfo.InvariantCulture)
                : Path.GetFileNameWithoutExtension(originalFileName);
            return Path.Combine(outputDir, baseName + "_north.jpg");
        }

        private static double NormalizeDegrees(double deg)
        {
            deg %= 360.0;
            if (deg < 0) deg += 360.0;
            return deg;
        }

        private static string EscapeCsv(string value)
        {
            return (value ?? string.Empty).Replace("\"", "\"\"");
        }

        private static readonly ImageCodecInfo JpegCodec = GetJpegCodec();

        private static ImageCodecInfo GetJpegCodec()
        {
            foreach (var codec in ImageCodecInfo.GetImageEncoders())
            {
                if (codec.MimeType == "image/jpeg") return codec;
            }
            return null;
        }
    }
}
