using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using dsat_cal.UI.Acquisition;
using dsat_cal.UI.Acquisition.ZeroA;
using dsat_cal.Shared.Vision;

namespace dsat_cal.UI.Wizards
{
    /// <summary>
    /// 四个标定步骤向导(T5)：每个向导按「前置条件 → 用户输入(交互) → 采集/解算 → 结果确认 → 写 config」编排。
    /// 用户需要提供的信息(台基准量/板参数/确认)都在向导内以交互方式提示，并作为进入下一步的前提。
    /// 引擎执行走 RunNoConfig(--no-config)，用户确认后才 ApplyConfig 落盘(T4)。
    /// </summary>
    public sealed class ZeroAWizardForm : WizardShell
    {
        private readonly Func<AcquisitionSettings> _settings;
        private readonly Func<EngineRunner> _runner;
        private readonly Func<string> _deviceRoot;
        private readonly Action<string, Color> _log;
        private readonly Func<IntrinsicsCalibration> _calibFactory;

        private IntrinsicsCalibration _calib;
        private CalibrationResult _result;
        private string _inputPath;

        public ZeroAWizardForm(Func<AcquisitionSettings> settings, Func<EngineRunner> runner,
                               Func<string> deviceRoot, Action<string, Color> log,
                               Func<IntrinsicsCalibration> calibFactory)
            : base("Step 0A 相机内参标定", log)
        {
            _settings = settings; _runner = runner; _deviceRoot = deviceRoot;
            _log = log; _calibFactory = calibFactory;
        }

        protected override void BuildSteps()
        {
            // 步骤1：板参数录入(交互前提)
            AddStep("板参数录入",
                "请按实物棋盘格标定板填写：方格数(整格数，内角点=格数-1)与格距。录错一个格距，内参整体错误。",
                () =>
                {
                    var s = _settings();
                    var pnl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true, Padding = new Padding(12) };
                    var nudX = MakeNumeric(s.BoardCellsX, 2, 30, 0);
                    var nudY = MakeNumeric(s.BoardCellsY, 2, 30, 0);
                    var nudSq = MakeNumeric((decimal)s.BoardSquareMm, 1m, 100m, 1);
                    var nudN = MakeNumeric(s.IntrinsicsImageCount, 8, 60, 0);
                    pnl.Controls.Add(new Label { Text = "棋盘格列数(整格)", AutoSize = true }, 0, 0);
                    pnl.Controls.Add(nudX, 1, 0);
                    pnl.Controls.Add(new Label { Text = "棋盘格行数(整格)", AutoSize = true }, 0, 1);
                    pnl.Controls.Add(nudY, 1, 1);
                    pnl.Controls.Add(new Label { Text = "格距 (mm，相邻内角点间距)", AutoSize = true }, 0, 2);
                    pnl.Controls.Add(nudSq, 1, 2);
                    pnl.Controls.Add(new Label { Text = "目标采集张数(建议≥15)", AutoSize = true }, 0, 3);
                    pnl.Controls.Add(nudN, 1, 3);
                    return pnl;
                },
                v =>
                {
                    var s = _settings();
                    s.BoardCellsX = (int)GetNud(v, 0, 1).Value;
                    s.BoardCellsY = (int)GetNud(v, 1, 1).Value;
                    s.BoardSquareMm = (double)GetNud(v, 2, 1).Value;
                    s.IntrinsicsImageCount = (int)GetNud(v, 3, 1).Value;
                    if (s.BoardCellsX < 2 || s.BoardCellsY < 2) return "格数必须 ≥2。";
                    if (s.BoardSquareMm <= 0) return "格距必须 >0。";
                    // 二次确认：板参数直接决定内参正确性
                    var r = MessageBox.Show(this,
                        string.Format("请核对实物：\r\n\r\n  棋盘格 {0}×{1} 整格(内角点 {2}×{3})\r\n  格距 {4:F1} mm\r\n\r\n确认无误？",
                            s.BoardCellsX, s.BoardCellsY, s.BoardCellsX - 1, s.BoardCellsY - 1, s.BoardSquareMm),
                        "板参数确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    return r == DialogResult.Yes ? null : "已取消：请修正板参数后继续。";
                });

            // 步骤2：逐张采集(交互循环)
            AddStep("逐张采集",
                "每张图：把板换到新姿态(倾斜±20~35°、面内旋转、距离0.3~0.5m、覆盖画幅四角)后点『采集一张』。采够后点『下一步』。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bStart = new Button { Text = "开始标定会话", Left = 16, Top = 16, Width = 130, Height = 30 };
                    var bOne = new Button { Text = "采集一张", Left = 156, Top = 16, Width = 110, Height = 30, Enabled = false };
                    var lbN = new Label { Text = "已采集 0 张", Left = 280, Top = 22, Width = 300 };
                    var lbMsg = new Label { Text = "", Left = 16, Top = 60, Width = 640, Height = 60, ForeColor = Color.Firebrick };
                    bStart.Click += (o, e) =>
                    {
                        try
                        {
                            _calib = _calibFactory();
                            bOne.Enabled = true;
                            lbN.Text = "已采集 0 / " + _settings().IntrinsicsImageCount + " 张";
                            lbMsg.ForeColor = Color.Green; lbMsg.Text = "会话已开始。请换姿态后逐张采集。";
                        }
                        catch (Exception ex) { lbMsg.ForeColor = Color.Firebrick; lbMsg.Text = "开始失败: " + ex.Message; }
                    };
                    bOne.Click += (o, e) =>
                    {
                        try
                        {
                            bool ok = _calib.CaptureOne();
                            lbN.Text = "已采集 " + _calib.ImageCount + " / " + _settings().IntrinsicsImageCount + " 张";
                            if (ok) { lbMsg.ForeColor = Color.Green; lbMsg.Text = "第 " + _calib.ImageCount + " 张收录成功。"; }
                            else { lbMsg.ForeColor = Color.DarkOrange; lbMsg.Text = "该张未收录: " + _calib.LastMessage + "（可重拍）"; }
                        }
                        catch (Exception ex) { lbMsg.ForeColor = Color.Firebrick; lbMsg.Text = "采集异常: " + ex.Message; }
                    };
                    pnl.Controls.AddRange(new Control[] { bStart, bOne, lbN, lbMsg });
                    return pnl;
                },
                v =>
                {
                    if (_calib == null || _calib.ImageCount < 8)
                        return "采集张数不足(至少 8 张，建议 ≥15)。请继续采集。";
                    return null;
                });

