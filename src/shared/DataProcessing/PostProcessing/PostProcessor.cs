using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using dsat.DataProcessing.Calibration;

namespace dsat.DataProcessing.PostProcessing
{
    public class PostProcessor
    {
        public ProcessingReport Run(
            string imuCsvPath,
            string cameraCsvPath,
            CalibrationConfig config,
            bool drawDetectedCircleOutline = true,
            bool metadataOnlyMode = false)
        {
            if (!File.Exists(imuCsvPath))
                throw new FileNotFoundException("IMU CSV file not found.", imuCsvPath);
            if (!File.Exists(cameraCsvPath))
                throw new FileNotFoundException("Camera CSV file not found.", cameraCsvPath);
            if (config == null)
                throw new ArgumentNullException("config");

            // 前置校验：内参/高度缺失直接失败，避免"静默零偏移"的假结论。
            OffsetCalculator.EnsureSolvable(config);

            var imuStats = new CsvParseStats();
            var imuData = CsvParser.ParseImuCsv(imuCsvPath, imuStats);
            if (imuData.Count == 0)
                throw new InvalidOperationException("No valid IMU samples parsed from: " + imuCsvPath
                    + "\n(" + imuStats + ")");

            var camStats = new CsvParseStats();
            var cameraFrames = CsvParser.ParseCameraCsv(cameraCsvPath, camStats);
            if (cameraFrames.Count == 0)
                throw new InvalidOperationException("No valid camera frames parsed from: " + cameraCsvPath
                    + "\n(" + camStats + ")");

            // CSV 记录的图片路径可能指向旧安装目录(如 D:\dsat)，目录搬迁后失效。
            // 失效时按 CSV 所在目录回退查找(photo 与 CSV 同级或上一级 camera 目录)。
            string csvDir = Path.GetDirectoryName(Path.GetFullPath(cameraCsvPath));
            int remapped = 0;
            foreach (var cf in cameraFrames)
            {
                if (!string.IsNullOrWhiteSpace(cf.FilePath) && File.Exists(cf.FilePath)) continue;
                string cand = Path.Combine(csvDir, cf.FileName);
                if (!File.Exists(cand))
                    cand = Path.Combine(Path.GetDirectoryName(csvDir) ?? csvDir, cf.FileName);
                if (File.Exists(cand)) { cf.FilePath = cand; remapped++; }
            }
            if (remapped > 0)
                System.Diagnostics.Debug.WriteLine("[PostProcessor] {0} frame image paths remapped near CSV: {1}", remapped, csvDir);

            // 尺寸核对：照片尺寸与配置 ImageWidth/Height 不一致 → 配置可能来自仿真/其他相机，坐标系错配
            string dimWarning = CheckImageDimensionMismatch(cameraFrames, config);

            var synced = TimeSync.Synchronize(imuData, cameraFrames);

            var stable = StabilityFilter.Filter(synced, config.GThreshold, config.OmegaThreshold, config.MinStableFrames);
            if (stable.Count == 0)
                throw new InvalidOperationException(
                    "No stable frames found after filtering. 请确认采集期间设备静止、且 IMU 与相机 CSV 时间重叠。");

            // Step 4：逐帧检测靶标中心 → 去畸变。检测失败的帧不参与解算。
            DetectTargets(stable, config);
            int usable = stable.Count(f => f.TargetUsable);
            if (usable == 0)
                throw new InvalidOperationException(
                    "所有稳定帧均未检测到有效靶标中心，无法解算偏移。请确认图像中存在清晰可见的圆形靶标。");

            var report = ProcessingReport.Generate(stable, config);
            report.DimensionWarning = dimWarning;
            report.TargetUsableFrames = usable;
            report.TargetDetectFailedFrames = stable.Count - usable;
            report.TargetUsableFound = usable > 0;
            report.ImuParsedSamples = imuData.Count;
            report.CameraParsedFrames = cameraFrames.Count;
            report.ImuParseWarnings = imuStats.SkippedBadColumnCount + imuStats.SkippedBadTimestamp + imuStats.NumericFieldFailures;
            report.CameraParseWarnings = camStats.SkippedBadColumnCount + camStats.SkippedBadTimestamp + camStats.NumericFieldFailures;

            string cameraCsvDir = Path.GetDirectoryName(Path.GetFullPath(cameraCsvPath));
            string outDir = Path.Combine(cameraCsvDir, "north_annotated");
            var anno = NorthDirectionImageAnnotator.AnnotateFrames(stable, config, outDir, drawDetectedCircleOutline, metadataOnlyMode);
            report.AnnotatedImageCount = anno.SuccessCount;
            report.AnnotatedImageFailedCount = anno.FailedCount;
            report.AnnotatedImageDirectory = anno.OutputDirectory;
            report.AnnotatedImageManifestPath = anno.ManifestCsvPath;
            report.MetadataOnlyMode = metadataOnlyMode;

            if (!string.IsNullOrEmpty(anno.ManifestCsvPath) && File.Exists(anno.ManifestCsvPath))
            {
                var lines = File.ReadAllLines(anno.ManifestCsvPath).Skip(1);
                int detected = 0;
                int fallback = 0;
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    if (line.Contains(",OK,") == false) continue;
                    if (line.Contains(",Y,OK,")) detected++;
                    else if (line.Contains(",N,OK,")) fallback++;
                }
                report.CircleDetectedCount = detected;
                report.CircleFallbackCenterCount = fallback;
            }

