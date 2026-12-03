using System;
using System.Globalization;
using System.IO;
using System.Text;
using dsat_cal.Shared.Engine.Models;

namespace dsat_cal.Shared.Engine
{
    /// <summary>
    /// 由 config + Step 0D 输出生成填好的出厂校准报告(Markdown)。
    /// 结构对齐《被校设备出厂校准报告模板.md》9 节。
    /// </summary>
    public static class ReportWriter
    {
        public static string Build(CalibrationConfig cfg, Step0DOutput d)
        {
            return Build(cfg, d, null);
        }

        /// <summary>
        /// 生成出厂校准报告。
        /// </summary>
        /// <param name="cfg">汇总校准配置(calibration_config.json 内容)</param>
        /// <param name="d">Step 0D 综合验证结果；为 null 时报告标注缺 0D 结果</param>
        /// <param name="sup">补充信息(0A RMS / 0B 最大偏差 / 0C 残差 / 台基准溯源 / 环境信息)；可为 null</param>
        public static string Build(CalibrationConfig cfg, Step0DOutput d, ReportSupplement sup)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            // 判据列显示当次实际阈值(§6.2)：sup 为空时退回规范默认
            double rmsLim = sup == null ? 0.5 : sup.RmsLimitPx;
            double tolB = sup == null ? 0.05 : sup.ToleranceDegB;
            double tolC = sup == null ? 0.1 : sup.ToleranceDegC;
            int azMin = sup == null ? 8 : sup.AzimuthCountMin;
            // Mark 判据与引擎同源同符号(≤ 含边界，§6.1 口径)
            bool okRms = sup != null && sup.ReprojRms >= 0 && sup.ReprojRms <= rmsLim;
            bool okB = sup != null && sup.MaxDeviationDeg >= 0 && sup.MaxDeviationDeg <= tolB;
            bool okC = sup != null && sup.HeadingResidualDeg >= 0
                       && sup.HeadingResidualDeg <= tolC && sup.AzimuthCount >= azMin;
            string Mark(bool ok) => ok ? "✓ 合格" : "✗ 不合格";
            string Blank(string s) => string.IsNullOrEmpty(s) ? "________" : s;
            // 证书优先取 config(复检从 calibration_config.json 追溯)，缺失再退回 supplement
            string Cert(string cfgVal, string supVal) => !string.IsNullOrEmpty(cfgVal) ? cfgVal : (supVal ?? "");
            // 证书过期标注(T14：报告正文体现"引用当期有效证书")
            string CertMark(string expiry)
            {
                if (string.IsNullOrEmpty(expiry)) return "";
                DateTime dt;
                if (DateTime.TryParse(expiry, out dt) && dt.Date < DateTime.Today)
                    return string.Format(ci, "（已过期 {0}，建议送检）", expiry);
                return "";
            }

            sb.AppendLine("# 数字对中仪 — 出厂校准报告");
            sb.AppendLine();
            sb.AppendLine("> 本报告由数字对中调节仪校准台自动生成。判据依据《校准与测量流程.md》《校准台研制详细方案设计.md》。");
            sb.AppendLine();

            // ── 1. 设备与环境信息 ──
            sb.AppendLine("## 1. 设备与环境信息");
            sb.AppendLine();
            sb.AppendLine("| 项 | 内容 |");
            sb.AppendLine("|----|------|");
            sb.AppendLine(string.Format(ci, "| 设备编号 DeviceId | {0} |", NZ(cfg.DeviceId)));
            sb.AppendLine(string.Format(ci, "| 型号 / 序列号 | {0} / {1} |", Blank(sup == null ? null : sup.Model), Blank(sup == null ? null : sup.SerialNumber)));
            sb.AppendLine(string.Format(ci, "| 相机型号 / 镜头 | {0} |", Blank(sup == null ? null : sup.CameraModel)));
            sb.AppendLine("| IMU 型号 | BWT901BLE |");
            sb.AppendLine(string.Format(ci, "| 校准日期 (UTC) | {0} |", NZ(cfg.CalibratedAtUtc)));
            sb.AppendLine(string.Format(ci, "| 操作员 | {0} |", Blank(sup == null ? null : sup.Operator)));
            sb.AppendLine(string.Format(ci, "| 环境温度 / 湿度 | {0}℃ / {1}% |",
                Blank(sup == null ? null : sup.AmbientTemp), Blank(sup == null ? null : sup.AmbientHumidity)));
            sb.AppendLine(string.Format(ci, "| 工作高度档 H | {0} |", Blank(sup == null ? null : sup.WorkHeightH)));
            sb.AppendLine();

