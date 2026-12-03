using System;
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
    /// 铅垂线校准向导（§4.2a）：
    ///   步骤1 前置检查（0A 内参已完成）
    ///   步骤2 铅垂线成像（拍照 + 天底点检测 + 可视化）
    ///   步骤3 多次采集取均值（离散度 < 0.5px）
    ///   步骤4 结果确认并写入 config（NadirU/NadirV + HasMounting）
    /// </summary>
    public sealed class PlumbLineWizardForm : WizardShell
    {
        private readonly Func<EngineRunner> _runner;
        private readonly Func<string> _deviceRoot;
        private readonly Action<string, Color> _log;
        private readonly Func<Bitmap> _captureFactory;

        private Bitmap _capturedImage;
        private double _nadirU, _nadirV;
        private int _frameCount;
        private readonly System.Collections.Generic.List<double> _uSamples = new System.Collections.Generic.List<double>();
        private readonly System.Collections.Generic.List<double> _vSamples = new System.Collections.Generic.List<double>();

        public PlumbLineWizardForm(Func<EngineRunner> runner, Func<string> deviceRoot,
            Action<string, Color> log, Func<Bitmap> captureFactory)
            : base("Step 0B 铅垂线标定（天底点）", log)
        {
            _runner = runner; _deviceRoot = deviceRoot; _log = log;
            _captureFactory = captureFactory ?? (() => null);
        }

        protected override void BuildSteps()
        {
            // 步骤1：前置检查
            AddStep("前置条件检查",
                "铅垂线标定需要 0A 内参已完成(fx/fy/cx/cy 写入 config)。缺失项如下。",
                () => new TextBox { Dock = DockStyle.Top, Multiline = true, ReadOnly = true, Height = 160,
                    Text = MissingText("0B") + "\r\n\r\n" + ThresholdsText() },
                v =>
                {
                    var miss = ListMissing("0B");
                    return miss.Count == 0 ? null : "前置条件未满足：\r\n- " + string.Join("\r\n- ", miss.ToArray());
                });

            // 步骤2：铅垂线成像
            AddStep("铅垂线成像",
                "设备铅垂悬挂、镜头朝下。铅垂线置于相机视野内（铅垂线在天花板/地面上的投影点即天底点）。\n" +
                "点击『拍照检测』拍摄当前画面，自动检测天底点像素位置。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bCap = new Button { Text = "拍照检测天底点", Left = 16, Top = 16, Width = 160, Height = 32 };
                    var lbNadir = new Label { Text = "天底点: 未检测", Left = 190, Top = 22, Width = 400, AutoSize = false };
                    var pic = new PictureBox { Left = 16, Top = 56, Width = 640, Height = 240, SizeMode = PictureBoxSizeMode.Zoom, BackColor = Color.FromArgb(30, 30, 30) };
                    bCap.Click += (s, e) =>
                    {
                        try
                        {
                            _capturedImage = _captureFactory();
                            if (_capturedImage == null)
                            {
                                lbNadir.Text = "拍照失败：未获取图像";
                                lbNadir.ForeColor = Color.Firebrick;
                                return;
                            }
                            bool ok = NadirDetector.TryDetect(_capturedImage, out _nadirU, out _nadirV);
                            if (ok)
                            {
                                _uSamples.Add(_nadirU);
                                _vSamples.Add(_nadirV);
                                _frameCount = _uSamples.Count;
                                pic.Image = NadirDetector.DrawNadir(_capturedImage, _nadirU, _nadirV);
                                lbNadir.Text = string.Format(CultureInfo.InvariantCulture,
                                    "天底点: ({0:F1}, {1:F1})  第 {2} 次", _nadirU, _nadirV, _frameCount);
                                lbNadir.ForeColor = Color.DarkGreen;
                            }
                            else
                            {
                                lbNadir.Text = "天底点检测失败：请确认铅垂线在视野内且成像清晰";
                                lbNadir.ForeColor = Color.Firebrick;
                            }
                        }
                        catch (Exception ex)
                        {
                            lbNadir.Text = "检测异常: " + ex.Message;
                            lbNadir.ForeColor = Color.Firebrick;
                        }
                    };
                    pnl.Controls.AddRange(new Control[] { bCap, lbNadir, pic });
                    return pnl;
                },
                v =>
                {
                    if (_frameCount < 1)
                        return "请至少完成一次天底点检测。";
                    return null;
                });

            // 步骤3：多次采集
            AddStep("多次采集取均值",
                "为评估离散度，建议采集 ≥5 次（每次微调设备姿态后重新拍照）。\n" +
                "离散度 σ < 0.5 px 为合格；σ 大说明铅垂点定位不稳或设备晃动。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bCap = new Button { Text = "再拍一次", Left = 16, Top = 16, Width = 120, Height = 30 };
                    var txt = new TextBox { Left = 16, Top = 56, Width = 640, Height = 200, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    bCap.Click += (s, e) =>
                    {
                        try
                        {
                            _capturedImage = _captureFactory();
                            if (_capturedImage == null) return;
                            bool ok = NadirDetector.TryDetect(_capturedImage, out _nadirU, out _nadirV);
                            if (ok)
                            {
                                _uSamples.Add(_nadirU);
                                _vSamples.Add(_nadirV);
                                _frameCount = _uSamples.Count;
                                UpdateStats(txt);
                            }
                        }
                        catch { }
                    };
                    UpdateStats(txt);
                    pnl.Controls.AddRange(new Control[] { bCap, txt });
                    return pnl;
                },
                v =>
                {
                    if (_frameCount < 1) return "请至少完成一次检测。";
                    return null;
                });

            // 步骤4：结果确认并写入
            AddStep("结果确认并写入",
                "确认天底点像素后写入 config（NadirU/NadirV + HasMounting=true）。\n" +
                "现场算法将用天底点替代主点计算偏移。",
                () =>
                {
                    var txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    UpdateStats(txt);
                    return txt;
                },
                v =>
                {
                    var r = MessageBox.Show(this,
                        string.Format(CultureInfo.InvariantCulture,
                            "确认写入天底点到 config？\r\n\r\n  NadirU = {0:F1} px\r\n  NadirV = {1:F1} px\r\n  样本数 = {2}\r\n  σ_u = {3:F2} px  σ_v = {4:F2} px\r\n\r\n写入后现场算法用天底点替代主点。",
                            _nadirU, _nadirV, _frameCount, StdDev(_uSamples), StdDev(_vSamples)),
                        "写入确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) return "已取消写入：config 未变。";

                    try
                    {
                        var cfgPath = ConfigPathOf();
                        var cfg = File.Exists(cfgPath)
                            ? Json.ReadFile<EngineModels.CalibrationConfig>(cfgPath)
                            : new EngineModels.CalibrationConfig();
                        cfg.NadirU = _nadirU;
                        cfg.NadirV = _nadirV;
                        cfg.HasMounting = true;
                        cfg.CalibratedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                        Json.WriteFile(cfgPath, cfg);

                        // 归档
                        string dir = AcqDir(_deviceRoot());
                        Directory.CreateDirectory(Path.Combine(dir, "output"));
                        string ts = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                        string archivePath = Path.Combine(dir, "output", "0B_plumb_" + ts + ".json");
                        Json.WriteFile(archivePath, new { NadirU = _nadirU, NadirV = _nadirV, SampleCount = _frameCount, UStdDev = StdDev(_uSamples), VStdDev = StdDev(_vSamples) });

                        _log("✔ 铅垂线标定已写入 config: NadirU=" + _nadirU.ToString("F1") + " NadirV=" + _nadirV.ToString("F1"), Color.Green);
                        return null;
                    }
                    catch (Exception ex) { return "写入失败: " + ex.Message; }
                });
        }

        private void UpdateStats(TextBox txt)
        {
            if (_uSamples.Count == 0)
            {
                txt.Text = "尚无采样数据。";
                return;
            }
            double uMean = Mean(_uSamples), vMean = Mean(_vSamples);
            double uStd = StdDev(_uSamples), vStd = StdDev(_vSamples);
            bool pass = uStd < 0.5 && vStd < 0.5;

            txt.Text = string.Format(CultureInfo.InvariantCulture,
                "=== 铅垂线标定结果 ===\r\n\r\n" +
                "NadirU = {0:F1} px   (σ = {1:F2})\r\n" +
                "NadirV = {2:F1} px   (σ = {3:F2})\r\n" +
                "样本数 = {4}\r\n\r\n" +
                "离散度判定: {5}\r\n\r\n" +
                "逐次明细:\r\n",
                uMean, uStd, vMean, vStd, _uSamples.Count,
                pass ? "✓ 合格 (σ < 0.5 px)" : "⚠ 离散度偏大 (建议重采)");
            for (int i = 0; i < _uSamples.Count; i++)
                txt.Text += string.Format(CultureInfo.InvariantCulture,
                    "  第 {0} 次: ({1:F1}, {2:F1})\r\n", i + 1, _uSamples[i], _vSamples[i]);
        }

        private static double Mean(System.Collections.Generic.List<double> vals)
        {
            double s = 0; foreach (var v in vals) s += v; return s / vals.Count;
        }

        private static double StdDev(System.Collections.Generic.List<double> vals)
        {
            if (vals.Count < 2) return 0;
            double m = Mean(vals);
            double s = 0; foreach (var v in vals) s += (v - m) * (v - m);
            return Math.Sqrt(s / vals.Count);
        }

        private System.Collections.Generic.List<string> ListMissing(string step)
        {
            var s = MainSettings();
            s.SimulationMode = IsSimulation();
            ConfigLoader.ConfigPath = ConfigPathOf();
            return ConfigLoader.CheckPrerequisites(s, step);
        }
    }
}