            // 步骤3：执行标定
            AddStep("执行标定",
                "点击『执行标定』解算内参。RMS ≤ 生效阈值为合格(下方显示)；姿态过平行会提示退化。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bRun = new Button { Text = "执行标定", Left = 16, Top = 16, Width = 130, Height = 30 };
                    var txt = new TextBox { Left = 16, Top = 60, Width = 640, Height = 200, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    bRun.Click += (o, e) =>
                    {
                        try
                        {
                            var s = _settings();
                            var th = Thresholds();   // §6.2：RMS 阈值与引擎/主界面同源
                            if (_calib == null || _calib.ImageCount < 8) { txt.Text = "请先完成采集。"; return; }
                            _result = _calib.Calibrate();
                            txt.Text = _result.Ok
                                ? string.Format("标定完成：{0} 图\r\nRMS = {1:F4} px (阈 {2:F2})\r\nfx={3:F2} fy={4:F2} cx={5:F2} cy={6:F2}\r\nk1={7:F5} k2={8:F5} p1={9:F6} p2={10:F6}\r\n\r\n{11}",
                                    _result.ImageCount, _result.ReprojRms, th.RmsLimitPx,
                                    _result.Intrinsics.Fx, _result.Intrinsics.Fy,
                                    _result.Intrinsics.Cx, _result.Intrinsics.Cy,
                                    _result.Intrinsics.K1, _result.Intrinsics.K2,
                                    _result.Intrinsics.P1, _result.Intrinsics.P2, _result.Diagnostics ?? "")
                                : "标定失败: " + _result.Message;
                        }
                        catch (Exception ex) { txt.Text = "执行异常: " + ex.Message; }
                    };
                    pnl.Controls.AddRange(new Control[] { bRun, txt });
                    return pnl;
                },
                v =>
                {
                    var th = Thresholds();   // T14：符号统一 ≤，阈值同源(不再 UI 私设第二道门)
                    return (_result != null && _result.Ok && _result.ReprojRms <= th.RmsLimitPx)
                        ? null
                        : (_result != null && _result.Ok
                            ? string.Format("RMS={0:F4} px > 阈 {1:F2} px，未达合格线。建议按配比重采(正对3+倾斜9+面内旋转3)。", _result.ReprojRms, th.RmsLimitPx)
                            : "标定未完成或失败：请回到上一步重采并重新标定。");
                });

