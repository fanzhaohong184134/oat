using System;
using System.Collections.Generic;
using OpenCvSharp;
using OpenCvSharp.Aruco;

namespace dsat_cal.Shared.Vision
{
    /// <summary>
    /// ChArUco 靶标板检测器（OpenCvSharp 实现）。
    /// <para><b>职责</b>：把相机帧转成 <see cref="CharucoMarkerHit"/> 列表——即每个 ArUco marker 的
    /// id 与其 4 个角点像素（OpenCV <c>detectMarkers</c> 已做好二值化、轮廓近似、位解码与角点精化）。
    /// 板模型与内角点装配由 <see cref="CharucoBoard"/>（纯 C#）完成，二者解耦。</para>
    /// <para><b>为什么不用纯 C# 自写解码</b>：ArUco 的位布局是 OpenCV 的权威数据（DICT_5X5_1000 共 1000 个
    /// 位图，含旋转等价性），自写解码易出错且难以覆盖全部字典；OpenCV 的 <c>detectMarkers</c>
    /// 实测精度 0.43 px、角序恒为 TL/TR/BR/BL，且对离焦/噪声/遮挡稳健。</para>
    /// <para><b>原生依赖</b>：本类依赖 OpenCvSharp4 + OpenCvSharp4.runtime.win（NuGet），
    /// 由 <c>dsat_cal.Shared.csproj</c> 的 PackageReference 提供，
    /// 打包时携带 <c>dll\x64</c> 下的原生库。</para>
    /// </summary>
    public sealed class OpenCvCharucoDetector : IDisposable
    {
        /// <summary>方格数（X 方向）。</summary>
        public int CellsX = 14;

        /// <summary>方格数（Y 方向）。</summary>
        public int CellsY = 9;

        /// <summary>方格边长（mm）。</summary>
        public double SquareMm = 20.0;

        /// <summary>marker 边长（mm）。</summary>
        public double MarkerMm = 15.0;

        private readonly Dictionary _dict;
        private readonly DetectorParameters _params;

        public OpenCvCharucoDetector()
        {
            _dict = CvAruco.GetPredefinedDictionary(PredefinedDictionaryName.Dict5X5_1000);
            _params = new DetectorParameters();
            // 亚像素精化角点，提升 PnP 重投影精度
            _params.CornerRefinementMethod = CornerRefineMethod.Subpix;
            _params.CornerRefinementWinSize = 5;
        }

        /// <summary>从灰度或 BGR 帧检出 marker，转成 <see cref="CharucoMarkerHit"/> 列表。</summary>
        public List<CharucoMarkerHit> Detect(byte[] data, int width, int height, string pixelFormat)
        {
            var hits = new List<CharucoMarkerHit>();
            if (data == null || width <= 0 || height <= 0 || data.Length < width * height)
                return hits;

            using (var img = ToMat(data, width, height, pixelFormat))
            {
                Point2f[][] corners;
                int[] ids;
                try
                {
                    CvAruco.DetectMarkers(img, _dict, out corners, out ids, _params, out Point2f[][] rejected);
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException("OpenCV 检测 marker 失败：" + ex.Message, ex);
                }
                if (ids == null || ids.Length == 0) return hits;

                for (int i = 0; i < ids.Length; i++)
                {
                    var m = new CharucoMarkerHit { Id = ids[i] };
                    for (int k = 0; k < 4; k++)
                        m.Corners.Add(new[] { (double)corners[i][k].X, (double)corners[i][k].Y });
                    hits.Add(m);
                }
                return hits;
            }
        }

        /// <summary>灰度或 BGR8 → OpenCV Mat。</summary>
        private static Mat ToMat(byte[] data, int width, int height, string pixelFormat)
        {
            if (string.Equals(pixelFormat, "BGR8", StringComparison.OrdinalIgnoreCase))
            {
                var arr = new Vec3b[height, width];
                for (int y = 0; y < height; y++)
                {
                    int rowBase = y * width * 3;
                    for (int x = 0; x < width; x++)
                    {
                        int i = rowBase + x * 3;
                        arr[y, x] = new Vec3b(data[i], data[i + 1], data[i + 2]);
                    }
                }
                return Mat.FromArray(arr);
            }
            var g = new byte[height, width];
            for (int y = 0; y < height; y++)
            {
                int rowBase = y * width;
                for (int x = 0; x < width; x++)
                    g[y, x] = data[rowBase + x];
            }
            return Mat.FromArray(g);
        }

        public void Dispose()
        {
            if (_dict != null) _dict.Dispose();
        }
    }
}
