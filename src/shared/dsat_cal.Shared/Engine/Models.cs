using System.Collections.Generic;
using System.Runtime.Serialization;

namespace dsat_cal.Shared.Engine.Models
{
    // ===================== 通用 =====================

    /// <summary>相机内参与畸变（Step 0A 产物，供 0D/现场算法使用）。</summary>
    [DataContract]
    public sealed class CameraIntrinsics
    {
        [DataMember] public double Fx;          // 焦距(像素) X
        [DataMember] public double Fy;          // 焦距(像素) Y
        [DataMember] public double Cx;          // 主点 X(像素)
        [DataMember] public double Cy;          // 主点 Y(像素)
        [DataMember] public double K1;          // 径向畸变
        [DataMember] public double K2;          // 径向畸变
        [DataMember] public double P1;          // 切向畸变
        [DataMember] public double P2;          // 切向畸变
        [DataMember] public int ImageWidth;     // 图像宽(像素)
        [DataMember] public int ImageHeight;    // 图像高(像素)
    }

    /// <summary>汇总校准配置（写入 calibration_config.json）。
    /// 结构与 dsat 后处理的 CalibrationConfig 完全一致(扁平)，保证后处理可直接解析计算。
    /// 额外字段 DeviceId/AlphaBoard/CalibratedAtUtc 仅供工装留痕，dsat 读取时忽略。</summary>
    [DataContract]
    public sealed class CalibrationConfig
    {
        // 相机内参(顶层，与 dsat 一致)
        [DataMember] public double Fx;
        [DataMember] public double Fy;
        [DataMember] public double Cx;
        [DataMember] public double Cy;
        [DataMember] public double K1;
        [DataMember] public double K2;
        [DataMember] public double P1;
        [DataMember] public double P2;
        [DataMember] public int ImageWidth;
        [DataMember] public int ImageHeight;
        // 标定量
        [DataMember] public double PsiOffset;           // Step 0C 航向偏差(°)
        [DataMember] public double DeltaPitch;          // Step 0B 安装角 pitch(°)
        [DataMember] public double DeltaRoll;           // Step 0B 安装角 roll(°)
        [DataMember] public double MagneticDeclination; // 磁偏角 D(°)
        [DataMember] public double HeightH;             // 相机到地面高度 H(mm)，现场测量后填入
        // 铅垂线方案：天底点像素（0B 铅垂线标定结果）；>0 时现场算法用天底点替代主点
        [DataMember] public double NadirU;
        [DataMember] public double NadirV;
        // 定制角标：两十字中心间距(mm)，>0 时用角标间距反推尺度替代 H
        [DataMember] public double CrosshairSpacingMm;
        // 稳态阈值(与 dsat 默认一致)
        [DataMember] public double GThreshold = 0.02;
        [DataMember] public double OmegaThreshold = 0.3;
        [DataMember] public int MinStableFrames = 3;
        // 工装留痕(dsat 忽略)
        [DataMember] public string DeviceId;
        [DataMember] public double AlphaBoard;          // 靶标板 X 轴真方位(°)
        // 校准台基准溯源证书(dsat 忽略)。由 report_supplement.json 同步写入，复检可追溯。
        [DataMember] public string TargetBoardCertNo;      // 靶标板几何证书号
        [DataMember] public string TargetBoardCertExpiry;  // 靶标板证书有效期至
        [DataMember] public string AlphaBoardCertNo;       // 板真方位 α_board 证书号
        [DataMember] public string AlphaBoardCertExpiry;
        [DataMember] public string LaserHeightCertNo;      // 激光测距 H 证书号
        [DataMember] public string LaserHeightCertExpiry;
        [DataMember] public string LevelMeterCertNo;       // 电子水平仪/温度记录仪证书号
        [DataMember] public string LevelMeterCertExpiry;
        // 各步骤完成标记：用于区分"未标定"与"标定值恰好为 0"
        [DataMember] public bool HasIntrinsics;          // Step 0A 已完成
        [DataMember] public bool HasMounting;            // Step 0B 已完成
        [DataMember] public bool HasHeading;             // Step 0C 已完成
        [DataMember] public string CalibratedAtUtc;
        // 0D 综合验证通过标记：只有 Verified=true 才允许 dsat 导入放行
        [DataMember] public bool Verified;               // Step 0D 已通过
        [DataMember] public string VerifiedAtUtc;        // 0D 通过时间(留痕)
    }

