using System;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace dsat.DataProcessing.Calibration
{
    [DataContract]
    public class CalibrationConfig
    {
        [DataMember] public double Fx { get; set; }
        [DataMember] public double Fy { get; set; }
        [DataMember] public double Cx { get; set; }
        [DataMember] public double Cy { get; set; }
        [DataMember] public double K1 { get; set; }
        [DataMember] public double K2 { get; set; }
        [DataMember] public double P1 { get; set; }
        [DataMember] public double P2 { get; set; }
        [DataMember] public int ImageWidth { get; set; }
        [DataMember] public int ImageHeight { get; set; }
        [DataMember] public double PsiOffset { get; set; }
        [DataMember] public double DeltaPitch { get; set; }
        [DataMember] public double DeltaRoll { get; set; }
        [DataMember] public double MagneticDeclination { get; set; }
        // 铅垂线方案：天底点像素（0B 铅垂线标定结果）；>0 时现场算法用天底点替代主点
        [DataMember] public double NadirU { get; set; }
        [DataMember] public double NadirV { get; set; }
        // 定制角标：两十字中心间距(mm)，>0 时用角标间距反推尺度替代 H
        [DataMember] public double CrosshairSpacingMm { get; set; }
        // 角标反推尺度(mm/px，0D 综合验证通过后从 0D 输入持久化；现场算法复用)
        [DataMember] public double ScaleMmPerPixel { get; set; }
        [DataMember] public double GThreshold { get; set; } = 0.02;
        [DataMember] public double OmegaThreshold { get; set; } = 0.3;
        [DataMember] public int MinStableFrames { get; set; } = 3;
        // 出厂工装留痕(由 CalibrationBench 写入；本程序仅展示/透传)
        [DataMember] public string DeviceId { get; set; }
        [DataMember] public double AlphaBoard { get; set; }
        [DataMember] public string CalibratedAtUtc { get; set; }
        // 各步骤完成标记：区分"未标定"与"标定值恰好为 0"(与引擎 CalibrationEngine.Models.CalibrationConfig 对齐)
        [DataMember] public bool HasIntrinsics { get; set; }
        [DataMember] public bool HasMounting { get; set; }
        [DataMember] public bool HasHeading { get; set; }
        // 0D 综合验证通过标记：只有 Verified=true 才允许正式使用
        [DataMember] public bool Verified { get; set; }
        [DataMember] public string VerifiedAtUtc { get; set; }

        public void Save(string filePath)
        {
            var serializer = new DataContractJsonSerializer(typeof(CalibrationConfig));
            using (var stream = File.Create(filePath))
            {
                serializer.WriteObject(stream, this);
            }
        }

        public static CalibrationConfig Load(string filePath)
        {
            // 先读字节并剥离 UTF-8 BOM：DataContractJsonSerializer 遇到 BOM 会报
            // "遇到意外字符 'ï'"，而用户从 Excel/记事本另存的文件常带 BOM。
            byte[] raw = File.ReadAllBytes(filePath);
            int offset = 0;
            if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF)
                offset = 3;

            var serializer = new DataContractJsonSerializer(typeof(CalibrationConfig));
            using (var stream = new MemoryStream(raw, offset, raw.Length - offset))
            {
                return (CalibrationConfig)serializer.ReadObject(stream);
            }
        }
    }
}