            // ── 2. 校准台基准溯源 ──
            sb.AppendLine("## 2. 校准台基准溯源（引用当期有效证书）");
            sb.AppendLine();
            sb.AppendLine("| 台基准 | 证书号 | 有效期至 |");
            sb.AppendLine("|--------|--------|----------|");
            sb.AppendLine(string.Format(ci, "| 靶标板几何（格距/平整） | {0} | {1}{2} |",
                Blank(Cert(cfg.TargetBoardCertNo, sup == null ? null : sup.TargetBoardCertNo)),
                Blank(Cert(cfg.TargetBoardCertExpiry, sup == null ? null : sup.TargetBoardCertExpiry)),
                CertMark(Cert(cfg.TargetBoardCertExpiry, sup == null ? null : sup.TargetBoardCertExpiry))));
            sb.AppendLine(string.Format(ci, "| 板真方位 α_board | {0} | {1}{2} |",
                Blank(Cert(cfg.AlphaBoardCertNo, sup == null ? null : sup.AlphaBoardCertNo)),
                Blank(Cert(cfg.AlphaBoardCertExpiry, sup == null ? null : sup.AlphaBoardCertExpiry)),
                CertMark(Cert(cfg.AlphaBoardCertExpiry, sup == null ? null : sup.AlphaBoardCertExpiry))));
            sb.AppendLine(string.Format(ci, "| 激光测距 H | {0} | {1}{2} |",
                Blank(Cert(cfg.LaserHeightCertNo, sup == null ? null : sup.LaserHeightCertNo)),
                Blank(Cert(cfg.LaserHeightCertExpiry, sup == null ? null : sup.LaserHeightCertExpiry)),
                CertMark(Cert(cfg.LaserHeightCertExpiry, sup == null ? null : sup.LaserHeightCertExpiry))));
            sb.AppendLine(string.Format(ci, "| 电子水平仪 / 温度记录仪 | {0} | {1}{2} |",
                Blank(Cert(cfg.LevelMeterCertNo, sup == null ? null : sup.LevelMeterCertNo)),
                Blank(Cert(cfg.LevelMeterCertExpiry, sup == null ? null : sup.LevelMeterCertExpiry)),
                CertMark(Cert(cfg.LevelMeterCertExpiry, sup == null ? null : sup.LevelMeterCertExpiry))));
            sb.AppendLine();

            // ── 3. Step 0A 相机内参 ──
            sb.AppendLine("## 3. Step 0A 相机内参");
            sb.AppendLine();
            sb.AppendLine("| 参数 | 值 | 判据 | 结果 |");
            sb.AppendLine("|------|----|------|------|");
            sb.AppendLine(string.Format(ci, "| fx / fy | {0:F2} / {1:F2} | >0 | {2} |",
                cfg.Fx, cfg.Fy, Mark(cfg.Fx > 0 && cfg.Fy > 0)));
            sb.AppendLine(string.Format(ci, "| cx / cy | {0:F2} / {1:F2} | — | — |", cfg.Cx, cfg.Cy));
            sb.AppendLine(string.Format(ci, "| k1 / k2 / p1 / p2 | {0:F5} / {1:F5} / {2:F5} / {3:F5} | — | — |",
                cfg.K1, cfg.K2, cfg.P1, cfg.P2));
            sb.AppendLine(string.Format(ci, "| 图像宽×高 | {0} × {1} | — | — |", cfg.ImageWidth, cfg.ImageHeight));
            if (sup != null && sup.ReprojRms >= 0)
            {
                sb.AppendLine(string.Format(ci, "| 重投影 RMS | {0:F4} px | ≤{1:F2} px | {2} |",
                    sup.ReprojRms, rmsLim, Mark(okRms)));
            }
            else
            {
                sb.AppendLine(string.Format(ci, "| 重投影 RMS | (未提供) | ≤{0:F2} px | ⚠ 待补 |", rmsLim));
            }
            sb.AppendLine();