            // 步骤4：结果确认 + 写 config(T4: RunNoConfig → 用户确认 → ApplyConfig)
            AddStep("结果确认并写入",
                "确认内参后写入 calibration_config.json(后续 PnP 与 0D 都以它为准)。确认前 config 不变。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var txt = new TextBox { Left = 16, Top = 16, Width = 640, Height = 220, Multiline = true, ReadOnly = true };
                    txt.Text = _result == null ? "" : string.Format(
                        "fx = {0:F3} px\r\nfy = {1:F3} px\r\ncx = {2:F2} px\r\ncy = {3:F2} px\r\nk1={4:F5}  k2={5:F5}\r\np1={6:F6}  p2={7:F6}\r\n图像: {8} × {9}\r\n重投影 RMS = {10:F4} px   [合格线 ≤{11:F2}]\r\n图像数 = {12}",
                        _result.Intrinsics.Fx, _result.Intrinsics.Fy, _result.Intrinsics.Cx, _result.Intrinsics.Cy,
                        _result.Intrinsics.K1, _result.Intrinsics.K2, _result.Intrinsics.P1, _result.Intrinsics.P2,
                        _result.Intrinsics.ImageWidth, _result.Intrinsics.ImageHeight, _result.ReprojRms,
                        Thresholds().RmsLimitPx, _result.ImageCount);
                    pnl.Controls.Add(txt);
                    return pnl;
                },
                v =>
                {
                    var r = MessageBox.Show(this, "确认把以上内参写入 calibration_config.json？\r\n(写后 0B 天底点换算/0C/0D 全部使用该内参)",
                        "写入确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) return "已取消写入：归档保留，config 未变。";
                    try
                    {
                        var s = _settings();
                        string dir = Path.Combine(_deviceRoot(), "acquired");
                        Directory.CreateDirectory(dir);
                        var input = IntrinsicsCalibration.ToInput(s.DeviceId, _result, Thresholds().RmsLimitPx); // §6.2 阈值同源
                        _inputPath = Path.Combine(dir, "0A_input.json");
                        IntrinsicsCalibration.Save(dir, input);

                        var runner = _runner();
                        string outPath = Path.Combine(dir, "output", "0A_output.json");
                        var run = runner.RunNoConfig("0A", _inputPath, outPath, _deviceRoot(), s.DeviceId);
                        _log(run.StdOut, Color.Black);
                        if (run.ExitCode != 0) { _log(run.StdErr, Color.Firebrick); return "引擎执行失败(退出码 " + run.ExitCode + ")，config 未写入。"; }

                        var apply = runner.ApplyConfig(outPath, ConfigPathOf(), s.DeviceId);
                        _log(apply.StdOut, Color.Black);
                        if (apply.ExitCode != 0) return "写入 config 失败: " + apply.StdErr;
                        _log("✔ 0A 内参已写入 config。", Color.Green);
                        return null;
                    }
                    catch (Exception ex) { return "写入异常: " + ex.Message; }
                });
        }

