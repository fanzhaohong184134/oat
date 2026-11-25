using System;
using CalibrationVision;

namespace CalibrationBench.UI.Acquisition.Real
{
    /// <summary>
    /// 棋盘格 PnP 适配器：内部调用 CalibrationVision 的 <see cref="ChessboardDetector"/> +
    /// <see cref="PnpSolver"/>，替换原 <c>OpenCvCharucoPnpSolver</c>
    /// （该骨架在未定义 USE_OPENCV 时直接 throw，且 ReprojRms 写死为 0，丢帧判据永不触发）。
    /// 本适配器把重投影 RMS 与角点数原样带出，供采集编排的丢帧判据使用。
    /// </summary>
    public sealed class CharucoPnpSolver : ICharucoPnpSolver
    {
        private readonly int _cornerCols;
        private readonly int _cornerRows;
        private readonly double _squareMm;
        private readonly ChessboardDetector _detector;
        private readonly PnpSolver _pnp;

        /// <param name="cornerCols">内角点列数（如 9×6 板的 9）。</param>
        /// <param name="cornerRows">内角点行数（如 9×6 板的 6）。</param>
        /// <param name="squareMm">相邻内角点间距（mm），即棋盘格方格边长。</param>
        public CharucoPnpSolver(int cornerCols, int cornerRows, double squareMm)
        {
            _cornerCols = cornerCols;
            _cornerRows = cornerRows;
            _squareMm = squareMm;
            _detector = new ChessboardDetector { ExpectedCols = cornerCols, ExpectedRows = cornerRows };
            _pnp = new PnpSolver();
        }

        public PnpRaw Solve(RawImage image, CameraIntrinsics intrinsics)
        {
            var raw = new PnpRaw { Ok = false };

            if (image == null || image.Data == null || image.Width <= 0 || image.Height <= 0)
            {
                raw.Message = "图像数据非法。";
                return raw;
            }
            if (intrinsics == null || intrinsics.Fx <= 0 || intrinsics.Fy <= 0)
            {
                raw.Message = "内参非法（fx/fy 必须为正），请先完成 Step 0A。";
                return raw;
            }

            ChessboardDetection det;
            if (string.Equals(image.PixelFormat, "BGR8", StringComparison.OrdinalIgnoreCase))
                det = _detector.DetectBgr(image.Data, image.Width, image.Height);
            else
                det = _detector.Detect(image.Data, image.Width, image.Height);

            if (!det.Ok || det.Corners == null || det.Corners.Count < _pnp.MinPoints)
            {
                raw.Message = string.IsNullOrEmpty(det.Message)
                    ? "未检出足够棋盘格角点（离焦/板出视场/光照不足）。"
                    : det.Message;
                return raw;
            }

            // 板系 3D 角点：原点在第一个内角点，X 沿列、Y 沿行，Z=0（与 ZhangCalibrator 约定一致）
            var obj = ZhangCalibrator.BuildBoardObjectPoints(_cornerCols, _cornerRows, _squareMm);

            var k = ToVisionIntrinsics(intrinsics);
            var r = _pnp.Solve(obj, det.Corners, k);

            raw.Ok = r.Ok;
            raw.ReprojRms = r.ReprojRms;
            raw.PointCount = r.PointCount;
            raw.Message = r.Message;
            if (!r.Ok) return raw;

            raw.Rvec = r.Rvec;
            raw.Tvec = r.Tvec;

            // 板原点(0,0,0)的无畸变针孔投影 = 校正后靶心像素（与引擎 UCorr/VCorr 对齐）
            double ou, ov;
            CameraModel.ProjectUndistorted(new double[] { 0.0, 0.0, 0.0 }, r.R, r.Tvec, k, out ou, out ov);
            raw.OriginU = ou;
            raw.OriginV = ov;
            return raw;
        }

        // 界面侧 CameraIntrinsics → CalibrationVision.CameraIntrinsics（两处同名，逐字段拷贝）
        private static CalibrationVision.CameraIntrinsics ToVisionIntrinsics(CameraIntrinsics k)
        {
            return new CalibrationVision.CameraIntrinsics
            {
                Fx = k.Fx, Fy = k.Fy, Cx = k.Cx, Cy = k.Cy,
                K1 = k.K1, K2 = k.K2, P1 = k.P1, P2 = k.P2,
                ImageWidth = k.ImageWidth, ImageHeight = k.ImageHeight
            };
        }
    }
}
