using System;
using System.Collections.Generic;

namespace dsat.DataProcessing.PostProcessing
{
    public static class TimeSync
    {
        /// <summary>
        /// 允许的最大插值外推间隔（ms）。相机帧落在 IMU 采样区间之外超过该值时，
        /// 说明两份 CSV 并非同一次采集，直接报错而不是静默 clamp 到首/末样本。
        /// </summary>
        public const double MaxExtrapolationMs = 1000.0;

        public static List<SyncedFrame> Synchronize(List<ImuSample> imuData, List<CameraFrame> cameraFrames)
        {
            if (imuData == null || imuData.Count == 0)
                throw new ArgumentException("IMU data is empty.");
            if (cameraFrames == null || cameraFrames.Count == 0)
                throw new ArgumentException("Camera frames are empty.");

            double imuStart = imuData[0].Timestamp.Ticks;
            double imuEnd = imuData[imuData.Count - 1].Timestamp.Ticks;

            var results = new List<SyncedFrame>();
            int outOfRange = 0;

            foreach (var cam in cameraFrames)
            {
                // 越界校验：相机帧必须落在 IMU 采样区间附近，否则视为两份数据不同源。
                double deltaMs;
                if (cam.Timestamp.Ticks < imuStart)
                    deltaMs = (imuStart - cam.Timestamp.Ticks) / (double)TimeSpan.TicksPerMillisecond;
                else if (cam.Timestamp.Ticks > imuEnd)
                    deltaMs = (cam.Timestamp.Ticks - imuEnd) / (double)TimeSpan.TicksPerMillisecond;
                else
                    deltaMs = 0;

                if (deltaMs > MaxExtrapolationMs)
                {
                    outOfRange++;
                    continue;
                }

                var interpolated = InterpolateImu(imuData, cam.Timestamp);
                results.Add(new SyncedFrame
                {
                    Camera = cam,
                    InterpolatedImu = interpolated,
                    IsStable = false
                });
            }

            if (results.Count == 0)
                throw new InvalidOperationException(string.Format(
                    "IMU 与相机 CSV 时间区间不重叠(超出容差 {0:F0} ms，{1} 帧相机数据无对应 IMU)。请确认两份 CSV 为同一次采集。",
                    MaxExtrapolationMs, outOfRange));

            return results;
        }

        private static ImuSample InterpolateImu(List<ImuSample> imuData, DateTime target)
        {
            long targetTicks = target.Ticks;

            if (targetTicks <= imuData[0].Timestamp.Ticks)
                return CloneSample(imuData[0], target);

            if (targetTicks >= imuData[imuData.Count - 1].Timestamp.Ticks)
                return CloneSample(imuData[imuData.Count - 1], target);

            int lo = 0, hi = imuData.Count - 1;
            while (lo < hi - 1)
            {
                int mid = (lo + hi) / 2;
                if (imuData[mid].Timestamp.Ticks <= targetTicks)
                    lo = mid;
                else
                    hi = mid;
            }

            var a = imuData[lo];
            var b = imuData[hi];
            double range = (b.Timestamp - a.Timestamp).TotalMilliseconds;
            double t = range > 0 ? (target - a.Timestamp).TotalMilliseconds / range : 0;

            // 角度跨 ±180° 时按最短弧插值，避免 179°→-179° 被线性插成 0°。
            return new ImuSample
            {
                Timestamp = target,
                AccX = Lerp(a.AccX, b.AccX, t),
                AccY = Lerp(a.AccY, b.AccY, t),
                AccZ = Lerp(a.AccZ, b.AccZ, t),
                GyroX = Lerp(a.GyroX, b.GyroX, t),
                GyroY = Lerp(a.GyroY, b.GyroY, t),
                GyroZ = Lerp(a.GyroZ, b.GyroZ, t),
                AngleX = Lerp(a.AngleX, b.AngleX, t),
                AngleY = Lerp(a.AngleY, b.AngleY, t),
                AngleZ = LerpAngle(a.AngleZ, b.AngleZ, t),
                MagX = Lerp(a.MagX, b.MagX, t),
                MagY = Lerp(a.MagY, b.MagY, t),
                MagZ = Lerp(a.MagZ, b.MagZ, t),
                Q0 = Lerp(a.Q0, b.Q0, t),
                Q1 = Lerp(a.Q1, b.Q1, t),
                Q2 = Lerp(a.Q2, b.Q2, t),
                Q3 = Lerp(a.Q3, b.Q3, t)
            };
        }

        private static ImuSample CloneSample(ImuSample src, DateTime timestamp)
        {
            return new ImuSample
            {
                Timestamp = timestamp,
                AccX = src.AccX, AccY = src.AccY, AccZ = src.AccZ,
                GyroX = src.GyroX, GyroY = src.GyroY, GyroZ = src.GyroZ,
                AngleX = src.AngleX, AngleY = src.AngleY, AngleZ = src.AngleZ,
                MagX = src.MagX, MagY = src.MagY, MagZ = src.MagZ,
                Q0 = src.Q0, Q1 = src.Q1, Q2 = src.Q2, Q3 = src.Q3
            };
        }

        private static double Lerp(double a, double b, double t)
        {
            return a + (b - a) * t;
        }

        /// <summary>角度插值：以最短弧跨越 ±180° 边界。</summary>
        private static double LerpAngle(double a, double b, double t)
        {
            double diff = b - a;
            if (diff > 180.0) diff -= 360.0;
            else if (diff < -180.0) diff += 360.0;
            double v = a + diff * t;
            v %= 360.0;
            if (v < 0) v += 360.0;
            return v;
        }
    }
}
