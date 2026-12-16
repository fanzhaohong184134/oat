using System;
using System.Collections.Generic;
using dsat_cal.Shared.Engine.Models;

namespace dsat_cal.Shared.Engine
{
    /// <summary>四个标定步骤的纯数学实现。PnP/角点检测由采集端提供，此处只做解算/判据/统计。</summary>
    public static class Steps
    {
        private const double Deg2Rad = Math.PI / 180.0;

        // ---------- 角度工具 ----------
        public static double NormDeg(double a)
        {
            while (a > 180.0) a -= 360.0;
            while (a < -180.0) a += 360.0;
            return a;
        }

        /// <summary>角度圆均值(°)。</summary>
        public static double CircularMean(IEnumerable<double> anglesDeg)
        {
            double sx = 0, sy = 0; int n = 0;
            foreach (var a in anglesDeg) { sx += Math.Cos(a * Deg2Rad); sy += Math.Sin(a * Deg2Rad); n++; }
            if (n == 0) return 0;
            return Math.Atan2(sy, sx) / Deg2Rad;
        }

        // ---------- Step 0A ----------
        public static Step0AOutput Run0A(Step0AInput inp)
        {
            var o = new Step0AOutput { Intrinsics = inp.Intrinsics, ReprojRms = inp.ReprojRms };
            var k = inp.Intrinsics;
            if (k == null || k.Fx <= 0 || k.Fy <= 0 || k.ImageWidth <= 0 || k.ImageHeight <= 0)
            {
                o.Passed = false; o.Message = "内参非法(Fx/Fy/ImageWidth/ImageHeight 必须为正)。"; return o;
            }
            if (double.IsNaN(inp.ReprojRms))
            {
                o.Passed = false; o.Message = "重投影 RMS 无效(NaN)：标定解算退化(角点共线/不可解)。"; o.RmsLimitPx = inp.RmsLimitPx; return o;
            }
            if (inp.ReprojRms >= 0 && inp.ReprojRms > inp.RmsLimitPx)
            {
                o.Passed = false; o.Message = string.Format("重投影 RMS {0:F3} px 超阈 {1:F3} px。", inp.ReprojRms, inp.RmsLimitPx); o.RmsLimitPx = inp.RmsLimitPx; return o;
            }
            o.Passed = true;
            o.RmsLimitPx = inp.RmsLimitPx;
            o.Message = inp.ReprojRms >= 0
                ? string.Format("内参合格，RMS={0:F3} px。", inp.ReprojRms)
                : "内参已接受(未提供 RMS)。";
            return o;
        }

        // ---------- Step 0B ----------
        /// <summary>
        /// 铅垂线方案(§4.2a)：tan(δ_roll)≈(u_nadir−cx)/fx，tan(δ_pitch)≈(v_nadir−cy)/fy。
        /// δ 语义仍是安装角(相机光轴相对 IMU 重力基准的固定偏差)，下游 0C/0D/现场链消费不变。
        /// </summary>
        public static Step0BOutput Run0B(Step0BInput inp)
        {
            var o = new Step0BOutput();
            if (inp.Samples == null || inp.Samples.Count == 0)
            {
                o.Passed = false; o.Message = "无铅垂线样本。"; return o;
            }
            var k = inp.Intrinsics;
            if (k == null || k.Fx <= 0 || k.Fy <= 0)
            {
                o.Passed = false; o.Message = "内参非法(Fx/Fy 必须为正)：δ 需由天底点像素与内参换算。"; return o;
            }
            const double R2D = 180.0 / Math.PI;
            var dp = new List<double>(); var dr = new List<double>();
            var su = new List<double>(); var sv = new List<double>();
            foreach (var s in inp.Samples)
            {
                dp.Add(Math.Atan2(s.NadirVPx - k.Cy, k.Fy) * R2D);
                dr.Add(Math.Atan2(s.NadirUPx - k.Cx, k.Fx) * R2D);
                su.Add(s.NadirUPx); sv.Add(s.NadirVPx);
            }
            double mp = Mean(dp), mr = Mean(dr);
            double mu = Mean(su), mv = Mean(sv);   // 天底点像素均值：0B 的主交付量
            double maxDev = 0;
            for (int i = 0; i < dp.Count; i++)
            {
                maxDev = Math.Max(maxDev, Math.Abs(dp[i] - mp));
                maxDev = Math.Max(maxDev, Math.Abs(dr[i] - mr));
            }
            o.DeltaPitch = mp; o.DeltaRoll = mr; o.NadirU = mu; o.NadirV = mv; o.MaxDeviationDeg = maxDev;
            o.SampleCount = inp.Samples.Count;
            o.ToleranceDeg = inp.ToleranceDeg;
            o.Passed = maxDev <= inp.ToleranceDeg;
            o.Message = string.Format(
                "δ_pitch={0:F4}°, δ_roll={1:F4}°, 最大偏差={2:F4}° (σ_u={3:F2}, σ_v={4:F2} px, {5})",
                mp, mr, maxDev, Std(su), Std(sv), o.Passed ? "合格" : "超阈 " + inp.ToleranceDeg.ToString("F3") + "°");
            return o;
        }

