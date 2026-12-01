using System;
using System.Collections.Generic;
using dsat_cal.Shared.Vision;

namespace dsat_cal.UI.Acquisition.Real
{
    /// <summary>
    /// ChArUco 靶标板 PnP 适配器：
    /// <list type="number">
    /// <item><see cref="OpenCvCharucoDetector"/> 用 OpenCV 检出 ArUco marker（id + 4 角点像素）；</item>
    /// <item><see cref="CharucoBoard"/>（纯 C#）按板模型装配内角点，输出<b>工程板系</b> 3D 角点；</item>
    /// <item><see cref="PnpSolver"/> 解算位姿，带出重投影 RMS 供丢帧判据使用。</item>
    /// </list>
    /// <para>板系 3D 角点口径：原点 = <b>左上内角点</b>，X 沿列（图纸右）、Y 沿行（图纸下）、Z=0，
    /// 与 <see cref="ZhangCalibrator.BuildBoardObjectPoints"/> 完全一致，因此 0A/0B/0C/0D 复用同一套坐标约定。</para>
    /// </summary>
    public sealed class CharucoPnpSolver : ICharucoPnpSolver
    {
        private readonly double _squareMm;
        private readonly CharucoBoard _board;
        private readonly OpenCvCharucoDetector _detector;
        private readonly PnpSolver _pnp;

        /// <param name="cellsX">方格数（X 方向），物理板 14×9 板传 14。</param>
        /// <param name="cellsY">方格数（Y 方向），物理板传 9。</param>
        /// <param name="squareMm">方格边长（mm），即 marker 中心间距。</param>
        /// <param name="markerMm">marker 黑色方块边长（mm）。</param>
        public CharucoPnpSolver(int cellsX, int cellsY, double squareMm, double markerMm = 15.0)
        {
            _squareMm = squareMm;
            _board = new CharucoBoard
            {
                CellsX = cellsX,
                CellsY = cellsY,
                SquareMm = squareMm,
                MarkerMm = markerMm
            };
            _detector = new OpenCvCharucoDetector
            {
                CellsX = cellsX,
                CellsY = cellsY,
                SquareMm = squareMm,
                MarkerMm = markerMm
            };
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

            List<CharucoMarkerHit> markers;
            try
            {
                markers = _detector.Detect(image.Data, image.Width, image.Height, image.PixelFormat);
            }
            catch (Exception ex)
            {
                raw.Message = "OpenCV 检测异常：" + ex.Message;
                return raw;
            }
            if (markers.Count == 0)
            {
                raw.Message = "未检出任何 ArUco marker（离焦/板出视场/光照不足/字典不匹配）。";
                return raw;
            }

            var det = _board.Assemble(markers);
            if (!det.Ok)
            {
                raw.Message = string.IsNullOrEmpty(det.Message)
                    ? "ChArUco 内角点装配失败。"
                    : det.Message;
                return raw;
            }
            if (det.ImagePoints.Count < _pnp.MinPoints)
            {
                raw.Message = string.Format("内角点不足（{0} < {1}）。", det.ImagePoints.Count, _pnp.MinPoints);
                return raw;
            }

            // 板系 3D 角点：原点在左上内角点，X 沿列、Y 沿行，Z=0
            var obj = det.ObjectPoints;
            var img = det.ImagePoints;

            var k = ToVisionIntrinsics(intrinsics);
            var r = _pnp.Solve(obj, img, k);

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

        // 界面侧 CameraIntrinsics → dsat_cal.Shared.Vision.CameraIntrinsics（两处同名，逐字段拷贝）
        private static dsat_cal.Shared.Vision.CameraIntrinsics ToVisionIntrinsics(CameraIntrinsics k)
        {
            return new dsat_cal.Shared.Vision.CameraIntrinsics
            {
                Fx = k.Fx, Fy = k.Fy, Cx = k.Cx, Cy = k.Cy,
                K1 = k.K1, K2 = k.K2, P1 = k.P1, P2 = k.P2,
                ImageWidth = k.ImageWidth, ImageHeight = k.ImageHeight
            };
        }
    }
}