            // ── 4. Step 0B 安装角 ──
            sb.AppendLine("## 4. Step 0B 相机-IMU 安装角");
            sb.AppendLine();
            sb.AppendLine("| 参数 | 值 | 判据 | 结果 |");
            sb.AppendLine("|------|----|------|------|");
            // 铅垂线方案：显示天底点像素，δ 由像素偏移解析
            bool useNadir = cfg.NadirU > 0 || cfg.NadirV > 0;
            if (useNadir)
            {
                sb.AppendLine(string.Format(ci, "| 天底点 NadirU / NadirV | {0:F1} / {1:F1} px | σ < 0.5 px | — |",
                    cfg.NadirU, cfg.NadirV));
                sb.AppendLine(string.Format(ci, "| 标定方法 | 铅垂线方案（§4.2a） | — | — |"));
            }
            else
            {
                sb.AppendLine(string.Format(ci, "| δ_pitch | {0:F4}° | 各次偏差 ≤{1:F2}° | — |", cfg.DeltaPitch, tolB));
                sb.AppendLine(string.Format(ci, "| δ_roll | {0:F4}° | 各次偏差 ≤{1:F2}° | — |", cfg.DeltaRoll, tolB));
                sb.AppendLine(string.Format(ci, "| 标定方法 | PnP 方案（§4.2） | — | — |"));
            }
            if (sup != null && sup.MaxDeviationDeg >= 0 && !useNadir)
            {
                sb.AppendLine(string.Format(ci, "| 最大偏差 | {0:F4}° | ≤{1:F2}° | {2} |",
                    sup.MaxDeviationDeg, tolB, Mark(okB)));
            }
            else if (useNadir)
            {
                sb.AppendLine(string.Format(ci, "| 离散度 σ | (铅垂线方案由多次成像 σ 判定) | < 0.5 px | — |"));
            }
            else
            {
                sb.AppendLine(string.Format(ci, "| 最大偏差 | (未提供) | ≤{0:F2}° | ⚠ 待补 |", tolB));
            }
            sb.AppendLine();
            sb.AppendLine("> 约定：δ_pitch = 光轴朝**图像右 (X_cam)** 倾的偏置（配 IMU AngleY）；δ_roll = 光轴朝**图像下 (Y_cam)** 倾的偏置（配 IMU AngleX）。");
            sb.AppendLine("> 铅垂线方案：天底点像素 (NadirU, NadirV) 由铅垂线落点十字成像直接测量，现场算法用天底点替代主点，无需 δ 补偿。");
            sb.AppendLine();