            return report;
        }

        /// <summary>
        /// 尺寸核对：抽样前几帧照片尺寸与配置 ImageWidth/Height 比对，不一致返回警告
        /// （防仿真/其他相机配置错配——天底点/主点像素坐标系错位会静默产出错误偏移）。
        /// </summary>
        private static string CheckImageDimensionMismatch(System.Collections.Generic.List<CameraFrame> frames, CalibrationConfig config)
        {
            if (config == null || frames == null || frames.Count == 0)
                return null;

            int checkedCount = 0, mismatched = 0;
            int sampleW = 0, sampleH = 0;
            foreach (var cf in frames)
            {
                if (checkedCount >= 5) break;
                if (cf == null || string.IsNullOrWhiteSpace(cf.FilePath) || !File.Exists(cf.FilePath))
                    continue;
                try
                {
                    using (var bmp = new Bitmap(cf.FilePath))
                    {
                        checkedCount++;
                        if (bmp.Width != config.ImageWidth || bmp.Height != config.ImageHeight)
                        {
                            mismatched++;
                            if (sampleW == 0) { sampleW = bmp.Width; sampleH = bmp.Height; }
                        }
                    }
                }
                catch { }
            }
            if (checkedCount == 0 || mismatched == 0)
                return null;

            return string.Format(CultureInfo.InvariantCulture,
                "警告: {0}/{1} 帧照片尺寸({2}x{3})与校准配置 ImageWidth/Height({4}x{5})不一致!\n" +
                "校准配置可能来自仿真相机或其他机型——天底点/主点像素坐标系与现场照片错配，\n" +
                "偏移解算结果不可信。请重新用真实相机完成 0A/0B 标定后再处理。",
                mismatched, checkedCount, sampleW, sampleH, config.ImageWidth, config.ImageHeight);
        }

        /// <summary>
        /// 对每个稳定帧做靶标检测 + 去畸变，结果写回 SyncedFrame。
        /// </summary>
        private static void DetectTargets(System.Collections.Generic.List<SyncedFrame> frames, CalibrationConfig config)
        {
            int detectFailed = 0, loadFailed = 0, undistortFailed = 0;

            foreach (var frame in frames)
            {
                frame.TargetUsable = false;
                if (frame.Camera == null || string.IsNullOrWhiteSpace(frame.Camera.FilePath)
                    || !File.Exists(frame.Camera.FilePath))
                    continue;

                try
                {
                    using (var bmp = new Bitmap(frame.Camera.FilePath))
                    {
                        TargetDetectionResult det = TargetDetector.Detect(bmp);
                        frame.TargetDetected = det.Detected;
                        frame.TargetScore = det.Score;
                        if (!det.Detected)
                        {
                            detectFailed++;
                            continue;
                        }

                        frame.TargetURaw = det.U;
                        frame.TargetVRaw = det.V;
                        frame.TargetRadiusRaw = det.Radius;

                        double uc, vc;
                        try
                        {
                            DistortionCorrector.Undistort(config, det.U, det.V, out uc, out vc);
                        }
                        catch
                        {
                            undistortFailed++;
                            continue;
                        }
                        frame.TargetU = uc;
                        frame.TargetV = vc;
                        frame.TargetUsable = true;
                    }
                }
                catch
                {
                    loadFailed++;
                    frame.TargetUsable = false;
                }
            }

            if (detectFailed > 0 || loadFailed > 0 || undistortFailed > 0)
                System.Diagnostics.Debug.WriteLine(
                    "[PostProcessor] Target detect: {0} detectFailed, {1} loadFailed, {2} undistortFailed",
                    detectFailed, loadFailed, undistortFailed);
        }
    }
}
