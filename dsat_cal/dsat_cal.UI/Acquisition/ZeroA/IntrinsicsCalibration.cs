using System;
using System.Collections.Generic;
using System.IO;
using dsat_cal.UI.Acquisition.Real;
using dsat_cal.Shared.Vision;

namespace dsat_cal.UI.Acquisition.ZeroA
{
    /// <summary>
    /// Step 0A 相机内参自动标定：用 <see cref="OpenCvCharucoDetector"/>（OpenCV）检出 ArUco marker，
    /// <see cref="CharucoBoard"/>（纯 C#）装配 ChArUco 内角点，再用 <see cref="ZhangCalibrator"/>
    /// （张正友三阶段：线性 → 线性畸变 → 联合 LM 精化）解出内参。
    /// 全程在本进程内完成，去掉外部 Python 标定依赖，保证"同一份代码 → 同一份内参"的复现性。
    /// 产出符合引擎契约的 <see cref="Step0AInput"/>（0A_input.json）。
    /// <para>ChArUco 的 marker 带唯一编码，<b>无 180° 方向歧义</b>，因此无需棋盘格的方向变体搜索，
    /// 直接用 <see cref="ZhangCalibrator.Calibrate"/> 标定。</para>
    /// </summary>
    public sealed class IntrinsicsCalibration : IDisposable
    {
        private readonly ICameraSource _camera;
        private readonly AcquisitionSettings _s;
        private readonly Action<string> _log;
        private readonly OpenCvCharucoDetector _detector;
        private readonly CharucoBoard _board;

        private readonly List<IList<double[]>> _obj = new List<IList<double[]>>();
        private readonly List<IList<double[]>> _img = new List<IList<double[]>>();
        private int _imageWidth, _imageHeight;
        private string _lastMessage;

        public IntrinsicsCalibration(ICameraSource camera, AcquisitionSettings s, Action<string> log)
        {
            _camera = camera; _s = s; _log = log;
            _detector = new OpenCvCharucoDetector
            {
                CellsX = s.BoardCellsX,
                CellsY = s.BoardCellsY,
                SquareMm = s.BoardSquareMm,
                MarkerMm = s.BoardMarkerMm
            };
            _board = new CharucoBoard
            {
                CellsX = s.BoardCellsX,
                CellsY = s.BoardCellsY,
                SquareMm = s.BoardSquareMm,
                MarkerMm = s.BoardMarkerMm
            };
        }

        /// <summary>已采集并成功检出内角点的图像数。</summary>
        public int ImageCount { get { return _obj.Count; } }

        /// <summary>最近一次检测的说明（成功为 null）。</summary>
        public string LastMessage { get { return _lastMessage; } }

        /// <summary>
        /// 采集并检测一张 ChArUco 图。操作员需在每次调用前把板换到新的朝向/距离。
        /// 返回 false 表示该张未检出完整内角点（不计入标定集，可重拍）。
        /// </summary>
        public bool CaptureOne()
        {
            if (_camera == null) throw new InvalidOperationException("未提供相机源。");

            var img = _camera.Grab();
            if (img == null || img.Data == null || img.Width <= 0 || img.Height <= 0)
            {
                _lastMessage = "图像数据非法。";
                return false;
            }
            if (_imageWidth == 0) { _imageWidth = img.Width; _imageHeight = img.Height; }

            List<CharucoMarkerHit> markers;
            try
            {
                markers = _detector.Detect(img.Data, img.Width, img.Height, img.PixelFormat);
            }
            catch (Exception ex)
            {
                _lastMessage = "OpenCV 检测异常：" + ex.Message;
                return false;
            }
            if (markers.Count == 0)
            {
                _lastMessage = "未检出任何 ArUco marker（离焦/板出视场/光照不足/字典不匹配）。";
                return false;
            }

            var det = _board.Assemble(markers);
            if (!det.Ok || det.ObjectPoints.Count < 4)
            {
                _lastMessage = string.IsNullOrEmpty(det.Message)
                    ? "未检出完整 ChArUco 内角点（板需完整在视场内、对焦清晰）。"
                    : det.Message;
                return false;
            }

            _obj.Add(det.ObjectPoints);
            _img.Add(det.ImagePoints);
            _lastMessage = null;
            return true;
        }

        /// <summary>
        /// 用已采集的图像集执行张正友标定。
        /// ChArUco 无方向歧义，直接标定，无需逐图变体搜索。
        /// </summary>
        /// <returns>标定结果（含内参与重投影 RMS）。</returns>
        public CalibrationResult Calibrate()
        {
            var cal = new ZhangCalibrator
            {
                MinImages = 3,
                MinPointsPerImage = 4,
                Verbose = false
            };

            return cal.Calibrate(_obj, _img, _imageWidth, _imageHeight);
        }

        /// <summary>把标定结果转成引擎契约的 Step0AInput。</summary>
        public static Step0AInput ToInput(string deviceId, CalibrationResult res, double rmsLimitPx)
        {
            return new Step0AInput
            {
                DeviceId = deviceId,
                Intrinsics = ToContract(res.Intrinsics),
                ReprojRms = res.ReprojRms,
                RmsLimitPx = rmsLimitPx
            };
        }

        /// <summary>写出 0A_input.json，返回路径。</summary>
        public static string Save(string outDir, Step0AInput input)
        {
            Directory.CreateDirectory(outDir);
            string path = Path.Combine(outDir, "0A_input.json");
            JsonUtil.Write(path, input);
            return path;
        }

        // dsat_cal.Shared.Vision.CameraIntrinsics → 界面侧契约（两处同名，逐字段拷贝）
        private static CameraIntrinsics ToContract(dsat_cal.Shared.Vision.CameraIntrinsics k)
        {
            return new CameraIntrinsics
            {
                Fx = k.Fx, Fy = k.Fy, Cx = k.Cx, Cy = k.Cy,
                K1 = k.K1, K2 = k.K2, P1 = k.P1, P2 = k.P2,
                ImageWidth = k.ImageWidth, ImageHeight = k.ImageHeight
            };
        }

        public void Dispose() { _camera?.Dispose(); _detector?.Dispose(); }
    }
}