            // ── 5. Step 0C 航向 ──
            sb.AppendLine("## 5. Step 0C 航向 ψ_offset");
            sb.AppendLine();
            sb.AppendLine("| 参数 | 值 | 判据 | 结果 |");
            sb.AppendLine("|------|----|------|------|");
            sb.AppendLine(string.Format(ci, "| α_board（板真方位） | {0:F2}° | — | — |", cfg.AlphaBoard));
            sb.AppendLine(string.Format(ci, "| 磁偏角 D（出厂标称） | {0:F4}° | 东偏为正 | — |", cfg.MagneticDeclination));
            sb.AppendLine(string.Format(ci, "| ψ_offset | {0:F4}° | 残差 ≤{1:F2}° | — |", cfg.PsiOffset, tolC));
            if (sup != null && sup.HeadingResidualDeg >= 0)
            {
                sb.AppendLine(string.Format(ci, "| 方位数 / 残差 | {0} / {1:F4}° | ≥{2} / ≤{3:F2}° | {4} |",
                    sup.AzimuthCount, sup.HeadingResidualDeg, azMin, tolC, Mark(okC)));
            }
            else
            {
                sb.AppendLine(string.Format(ci, "| 方位数 / 残差 | (未提供) | ≥{0} / ≤{1:F2}° | ⚠ 待补 |", azMin, tolC));
            }
            sb.AppendLine();
            sb.AppendLine("> ψ_offset = h − (AngleZ + D)，h = 相机 X_cam(图像右)相对真北的方位角。它是**复合量**（不是单纯的 IMU 零位偏差）：磁力计剩磁/融合零偏 + 相机-IMU yaw 失配（0B 只标 pitch/roll）+ 磁北修正残差。");
            sb.AppendLine("> 地平面天底点方案（§4.3a）：θ_img 由图像中靶标板 X 轴方向线角度直接测量（无需 PnP），ψ_offset = θ_img − IMU_AngleZ − α_board。");
            sb.AppendLine();

