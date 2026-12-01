using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace dsat_cal.Shared.Engine
{
    /// <summary>
    /// 约束指标（判据阈值，§6.2 配置化）：calibration_thresholds.json 契约。
    /// 标定开始前经『约束指标』表单录入；引擎 --thresholds 读取，未提供时用内置默认值。
    /// 默认值对应最终精度要求 R = 1 mm（设计文档 §11.4 误差预算）。
    /// </summary>
    [DataContract]
    public sealed class CalibrationThresholds
    {
        /// <summary>最终精度要求 R(mm)：顶层指标，各步骤阈值由 R 推导。</summary>
        [DataMember] public double FinalAccuracyReq_mm = 1.0;

        // ---- Step 0A ----
        [DataMember] public double RmsLimitPx = 0.5;        // 不随 R 缩放

        // ---- Step 0B ----
        [DataMember] public double ToleranceDegB = 0.05;    // 按倾斜误差占比随 R 近似放大

        // ---- Step 0C ----
        [DataMember] public double ToleranceDegC = 0.1;     // 重复性指标，不随 R 缩放
        [DataMember] public int AzimuthCountMin = 8;        // 覆盖一周的最低方位数，不变

        // ---- Step 0D ----
        [DataMember] public double SigmaRotLimit_mm = 0.3;      // × R
        [DataMember] public double ClosureLimit_mm = 0.5;       // × R
        [DataMember] public double ClosureMeanLimit_mm = 0.3;   // × R
        [DataMember] public double AbsDevLimit_mm = 1.0;        // × R
        [DataMember] public double PredictedErrRef_mm = 1.0;    // × R，参考线不入放行

        /// <summary>手工覆盖过的阈值项名（相对规范默认值），留痕进报告脚注。</summary>
        [DataMember] public System.Collections.Generic.List<string> Overridden = new System.Collections.Generic.List<string>();

        /// <summary>内置默认实例（未提供 thresholds 文件时使用）。</summary>
        public static CalibrationThresholds Defaults()
        {
            return new CalibrationThresholds();
        }

        /// <summary>
        /// 从 JSON 加载；文件不存在返回 null（调用方退回默认）；解析失败抛异常（损坏的阈值文件必须显式报错，不允许静默回默认——改阈值等于改放行门）。
        /// </summary>
        public static CalibrationThresholds Load(string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
            using (var fs = File.OpenRead(path))
            {
                var ser = new DataContractJsonSerializer(typeof(CalibrationThresholds));
                var t = (CalibrationThresholds)ser.ReadObject(fs);
                if (t != null && t.Overridden == null) t.Overridden = new System.Collections.Generic.List<string>();
                return t;
            }
        }

        /// <summary>基础校验：全部阈值必须为正，方位数在 3~36 内。</summary>
        public void Validate()
        {
            if (FinalAccuracyReq_mm <= 0 || RmsLimitPx <= 0 || ToleranceDegB <= 0 || ToleranceDegC <= 0
                || SigmaRotLimit_mm <= 0 || ClosureLimit_mm <= 0 || ClosureMeanLimit_mm <= 0
                || AbsDevLimit_mm <= 0 || PredictedErrRef_mm <= 0)
                throw new InvalidOperationException("calibration_thresholds.json 存在非正阈值（全部阈值必须 >0）。");
            if (AzimuthCountMin < 3 || AzimuthCountMin > 36)
                throw new InvalidOperationException("AzimuthCountMin 必须在 3~36 内：" + AzimuthCountMin);
        }
    }
}