        // ---------- Step 0C ----------
        public static Step0COutput Run0C(Step0CInput inp)
        {
            var o = new Step0COutput { PerAzimuth = new List<HeadingPerAzimuth>() };
            if (inp.Samples == null || inp.Samples.Count == 0)
            {
                o.Passed = false; o.Message = "无航向样本。"; return o;
            }
            var psi = new List<double>();
            foreach (var s in inp.Samples)
            {
                // 相机 X 轴(图像右)真方位 = 板真方位 + 板 X 轴在图像中的方位(逆时针为正)
                double psiCam = inp.AlphaBoardDeg + s.ThetaImgBoardDeg;
                double psiImu = s.ImuAngleZDeg + inp.MagneticDeclinationDeg;
                psi.Add(NormDeg(psiCam - psiImu));
            }
            double mean = CircularMean(psi);
            double maxRes = 0;
            for (int i = 0; i < psi.Count; i++)
            {
                double res = NormDeg(psi[i] - mean);
                maxRes = Math.Max(maxRes, Math.Abs(res));
                o.PerAzimuth.Add(new HeadingPerAzimuth
                {
                    NominalAzimuthDeg = inp.Samples[i].NominalAzimuthDeg,
                    PsiOffsetDeg = psi[i],
                    ResidualDeg = res
                });
            }
            o.PsiOffsetDeg = NormDeg(mean);
            o.ResidualDeg = maxRes;
            o.AzimuthCount = inp.Samples.Count;
            o.ToleranceDeg = inp.ToleranceDeg;
            o.AzimuthCountMin = inp.AzimuthCountMin;
            // 判据：最大残差 ≤ 阈值 且 方位数 ≥ AzimuthCountMin（T14：方位数硬校验）
            o.Passed = maxRes <= inp.ToleranceDeg && inp.Samples.Count >= inp.AzimuthCountMin;
            o.Message = string.Format("ψ_offset={0:F4}°, 最大残差={1:F4}° ({2}), 方位数={3}{4}",
                o.PsiOffsetDeg, maxRes,
                maxRes > inp.ToleranceDeg ? "残差超阈 " + inp.ToleranceDeg.ToString("F3") + "°"
                    : (o.Passed ? "合格" : "方位数不足(最少 " + inp.AzimuthCountMin + ")"),
                inp.Samples.Count,
                o.Passed ? "" : " ✖");
            return o;
        }

