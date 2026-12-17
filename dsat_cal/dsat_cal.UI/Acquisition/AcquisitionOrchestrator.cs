using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.Serialization.Json;
using System.Text;

namespace dsat_cal.UI.Acquisition
{
    /// <summary>
    /// 采集编排：step-and-stare 多方位采集(0C/0D 共用) + 0B 静止采集。
    /// 产出符合引擎输入契约的 JSON；执行仍交由引擎 exe。
    /// </summary>
    public sealed class AcquisitionOrchestrator
    {
        private readonly IRotaryStage _stage;
        private readonly ISceneCapture _scene;
        private readonly Action<string> _log;

        public AcquisitionOrchestrator(IRotaryStage stage, ISceneCapture scene, Action<string> log)
        {
            _stage = stage; _scene = scene; _log = log;
        }

        /// <summary>0B 天底点标定：设备铅垂静止（不转——天底点像素与方位角无关），采集多帧 → Step0BInput。</summary>
        public string AcquireMounting(AcquisitionSettings s, string outDir, CalibrationThresholds th = null)
        {
            // 0B 铅垂线方案需内参(fx/fy/cx/cy 换算 δ) ⇒ 真实源必须有内参；缺失直接阻断(占位内参解出的 δ 全错)。
            var why = ConfigLoader.CheckPrerequisites(s, "0B");
            if (why.Count > 0)
                throw new InvalidOperationException("前置条件不满足，未开始 0B 采集：\r\n- " + string.Join("\r\n- ", why.ToArray()));

            Directory.CreateDirectory(outDir);
            _log("▶ 0B 铅垂线会话：设备铅垂悬挂、铅垂线成像于天底点，采集多帧 ...");
            if (_stage != null) { _stage.MoveTo(0); _stage.Lock(); }   // 转台可选(手动/无台场景 stage 可为 null)
            try
            {
                WaitSettle(s, "0B");   // T15：0B 采集前也等待稳态
                // 0B 内参：模拟源用占位；真实源从 config 读(缺失回退占位，0B 换算 δ 需要 fx/fy/cx/cy)
                var k = s.SimulationMode ? s.SimIntrinsics() : (ConfigLoader.LoadIntrinsics(ConfigLoader.ConfigPath) ?? s.SimIntrinsics());
                var input = new Step0BInput { DeviceId = s.DeviceId, Intrinsics = k, ToleranceDeg = th != null ? th.ToleranceDegB : 0.05, Samples = new List<MountingSample>() };
                for (int i = 0; i < s.MountingFrames; i++)
                {
                    var f = FrameQuality.CaptureNadirWithRetry(() => _scene.CaptureNadir(), s, s.MaxReframes, _log, "0B");
                    input.Samples.Add(new MountingSample { NadirUPx = f.NadirUPx, NadirVPx = f.NadirVPx });
                }
                string path = Path.Combine(outDir, "0B_input.json");
                JsonUtil.Write(path, input);
                _log("  采集 " + s.MountingFrames + " 帧 → " + path);
                return path;
            }
            finally
            {
                SafeUnlock();   // T15：异常路径也解锁转台
            }
        }

