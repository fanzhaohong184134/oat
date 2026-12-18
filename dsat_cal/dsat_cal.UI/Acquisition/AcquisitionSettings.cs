using System;

namespace dsat_cal.UI.Acquisition
{
    /// <summary>采集参数设置(界面可配) + 模拟数据源真值(真实驱动时忽略真值段)。</summary>
    public sealed class AcquisitionSettings
    {
        // ---- 采集编排参数 ----
        public string DeviceId = "AT1";
        public double AzimuthStepDeg = 45;   // 方位间隔角(如 40/45)
        public int AzimuthCount = 8;         // 方位数
        public int FramesPerAzimuth = 25;    // 每方位帧数(间隔采样累计)
        public int SampleIntervalMs = 200;   // 间隔采样周期
        public double SettleSeconds = 1.0;   // 每方位稳定等待(模拟压缩；真实源规范 ≥10s——UI/编排按数据源取值)
        public int MountingFrames = 20;      // 0B 静止采集帧数

        /// <summary>按数据源返回生效稳定秒：真实源规范 ≥10s(T15)；模拟源维持压缩值。</summary>
        public double EffectiveSettleSeconds
        {
            get { return SimulationMode ? SettleSeconds : Math.Max(SettleSeconds, 10.0); }
        }

        // ---- 丢帧判据(重投影 RMS 超阈重采) ----
        public double RmsLimitPx = 0.5;      // 重投影 RMS 合格阈值(px)
        public int MaxReframes = 5;          // 单帧最多重采次数，超出则判失败
        public int MinPnpPoints = 12;        // PnP 最少角点数，低于此直接丢弃

        // ---- 0A 内参标定靶标板参数（ChArUco 靶标板）----
        public int BoardCellsX = 14;         // ChArUco 方格数(X)，内角点 = BoardCellsX-1
        public int BoardCellsY = 9;          // ChArUco 方格数(Y)，内角点 = BoardCellsY-1
        public double BoardSquareMm = 20.0;  // 方格边长(mm)，即 marker 中心间距
        public double BoardMarkerMm = 15.0;  // marker 黑色方块边长(mm)
        public int IntrinsicsImageCount = 15;// 0A 采集图像数(不同角度/距离)
        public int IntrinsicsImageW = 2448;  // 图像宽(铅垂线帧越界判据用)
        public int IntrinsicsImageH = 2048;   // 图像高

        // ---- 真实硬件连接参数 ----
        public string CameraIp = "192.168.0.38";   // WiFi 相机 IP
        public string CameraSaveDir = "";           // 拍照保存目录(空=默认)
        public string ImuNameFilter = "WT901BLE68"; // 蓝牙 IMU 名称关键字

        // ---- 台基准量(真实数据源使用；操作员按台基准证书录入，采集前需二次确认) ----
        public double RealAlphaBoardDeg = 0.0;      // 板真方位 α_board(°)，溯源 <0.1°
        public double RealDeclinationDeg = 0.0;     // 磁偏角 D(°)，东偏为正
        public double RealScaleMmPerPixel = 0;      // 角标反推尺度(mm/px，真实源 0D 解算用：角标点距mm ÷ 角标像素间距)

        // ---- 采集元数据(固化进 0D 输入，留痕不参与解算) ----
        public string MetaCameraSerial = "";   // 相机序列号
        public string MetaLensModel = "";      // 镜头型号
        public string MetaBoardId = "";        // 靶标板编号
        public double MetaCrosshairSpacingMm = 40.0; // 角标横向/纵向十字点距(mm，出厂高精度定制)
        public double MetaCrossArmMm = 6.0;          // 十字长宽(mm，出厂高精度定制)
        public double MetaTemperatureC = 0;    // 环境温度(°C)
        public double MetaHumidityPct = 0;     // 环境湿度(%)
        public string MetaOperator = "";       // 操作员

        // 稳态阈值(真实驱动判定用)
        public double AccTolG = 0.005;
        public double GyroTolDps = 0.3;

        // ---- 模拟真值(仅模拟数据源) ----
        public bool SimulationMode = true;
        public double SimPsiOffsetDeg = 12.34;
        public double SimDeltaPitchDeg = 0.02;
        public double SimDeltaRollDeg = -0.015;
        public double SimAlphaBoardDeg = 30.0;
        public double SimDeclinationDeg = -6.5;
        public double SimOffsetE_mm = 10.0;
        public double SimOffsetN_mm = 5.0;
        public double SimH_mm = 400.0;
        public double SimNoisePx = 0.10;     // 像素噪声
        public double SimNoiseDeg = 0.02;    // 角度噪声
        // 对点方案真值：天底点像素 + 角标反推尺度(0D 解算原点与 px→mm 换算)
        public double SimScaleMmPerPixel = 0.2; // 角标反推尺度真值(mm/px)
        // 真实相机分辨率 2588x1520：天底点真值 = 主点(1294,760) + f·tan(δ)
        public double SimNadirU = 1293.42;   // 天底点 u 真值(px)
        public double SimNadirV = 760.77;   // 天底点 v 真值(px)

        public CameraIntrinsics SimIntrinsics()
        {
            return new CameraIntrinsics
            {
                Fx = 2200, Fy = 2200, Cx = 1294, Cy = 760,
                K1 = 0, K2 = 0, P1 = 0, P2 = 0,
                ImageWidth = 2588, ImageHeight = 1520
            };
        }
    }
}
