using System;
using System.IO;
using dsat.DataProcessing.Calibration;

namespace dsat.DataProcessing.PostProcessing
{
    /// <summary>
    /// 现场测量的业务编排：加载并校验校准配置 → 运行后处理 → 返回报告。
    /// 把原先散落在 Form1 里的"读配置 + 完整性校验 + 调用后处理"收敛到一处，
    /// UI 只负责对话框与按钮状态。
    /// </summary>
    public static class MeasurementRunner
    {
        /// <summary>
        /// 加载并校验校准配置。内参(Fx/Fy)或天底点/角标尺度缺失时抛出 IncompleteConfigurationException，
        /// 避免后续静默输出零偏移。
        /// </summary>
        public static CalibrationConfig LoadAndValidateConfig(string configPath)
        {
            if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath))
                throw new IncompleteConfigurationException(
                    "未找到 calibration_config.json，无法进行数据处理。\n\n" +
                    "请先『导入出厂校准 / 现场参数』导入完成 0A 的配置。");

            CalibrationConfig config;
            try
            {
                config = CalibrationConfig.Load(configPath);
            }
            catch (Exception ex)
            {
                throw new IncompleteConfigurationException("加载校准配置失败: " + ex.Message);
            }

            if (!DistortionCorrector.HasUsableIntrinsics(config))
                throw new IncompleteConfigurationException(
                    "校准配置缺少相机内参(Fx/Fy 为 0)，无法解算偏移。\n\n" +
                    "请在『导入出厂校准 / 现场参数』中导入完成 0A 的 calibration_config.json。");

            // H 已废弃：现场用天底点(NadirU/NadirV) + 角标尺度(CrosshairSpacingMm)替代
            bool hasNadir = Math.Abs(config.NadirU) > 0 || Math.Abs(config.NadirV) > 0;
            bool hasCrosshair = Math.Abs(config.CrosshairSpacingMm) > 0;
            if (!hasNadir && !hasCrosshair)
                throw new IncompleteConfigurationException(
                    "校准配置缺少天底点(NadirU/NadirV 为 0)且未设置角标间距(CrosshairSpacingMm 为 0)，偏移结果恒为 0。\n\n" +
                    "请用铅垂线标定或设置角标参数。");

            return config;
        }

        /// <summary>
        /// 运行后处理并落盘报告。
        /// </summary>
        public static MeasurementResult Run(
            string imuCsvPath,
            string cameraCsvPath,
            CalibrationConfig config,
            bool drawCircleOutline,
            bool metadataOnly)
        {
            var processor = new PostProcessor();
            ProcessingReport report = processor.Run(imuCsvPath, cameraCsvPath, config, drawCircleOutline, metadataOnly);

            string reportDir = Path.GetDirectoryName(imuCsvPath);
            string reportPath = Path.Combine(reportDir ?? ".", "correction_report_"
                + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt");
            report.SaveToFile(reportPath);

            return new MeasurementResult { Report = report, ReportPath = reportPath };
        }
    }

    /// <summary>后处理结果：报告数据 + 报告落盘路径。</summary>
    public sealed class MeasurementResult
    {
        public ProcessingReport Report { get; set; }
        public string ReportPath { get; set; }
    }

    /// <summary>配置不足以解算偏移时抛出（UI 用于提示用户补齐校准/高度）。</summary>
    public class IncompleteConfigurationException : Exception
    {
        public IncompleteConfigurationException(string message) : base(message) { }
    }
}
