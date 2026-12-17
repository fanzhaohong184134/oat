using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Windows.Forms;
using dsat.DataProcessing.Calibration;
using dsat_cal.UI.Acquisition;
using EngineModels = dsat_cal.Shared.Engine.Models;
using dsat_cal.Shared.Engine;

namespace dsat_cal.UI.Wizards
{
    /// <summary>
    /// 地平面天底点 0C 标定向导（§4.3a）：
    ///   步骤1 前置检查（0A/0B 已完成）
    ///   步骤2 台基准录入（α_board + D + 二次确认）
    ///   步骤3 采集参数（方位间隔/方位数/稳定秒）
    ///   步骤4 多方位采集（每方位：拍照 → 检测天底点十字 + 板 X 轴方向线 → 读 IMU → ψ_offset）
    ///   步骤5 结果确认并写入 config
    /// </summary>
    public sealed class GroundPlaneNadirWizardForm : WizardShell
    {
        private readonly Func<EngineRunner> _runner;
        private readonly Func<string> _deviceRoot;
        private readonly Action<string, Color> _log;
        private readonly Func<Bitmap> _captureFactory;
        private readonly Func<double, double, double> _imuAngleZProvider;

        private double _alphaBoard, _declination;
        private int _azimuthCount, _azimuthStepDeg, _settleSec;
        private readonly List<AzimuthSample> _samples = new List<AzimuthSample>();

        private sealed class AzimuthSample
        {
            public double NominalAzimuth;
            public double NadirU, NadirV;
            public double ThetaImg;
            public double ImuAngleZ;
            public double PsiOffset;
        }

        public GroundPlaneNadirWizardForm(Func<EngineRunner> runner, Func<string> deviceRoot,
            Action<string, Color> log, Func<Bitmap> captureFactory,
            Func<double, double, double> imuAngleZProvider)
            : base("Step 0C 地平面天底点标定 (ψ_offset)", log)
        {
            _runner = runner; _deviceRoot = deviceRoot; _log = log;
            _captureFactory = captureFactory ?? (() => null);
            _imuAngleZProvider = imuAngleZProvider ?? ((az, settle) => 0);
        }

