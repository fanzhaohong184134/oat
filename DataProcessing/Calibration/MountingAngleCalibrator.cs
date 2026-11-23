using System;

namespace dsat.DataProcessing.Calibration
{
    public class MountingAngleCalibrator
    {
        /// <summary>
        /// 由图像靶点与 IMU 倾角求相机-IMU 安装角偏差。
        /// 约定: pitch = 光轴朝图像右(X_cam)倾为正; roll = 光轴朝图像下(Y_cam)倾为正。
        /// 靶点正下方时图像量得角 = −(光轴倾角), 故取负号后再与 IMU 角相减。
        /// </summary>
        public void Calibrate(double imuAngleX, double imuAngleY, double uActual, double vActual,
            double fx, double fy, double cx, double cy,
            out double deltaPitch, out double deltaRoll)
        {
            double pitchFromImage = -Math.Atan((uActual - cx) / fx) * 180.0 / Math.PI;
            double rollFromImage = -Math.Atan((vActual - cy) / fy) * 180.0 / Math.PI;
            deltaPitch = pitchFromImage - imuAngleY;
            deltaRoll = rollFromImage - imuAngleX;
        }
    }
}