        // ---------- Step 0D ----------
        public static Step0DOutput Run0D(Step0DInput inp)
        {
            var o = new Step0DOutput { PerAzimuth = new List<VerifyPerAzimuth>() };
            if (inp.Frames == null || inp.Frames.Count == 0)
            {
                o.Passed = false; o.Message = "无验证帧。"; return o;
            }
            var k = inp.Intrinsics;
            // 按名义方位分组
            var groups = new Dictionary<double, List<VerifyFrame>>();
            foreach (var f in inp.Frames)
            {
                if (!groups.ContainsKey(f.NominalAzimuthDeg)) groups[f.NominalAzimuthDeg] = new List<VerifyFrame>();
                groups[f.NominalAzimuthDeg].Add(f);
            }
            var sysE = new List<double>(); var sysN = new List<double>();

            // 外部真值抽样：按名义方位索引(可选)
            var truthMap = new Dictionary<double, ExternalTruth>();
            if (inp.ExternalTruths != null)
                foreach (var t in inp.ExternalTruths)
                    if (t != null) truthMap[t.NominalAzimuthDeg] = t;
            double absDevSum = 0, absDevMax = 0; int truthCount = 0;

            foreach (var kv in groups)
            {
                double sumSE = 0, sumSN = 0, sumMagErr = 0; int n = 0;
                foreach (var f in kv.Value)
                {
                    ComputeSysOffset(f, inp.ScaleMmPerPixel, inp.NadirU, inp.NadirV,
                        inp.DeltaPitch, inp.DeltaRoll, inp.PsiOffsetDeg,
                        inp.MagneticDeclinationDeg, out double dE, out double dN);
                    sumSE += dE; sumSN += dN;
                    // 磁航向误差 = (AngleZ+D+ψ_offset) − 相机 X 轴真方位(α_board + θ_img)
                    double camAz = inp.AlphaBoardDeg + f.ThetaImgBoardDeg;
                    double magHead = f.ImuAngleZDeg + inp.MagneticDeclinationDeg + inp.PsiOffsetDeg;
                    sumMagErr += NormDeg(magHead - camAz);
                    n++;
                }
                double mSE = sumSE / n, mSN = sumSN / n;
                sysE.Add(mSE); sysN.Add(mSN);

                // 外部真值比对：用产品输出 offset_sys 与真值比较(衡量"准确性"而非"一致性")
                var pa = new VerifyPerAzimuth
                {
                    NominalAzimuthDeg = kv.Key, FrameCount = n,
                    OffsetSysE_mm = mSE, OffsetSysN_mm = mSN,
                    MagHeadingErrDeg = sumMagErr / n
                };
                ExternalTruth truth;
                if (truthMap.TryGetValue(kv.Key, out truth))
                {
                    pa.HasTruth = true;
                    pa.TruthE_mm = truth.TruthE_mm; pa.TruthN_mm = truth.TruthN_mm;
                    pa.AbsDevE_mm = mSE - truth.TruthE_mm;
                    pa.AbsDevN_mm = mSN - truth.TruthN_mm;
                    pa.AbsDev_mm = Math.Sqrt(pa.AbsDevE_mm * pa.AbsDevE_mm + pa.AbsDevN_mm * pa.AbsDevN_mm);
                    absDevSum += pa.AbsDev_mm;
                    if (pa.AbsDev_mm > absDevMax) absDevMax = pa.AbsDev_mm;
                    truthCount++;
                }
                o.PerAzimuth.Add(pa);
            }
            // 旋转一致性: 各方位 offset_sys 到质心的 RMS 距离
            double cE = Mean(sysE), cN = Mean(sysN), sq = 0;
            for (int i = 0; i < sysE.Count; i++)
                sq += (sysE[i] - cE) * (sysE[i] - cE) + (sysN[i] - cN) * (sysN[i] - cN);
            o.SigmaRot_mm = sysE.Count > 0 ? Math.Sqrt(sq / sysE.Count) : 0;
            o.ExternalTruthCount = truthCount;
            o.MaxAbsDev_mm = absDevMax;
            o.MeanAbsDev_mm = truthCount > 0 ? absDevSum / truthCount : 0;
            o.AbsDevLimit_mm = inp.AbsDevLimit_mm;
            // 阈值回显（§6.2：报告判据列显示当次实际使用的阈值）
            o.SigmaRotLimit_mm = inp.SigmaRotLimit_mm;
            o.PredictedErrRef_mm = inp.PredictedErrRef_mm;
            // 预测最终误差: δψ=1°×|offset| 主项（参考项，不入放行）
            double offMag = Math.Sqrt(cE * cE + cN * cN);
            double aHeading = offMag * Math.Sin(1.0 * Deg2Rad);
            o.PredictedErr_mm = aHeading;
            // 外部真值(必选)须满足绝对偏差阈值；缺失则无法判定绝对误差 → 不放行
            bool absOk = truthCount > 0 && o.MaxAbsDev_mm <= inp.AbsDevLimit_mm;
            bool hasTruth = truthCount > 0;
            o.Passed = hasTruth && o.SigmaRot_mm <= inp.SigmaRotLimit_mm && absOk;
            o.Message = string.Format("σ_rot={0:F3}mm(阈{1:F2}), 预测={2:F3}mm(参考线{3:F2}){4} ({5})",
                o.SigmaRot_mm, inp.SigmaRotLimit_mm, o.PredictedErr_mm, inp.PredictedErrRef_mm,
                truthCount > 0
                    ? string.Format(", 绝对偏差max={0:F3}mm/{1}工位(阈{2:F2})", o.MaxAbsDev_mm, truthCount, inp.AbsDevLimit_mm)
                    : string.Format(", 绝对偏差=(未提供外部真值，不放行)"),
                o.Passed ? "放行" : "未通过");
            return o;
        }

