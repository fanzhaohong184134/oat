using System;

namespace dsat_cal.UI.Acquisition.Real
{
    /// <summary>
    /// 真机接线示例：把 WiFi 相机 + BWT901BLE IMU + PnP + 旋转台 组装成采集编排。
    /// 相机与 IMU 均复用 dsat.Shared 已跑通的实现(CameraManager / Bwt901ble)，
    /// PnP 用 <see cref="CharucoPnpSolver"/>(ChArUco：OpenCvSharp 检 marker + dsat_cal.Shared.Vision 装配内角点，
    /// 带重投影 RMS)；旋转台为串口可用实现。需要换相机/IMU SDK 时，用 Delegating* 注入即可，其余零改动。
    /// </summary>
    public static class RealWiringSample
    {
        public static AcquisitionOrchestrator BuildOrchestrator(
            AcquisitionSettings settings, CameraIntrinsics intrinsics, string stagePort, Action<string> log)
        {
            // 1) 相机：WiFi 相机(demo_jpeg_app.exe 单张拍照 → BGR8)
            var camera = new WifiCameraSource(settings.CameraIp, settings.CameraSaveDir);

            // 2) IMU：BWT901BLE 蓝牙
            var imu = new BleImuSource(settings.ImuNameFilter);

            // 3) PnP：ChArUco 检测 + PnP(dsat_cal.Shared.Vision)。按物理靶标板设置方格数/格距/marker 尺寸
            var pnp = new CharucoPnpSolver(
                settings.BoardCellsX, settings.BoardCellsY, settings.BoardSquareMm, settings.BoardMarkerMm);

            // 4) 场景 = 相机 + PnP + IMU（PnP 位姿→offset/H/姿态/方位 换算已内置）
            var scene = new RealSceneCapture(camera, pnp, imu, intrinsics);

            // 5) 旋转台（串口，按转台协议改 RealRotaryStage 命令帧）
            var stage = new RealRotaryStage(stagePort);

            // 6) 采集编排：AcquireRotation(8方位 step-and-stare) / AcquireMounting(静止)
            return new AcquisitionOrchestrator(stage, scene, log);
        }
    }
}
