using System;

namespace dsat_cal.UI.Acquisition
{
    /// <summary>
    /// 帧质量判据：重投影 RMS 超阈或角点数不足时判定该帧不合格，需要重采。
    /// 采集编排(自动 step-and-stare)与手动挪位采样共用本判据，保证两条链路口径一致。
    /// </summary>
    public static class FrameQuality
    {
        /// <summary>
        /// 判定一帧是否合格。
        /// </summary>
        /// <param name="f">待判定帧。</param>
        /// <param name="s">采集参数(含 RmsLimitPx / MinPnpPoints)。</param>
        /// <param name="reason">不合格原因(合格时为 null)。</param>
        public static bool IsAcceptable(AcqFrame f, AcquisitionSettings s, out string reason)
        {
            reason = null;
            if (f == null)
            {
                reason = "空帧。";
                return false;
            }
            if (f.PointCount < s.MinPnpPoints)
            {
                reason = string.Format("角点数不足：{0} < {1}。", f.PointCount, s.MinPnpPoints);
                return false;
            }
            // 用 !(<=) 而非 >：NaN 与任何阈值比较恒为 false，
            // 用 > 会让退化帧(RMS 解算不出=NaN)被误判为合格。
            if (!(f.ReprojRms <= s.RmsLimitPx))
            {
                reason = double.IsNaN(f.ReprojRms)
                    ? "重投影 RMS 无效(NaN)：解算退化（角点共线/不可解），该帧不可用。"
                    : string.Format("重投影 RMS 超阈：{0:F3} > {1:F3} px。", f.ReprojRms, s.RmsLimitPx);
                return false;
            }
            return true;
        }

        /// <summary>
        /// 铅垂线帧合格判据(0B)：天底点像素有限且在图像范围内(无 PnP/RMS 判据)。
        /// </summary>
        public static bool IsAcceptableNadir(AcqFrame f, int imgW, int imgH, out string reason)
        {
            reason = null;
            if (f == null) { reason = "空帧。"; return false; }
            if (double.IsNaN(f.NadirUPx) || double.IsNaN(f.NadirVPx)
                || f.NadirUPx < 0 || f.NadirUPx > imgW || f.NadirVPx < 0 || f.NadirVPx > imgH)
            {
                reason = string.Format("天底点像素越界/无效：({0:F1}, {1:F1})，图像 {2}×{3}。",
                    f.NadirUPx, f.NadirVPx, imgW, imgH);
                return false;
            }
            return true;
        }

        /// <summary>带重采的铅垂线采集：不合格帧重采，最多 <paramref name="maxReframes"/> 次。</summary>
        public static AcqFrame CaptureNadirWithRetry(Func<AcqFrame> capture, AcquisitionSettings s,
                                                    int maxReframes, Action<string> log, string tag)
        {
            for (int attempt = 0; attempt <= maxReframes; attempt++)
            {
                var f = capture();
                if (IsAcceptableNadir(f, (int)s.IntrinsicsImageW, (int)s.IntrinsicsImageH, out var reason)) return f;

                if (attempt < maxReframes)
                    log(string.Format("  [{0}] 丢弃第 {1} 帧：{2} → 重采", tag, attempt + 1, reason));
                else
                    throw new InvalidOperationException(
                        string.Format("[{0}] 连续 {1} 次铅垂线采集均不合格，最后一帧：{2}", tag, maxReframes + 1, reason));
            }
            throw new InvalidOperationException("unreachable");
        }

        /// <summary>
        /// 带重采的采集：不合格帧重采，最多 <paramref name="maxReframes"/> 次；
        /// 每次丢弃都通过 <paramref name="log"/> 记录丢弃原因。全部失败则抛异常。
        /// </summary>
        /// <param name="capture">采集动作。</param>
        /// <param name="s">采集参数。</param>
        /// <param name="maxReframes">最大重采次数。</param>
        /// <param name="log">日志(记录每次丢弃原因)。</param>
        /// <param name="tag">日志前缀(如"方位 3/8")。</param>
        public static AcqFrame CaptureWithRetry(Func<AcqFrame> capture, AcquisitionSettings s,
                                                int maxReframes, Action<string> log, string tag)
        {
            for (int attempt = 0; attempt <= maxReframes; attempt++)
            {
                var f = capture();
                if (IsAcceptable(f, s, out var reason)) return f;

                if (attempt < maxReframes)
                    log(string.Format("  [{0}] 丢弃第 {1} 帧：{2} → 重采", tag, attempt + 1, reason));
                else
                    throw new InvalidOperationException(
                        string.Format("[{0}] 连续 {1} 次采集均不合格，最后一帧：{2}", tag, maxReframes + 1, reason));
            }
            throw new InvalidOperationException("unreachable");
        }
    }
}