        /// <summary>多方位 step-and-stare 采集：一次产出 0C 与 0D 输入。</summary>
        public void AcquireRotation(AcquisitionSettings s, string outDir,
                                    out string path0C, out string path0D,
                                    CalibrationThresholds th = null)
        {
            // 0C/0D 依赖内参 + 台基准量(α_board/D)：任何一项缺失/占位都让真值链整体作废，直接阻断。
            var why = ConfigLoader.CheckPrerequisites(s, "0C0D");
            if (why.Count > 0)
                throw new InvalidOperationException("前置条件不满足，未开始 0C/0D 采集：\r\n- " + string.Join("\r\n- ", why.ToArray()));

            Directory.CreateDirectory(outDir);
            var c = new Step0CInput
            {
                DeviceId = s.DeviceId,
                AlphaBoardDeg = s.SimulationMode ? s.SimAlphaBoardDeg : s.RealAlphaBoardDeg,
                MagneticDeclinationDeg = s.SimulationMode ? s.SimDeclinationDeg : s.RealDeclinationDeg,
                ToleranceDeg = th != null ? th.ToleranceDegC : 0.1,
                AzimuthCountMin = th != null ? th.AzimuthCountMin : 8,
                Samples = new List<HeadingSample>()
            };
            // 0D 标定参数：模拟源用模拟占位；真实源从 config 预填（Has*=true 才取真实值）
            CameraIntrinsics dk; double dpitch, droll, dpsi; bool hasCal;
            if (s.SimulationMode)
            {
                dk = s.SimIntrinsics(); dpitch = s.SimDeltaPitchDeg; droll = s.SimDeltaRollDeg; dpsi = s.SimPsiOffsetDeg; hasCal = true;
            }
            else
            {
                dk = ConfigLoader.LoadIntrinsics(ConfigLoader.ConfigPath);
                ConfigLoader.LoadMountingHeading(ConfigLoader.ConfigPath, out dpitch, out droll, out dpsi, out hasCal);
            }
            var d = new Step0DInput
            {
                DeviceId = s.DeviceId, Intrinsics = dk,
                DeltaPitch = dpitch, DeltaRoll = droll,
                PsiOffsetDeg = dpsi,
                MagneticDeclinationDeg = c.MagneticDeclinationDeg,
                AlphaBoardDeg = c.AlphaBoardDeg, Frames = new List<VerifyFrame>(),
                SigmaRotLimit_mm = th != null ? th.SigmaRotLimit_mm : 0.3,
                AbsDevLimit_mm = th != null ? th.AbsDevLimit_mm : 1.0,
                PredictedErrRef_mm = th != null ? th.PredictedErrRef_mm : 1.0,
                Meta = BuildMeta(s)
            };
            // 对点方案核心参数：天底点(0B 产出，做原点) + 角标反推尺度(px→mm)。缺失则 offset_sys 解成 0。
            if (s.SimulationMode)
            {
                d.NadirU = s.SimNadirU; d.NadirV = s.SimNadirV;
                d.ScaleMmPerPixel = s.SimScaleMmPerPixel;
            }
            else
            {
                double nu, nv, scale;
                ConfigLoader.LoadNadirScale(ConfigLoader.ConfigPath, out nu, out nv, out scale);
                d.NadirU = nu; d.NadirV = nv;
                d.ScaleMmPerPixel = s.RealScaleMmPerPixel > 0 ? s.RealScaleMmPerPixel : scale;
                if (d.ScaleMmPerPixel <= 0)
                    _log("⚠ 真实源 0D 缺角标尺度(界面未录入且 config 无记录)——offset_sys 将解算为 0，0D 必然未通过。请在台基准量栏录入『角标尺度mm/px』。");
            }

            try
            {
                for (int k = 0; k < s.AzimuthCount; k++)
                {
                    double phi = k * s.AzimuthStepDeg;
                    _log(string.Format("▶ 方位 {0}/{1}: 手动转到约 {2:F0}° 后采一站 ...", k + 1, s.AzimuthCount, phi));
                    if (_stage != null) { _stage.MoveTo(phi); _stage.Lock(); }
                    WaitSettle(s, string.Format("方位 {0}/{1}", k + 1, s.AzimuthCount));

                    double sumTheta = 0, sumZ = 0; int n = 0;
                    string tag = string.Format("方位 {0}/{1}", k + 1, s.AzimuthCount);
                    for (int i = 0; i < s.FramesPerAzimuth; i++)
                    {
                        var f = FrameQuality.CaptureWithRetry(() => _scene.Capture(phi), s, s.MaxReframes, _log, tag);
                        sumTheta += f.ThetaImgBoardDeg; sumZ += f.ImuAngleZDeg; n++;
                        d.Frames.Add(new VerifyFrame
                        {
                            NominalAzimuthDeg = phi, UCorrPx = f.UCorrPx, VCorrPx = f.VCorrPx, H_mm = f.H_mm,
                            ImuAngleXDeg = f.ImuAngleXDeg, ImuAngleYDeg = f.ImuAngleYDeg, ImuAngleZDeg = f.ImuAngleZDeg,
                            ThetaImgBoardDeg = f.ThetaImgBoardDeg,
                            OffsetPnpE_mm = f.OffsetPnpE_mm, OffsetPnpN_mm = f.OffsetPnpN_mm
                        });
                    }
                    _stage.Unlock();
                    c.Samples.Add(new HeadingSample
                    {
                        NominalAzimuthDeg = phi, ThetaImgBoardDeg = sumTheta / n, ImuAngleZDeg = sumZ / n
                    });
                    _log(string.Format("  采集 {0} 帧, θ_img均值={1:F3}°", n, sumTheta / n));
                }
            }
            finally
            {
                SafeUnlock();   // T15：异常路径也解锁转台
            }

            // 模拟源：外部真值即模拟真值(演练自包含，0D 绝对偏差判据可全链路跑通)
            if (s.SimulationMode && d.Frames.Count > 0)
            {
                d.ExternalTruths = d.Frames.Select(f => f.NominalAzimuthDeg)
                    .Distinct().OrderBy(x => x)
                    .Select(az => new ExternalTruth
                    {
                        NominalAzimuthDeg = az,
                        TruthE_mm = s.SimOffsetE_mm, TruthN_mm = s.SimOffsetN_mm
                    }).ToList();
            }

            path0C = Path.Combine(outDir, "0C_input.json");
            path0D = Path.Combine(outDir, "0D_input.json");
            JsonUtil.Write(path0C, c);
            JsonUtil.Write(path0D, d);
            _log("0C 输入 → " + path0C);
            _log("0D 输入 → " + path0D + "  (共 " + d.Frames.Count + " 帧)");
        }

        /// <summary>稳态等待：到点未稳态打警告(T15——原静默返回，稳态判据形同虚设)。真实源规范要求 ≥10 s。</summary>
        private void WaitSettle(AcquisitionSettings s, string tag)
        {
            if (_stage == null) return;   // 无转台(0B 手动/悬挂场景)跳过
            double settle = s.EffectiveSettleSeconds;   // T15：真实源至少 10s(规范)
            int waited = 0, target = (int)(settle * 1000);
            while (waited < target)
            {
                if (_stage.IsSettled()) return;
                System.Threading.Thread.Sleep(50); waited += 50;
            }
            // 超时未稳态：不静默。真实源下这是稳态判据失效的信号。
            _log(string.Format("⚠ [{0}] 稳定等待 {1:F0}s 到时仍未稳态(STAT≠1)，继续采集——数据可能含运动残差。", tag, settle));
        }

        private void SafeUnlock()
        {
            if (_stage == null) return;
            try { _stage.Unlock(); }
            catch (Exception ex) { _log("⚠ 转台解锁失败: " + ex.Message); }
        }

        // 采集元数据：固化进 0D 输入，留痕不参与解算
        private static CalibrationMeta BuildMeta(AcquisitionSettings s)
        {
            return new CalibrationMeta
            {
                CameraSerial = s.MetaCameraSerial,
                LensModel = s.MetaLensModel,
                BoardId = s.MetaBoardId,
                CrosshairSpacingMm = s.MetaCrosshairSpacingMm,
                CrossArmMm = s.MetaCrossArmMm,
                TemperatureC = s.MetaTemperatureC,
                HumidityPct = s.MetaHumidityPct,
                Operator = s.MetaOperator
            };
        }
    }
}
