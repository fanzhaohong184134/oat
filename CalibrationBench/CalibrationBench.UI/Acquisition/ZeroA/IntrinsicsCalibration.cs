using System;
using System.Collections.Generic;
using System.IO;
using CalibrationBench.UI.Acquisition.Real;
using CalibrationVision;

namespace CalibrationBench.UI.Acquisition.ZeroA
{
    /// <summary>
    /// Step 0A 相机内参自动标定：用 <see cref="ChessboardDetector"/> 检测棋盘格角点，
    /// 再用 <see cref="ZhangCalibrator"/>（张正友三阶段：线性 → 线性畸变 → 联合 LM 精化）解出内参。
    /// 全程在本进程内完成，去掉外部 Python 标定依赖，保证"同一份代码 → 同一份内参"的复现性。
    /// 产出符合引擎契约的 <see cref="Step0AInput"/>（0A_input.json）。
    /// </summary>
    public sealed class IntrinsicsCalibration : IDisposable
    {
        private readonly ICameraSource _camera;
        private readonly AcquisitionSettings _s;
        private readonly Action<string> _log;
        private readonly ChessboardDetector _detector;

        private readonly List<List<List<double[]>>> _grids = new List<List<List<double[]>>>();
        private readonly List<int> _phases = new List<int>();
        private int _imageWidth, _imageHeight;
        private string _lastMessage;

        public IntrinsicsCalibration(ICameraSource camera, AcquisitionSettings s, Action<string> log)
        {
            _camera = camera; _s = s; _log = log;
            _detector = new ChessboardDetector
            {
                ExpectedCols = s.BoardCellsX - 1,
                ExpectedRows = s.BoardCellsY - 1
            };
        }

        /// <summary>已采集并成功检出角点的图像数。</summary>
        public int ImageCount { get { return _grids.Count; } }

        /// <summary>最近一次检测的说明（成功为 null）。</summary>
        public string LastMessage { get { return _lastMessage; } }

        /// <summary>
        /// 采集并检测一张棋盘格图。操作员需在每次调用前把板换到新的朝向/距离。
        /// 返回 false 表示该张未检出完整角点（不计入标定集，可重拍）。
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

            ChessboardDetection det;
            if (string.Equals(img.PixelFormat, "BGR8", StringComparison.OrdinalIgnoreCase))
                det = _detector.DetectBgr(img.Data, img.Width, img.Height);
            else
                det = _detector.Detect(img.Data, img.Width, img.Height);

            if (!det.Ok || det.Grid == null || det.Grid.Count == 0)
            {
                _lastMessage = string.IsNullOrEmpty(det.Message)
                    ? "未检出完整棋盘格角点（板需完整在视场内、对焦清晰）。"
                    : det.Message;
                return false;
            }

            _grids.Add(det.Grid);
            _phases.Add(det.BoardPhase);
            _lastMessage = null;
            return true;
        }

        /// <summary>
        /// 用已采集的图像集执行张正友标定。
        /// 用棋盘格明暗相位多数表决消解 180° 方向歧义（推荐入口，跳过逐图变体搜索）。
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

            int[] variants;
            var res = cal.CalibrateBoardAuto(
                _grids, _phases,
                _s.BoardCellsX - 1, _s.BoardCellsY - 1, _s.BoardSquareMm,
                _imageWidth, _imageHeight, out variants);

            if (res.Diagnostics != null) _log(res.Diagnostics.TrimEnd());
            return res;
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

        // CalibrationVision.CameraIntrinsics → 界面侧契约（两处同名，逐字段拷贝）
        private static CameraIntrinsics ToContract(CalibrationVision.CameraIntrinsics k)
        {
            return new CameraIntrinsics
            {
                Fx = k.Fx, Fy = k.Fy, Cx = k.Cx, Cy = k.Cy,
                K1 = k.K1, K2 = k.K2, P1 = k.P1, P2 = k.P2,
                ImageWidth = k.ImageWidth, ImageHeight = k.ImageHeight
            };
        }

        public void Dispose() { _camera?.Dispose(); }
    }
}