        /// <summary>现场简化算法(Step 4-6): 像素→相机系水平位移→倾斜修正→heading 旋转到 ENU。</summary>
        /// <remarks>
        /// 坐标约定(全工程唯一事实源, 采集端/解算端/后处理端必须一致):
        ///   相机系 C(OpenCV): X_cam = 图像右, Y_cam = 图像下, Z_cam = 光轴向前。
        ///   heading = 相机 X_cam(图像右)相对真北的方位角 = AngleZ + D + ψ_offset。
        ///   ENU: E=正东, N=正北, U=向上。
        /// 由此 X_cam 在 ENU 的单位向量 = (sin h, cos h, 0), Y_cam = Z_cam × X_cam = (cos h, −sin h, 0),
        /// 故相机系水平分量 → ENU 的变换为:
        ///   E = dx·sin h + dy·cos h
        ///   N = dx·cos h − dy·sin h
        /// (注意与"以 Y_cam 为基准"的旧式矩阵相差 90°, 勿混用。)
        /// </remarks>
        /// <summary>对点方案产品链：天底点做原点 + 角标尺度反推，替代 PnP 的 (u−cx)/fx×H。</summary>
        public static void ComputeSysOffset(VerifyFrame f, double scaleMmPerPixel,
            double nadirU, double nadirV,
            double deltaPitch, double deltaRoll, double psiOffset, double magDecl,
            out double dE, out double dN)
        {
            // 对点方案：dx = (u − NadirU) × scale，替代 (u−Cx)/fx × H
            double dx = (f.UCorrPx - nadirU) * scaleMmPerPixel;
            double dy = (f.VCorrPx - nadirV) * scaleMmPerPixel;
            // 倾角修正：H 已废弃，用默认 400mm 近似（倾角修正量级小，与 OffsetCalculator 一致）
            const double H = 400.0;
            dx += H * Math.Tan((f.ImuAngleYDeg + deltaPitch) * Deg2Rad);
            dy += H * Math.Tan((f.ImuAngleXDeg + deltaRoll) * Deg2Rad);
            double heading = (f.ImuAngleZDeg + magDecl + psiOffset) * Deg2Rad;
            dE = dx * Math.Sin(heading) + dy * Math.Cos(heading);
            dN = dx * Math.Cos(heading) - dy * Math.Sin(heading);
        }

        private static double Mean(List<double> v)
        {
            if (v.Count == 0) return 0; double s = 0; foreach (var x in v) s += x; return s / v.Count;
        }

        private static double Std(List<double> v)
        {
            if (v.Count < 2) return 0;
            double m = Mean(v), s = 0; foreach (var x in v) s += (x - m) * (x - m);
            return Math.Sqrt(s / (v.Count - 1));
        }
    }
}
