using System;
using System.Collections.Generic;
using System.IO;

namespace CalibrationBench.UI.Acquisition
{
    /// <summary>
    /// 手动挪位采样：无旋转台时，操作员人工把设备转/挪到各位置，逐站触发采集，累积后生成输入。
    /// 与自动 step-and-stare 产出同样的引擎输入契约(0B/0C/0D)。
    /// </summary>
    public sealed class ManualAcquisition : IDisposable
    {
        private readonly ISceneCapture _scene;
        private readonly AcquisitionSettings _s;
        private readonly Action<string> _log;

        public readonly Step0CInput C;
        public readonly Step0DInput D;
        public readonly Step0BInput B;

        public int StationCount { get; private set; }
        public int MountingFrameCount { get; private set; }

        public ManualAcquisition(ISceneCapture scene, AcquisitionSettings s, Action<string> log)
        {
            _scene = scene; _s = s; _log = log;
            // T15：α_board/D 按数据源分支——真实源必须用录入的台基准量(模拟值会污染 ψ_offset)；
            // 调用方(主界面)已对真实源做二次确认。
            bool sim = s.SimulationMode;
            double alpha = sim ? s.SimAlphaBoardDeg : s.RealAlphaBoardDeg;
            double decl = sim ? s.SimDeclinationDeg : s.RealDeclinationDeg;
            C = new Step0CInput
            {
                DeviceId = s.DeviceId, AlphaBoardDeg = alpha,
                MagneticDeclinationDeg = decl, ToleranceDeg = 0.1,
                Samples = new List<HeadingSample>()
            };
            D = new Step0DInput
            {
                DeviceId = s.DeviceId, Intrinsics = s.SimIntrinsics(),
                DeltaPitch = s.SimDeltaPitchDeg, DeltaRoll = s.SimDeltaRollDeg,
                PsiOffsetDeg = s.SimPsiOffsetDeg, MagneticDeclinationDeg = decl,
                AlphaBoardDeg = alpha, Frames = new List<VerifyFrame>(),
                SigmaRotLimit_mm = 0.3, ClosureLimit_mm = 0.5, ClosureMeanLimit_mm = 0.3,
                Meta = BuildMeta(s)
            };
            B = new Step0BInput { DeviceId = s.DeviceId, ToleranceDeg = 0.05, Samples = new List<MountingSample>() };
        }

        private static CalibrationMeta BuildMeta(AcquisitionSettings s)
        {
            return new CalibrationMeta
            {
                CameraSerial = s.MetaCameraSerial,
                LensModel = s.MetaLensModel,
                BoardId = s.MetaBoardId,
                HeightH_mm = s.MetaHeightH_mm,
                TemperatureC = s.MetaTemperatureC,
                HumidityPct = s.MetaHumidityPct,
                Operator = s.MetaOperator
            };
        }

        /// <summary>按约束指标(§6.2)刷新全部判据阈值(构造后再调用；自动/手动两链路同源)。</summary>
        public void ApplyThresholds(Acquisition.CalibrationThresholds t)
        {
            if (t == null) return;
            B.ToleranceDeg = t.ToleranceDegB;
            C.ToleranceDeg = t.ToleranceDegC;
            C.AzimuthCountMin = t.AzimuthCountMin;
            D.SigmaRotLimit_mm = t.SigmaRotLimit_mm;
            D.ClosureLimit_mm = t.ClosureLimit_mm;
            D.ClosureMeanLimit_mm = t.ClosureMeanLimit_mm;
            D.AbsDevLimit_mm = t.AbsDevLimit_mm;
            D.PredictedErrRef_mm = t.PredictedErrRef_mm;
        }

        /// <summary>采集当前位置(一站)：用于 0C/0D。nominalAz 仅作分组标签。</summary>
        public void CaptureStation(double nominalAz, int frames)
        {
            double sumT = 0, sumZ = 0; int n = 0;
            string tag = string.Format("手动站 {0:F0}°", nominalAz);
            for (int i = 0; i < frames; i++)
            {
                var f = FrameQuality.CaptureWithRetry(() => _scene.Capture(nominalAz), _s, _s.MaxReframes, _log, tag);
                sumT += f.ThetaImgBoardDeg; sumZ += f.ImuAngleZDeg; n++;
                D.Frames.Add(new VerifyFrame
                {
                    NominalAzimuthDeg = nominalAz, UCorrPx = f.UCorrPx, VCorrPx = f.VCorrPx, H_mm = f.H_mm,
                    ImuAngleXDeg = f.ImuAngleXDeg, ImuAngleYDeg = f.ImuAngleYDeg, ImuAngleZDeg = f.ImuAngleZDeg,
                    ThetaImgBoardDeg = f.ThetaImgBoardDeg,
                    OffsetPnpE_mm = f.OffsetPnpE_mm, OffsetPnpN_mm = f.OffsetPnpN_mm
                });
            }
            C.Samples.Add(new HeadingSample { NominalAzimuthDeg = nominalAz, ThetaImgBoardDeg = sumT / n, ImuAngleZDeg = sumZ / n });
            StationCount++;
            _log(string.Format("  本站 {0:F0}° 采 {1} 帧；累计站数 {2}", nominalAz, n, StationCount));
        }

        /// <summary>采集当前静止(追加 0B 帧)。</summary>
        public void CaptureMounting(int frames)
        {
            for (int i = 0; i < frames; i++)
            {
                var f = FrameQuality.CaptureWithRetry(() => _scene.Capture(0), _s, _s.MaxReframes, _log, "0B");
                B.Samples.Add(new MountingSample
                {
                    PitchCamDeg = f.PitchCamDeg, RollCamDeg = f.RollCamDeg,
                    ImuAngleYDeg = f.ImuAngleYDeg, ImuAngleXDeg = f.ImuAngleXDeg
                });
                MountingFrameCount++;
            }
            _log(string.Format("  0B 静止追加 {0} 帧；累计 {1}", frames, MountingFrameCount));
        }

        public void SaveRotation(string outDir, out string p0c, out string p0d)
        {
            Directory.CreateDirectory(outDir);
            p0c = Path.Combine(outDir, "0C_input.json");
            p0d = Path.Combine(outDir, "0D_input.json");
            JsonUtil.Write(p0c, C);
            JsonUtil.Write(p0d, D);
        }

        public string SaveMounting(string outDir)
        {
            Directory.CreateDirectory(outDir);
            string p = Path.Combine(outDir, "0B_input.json");
            JsonUtil.Write(p, B);
            return p;
        }

        /// <summary>释放底层场景(真实源=相机/IMU 连接；T15)。</summary>
        public void Dispose()
        {
            var d = _scene as IDisposable;
            if (d != null) d.Dispose();
        }
    }
}
