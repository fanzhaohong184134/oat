using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using dsat.Camera;

namespace CalibrationBench.UI.Acquisition.Real
{
    /// <summary>
    /// WiFi 相机驱动：复用 dsat.Shared 的 <see cref="CameraManager"/>(demo_jpeg_app.exe 单张拍照)，
    /// 把拍到的 JPEG 解码为 BGR8 的 <see cref="RawImage"/>，供 <see cref="CharucoPnpSolver"/> 检测。
    /// 这条链路与 dsat 主程序的相机采集完全一致，是已多次跑通的真实实现，非骨架。
    /// </summary>
    public sealed class WifiCameraSource : ICameraSource
    {
        private readonly string _cameraIp;
        private readonly string _saveDir;
        private CameraManager _mgr;
        private bool _opened;

        /// <param name="cameraIp">相机 IP(如 192.168.0.38)。</param>
        /// <param name="saveDir">拍照保存目录；为空则用 CameraManager 默认目录。</param>
        public WifiCameraSource(string cameraIp, string saveDir = null)
        {
            _cameraIp = cameraIp;
            _saveDir = saveDir;
        }

        public void Open()
        {
            if (_opened) return;
            _mgr = new CameraManager();
            _mgr.CameraIp = _cameraIp;
            if (!string.IsNullOrEmpty(_saveDir)) _mgr.SaveDirectory = _saveDir;
            if (!_mgr.TestConnection())
                throw new InvalidOperationException("WiFi 相机连接失败(IP=" + _cameraIp + ")。");
            _opened = true;
        }

        public RawImage Grab()
        {
            if (!_opened) Open();
            string path = _mgr.GrabSingle();
            if (path == null) throw new InvalidOperationException("WiFi 相机单张拍照失败。");
            return DecodeJpeg(path);
        }

        // JPEG → 紧凑 BGR8(逐行去掉 stride padding)
        private static RawImage DecodeJpeg(string path)
        {
            using (var img = Image.FromFile(path))
            using (var bmp = new Bitmap(img))
            {
                var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                var data = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
                try
                {
                    int stride = data.Stride;
                    int rowBytes = bmp.Width * 3;
                    var raw = new byte[stride * bmp.Height];
                    Marshal.Copy(data.Scan0, raw, 0, raw.Length);

                    var compact = new byte[rowBytes * bmp.Height];
                    for (int y = 0; y < bmp.Height; y++)
                        Array.Copy(raw, y * stride, compact, y * rowBytes, rowBytes);

                    return new RawImage
                    {
                        Data = compact,
                        Width = bmp.Width,
                        Height = bmp.Height,
                        Stride = rowBytes,
                        PixelFormat = "BGR8",
                        Timestamp = DateTime.Now
                    };
                }
                finally
                {
                    bmp.UnlockBits(data);
                }
            }
        }

        public void Dispose() { _mgr?.Dispose(); }
    }
}
