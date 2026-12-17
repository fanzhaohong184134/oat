using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;

namespace dsat_cal.UI.Acquisition
{
    // 引擎输入 JSON 的界面侧镜像契约(字段名与 dsat_cal.Engine 输入一致)。
    // 通过进程 + JSON 边界与引擎解耦。

    [DataContract]
    public sealed class CameraIntrinsics
    {
        [DataMember] public double Fx, Fy, Cx, Cy, K1, K2, P1, P2;
        [DataMember] public int ImageWidth, ImageHeight;
    }

    /// <summary>Step 0A 输入（字段名与 dsat_cal.Engine.Models.Step0AInput 一致）。</summary>
    [DataContract]
    public sealed class Step0AInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public CameraIntrinsics Intrinsics;
        [DataMember] public double ReprojRms = -1;      // <0 表示未提供
        [DataMember] public double RmsLimitPx = 0.5;
    }

    /// <summary>
    /// 约束指标（§6.2 配置化）：与引擎 CalibrationThresholds 字段一致。
    /// 落盘 &lt;设备根&gt;/calibration_thresholds.json；后续所有引擎调用带 --thresholds。
    /// </summary>
    [DataContract]
    public sealed class CalibrationThresholds
    {
        [DataMember] public double FinalAccuracyReq_mm = 1.0;   // 最终精度要求 R(mm)
        [DataMember] public double RmsLimitPx = 0.5;            // 0A，不随 R 缩放
        [DataMember] public double ToleranceDegB = 0.05;        // 0B，随 R 近似放大
        [DataMember] public double ToleranceDegC = 0.1;         // 0C 残差，不随 R 缩放
        [DataMember] public int AzimuthCountMin = 8;            // 0C 方位数下限，不变
        [DataMember] public double SigmaRotLimit_mm = 0.3;      // 0D，× R
        [DataMember] public double AbsDevLimit_mm = 0.3;        // 0D 外部真值，× R，标点到天底点误差
        [DataMember] public double PredictedErrRef_mm = 1.0;    // 0D 参考线，× R，不入放行
        [DataMember] public List<string> Overridden = new List<string>(); // 覆盖项留痕

        /// <summary>加载 thresholds；文件不存在返回 null(调用方用默认)；解析失败抛异常。</summary>
        public static CalibrationThresholds Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            var t = JsonUtil.Read<CalibrationThresholds>(path);
            if (t != null && t.Overridden == null) t.Overridden = new List<string>();
            return t;
        }

        /// <summary>全部阈值必须 >0，方位数 3~36。</summary>
        public void Validate()
        {
            if (FinalAccuracyReq_mm <= 0 || RmsLimitPx <= 0 || ToleranceDegB <= 0 || ToleranceDegC <= 0
                || SigmaRotLimit_mm <= 0
                || AbsDevLimit_mm <= 0 || PredictedErrRef_mm <= 0)
                throw new InvalidOperationException("约束指标存在非正阈值（全部阈值必须 >0）。");
            if (AzimuthCountMin < 3 || AzimuthCountMin > 36)
                throw new InvalidOperationException("方位数下限必须在 3~36 内：" + AzimuthCountMin);
        }

        /// <summary>基础校验（放宽二次确认前的轻量检查）。</summary>
        public string Summary()
        {
            // 分行显示：单行过长在窄栏里会挤在一起不可读
            return string.Format(
                "最终精度要求 R = {0:F1} mm\r\n" +
                "0A  RMS ≤ {1:F2} px　　0B  偏差 ≤ {2:F2}°\r\n" +
                "0C  残差 ≤ {3:F2}°，方位数 ≥ {4}\r\n" +
                "0D  σ_rot ≤ {5:F2} mm\r\n" +
                "     外部真值偏差 ≤ {6:F2} mm（参考线 {7:F1} mm）",
                FinalAccuracyReq_mm, RmsLimitPx, ToleranceDegB, ToleranceDegC, AzimuthCountMin,
                SigmaRotLimit_mm, AbsDevLimit_mm, PredictedErrRef_mm);
        }
    }

    [DataContract]
    public sealed class MountingSample
    {
        [DataMember] public double NadirUPx, NadirVPx;  // 天底点像素(铅垂线方案，逐帧不平均)
    }

    [DataContract]
    public sealed class Step0BInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public CameraIntrinsics Intrinsics;   // 内参(0A 产出)：δ 由天底点像素换算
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
        [DataMember] public int AzimuthCountMin = 8;   // 方位数下限(T14 硬校验；从 thresholds 读)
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
        [DataMember] public double ScaleMmPerPixel;   // 角标反推尺度(mm/px)，对点方案核心参数
        [DataMember] public double NadirU, NadirV;     // 天底点像素（0B 产出，对点方案做原点）
        [DataMember] public double SigmaRotLimit_mm;
        [DataMember] public CalibrationMeta Meta;   // 采集元数据(留痕，不参与解算)
        [DataMember] public double AbsDevLimit_mm = 1.0;          // 外部真值绝对偏差合格阈值(mm)
        [DataMember] public List<ExternalTruth> ExternalTruths;   // 外部真值抽样(必选，缺失则 0D 不放行)
        [DataMember] public double PredictedErrRef_mm = 1.0;      // 预测误差参考线(mm，参考项不入放行；从 thresholds 读)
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
        [DataMember] public double CrosshairSpacingMm;  // 角标横向/纵向十字点距(mm，出厂高精度定制，无需现场实测)
        [DataMember] public double CrossArmMm;          // 十字长宽(mm，出厂高精度定制)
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
        [DataMember] public int AzimuthCount;      // 回显：参与解算的方位数
        [DataMember] public double ToleranceDeg;   // 回显：当次残差阈值
        [DataMember] public int AzimuthCountMin;   // 回显：当次方位数下限
    }
}
