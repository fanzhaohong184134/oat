using System;

namespace dsat.DataProcessing.Calibration
{
    public class InstrumentCalibrator
    {
        /// <summary>
        /// 现场航向校核(模式A: 已知方向参考线)。
        /// 坐标约定: heading = 相机 X_cam(图像右)真方位 = AngleZ + D + ψ_offset;
        /// 参考线在图像中相对相机 X 轴逆时针的方位为 theta_img。
        ///   azX = knownAzimuth + theta_img
        ///   ψ_offset = azX − (AngleZ + D)
        /// </summary>
        public double CalibrateHeadingOffset(
            double imuAngleZ, double magneticDeclination,
            double u1, double v1, double u2, double v2,
            double knownAzimuth)
        {
            double thetaImg = Math.Atan2(-(v2 - v1), (u2 - u1)) * 180.0 / Math.PI;
            double psiTrue = imuAngleZ + magneticDeclination;
            double psiOffset = knownAzimuth + thetaImg - psiTrue;
            return NormalizeTo180(psiOffset);
        }

        /// <summary>
        /// 预测参考线真方位: knownAzimuth = (AngleZ + D + ψ_offset) − theta_img。
        /// </summary>
        public double Verify(
            double imuAngleZ, double magneticDeclination, double psiOffset,
            double u1, double v1, double u2, double v2)
        {
            double thetaImg = Math.Atan2(-(v2 - v1), (u2 - u1)) * 180.0 / Math.PI;
            double psiTrue = imuAngleZ + magneticDeclination;
            double predictedAzimuth = psiTrue + psiOffset - thetaImg;
            return NormalizeTo180(predictedAzimuth);
        }

        private static double NormalizeTo180(double angle)
        {
            while (angle > 180.0) angle -= 360.0;
            while (angle <= -180.0) angle += 360.0;
            return angle;
        }
    }
}