            // ── 6. Step 0D 综合验证 ──
            sb.AppendLine("## 6. Step 0D 综合验证（PnP 闭合 + 旋转不变性）");
            sb.AppendLine();
            sb.AppendLine("| 指标 | 值 | 判据 | 结果 |");
            sb.AppendLine("|------|----|------|------|");
            if (d != null)
            {
                // 0D 阈值以本次 0D 输出回显为准(无回显时退 supplement/默认，§6.2)
                double sigLim = d.SigmaRotLimit_mm > 0 ? d.SigmaRotLimit_mm : (sup != null ? sup.SigmaRotLimit_mm : 0.3);
                double cloLim = d.ClosureLimit_mm > 0 ? d.ClosureLimit_mm : (sup != null ? sup.ClosureLimit_mm : 0.5);
                double cloMeanLim = d.ClosureMeanLimit_mm > 0 ? d.ClosureMeanLimit_mm : (sup != null ? sup.ClosureMeanLimit_mm : 0.3);
                double predRef = d.PredictedErrRef_mm > 0 ? d.PredictedErrRef_mm
                    : (sup != null ? sup.FinalAccuracyReq_mm : 1.0);
                sb.AppendLine(string.Format(ci, "| 旋转一致性 σ_rot | {0:F3} mm | ≤{1:F2} mm | {2} |",
                    d.SigmaRot_mm, sigLim, Mark(d.SigmaRot_mm <= sigLim)));
                sb.AppendLine(string.Format(ci, "| 闭合偏差 max / 均值 | {0:F3} / {1:F3} mm | ≤{2:F2} / ≤{3:F2} mm | {4} |",
                    d.ClosureMax_mm, d.ClosureMean_mm, cloLim, cloMeanLim,
                    Mark(d.ClosureMax_mm <= cloLim && d.ClosureMean_mm <= cloMeanLim)));
                // 预测误差：参考项(T14 方案 B 定案)——只标注「优于/劣于参考线」，不参与放行
                sb.AppendLine(string.Format(ci,
                    "| 预测最终误差 | {0:F3} mm | 参考线 ≤{1:F2} mm：{2}（参考项，含现场磁扰余量，**不参与放行**） | — |",
                    d.PredictedErr_mm, predRef, d.PredictedErr_mm <= predRef ? "优于" : "劣于"));
                if (d.ExternalTruthCount > 0)
                {
                    sb.AppendLine(string.Format(ci, "| 外部真值绝对偏差 max / 均值 | {0:F3} / {1:F3} mm | ≤{2:F2} mm | {3} |",
                        d.MaxAbsDev_mm, d.MeanAbsDev_mm, d.AbsDevLimit_mm, Mark(d.MaxAbsDev_mm <= d.AbsDevLimit_mm)));
                }
                sb.AppendLine(string.Format(ci, "| **放行** | | σ_rot、闭合偏差{0} 全通过 | **{1}** |",
                    d.ExternalTruthCount > 0 ? "、外部真值绝对偏差" : "", d.Passed ? "PASS ✓" : "FAIL ✗"));
                sb.AppendLine();
                if (d.PerAzimuth != null && d.PerAzimuth.Count > 0)
                {
                    sb.AppendLine("### 各方位明细");
                    sb.AppendLine();
                    sb.AppendLine("> offset 定义：**设备铅垂投影(天底点) → 靶标原点** 的水平矢量 (E,N)。");
                    sb.AppendLine("> **绝对偏差** = |产品输出 offset_sys − 外部真值|（外部真值由全站仪/激光跟踪仪实测；无真值的方位显示 —）。");
                    sb.AppendLine();
                    sb.AppendLine("| 方位° | 帧数 | offset_sys(E,N) mm | offset_pnp(E,N) mm | 闭合 mm | 磁航向误差° | 真值(E,N) mm | 绝对偏差 mm |");
                    sb.AppendLine("|-------|------|--------------------|--------------------|---------|-------------|--------------|-------------|");
                    foreach (var p in d.PerAzimuth)
                    {
                        string truthCell = p.HasTruth ? string.Format(ci, "({0:F2},{1:F2})", p.TruthE_mm, p.TruthN_mm) : "—";
                        string devCell = p.HasTruth ? p.AbsDev_mm.ToString("F3", ci) : "—";
                        sb.AppendLine(string.Format(ci, "| {0:F0} | {1} | ({2:F2},{3:F2}) | ({4:F2},{5:F2}) | {6:F3} | {7:F2} | {8} | {9} |",
                            p.NominalAzimuthDeg, p.FrameCount, p.OffsetSysE_mm, p.OffsetSysN_mm,
                            p.OffsetPnpE_mm, p.OffsetPnpN_mm, p.Closure_mm, p.MagHeadingErrDeg, truthCell, devCell));
                    }
                    sb.AppendLine();
                }
            }
            else
            {
                sb.AppendLine("| (无 0D 结果) | | | ⚠ 待补 |");
                sb.AppendLine();
            }
            sb.AppendLine("> 逐帧真值、闭合、磁航向误差曲线存档于 `device_info/<DeviceId>/factory_verification/`。");
            sb.AppendLine();