        protected override void OnWizardClosed()
        {
            _calib?.Dispose();
        }
    }

    public sealed class ZeroBWizardForm : WizardShell
    {
        private readonly Func<AcquisitionSettings> _settings;
        private readonly Func<EngineRunner> _runner;
        private readonly Func<string> _deviceRoot;
        private readonly Action<string, Color> _log;
        private readonly Func<Acquisition.IRotaryStage, Acquisition.ISceneCapture> _sceneFactory;

        private string _inputPath, _outputPath;

        public ZeroBWizardForm(Func<AcquisitionSettings> settings, Func<EngineRunner> runner,
                               Func<string> deviceRoot, Action<string, Color> log,
                               Func<Acquisition.IRotaryStage, Acquisition.ISceneCapture> sceneFactory)
            : base("Step 0B 天底点标定", log)
        {
            _settings = settings; _runner = runner; _deviceRoot = deviceRoot; _log = log; _sceneFactory = sceneFactory;
        }

        protected override void BuildSteps()
        {
            // 步骤1：前置条件(交互提示缺失项)
            AddStep("前置条件检查",
                "0B 需要 0A 内参(真实数据源)。缺失项如下，请先完成。当前生效判据见下方。",
                () => new TextBox { Dock = DockStyle.Top, Multiline = true, ReadOnly = true, Height = 160,
                    Text = MissingText("0B") + "\r\n\r\n" + ThresholdsText() },   // §6.2.3：显示当前生效阈值
                v =>
                {
                    var miss = ListMissing("0B");
                    return miss.Count == 0 ? null : "前置条件未满足：\r\n- " + string.Join("\r\n- ", miss.ToArray());
                });

            // 步骤2：采集帧数录入(交互前提)
            AddStep("采集参数",
                "设备铅垂悬挂、镜头朝下，铅垂线成像于天底点。录入铅垂线采集帧数(默认 20，逐帧保留以评估离散度)。",
                () =>
                {
                    var pnl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                    var nud = MakeNumeric(_settings().MountingFrames, 5, 200, 0);
                    pnl.Controls.Add(new Label { Text = "铅垂线采集帧数", AutoSize = true }, 0, 0);
                    pnl.Controls.Add(nud, 1, 0);
                    pnl.Controls.Add(new Label { Text = "稳态判据: |√ΣAcc²−1g|<0.005 g 且 |Gyro|<0.3°/s（采集前请静置）", AutoSize = true, ForeColor = Color.DimGray }, 0, 1);
                    pnl.SetColumnSpan(pnl.GetControlFromPosition(0, 1), 2);
                    return pnl;
                },
                v =>
                {
                    _settings().MountingFrames = (int)GetNud(v, 0, 1).Value;
                    if (_settings().MountingFrames < 5) return "帧数至少 5。";
                    return null;
                });

            // 步骤3：执行采集+解算
            AddStep("铅垂线采集与解算",
                "点击『开始采集』。设备保持铅垂静止——任何晃动都会直接变成 δ 抖动。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bGo = new Button { Text = "开始采集", Left = 16, Top = 16, Width = 130, Height = 30 };
                    var txt = new TextBox { Left = 16, Top = 60, Width = 640, Height = 200, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    bGo.Click += (o, e) =>
                    {
                        try
                        {
                            bGo.Enabled = false;
                            txt.Text = "采集中，请保持铅垂静止 ...";
                            var s = _settings();
                            var th = Thresholds();   // §6.2：0B 阈值同源
                            // 场景由主界面工厂构造(含依赖检查与内参加载)；模拟源 SimulatedBench 同时实现 IRotaryStage
                            var sc = _sceneFactory(null);
                            var stage = sc as Acquisition.IRotaryStage;
                            try
                            {
                                Directory.CreateDirectory(Path.Combine(AcqDir(_deviceRoot()), "output"));
                                var orch = new AcquisitionOrchestrator(stage, sc, m => txt.AppendText(m + Environment.NewLine));
                                _inputPath = orch.AcquireMounting(s, AcqDir(_deviceRoot()), th);

                                var runner = _runner();
                                _outputPath = Path.Combine(AcqDir(_deviceRoot()), "output", "0B_output.json");
                                var run = runner.RunNoConfig("0B", _inputPath, _outputPath, _deviceRoot(), s.DeviceId);
                                txt.AppendText(run.StdOut + Environment.NewLine);
                                if (run.ExitCode != 0) txt.AppendText(run.StdErr + Environment.NewLine);
                                txt.AppendText(run.Passed ? "\r\n✔ 判据通过，可进入下一步确认写入。" : "\r\n✖ 判据未通过，请回到步骤2 调整后重采。");
                            }
                            finally
                            {
                                // T15：真实源相机/IMU 必须释放；stage 若独立实现 IDisposable 也一并释放
                                var d = sc as IDisposable;
                                if (d != null) d.Dispose();
                                var ds = stage as IDisposable;
                                if (ds != null && !ReferenceEquals(stage, sc)) ds.Dispose();
                            }
                        }
                        catch (Exception ex) { txt.Text = "采集/解算异常:\r\n" + ex.Message; }
                        finally { bGo.Enabled = true; }
                    };
                    pnl.Controls.AddRange(new Control[] { bGo, txt });
                    return pnl;
                },
                v => File.Exists(_outputPath) ? null : "尚未完成采集与解算。");

            // 步骤4：结果确认 + 写 config
            AddStep("结果确认并写入",
                "确认 δ 后写入 config。最大偏差 ≤ 生效阈值(见下)为合格(0.05°@H=0.5m ≈ 0.44mm)。",
                () =>
                {
                    var txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    var th = Thresholds();   // §6.2：显示实际阈值
                    try
                    {
                        var o = Acquisition.JsonUtil.Read<Acquisition.Step0BOutputMirror>(_outputPath);
                        txt.Text = string.Format("δ_pitch = {0:F4}°\r\nδ_roll  = {1:F4}°\r\n最大偏差 = {2:F4}°  [阈 ≤{3:F2}°]\r\n样本数 = {4}\r\n\r\n{5}",
                            o.DeltaPitch, o.DeltaRoll, o.MaxDeviationDeg, th.ToleranceDegB, o.SampleCount, o.Message);
                    }
                    catch { txt.Text = "(输出读取失败，见上一步日志)"; }
                    return txt;
                },
                v =>
                {
                    var r = MessageBox.Show(this, "确认把以上 δ 写入 calibration_config.json？", "写入确认",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) return "已取消写入：config 未变。";
                    var apply = _runner().ApplyConfig(_outputPath, ConfigPathOf(), _settings().DeviceId);
                    _log(apply.StdOut, Color.Black);
                    return apply.ExitCode == 0 ? null : "写入失败: " + apply.StdErr;
                });
        }

        private List<string> ListMissing(string step)
        {
            var s = _settings();
            s.SimulationMode = IsSimulation();
            ConfigLoader.ConfigPath = ConfigPathOf();
            return ConfigLoader.CheckPrerequisites(s, step);
        }
    }

    public sealed class ZeroCWizardForm : WizardShell
    {
        private readonly Func<AcquisitionSettings> _settings;
        private readonly Func<EngineRunner> _runner;
        private readonly Func<string> _deviceRoot;
        private readonly Action<string, Color> _log;
        private readonly Func<Tuple<Acquisition.IRotaryStage, Acquisition.ISceneCapture>> _benchFactory;

        private string _input0C, _input0D, _output0C;

        public ZeroCWizardForm(Func<AcquisitionSettings> settings, Func<EngineRunner> runner,
                               Func<string> deviceRoot, Action<string, Color> log,
                               Func<Tuple<Acquisition.IRotaryStage, Acquisition.ISceneCapture>> benchFactory)
            : base("Step 0C 航向标定 (ψ_offset)", log)
        {
            _settings = settings; _runner = runner; _deviceRoot = deviceRoot; _log = log; _benchFactory = benchFactory;
        }

        protected override void BuildSteps()
        {
            // 步骤1：前置条件
            AddStep("前置条件检查",
                "0C 需要 0A 内参 + 台基准量 α_board/D(真实数据源)。缺失项如下。当前生效判据见下方。",
                () => new TextBox { Dock = DockStyle.Top, Multiline = true, ReadOnly = true, Height = 180,
                    Text = MissingText("0C0D") + "\r\n\r\n" + ThresholdsText() },   // §6.2.3：显示当前生效阈值
                v =>
                {
                    var miss = ListMissing("0C0D");
                    return miss.Count == 0 ? null : "前置条件未满足：\r\n- " + string.Join("\r\n- ", miss.ToArray());
                });

            // 步骤2：台基准量录入(交互前提+二次确认)
            AddStep("台基准量录入",
                "板真方位 α_board 按台基准证书录入(溯源<0.1°)；磁偏角 D 东偏为正。录错会直接进入 ψ_offset。",
                () =>
                {
                    var s = _settings();
                    var pnl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                    var nudA = MakeNumeric((decimal)(s.SimulationMode ? s.SimAlphaBoardDeg : s.RealAlphaBoardDeg), 0m, 360m, 1);
                    var nudD = MakeNumeric((decimal)(s.SimulationMode ? s.SimDeclinationDeg : s.RealDeclinationDeg), -30m, 30m, 1);
                    pnl.Controls.Add(new Label { Text = "板真方位 α_board (°，0~360，溯源<0.1°)", AutoSize = true }, 0, 0);
                    pnl.Controls.Add(nudA, 1, 0);
                    pnl.Controls.Add(new Label { Text = "磁偏角 D (°，东偏为正)", AutoSize = true }, 0, 1);
                    pnl.Controls.Add(nudD, 1, 1);
                    pnl.Controls.Add(new Label { Text = "方位间隔°", AutoSize = true }, 0, 2);
                    pnl.Controls.Add(MakeNumeric((decimal)s.AzimuthStepDeg, 5m, 90m, 0), 1, 2);
                    return pnl;
                },
                v =>
                {
                    var s = _settings();
                    double a = (double)GetNud(v, 0, 1).Value;
                    double d = (double)GetNud(v, 1, 1).Value;
                    s.AzimuthStepDeg = (double)GetNud(v, 2, 1).Value;
                    if (!s.SimulationMode) { s.RealAlphaBoardDeg = a; s.RealDeclinationDeg = d; }
                    var r = MessageBox.Show(this,
                        string.Format("请核对台基准：\r\n\r\n  α_board = {0:F1}°\r\n  D = {1:F1}° (东偏为正)\r\n\r\n这两项将绑定本次 0C/0D 采集并写入输入 JSON。\r\n录错会使 ψ_offset 与 offset_pnp 真值整体错误。确认无误？", a, d),
                        "台基准二次确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    return r == DialogResult.Yes ? null : "已取消：请修正 α_board/D 后继续。";
                });

            // 步骤3：采集节奏
            var th = Thresholds();   // §6.2：方位数下限从约束指标取(不再写死 8)
            AddStep("采集节奏",
                "step-and-stare：逐方位「转到位→稳定→采N帧」。方位数≥" + th.AzimuthCountMin + "(判据)、每方位≥25帧(规范)。",
                () =>
                {
                    var s = _settings();
                    var t = Thresholds();
                    var pnl = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(12) };
                    pnl.Controls.Add(new Label { Text = "方位数(≥" + t.AzimuthCountMin + ")", AutoSize = true }, 0, 0);
                    var nudN = MakeNumeric(s.AzimuthCount, t.AzimuthCountMin, 24, 0); pnl.Controls.Add(nudN, 1, 0);
                    pnl.Controls.Add(new Label { Text = "每方位帧数(规范≥25)", AutoSize = true }, 0, 1);
                    var nudF = MakeNumeric(s.FramesPerAzimuth, 1, 200, 0); pnl.Controls.Add(nudF, 1, 1);
                    pnl.Controls.Add(new Label { Text = "每方位稳定秒(模拟源可短)", AutoSize = true }, 0, 2);
                    var nudS = MakeNumeric((decimal)s.SettleSeconds, 0m, 60m, 0); pnl.Controls.Add(nudS, 1, 2);
                    _tmpN = nudN; _tmpF = nudF; _tmpS = nudS;
                    return pnl;
                },
                v =>
                {
                    var s = _settings();
                    var t = Thresholds();
                    s.AzimuthCount = (int)_tmpN.Value;
                    s.FramesPerAzimuth = (int)_tmpF.Value;
                    s.SettleSeconds = (double)_tmpS.Value;
                    if (s.AzimuthCount < t.AzimuthCountMin) return "方位数至少 " + t.AzimuthCountMin + "(判据要求)。";
                    if (s.AzimuthCount * s.AzimuthStepDeg % 360 > 0.01 && Math.Abs(s.AzimuthCount * s.AzimuthStepDeg - 360) > 0.01)
                        // 非整圈仅提示，不阻断
                        MessageBox.Show(this, "提示：方位数×间隔 不为整圈，B 类误差平均效果可能下降。", "提示",
                            MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return null;
                });

            // 步骤4：执行采集
            AddStep("多方位采集",
                "点击『开始采集』后自动逐方位推进。无转台可用主界面『手动挪位采样』。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bGo = new Button { Text = "开始采集", Left = 16, Top = 16, Width = 130, Height = 30 };
                    var txt = new TextBox { Left = 16, Top = 60, Width = 640, Height = 220, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    bGo.Click += (o, e) =>
                    {
                        try
                        {
                            bGo.Enabled = false;
                            var s = _settings();
                            var th4 = Thresholds();   // §6.2：0C/0D 输入阈值同源
                            var bench = _benchFactory();
                            try
                            {
                                var orch = new AcquisitionOrchestrator(bench.Item1, bench.Item2, m => txt.AppendText(m + Environment.NewLine));
                                string p0c, p0d;
                                orch.AcquireRotation(s, AcqDir(_deviceRoot()), out p0c, out p0d, th4);
                                _input0C = p0c; _input0D = p0d;
                            }
                            finally
                            {
                                // T15：真实源串口/相机/IMU 必须释放(模拟台同时实现两接口，只释放一次)
                                var d = bench.Item2 as IDisposable;
                                if (d != null) d.Dispose();
                                var ds = bench.Item1 as IDisposable;
                                if (ds != null && !ReferenceEquals(bench.Item1, bench.Item2)) ds.Dispose();
                            }

                            var runner = _runner();
                            _output0C = Path.Combine(AcqDir(_deviceRoot()), "output", "0C_output.json");
                            var run = runner.RunNoConfig("0C", _input0C, _output0C, _deviceRoot(), s.DeviceId);
                            txt.AppendText(run.StdOut + Environment.NewLine);
                            if (run.ExitCode != 0) txt.AppendText(run.StdErr + Environment.NewLine);
                            txt.AppendText(run.Passed ? "\r\n✔ 判据通过，可进入下一步确认写入。" : "\r\n✖ 判据未通过，按明细定位异常方位后重采。");
                        }
                        catch (Exception ex) { txt.Text = "采集/解算异常:\r\n" + ex.Message; }
                        finally { bGo.Enabled = true; }
                    };
                    pnl.Controls.AddRange(new Control[] { bGo, txt });
                    return pnl;
                },
                v => File.Exists(_output0C) ? null : "尚未完成采集与解算。");

            // 步骤5：结果确认 + 写 config
            AddStep("结果确认并写入",
                "ψ_offset 将写入 config(含 α_board/D)。0D 将以 config 为准。",
                () =>
                {
                    var txt = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    var t = Thresholds();   // §6.2：显示实际阈值
                    try
                    {
                        var o = Acquisition.JsonUtil.Read<Acquisition.Step0COutputMirror>(_output0C);
                        double tolC = o.ToleranceDeg > 0 ? o.ToleranceDeg : t.ToleranceDegC;   // 优先用引擎回显
                        int azMin = o.AzimuthCountMin > 0 ? o.AzimuthCountMin : t.AzimuthCountMin;
                        var sb = new StringBuilder();
                        sb.AppendFormat("ψ_offset(圆均值) = {0:F4}°\r\n最大残差 = {1:F4}°  [阈 ≤{2:F2}°]\r\n方位数 = {3}  [要求 ≥{4}]\r\n\r\n逐方位明细:\r\n",
                            o.PsiOffsetDeg, o.ResidualDeg, tolC,
                            o.AzimuthCount > 0 ? o.AzimuthCount : (o.PerAzimuth == null ? 0 : o.PerAzimuth.Count), azMin);
                        if (o.PerAzimuth != null)
                            foreach (var p in o.PerAzimuth)
                                sb.AppendFormat("  方位 {0,6:F1}°  ψ={1,8:F4}°  残差={2:F4}°\r\n", p.NominalAzimuthDeg, p.PsiOffsetDeg, p.ResidualDeg);
                        txt.Text = sb.ToString();
                    }
                    catch { txt.Text = "(输出读取失败，见上一步日志)"; }
                    return txt;
                },
                v =>
                {
                    var r = MessageBox.Show(this, "确认把 ψ_offset/α_board/D 写入 calibration_config.json？", "写入确认",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) return "已取消写入：config 未变。";
                    var apply = _runner().ApplyConfig(_output0C, ConfigPathOf(), _settings().DeviceId, _input0C);
                    _log(apply.StdOut, Color.Black);
                    return apply.ExitCode == 0 ? null : "写入失败: " + apply.StdErr;
                });
        }

        private NumericUpDown _tmpN, _tmpF, _tmpS;

        private List<string> ListMissing(string step)
        {
            var s = _settings();
            s.SimulationMode = IsSimulation();
            ConfigLoader.ConfigPath = ConfigPathOf();
            return ConfigLoader.CheckPrerequisites(s, step);
        }
    }

    public sealed class ZeroDWizardForm : WizardShell
    {
        private readonly Func<AcquisitionSettings> _settings;
        private readonly Func<EngineRunner> _runner;
        private readonly Func<string> _deviceRoot;
        private readonly Action<string, Color> _log;

        private string _output0D;

        public ZeroDWizardForm(Func<AcquisitionSettings> settings, Func<EngineRunner> runner,
                               Func<string> deviceRoot, Action<string, Color> log)
            : base("Step 0D 综合验证 (放行门)", log)
        {
            _settings = settings; _runner = runner; _deviceRoot = deviceRoot; _log = log;
        }

        protected override void BuildSteps()
        {
            // 步骤1：前置条件(0A/0B/0C 齐全)
            AddStep("前置条件检查",
                "0D 需要 0A/0B/0C 全部完成。执行时引擎将用 config 成果覆盖输入参数——归档输入即实际解算依据。当前生效判据见下方。",
                () => new TextBox { Dock = DockStyle.Top, Multiline = true, ReadOnly = true, Height = 180,
                    Text = MissingText() + "\r\n\r\n" + ThresholdsText() },   // §6.2.3：显示当前生效阈值
                v =>
                {
                    var miss = ListMissing();
                    return miss.Count == 0 ? null : "前置条件未满足：\r\n- " + string.Join("\r\n- ", miss.ToArray());
                });

            // 步骤2：选择 0D 输入(来自 0C 同次采集)
            AddStep("选择 0D 输入",
                "选择与 0C 同一次采集产出的 0D_input.json(在 设备根目录\\acquired 下)。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bSel = new Button { Text = "选择 0D_input.json", Left = 16, Top = 16, Width = 160, Height = 30 };
                    var lb = new Label { Text = "(未选择)", Left = 190, Top = 22, Width = 480 };
                    bSel.Click += (o, e) =>
                    {
                        using (var d = new OpenFileDialog { Filter = "JSON|*.json", Title = "选择 0D 输入" })
                            if (d.ShowDialog(this) == DialogResult.OK) { lb.Text = d.FileName; _input0D = d.FileName; }
                    };
                    pnl.Controls.AddRange(new Control[] { bSel, lb });
                    return pnl;
                },
                v => File.Exists(_input0D) ? null : "请选择 0D 输入 JSON。");

            // 步骤3：执行验证
            var th0d = Thresholds();   // §6.2：说明文案按生效阈值生成，符号统一 ≤
            AddStep("执行综合验证",
                "点击『执行 0D』。放行判据全过才 PASS：σ_rot≤" + th0d.SigmaRotLimit_mm.ToString("F2")
                + " (mm) 且 外部真值绝对偏差≤" + th0d.AbsDevLimit_mm.ToString("F2") + " mm(外部真值必选，缺失不放行)；预测误差为参考项不入放行。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bGo = new Button { Text = "执行 0D", Left = 16, Top = 16, Width = 130, Height = 30 };
                    var txt = new TextBox { Left = 16, Top = 60, Width = 640, Height = 240, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
                    bGo.Click += (o, e) =>
                    {
                        try
                        {
                            bGo.Enabled = false;
                            var s = _settings();
                            // 模拟源：输出/报告直接落 samples\SIM_DEV\output，不传 device-root(引擎跳过 device_info 归档)
                            string outRoot = IsSimulation() ? _deviceRoot() : AcqDir(_deviceRoot());
                            _output0D = Path.Combine(outRoot, "output", "0D_output.json");
                            string reportPath = IsSimulation()
                                ? Path.Combine(outRoot, "output", "calibration_report_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".md")
                                : null;
                            var run = _runner().Run("0D", _input0D, _output0D, ConfigPathOf(),
                                IsSimulation() ? null : _deviceRoot(), s.DeviceId, reportPath);
                            txt.Text = run.StdOut + (string.IsNullOrEmpty(run.StdErr) ? "" : run.StdErr);
                            txt.AppendText(run.Passed ? "\r\n\r\n✔ 放行。报告已自动生成，进入下一步查看。" : "\r\n\r\n✖ 未通过放行门。");
                        }
                        catch (Exception ex) { txt.Text = "执行异常: " + ex.Message; }
                        finally { bGo.Enabled = true; }
                    };
                    pnl.Controls.AddRange(new Control[] { bGo, txt });
                    return pnl;
                },
                v => File.Exists(_output0D) ? null : "尚未执行 0D。");

            // 步骤4：报告查看/重生成(T9)
            AddStep("出厂报告",
                "查看自动生成的报告；补录型号/证书等(报告补充信息)后可重新生成。",
                () =>
                {
                    var pnl = new Panel { Dock = DockStyle.Fill };
                    var bOpen = new Button { Text = "打开最新报告", Left = 16, Top = 16, Width = 140, Height = 30 };
                    var bRegen = new Button { Text = "重新生成报告", Left = 166, Top = 16, Width = 140, Height = 30 };
                    var bSup = new Button { Text = "报告补充信息…", Left = 316, Top = 16, Width = 140, Height = 30 };
                    var txt = new TextBox { Left = 16, Top = 60, Width = 640, Height = 180, Multiline = true, ReadOnly = true };
                    bOpen.Click += (o, e) => OpenLatest(txt);
                    bSup.Click += (o, e) =>
                    {
                        using (var f = new SupplementForm(_deviceRoot(), _settings().DeviceId)) f.ShowDialog(this);
                    };
                    bRegen.Click += (o, e) => Regen(txt);
                    pnl.Controls.AddRange(new Control[] { bOpen, bRegen, bSup, txt });
                    return pnl;
                },
                v =>
                {
                    // 放行确认(不写 config，只做结论确认)
                    var r = MessageBox.Show(this, "确认本次 0D 结论并归档？(0D 不写 config，仅产出报告与归档)", "完成确认",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    return r == DialogResult.Yes ? null : "已取消完成确认。";
                });
        }

        private void OpenLatest(TextBox txt)
        {
            try
            {
                // 模拟源：报告在 samples\SIM_DEV\output；真实源：device_info\<id>\factory_verification\output
                string idDir = IsSimulation()
                    ? Path.Combine(_deviceRoot(), "output")
                    : Path.Combine(_deviceRoot(), "device_info", _settings().DeviceId, "factory_verification", "output");
                var files = Directory.Exists(idDir) ? Directory.GetFiles(idDir, "calibration_report_*.md") : new string[0];
                if (files.Length == 0) { txt.Text = "未找到报告(先执行 0D)。查找: " + idDir; return; }
                string latest = files.OrderByDescending(File.GetLastWriteTime).First();
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(latest) { UseShellExecute = true });
                txt.Text = "已打开: " + latest;
            }
            catch (Exception ex) { txt.Text = "打开失败: " + ex.Message; }
        }

        private void Regen(TextBox txt)
        {
            try
            {
                var run = _runner().RunReport(_output0D, ConfigPathOf(),
                    IsSimulation() ? null : _deviceRoot(), _settings().DeviceId,
                    IsSimulation() ? Path.Combine(_deviceRoot(), "output", "calibration_report_regen.md") : null);
                txt.Text = run.StdOut + run.StdErr;
            }
            catch (Exception ex) { txt.Text = "重新生成失败: " + ex.Message; }
        }

        private string _input0D;

        private List<string> ListMissing()
        {
            var s = _settings();
            s.SimulationMode = IsSimulation();
            ConfigLoader.ConfigPath = ConfigPathOf();
            return ConfigLoader.CheckPrerequisites(s, "0D");
        }
    }
}
