namespace dsat_cal.UI.Acquisition
{
    /// <summary>一帧采集结果：相机拍照→ChArUco→PnP→读 IMU 后的综合量。</summary>
    public sealed class AcqFrame
    {
        /// <summary>板 X_B 轴相对相机 X_cam(图像右)的方位 θ_img(逆时针为正, °)。</summary>
        public double ThetaImgBoardDeg;
        /// <summary>PnP 真值: 天底点(相机铅垂投影)→目标(板原点) 的 ENU 位移 E(mm)。</summary>
        public double OffsetPnpE_mm;
        /// <summary>PnP 真值: 天底点(相机铅垂投影)→目标(板原点) 的 ENU 位移 N(mm)。</summary>
        public double OffsetPnpN_mm;
        public double H_mm;               // 相机到板面高度(PnP)
        public double PitchCamDeg;        // 相机光轴 pitch(PnP)
        public double RollCamDeg;         // 相机光轴 roll(PnP)
        public double UCorrPx, VCorrPx;   // 畸变校正后靶心像素
        public double NadirUPx, NadirVPx; // 天底点像素(铅垂线方案 0B 用；PnP 帧由姿态换算填充)
        public double ReprojRms;           // PnP 重投影 RMS(px)，丢帧判据用
        public int PointCount;             // PnP 参与解算的角点数
        public double ImuAngleXDeg;       // IMU roll
        public double ImuAngleYDeg;       // IMU pitch
        public double ImuAngleZDeg;       // IMU yaw(磁北)
    }

    /// <summary>旋转台抽象：下发方位、锁定、到位稳态判定。真实驱动实现同接口。</summary>
    public interface IRotaryStage
    {
        void MoveTo(double azimuthDeg);
        void Lock();
        void Unlock();
        bool IsSettled();
        double CurrentAzimuthDeg { get; }
    }

    /// <summary>场景采集抽象：拍照+靶标检测+PnP+读 IMU，返回一帧综合量。</summary>
    public interface ISceneCapture
    {
        AcqFrame Capture(double nominalAzimuthDeg);

        /// <summary>铅垂线会话采集：设备铅垂、天底点成像，返回天底点像素(0B 铅垂线方案)。</summary>
        AcqFrame CaptureNadir();
    }
}