    // ===================== Step 0A 相机内参 =====================

    /// <summary>Step 0A 输入：外部内参标定结果（或人工确认值）。</summary>
    [DataContract]
    public sealed class Step0AInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public CameraIntrinsics Intrinsics;
        [DataMember] public double ReprojRms = -1;      // 重投影 RMS(px)，<0 表示未提供
        [DataMember] public double RmsLimitPx = 0.5;    // 合格阈值
    }

    [DataContract]
    public sealed class Step0AOutput
    {
        [DataMember] public bool Passed;
        [DataMember] public string Message;
        [DataMember] public CameraIntrinsics Intrinsics;
        [DataMember] public double ReprojRms;
        [DataMember] public double RmsLimitPx;      // 回显当次实际阈值(报告判据列取此值)
    }

    // ===================== Step 0B 安装角 =====================

    /// <summary>安装角单帧样本。优先用 PnP 给出的相机光轴倾角；</summary>
    [DataContract]
    public sealed class MountingSample
    {
        [DataMember] public double PitchCamDeg;   // 相机光轴 pitch(由 PnP, 相对世界铅垂)
        [DataMember] public double RollCamDeg;    // 相机光轴 roll
        [DataMember] public double ImuAngleYDeg;  // IMU pitch = AngleY
        [DataMember] public double ImuAngleXDeg;  // IMU roll  = AngleX
    }

    [DataContract]
    public sealed class Step0BInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public List<MountingSample> Samples;
        [DataMember] public double ToleranceDeg = 0.05; // 各次偏差合格阈值
    }

    [DataContract]
    public sealed class Step0BOutput
    {
        [DataMember] public bool Passed;
        [DataMember] public string Message;
        [DataMember] public double DeltaPitch;      // 稳健均值(°)
        [DataMember] public double DeltaRoll;
        [DataMember] public double MaxDeviationDeg; // 各次相对均值最大偏差
        [DataMember] public int SampleCount;
        [DataMember] public double ToleranceDeg;    // 回显当次实际阈值
    }

    // ===================== Step 0C 航向 =====================

    /// <summary>航向单方位样本（该方位多帧已平均）。</summary>
    [DataContract]
    public sealed class HeadingSample
    {
        [DataMember] public double NominalAzimuthDeg; // 名义方位(仅记录)
        [DataMember] public double ThetaImgBoardDeg;  // 图像中板 X_B 相对相机 X 轴方位
        [DataMember] public double ImuAngleZDeg;      // IMU 航向 AngleZ(磁北)
    }

    [DataContract]
    public sealed class Step0CInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public double AlphaBoardDeg;         // 板真方位
        [DataMember] public double MagneticDeclinationDeg;// D
        [DataMember] public List<HeadingSample> Samples;  // ≥8 方位
        [DataMember] public double ToleranceDeg = 0.1;    // 残差合格阈值
        [DataMember] public int AzimuthCountMin = 8;      // 方位数下限（T14 硬校验；旧输入无此字段时默认 8）
    }

    [DataContract]
    public sealed class HeadingPerAzimuth
    {
        [DataMember] public double NominalAzimuthDeg;
        [DataMember] public double PsiOffsetDeg;   // 该方位反算 ψ_offset
        [DataMember] public double ResidualDeg;    // 相对总均值残差
    }

    [DataContract]
    public sealed class Step0COutput
    {
        [DataMember] public bool Passed;
        [DataMember] public string Message;
        [DataMember] public double PsiOffsetDeg;   // 圆均值
        [DataMember] public double ResidualDeg;    // 最大残差
        [DataMember] public List<HeadingPerAzimuth> PerAzimuth;
        [DataMember] public int AzimuthCount;      // 参与解算的方位样本数
        [DataMember] public double ToleranceDeg;   // 回显当次实际阈值
        [DataMember] public int AzimuthCountMin;   // 回显当次方位数下限
    }

    // ===================== Step 0D 综合验证 =====================

    /// <summary>
    /// 采集元数据：随 0D 输入一并固化，供日后复现/复检追溯。
    /// 这些量不参与解算，仅留痕；引擎归档 0D 输入时原样保留。
    /// </summary>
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

    /// <summary>
    /// 验证单帧：含 PnP 真值与简化算法所需量。
    /// 坐标约定：offset = 天底点(相机铅垂投影)→靶标原点 的水平矢量 (E,N)；
    /// heading = 相机 X_cam(图像右)真方位；θ_img = 板 X_B 轴相对相机 X 轴的方位(逆时针为正)。
    /// </summary>
    [DataContract]
    public sealed class VerifyFrame
    {
        [DataMember] public double NominalAzimuthDeg;
        [DataMember] public double UCorrPx;      // 畸变校正后靶心像素 u
        [DataMember] public double VCorrPx;      // 畸变校正后靶心像素 v
        [DataMember] public double H_mm;         // 相机到板面高度
        [DataMember] public double ImuAngleXDeg; // roll
        [DataMember] public double ImuAngleYDeg; // pitch
        [DataMember] public double ImuAngleZDeg; // yaw(磁北)
        [DataMember] public double ThetaImgBoardDeg;  // 板 X_B 轴相对相机 X 轴方位(°, 逆时针为正)
        [DataMember] public double OffsetPnpE_mm;// PnP 真值 E(天底点→靶标原点)
        [DataMember] public double OffsetPnpN_mm;// PnP 真值 N(天底点→靶标原点)
    }

    [DataContract]
    public sealed class Step0DInput
    {
        [DataMember] public string DeviceId;
        [DataMember] public CameraIntrinsics Intrinsics;
        [DataMember] public double DeltaPitch;
        [DataMember] public double DeltaRoll;
        [DataMember] public double PsiOffsetDeg;
        [DataMember] public double MagneticDeclinationDeg;
        [DataMember] public double AlphaBoardDeg;
        [DataMember] public List<VerifyFrame> Frames;
        [DataMember] public double SigmaRotLimit_mm = 0.3;
        [DataMember] public double ClosureLimit_mm = 0.5;
        [DataMember] public double ClosureMeanLimit_mm = 0.3;
        [DataMember] public CalibrationMeta Meta;   // 采集元数据(留痕，不参与解算)

        // ---- 外部真值抽样(P1)：可选；提供后用产品输出 offset_sys 与真值比对，出"绝对偏差" ----
        [DataMember] public double AbsDevLimit_mm = 1.0;        // 绝对偏差合格阈值(mm)
        [DataMember] public List<ExternalTruth> ExternalTruths; // 各工位外部真值(可选)

        // ---- 预测最终误差参考线(参考项，不入放行；§6.2 配置化) ----
        [DataMember] public double PredictedErrRef_mm = 1.0;    // 报告 §6 标注「优于/劣于参考线」
    }

    /// <summary>
    /// 外部真值：用全站仪/激光跟踪仪在某个名义方位测得的 offset 真值。
    /// <para>offset 定义与 0D 内部完全一致：<b>天底点(相机铅垂投影) → 靶标原点</b> 的水平矢量 (E,N)，单位 mm。</para>
    /// <para>0D 用产品链输出 offset_sys 与该真值比对，得出"绝对偏差"，把"一致性(闭合)"升级为"准确性"。</para>
    /// </summary>
    [DataContract]
    public sealed class ExternalTruth
    {
        [DataMember] public double NominalAzimuthDeg;  // 对应方位(与 Frames 的 NominalAzimuthDeg 匹配)
        [DataMember] public double TruthE_mm;          // 外部仪器实测 offset 东向(mm)
        [DataMember] public double TruthN_mm;          // 外部仪器实测 offset 北向(mm)
        [DataMember] public string CertNo;             // 外部测量证书号(可选，留痕)
    }

    [DataContract]
    public sealed class VerifyPerAzimuth
    {
        [DataMember] public double NominalAzimuthDeg;
        [DataMember] public int FrameCount;
        [DataMember] public double OffsetSysE_mm;
        [DataMember] public double OffsetSysN_mm;
        [DataMember] public double OffsetPnpE_mm;
        [DataMember] public double OffsetPnpN_mm;
        [DataMember] public double Closure_mm;         // |sys - pnp|
        [DataMember] public double MagHeadingErrDeg;   // 磁航向误差
        // ---- 外部真值比对(仅 HasTruth=true 时有效) ----
        [DataMember] public bool HasTruth;             // 该方位是否有外部真值
        [DataMember] public double TruthE_mm;          // 外部真值东向(mm)
        [DataMember] public double TruthN_mm;          // 外部真值北向(mm)
        [DataMember] public double AbsDevE_mm;         // 产品输出 offset_sys 相对真值东向偏差
        [DataMember] public double AbsDevN_mm;         // 产品输出 offset_sys 相对真值北向偏差
        [DataMember] public double AbsDev_mm;          // 绝对偏差模 |sys - truth|
    }

    [DataContract]
    public sealed class Step0DOutput
    {
        [DataMember] public bool Passed;
        [DataMember] public string Message;
        [DataMember] public double SigmaRot_mm;    // 旋转一致性散布
        [DataMember] public double ClosureMax_mm;  // 各方位最大闭合偏差
        [DataMember] public double ClosureMean_mm; // 均值
        [DataMember] public double PredictedErr_mm;// 计入 δψ 余量的预测
        [DataMember] public List<VerifyPerAzimuth> PerAzimuth;
        // ---- 阈值回显(报告判据列显示当次实际值，§6.2) ----
        [DataMember] public double SigmaRotLimit_mm;
        [DataMember] public double ClosureLimit_mm;
        [DataMember] public double ClosureMeanLimit_mm;
        [DataMember] public double PredictedErrRef_mm;  // 参考线(不入放行)
        // ---- 外部真值抽样汇总(无真值时 Count=0) ----
        [DataMember] public int ExternalTruthCount; // 参与比对的外部真值工位数
        [DataMember] public double MaxAbsDev_mm;    // 最大绝对偏差(mm)
        [DataMember] public double MeanAbsDev_mm;   // 平均绝对偏差(mm)
        [DataMember] public double AbsDevLimit_mm;  // 绝对偏差合格阈值(mm)
    }

    // ===================== 出厂报告补充数据 =====================

    /// <summary>
    /// 出厂报告所需的补充信息：0A/0B/0C 的判据指标与校准台基准溯源。
    /// 由 REPORT 步骤从各步骤归档输出与配置汇总，供 ReportWriter 填充报告。
    /// </summary>
    [DataContract]
    public sealed class ReportSupplement
    {
        // ---- Step 0A ----
        [DataMember] public double ReprojRms = -1;      // 重投影 RMS(px)，<0 表示未提供
        [DataMember] public double RmsLimitPx = 0.5;

        // ---- Step 0B ----
        [DataMember] public double MaxDeviationDeg = -1; // 0B 各次最大偏差(°)，<0 表示未提供
        [DataMember] public double ToleranceDegB = 0.05;

        // ---- Step 0C ----
        [DataMember] public double HeadingResidualDeg = -1; // 0C 最大残差(°)，<0 表示未提供
        [DataMember] public int AzimuthCount;                // 方位数
        [DataMember] public double ToleranceDegC = 0.1;
        [DataMember] public int AzimuthCountMin = 8;         // 方位数下限(§6.2，报告 Mark 用)

        // ---- Step 0D 阈值(§6.2：报告判据列显示当次实际值) ----
        [DataMember] public double SigmaRotLimit_mm = 0.3;
        [DataMember] public double ClosureLimit_mm = 0.5;
        [DataMember] public double ClosureMeanLimit_mm = 0.3;
        [DataMember] public double AbsDevLimit_mm = 1.0;

        // ---- 约束指标来源留痕(§6.2.4：报告 §7 阈值来源行) ----
        [DataMember] public double FinalAccuracyReq_mm = 1.0; // 最终精度要求 R(mm)
        [DataMember] public System.Collections.Generic.List<string> Overridden; // 手工覆盖项清单

        // ---- 校准台基准溯源(证书) ----
        [DataMember] public string TargetBoardCertNo;      // 靶标板几何证书号
        [DataMember] public string TargetBoardCertExpiry;  // 靶标板证书有效期至
        [DataMember] public string AlphaBoardCertNo;       // 板真方位 α_board 证书号
        [DataMember] public string AlphaBoardCertExpiry;
        [DataMember] public string LaserHeightCertNo;       // 激光测距 H 证书号
        [DataMember] public string LaserHeightCertExpiry;
        [DataMember] public string LevelMeterCertNo;        // 电子水平仪/温度记录仪证书号
        [DataMember] public string LevelMeterCertExpiry;

        // ---- 环境与作业信息 ----
        [DataMember] public string Model;         // 型号
        [DataMember] public string SerialNumber; // 序列号
        [DataMember] public string CameraModel;   // 相机型号/镜头
        [DataMember] public string Operator;      // 操作员
        [DataMember] public string AmbientTemp;   // 环境温度
        [DataMember] public string AmbientHumidity;// 环境湿度
        [DataMember] public string WorkHeightH;   // 工作高度档 H
    }
}