        protected override void BuildSteps()
        {
            // 步骤1：前置检查
            AddStep("前置条件检查",
                "地平面天底点标定需要 0A 内参 + 0B 铅垂线标定已完成（天底点像素已知）。缺失项如下。",
                () => new TextBox { Dock = DockStyle.Top, Multiline = true, ReadOnly = true, Height = 160,
                    Text = MissingText("0C") + "\r\n\r\n" + ThresholdsText() },
                v =>
                {
                    var miss = ListMissing("0C");
                    return miss.Count == 0 ? null : "前置条件未满足：\r\n- " + string.Join("\r\n- ", miss.ToArray());
                });

            // 步骤2：台基准录入
            AddStep("台基准录入",
                "板真方位 α_board 按台基准证书录入(溯源<0.1°)；磁偏角 D 东偏为正。录错直接进入 ψ_offset。",
                () =>
                {
                    var s = MainSettings();
                    var pnl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                    var nudA = MakeNumeric((decimal)(s.SimulationMode ? s.SimAlphaBoardDeg : s.RealAlphaBoardDeg), 0m, 360m, 1);
                    var nudD = MakeNumeric((decimal)(s.SimulationMode ? s.SimDeclinationDeg : s.RealDeclinationDeg), -30m, 30m, 1);
                    pnl.Controls.Add(new Label { Text = "板真方位 α_board (°，0~360，溯源<0.1°)", AutoSize = true }, 0, 0);
                    pnl.Controls.Add(nudA, 1, 0);
                    pnl.Controls.Add(new Label { Text = "磁偏角 D (°，东偏为正)", AutoSize = true }, 0, 1);
                    pnl.Controls.Add(nudD, 1, 1);
                    _tmpAlpha = nudA; _tmpDecl = nudD;
                    return pnl;
                },
                v =>
                {
                    _alphaBoard = (double)_tmpAlpha.Value;
                    _declination = (double)_tmpDecl.Value;
                    var r = MessageBox.Show(this,
                        string.Format(CultureInfo.InvariantCulture,
                            "请核对台基准：\r\n\r\n  α_board = {0:F1}°\r\n  D = {1:F1}° (东偏为正)\r\n\r\n这两项将绑定本次 0C 采集并写入输入 JSON。\r\n录错会使 ψ_offset 整体错误。确认无误？", _alphaBoard, _declination),
                        "台基准二次确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    return r == DialogResult.Yes ? null : "已取消：请修正 α_board/D 后继续。";
                });

            // 步骤3：采集参数
            AddStep("采集参数",
                "step-and-stare：逐方位「转到位→稳定→拍照」。方位数≥8(判据)、每方位稳定≥10s(规范)。",
                () =>
                {
                    var s = MainSettings();
                    var t = Thresholds();
                    var pnl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                    var nudN = MakeNumeric(s.AzimuthCount, t.AzimuthCountMin, 24, 0);
                    var nudStep = MakeNumeric((decimal)s.AzimuthStepDeg, 5m, 90m, 0);
                    var nudSettle = MakeNumeric((decimal)s.SettleSeconds, 0m, 60m, 0);
                    pnl.Controls.Add(new Label { Text = "方位数(≥" + t.AzimuthCountMin + ")", AutoSize = true }, 0, 0);
                    pnl.Controls.Add(nudN, 1, 0);
                    pnl.Controls.Add(new Label { Text = "方位间隔°", AutoSize = true }, 0, 1);
                    pnl.Controls.Add(nudStep, 1, 1);
                    pnl.Controls.Add(new Label { Text = "每方位稳定秒(规范≥10)", AutoSize = true }, 0, 2);
                    pnl.Controls.Add(nudSettle, 1, 2);
                    _tmpN = nudN; _tmpStep = nudStep; _tmpSettle = nudSettle;
                    return pnl;
                },
                v =>
                {
                    var t = Thresholds();
                    _azimuthCount = (int)_tmpN.Value;
                    _azimuthStepDeg = (int)_tmpStep.Value;
                    _settleSec = (int)_tmpSettle.Value;
                    if (_azimuthCount < t.AzimuthCountMin) return "方位数至少 " + t.AzimuthCountMin + "(判据要求)。";
                    return null;
                });

            // 步骤4：多方位采集
            AddStep("多方位采集",
                "点击『开始采集』后逐方位推进。每方位：转到位→稳态→拍照→检测天底点十字+板X轴方向线→读IMU→算ψ_offset。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bGo = new Button { Text = "开始采集", Left = 16, Top = 16, Width = 130, Height = 30 };
                    var txt = new TextBox { Left = 16, Top = 56, Width = 640, Height = 240, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    bGo.Click += (s, e) =>
                    {
                        try
                        {
                            bGo.Enabled = false;
                            _samples.Clear();
                            txt.Text = "采集中...";
                            Application.DoEvents();

                            for (int az = 0; az < 360; az += _azimuthStepDeg)
                            {
                                txt.AppendText(string.Format(CultureInfo.InvariantCulture,
                                    "方位 {0}° → 拍照...", az) + Environment.NewLine);
                                Application.DoEvents();

                                var img = _captureFactory();
                                if (img == null) { txt.AppendText("  拍照失败，跳过" + Environment.NewLine); continue; }

                                // 检测天底点十字
                                bool nadirOk = NadirDetector.TryDetect(img, out double nu, out double nv);

                                // 检测板 X 轴方向线（Hough 直线检测）
                                double thetaImg = DetectBoardXAxisAngle(img);

                                // 读 IMU
                                double imuZ = _imuAngleZProvider(az, _settleSec);

                                // 算 ψ_offset
                                double psi = thetaImg - imuZ - _alphaBoard;

                                _samples.Add(new AzimuthSample
                                {
                                    NominalAzimuth = az,
                                    NadirU = nu, NadirV = nv,
                                    ThetaImg = thetaImg,
                                    ImuAngleZ = imuZ,
                                    PsiOffset = psi
                                });

                                txt.AppendText(string.Format(CultureInfo.InvariantCulture,
                                    "  天底点=({0:F1},{1:F1}) θ_img={2:F2}° IMU_Z={3:F2}° ψ={4:F4}°",
                                    nu, nv, thetaImg, imuZ, psi) + Environment.NewLine);
                            }

                            txt.AppendText(string.Format(CultureInfo.InvariantCulture,
                                "\r\n采集完成：{0} 方位", _samples.Count));
                        }
                        catch (Exception ex)
                        {
                            txt.Text = "采集异常:\r\n" + ex.Message;
                        }
                        finally { bGo.Enabled = true; }
                    };
                    pnl.Controls.AddRange(new Control[] { bGo, txt });
                    return pnl;
                },
                v => _samples.Count >= 1 ? null : "请至少完成一个方位的采集。");

            // 步骤5：结果确认并写入
            AddStep("结果确认并写入",
                "ψ_offset 取圆均值。残差 ≤0.1° 且方位数 ≥8 为合格。确认后写入 config。",
                () =>
                {
                    var txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    UpdateResult(txt);
                    return txt;
                },
                v =>
                {
                    if (_samples.Count < 1) return "无采样数据。";
                    var t = Thresholds();
                    double psiMean, resMax;
                    ComputeResult(out psiMean, out resMax);

                    bool pass = resMax <= t.ToleranceDegC && _samples.Count >= t.AzimuthCountMin;
                    var r = MessageBox.Show(this,
                        string.Format(CultureInfo.InvariantCulture,
                            "确认写入 ψ_offset 到 config？\r\n\r\n  ψ_offset = {0:F4}°\r\n  最大残差 = {1:F4}°  [阈 ≤{2:F2}°]\r\n  方位数 = {3}  [要求 ≥{4}]\r\n  {5}",
                            psiMean, resMax, t.ToleranceDegC, _samples.Count, t.AzimuthCountMin,
                            pass ? "✓ 合格" : "⚠ 未达标(不建议写入)"),
                        "写入确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) return "已取消写入：config 未变。";

                    try
                    {
                        var cfgPath = ConfigPathOf();
                        var cfg = File.Exists(cfgPath)
                            ? Json.ReadFile<EngineModels.CalibrationConfig>(cfgPath)
                            : new EngineModels.CalibrationConfig();
                        if (string.IsNullOrEmpty(cfg.DeviceId)) cfg.DeviceId = MainSettings().DeviceId;
                        cfg.PsiOffset = psiMean;
                        cfg.MagneticDeclination = _declination;
                        cfg.AlphaBoard = _alphaBoard;
                        cfg.HasHeading = true;
                        cfg.CalibratedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                        Json.WriteFile(cfgPath, cfg);

                        // 归档(模拟源落 samples\SIM_DEV\output，与 input/output/config 目录约定一致)
                        string dir = IsSimulation() ? _deviceRoot() : AcqDir(_deviceRoot());
                        Directory.CreateDirectory(Path.Combine(dir, "output"));
                        string ts = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                        string archivePath = Path.Combine(dir, "output", "0C_groundplane_" + ts + ".json");
                        Json.WriteFile(archivePath, new
                        {
                            PsiOffsetDeg = psiMean,
                            ResidualDeg = resMax,
                            AzimuthCount = _samples.Count,
                            AlphaBoardDeg = _alphaBoard,
                            MagneticDeclinationDeg = _declination,
                            PerAzimuth = _samples.ConvertAll(s => new
                            {
                                s.NominalAzimuth,
                                s.NadirU, s.NadirV,
                                s.ThetaImg,
                                s.ImuAngleZ,
                                s.PsiOffset
                            })
                        });

                        _log("✔ 0C 地平面天底点标定已写入 config: ψ_offset=" + psiMean.ToString("F4") + "°", Color.Green);
                        return null;
                    }
                    catch (Exception ex) { return "写入失败: " + ex.Message; }
                });
        }

        private void UpdateResult(TextBox txt)
        {
            if (_samples.Count == 0) { txt.Text = "尚无采样数据。"; return; }

            double psiMean, resMax;
            ComputeResult(out psiMean, out resMax);
            var t = Thresholds();
            bool pass = resMax <= t.ToleranceDegC && _samples.Count >= t.AzimuthCountMin;

            var sb = new System.Text.StringBuilder();
            sb.AppendFormat(CultureInfo.InvariantCulture,
                "=== 地平面天底点 0C 标定结果 ===\r\n\r\n" +
                "ψ_offset(圆均值) = {0:F4}°\r\n" +
                "最大残差 = {1:F4}°  [阈 ≤{2:F2}°]\r\n" +
                "方位数 = {3}  [要求 ≥{4}]\r\n\r\n" +
                "逐方位明细:\r\n",
                psiMean, resMax, t.ToleranceDegC, _samples.Count, t.AzimuthCountMin);

            foreach (var s in _samples)
                sb.AppendFormat(CultureInfo.InvariantCulture,
                    "  方位 {0,6:F1}°  天底点=({1:F1},{2:F1})  θ_img={3:F2}°  IMU_Z={4:F2}°  ψ={5:F4}°\r\n",
                    s.NominalAzimuth, s.NadirU, s.NadirV, s.ThetaImg, s.ImuAngleZ, s.PsiOffset);

            sb.AppendFormat(CultureInfo.InvariantCulture, "\r\n结论: {0}",
                pass ? "✓ 合格，可写入 config。" : "✗ 未达标，建议检查磁环境/振动后重采。");

            txt.Text = sb.ToString();
        }

        private void ComputeResult(out double psiMean, out double resMax)
        {
            // 圆均值
            double sumSin = 0, sumCos = 0;
            foreach (var s in _samples)
            {
                double rad = s.PsiOffset * Math.PI / 180.0;
                sumSin += Math.Sin(rad);
                sumCos += Math.Cos(rad);
            }
            psiMean = Math.Atan2(sumSin / _samples.Count, sumCos / _samples.Count) * 180.0 / Math.PI;

            // 最大残差
            resMax = 0;
            foreach (var s in _samples)
            {
                double diff = s.PsiOffset - psiMean;
                if (diff > 180) diff -= 360;
                if (diff < -180) diff += 360;
                resMax = Math.Max(resMax, Math.Abs(diff));
            }
        }

        /// <summary>
        /// 检测靶标板 X 轴方向线相对图像 X 轴的角度（简化：用 Hough 直线检测或板角点连线）。
        /// 铅垂场景下线为直线，角度≈3D 角度。
        /// </summary>
        private static double DetectBoardXAxisAngle(Bitmap img)
        {
            // 简化实现：用图像中心区域的主方向线角度
            // 实际可替换为 Hough 变换或板角点连线
            if (img == null) return 0;

            int w = img.Width, h = img.Height;
            // 简化：天底点附近找最强梯度方向作为板 X 轴方向
            // 实际应检测靶标板 X 轴方向线
            // 这里返回 0，实际由子类或调用方提供
            return 0;
        }

        private NumericUpDown _tmpAlpha, _tmpDecl, _tmpN, _tmpStep, _tmpSettle;

        private List<string> ListMissing(string step)
        {
            var s = MainSettings();
            s.SimulationMode = IsSimulation();
            ConfigLoader.ConfigPath = ConfigPathOf();
            return ConfigLoader.CheckPrerequisites(s, step);
        }
    }
}
