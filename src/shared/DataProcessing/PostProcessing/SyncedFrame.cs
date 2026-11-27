namespace dsat.DataProcessing.PostProcessing
{
    public class SyncedFrame
    {
        public CameraFrame Camera { get; set; }
        public ImuSample InterpolatedImu { get; set; }
        public bool IsStable { get; set; }

        /// <summary>是否在图像中检测到靶标中心（原始像素坐标）。</summary>
        public bool TargetDetected { get; set; }

        /// <summary>检测到的靶标中心原始像素坐标（未去畸变）。</summary>
        public double TargetURaw { get; set; }

        /// <summary>检测到的靶标中心原始像素坐标（未去畸变）。</summary>
        public double TargetVRaw { get; set; }

        /// <summary>检测到的靶标半径（原始像素，仅用于标注可视化）。</summary>
        public double TargetRadiusRaw { get; set; }

        /// <summary>检测置信度（0~1，仅用于诊断）。</summary>
        public double TargetScore { get; set; }

        /// <summary>去畸变后的靶标中心像素坐标（用于偏移解算）。</summary>
        public double TargetU { get; set; }

        /// <summary>去畸变后的靶标中心像素坐标（用于偏移解算）。</summary>
        public double TargetV { get; set; }

        /// <summary>靶标是否可用于偏移解算（已检测且坐标有效）。</summary>
        public bool TargetUsable { get; set; }
    }
}