            // ── 7. 配置文件校验 ──
            sb.AppendLine("## 7. 配置文件校验");
            sb.AppendLine();
            sb.AppendLine("产出 `calibration_config.json`（扁平结构，与 dsat 后处理一致）。");
            sb.AppendLine();
            bool okIntr = cfg.Fx > 0 && cfg.Fy > 0 && cfg.Cx > 0 && cfg.Cy > 0;
            // T14 修正：第二项判定独立于内参(原误用 okIntr)——δ/ψ/D 已标定即打勾(以 Has* 标志优先)
            bool okMounting = cfg.HasMounting || (cfg.NadirU > 0 || cfg.NadirV > 0);
            bool okHeading = cfg.HasHeading
                || (Math.Abs(cfg.PsiOffset) > 0 && !string.IsNullOrEmpty(cfg.CalibratedAtUtc));
            sb.AppendLine(string.Format(ci, "- [{0}] 内参 Fx/Fy/Cx/Cy 顶层齐全", okIntr ? "x" : " "));
            sb.AppendLine(string.Format(ci, "- [{0}] 安装角(δ 或天底点 NadirU/NadirV)、PsiOffset、MagneticDeclination 齐全",
                (okMounting && okHeading) ? "x" : " "));
            sb.AppendLine(string.Format(ci, "- [{0}] HeightH=0（现场测量后由 dsat 导入面板录入）", cfg.HeightH <= 0 ? "x" : " "));
            // 铅垂线方案：NadirU/NadirV 已标定
            if (cfg.NadirU > 0 || cfg.NadirV > 0)
                sb.AppendLine(string.Format(ci, "- [x] 天底点 NadirU/NadirV 已标定（铅垂线方案，现场替代主点）"));
            // 角标方案：CrosshairSpacingMm 已设置
            if (cfg.CrosshairSpacingMm > 0)
                sb.AppendLine(string.Format(ci, "- [x] 角标间距 CrosshairSpacingMm={0:F0} mm（现场用角标反推尺度替代 H）",
                    cfg.CrosshairSpacingMm));
            sb.AppendLine(string.Format(ci, "- [{0}] GThreshold/OmegaThreshold/MinStableFrames 默认 0.02/0.3/3",
                (Math.Abs(cfg.GThreshold - 0.02) < 1e-9 && Math.Abs(cfg.OmegaThreshold - 0.3) < 1e-9 && cfg.MinStableFrames == 3) ? "x" : " "));
            // §6.2.4：判据阈值来源留痕
            string overriddenNote = (sup != null && sup.Overridden != null && sup.Overridden.Count > 0)
                ? "；覆盖项：" + string.Join("、", sup.Overridden.ToArray())
                : "";
            sb.AppendLine(string.Format(ci,
                "- 判据阈值来源：calibration_thresholds.json（最终精度要求 R={0:F1} mm{1}）；未提供时用规范默认值。",
                sup == null ? 1.0 : sup.FinalAccuracyReq_mm, overriddenNote));
            sb.AppendLine();

            // ── 8. 结论与签署 ──
            sb.AppendLine("## 8. 结论与签署");
            sb.AppendLine();
            bool released = d != null && d.Passed;
            sb.AppendLine(string.Format(ci, "综合结论：{0}", released ? "☑ 合格放行　☐ 不合格" : "☐ 合格放行　☑ 不合格"));
            sb.AppendLine();
            sb.AppendLine("| 角色 | 签名 | 日期 |");
            sb.AppendLine("|------|------|------|");
            sb.AppendLine("| 校准员 | | |");
            sb.AppendLine("| 复核 | | |");
            sb.AppendLine("| 质量 | | |");
            sb.AppendLine();

            // ── 9. 现场使用须知 ──
            sb.AppendLine("## 9. 现场使用须知（随机附）");
            sb.AppendLine();
            sb.AppendLine("1. dsat 主界面『导入出厂校准 / 现场参数(H·D)』导入本配置。");
            sb.AppendLine("2. **现场测量**：");
            sb.AppendLine("   - **铅垂线方案**（config 含 NadirU/NadirV）：现场无需测 H，offset = (u_target − NadirU) × 尺度，尺度由定制角标间距反推。");
            sb.AppendLine("   - **H 方案**（config 无 NadirU/NadirV）：每次架站必须现场测量并录入 H（相机到地面高度，mm），否则后处理偏移结果为 0。");
            sb.AppendLine("3. 按测站录入/确认磁偏角 D；磁扰现场可执行 0C 航向现场校核（模式 A）。");
            sb.AppendLine("4. 0A 内参 / 0B 安装角为出厂只读项；如需重标须返厂用校准台重做并重新导入。");
            sb.AppendLine("5. **定制角标**（两十字中心间距 4 cm）：现场放置角标，像素间距给出 mm/px 尺度，替代 H 与 fx 的角色。");
            sb.AppendLine();

            return sb.ToString();
        }

        private static string NZ(string s) => string.IsNullOrEmpty(s) ? "(无)" : s;
    }
}
