using System.Collections.Generic;
using System.Runtime.Serialization;

namespace CalibrationBench.UI.Acquisition
{
    // 引擎输入 JSON 的界面侧镜像契约(字段名与 CalibrationEngine 输入一致)。
    // 通过进程 + JSON 边界与引擎解耦。

    [DataContract]
    public sealed class CameraIntrinsics
    {
        [DataMember] public double Fx, Fy, Cx, Cy, K1, K2, P1, P2;
        [DataMember] public int ImageWidth, ImageHeight;
    }

    /// <summary>Step 0A 输入（字段名与 CalibrationEngine.Models.Step0AInput 一致）。</summary>
    [DataContract]
    public sealed class Step0AInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public CameraIntrinsics Intrinsics;
        [DataMember] public double ReprojRms = -1;      // <0 表示未提供
        [DataMember] public double RmsLimitPx = 0.5;
    }

    [DataContract]
    public sealed class MountingSample
    {
        [DataMember] public double PitchCamDeg, RollCamDeg, ImuAngleYDeg, ImuAngleXDeg;
    }

    [DataContract]
    public sealed class Step0BInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public List<MountingSample> Samples;
        [DataMember] public double ToleranceDeg;
    }

    [DataContract]
    public sealed class HeadingSample
    {
        [DataMember] public double NominalAzimuthDeg, ThetaImgBoardDeg, ImuAngleZDeg;
    }

    [DataContract]
    public sealed class Step0CInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public double AlphaBoardDeg, MagneticDeclinationDeg;
        [DataMember] public List<HeadingSample> Samples;
        [DataMember] public double ToleranceDeg;
    }

    [DataContract]
    public sealed class VerifyFrame
    {
        [DataMember] public double NominalAzimuthDeg, UCorrPx, VCorrPx, H_mm;
        [DataMember] public double ImuAngleXDeg, ImuAngleYDeg, ImuAngleZDeg;
        [DataMember] public double ThetaImgBoardDeg;
        [DataMember] public double OffsetPnpE_mm, OffsetPnpN_mm;
    }

    [DataContract]
    public sealed class Step0DInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public CameraIntrinsics Intrinsics;
        [DataMember] public double DeltaPitch, DeltaRoll, PsiOffsetDeg, MagneticDeclinationDeg, AlphaBoardDeg;
        [DataMember] public List<VerifyFrame> Frames;
        [DataMember] public double SigmaRotLimit_mm, ClosureLimit_mm, ClosureMeanLimit_mm;
        [DataMember] public CalibrationMeta Meta;   // 采集元数据(留痕，不参与解算)
        [DataMember] public double AbsDevLimit_mm = 1.0;          // 外部真值绝对偏差合格阈值(mm)
        [DataMember] public List<ExternalTruth> ExternalTruths;   // 外部真值抽样(可选)
    }

    /// <summary>
    /// 外部真值：用全站仪/激光跟踪仪在某名义方位测得的 offset 真值。
    /// offset 定义与 0D 内部一致：天底点(相机铅垂投影)→靶标原点 的水平矢量 (E,N)，单位 mm。
    /// </summary>
    [DataContract]
    public sealed class ExternalTruth
    {
        [DataMember] public double NominalAzimuthDeg;  // 对应方位(与 Frames 的 NominalAzimuthDeg 匹配)
        [DataMember] public double TruthE_mm;          // 外部仪器实测 offset 东向(mm)
        [DataMember] public double TruthN_mm;          // 外部仪器实测 offset 北向(mm)
        [DataMember] public string CertNo;             // 外部测量证书号(可选，留痕)
    }

    /// <summary>采集元数据：随 0D 输入一并固化，供日后复现/复检追溯。不参与解算，仅留痕。</summary>
    [DataContract]
    public sealed class CalibrationMeta
    {
        [DataMember] public string CameraSerial;    // 相机序列号
        [DataMember] public string LensModel;       // 镜头型号
        [DataMember] public string BoardId;         // 靶标板编号
        [DataMember] public double HeightH_mm;      // H 实测值(mm，相机到板面高度)
        [DataMember] public double TemperatureC;    // 环境温度(°C)
        [DataMember] public double HumidityPct;     // 环境湿度(%)
        [DataMember] public string Operator;        // 操作员
    }

    // ---- 引擎输出 JSON 的界面侧只读镜像(向导结果确认页展示用) ----

    [DataContract]
    public sealed class Step0BOutputMirror
    {
        [DataMember] public bool Passed;
        [DataMember] public string Message;
        [DataMember] public double DeltaPitch;
        [DataMember] public double DeltaRoll;
        [DataMember] public double MaxDeviationDeg;
        [DataMember] public int SampleCount;
    }

    [DataContract]
    public sealed class Step0CPerAzimuthMirror
    {
        [DataMember] public double NominalAzimuthDeg;
        [DataMember] public double PsiOffsetDeg;
        [DataMember] public double ResidualDeg;
    }

    [DataContract]
    public sealed class Step0COutputMirror
    {
        [DataMember] public bool Passed;
        [DataMember] public string Message;
        [DataMember] public double PsiOffsetDeg;
        [DataMember] public double ResidualDeg;
        [DataMember] public List<Step0CPerAzimuthMirror> PerAzimuth;
    }
}
