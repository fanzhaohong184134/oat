using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace CalibrationBench.UI
{
    /// <summary>出厂校准工装界面：设备信息 + 四步执行 + 日志。调用无界面引擎，独立解耦。</summary>
    public sealed class MainForm : Form
    {
        private readonly TextBox _deviceId = new TextBox();
        private readonly TextBox _deviceRoot = new TextBox();
        private readonly TextBox _enginePath = new TextBox();
        private readonly TextBox _configPath = new TextBox();
        private readonly RichTextBox _log = new RichTextBox();
        private readonly Label _status = new Label();
        private readonly NumericUpDown _azStep = new NumericUpDown();
        private readonly NumericUpDown _azCount = new NumericUpDown();
        private readonly NumericUpDown _framesPerAz = new NumericUpDown();
        private readonly NumericUpDown _settleSec = new NumericUpDown();
        private readonly ComboBox _dataSource = new ComboBox();
        private readonly TextBox _stagePort = new TextBox();
        private readonly TextBox _cameraIp = new TextBox();
        private readonly TextBox _imuName = new TextBox();
        // 台基准量(真实数据源使用，T1)
        private readonly NumericUpDown _alphaBoard = new NumericUpDown();
        private readonly NumericUpDown _declination = new NumericUpDown();
        // 0A 板参数(T2)
        private readonly NumericUpDown _boardCellsX = new NumericUpDown();
        private readonly NumericUpDown _boardCellsY = new NumericUpDown();
        private readonly NumericUpDown _boardSquareMm = new NumericUpDown();
        private readonly NumericUpDown _intrinsicsImages = new NumericUpDown();
        private readonly NumericUpDown _mountingFrames = new NumericUpDown();
        // 采集元数据(固化进 0D 输入)
        private readonly TextBox _metaCamera = new TextBox();
        private readonly TextBox _metaLens = new TextBox();
        private readonly TextBox _metaBoard = new TextBox();
        private readonly NumericUpDown _metaH = new NumericUpDown();
        private readonly NumericUpDown _metaTemp = new NumericUpDown();
        private readonly NumericUpDown _metaHum = new NumericUpDown();
        private readonly TextBox _metaOperator = new TextBox();
        private readonly NumericUpDown _manualAz = new NumericUpDown();
        private Acquisition.ManualAcquisition _manual;
        private Acquisition.ZeroA.IntrinsicsCalibration _calib0A;
        private readonly Label _calibN = new Label();

        public MainForm()
        {
            Text = "数字对中仪 出厂校准工装 V1.0";
            Width = 940; Height = 1010;
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);
            BuildUi();
            AutoDetectPaths();
            Acquisition.ConfigLoader.ConfigPath = _configPath.Text;
            _configPath.TextChanged += (s, e) => Acquisition.ConfigLoader.ConfigPath = _configPath.Text;
        }

        // ---- T5 向导入口 ----

        private void RunWizard0A()
        {
            Func<Acquisition.AcquisitionSettings> s = BuildSettings;
            using (var w = new Wizards.ZeroAWizardForm(
                s, MakeRunner, () => _deviceRoot.Text, Log,
                () => new Acquisition.ZeroA.IntrinsicsCalibration(MakeCameraSource(s()), s(), m => Log(m, Color.Black))))
            {
                w.ShowDialog(this);
            }
        }

        private Acquisition.Real.ICameraSource MakeCameraSource(Acquisition.AcquisitionSettings s)
        {
            if (_dataSource.SelectedIndex == 1)
                return new Acquisition.Real.WifiCameraSource(s.CameraIp, s.CameraSaveDir);
            throw new InvalidOperationException("0A 自动标定需『真实(硬件驱动)』数据源(需相机抓帧)。");
        }

        private Tuple<Acquisition.IRotaryStage, Acquisition.ISceneCapture> MakeBenchTuple(Acquisition.AcquisitionSettings s)
        {
            Acquisition.IRotaryStage stage; Acquisition.ISceneCapture scene;
            MakeBench(s, out stage, out scene);
            return Tuple.Create(stage, scene);
        }

        private void RunWizard0B()
        {
            using (var w = new Wizards.ZeroBWizardForm(BuildSettings, MakeRunner, () => _deviceRoot.Text, Log,
                _stage => MakeScene(BuildSettings())))
            {
                w.ShowDialog(this);
            }
        }

        private void RunWizard0C()
        {
            using (var w = new Wizards.ZeroCWizardForm(BuildSettings, MakeRunner, () => _deviceRoot.Text, Log,
                () => MakeBenchTuple(BuildSettings())))
            {
                w.ShowDialog(this);
            }
        }

        private void RunWizard0D()
        {
            using (var w = new Wizards.ZeroDWizardForm(BuildSettings, MakeRunner, () => _deviceRoot.Text, Log))
            {
                w.ShowDialog(this);
            }
        }

        private void RunSupplement()
        {
            using (var f = new Wizards.SupplementForm(_deviceRoot.Text, _deviceId.Text, () => _configPath.Text))
            {
                f.ShowDialog(this);
            }
        }

        /// <summary>约束指标（§6.2.3）：标定开始前录入判据阈值，落盘 calibration_thresholds.json。</summary>
        private void RunThresholds()
        {
            using (var f = new Wizards.ThresholdsForm(_configPath.Text))
            {
                f.ShowDialog(this);
                Log("约束指标：" + LoadThresholdsSafe().Summary(), Color.DimGray);
            }
        }

        /// <summary>加载生效约束指标(文件缺失用默认；损坏弹窗报错)。</summary>
        private Acquisition.CalibrationThresholds LoadThresholdsSafe()
        {
            try { return Acquisition.ConfigLoader.LoadThresholds(_configPath.Text); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message + "\r\n\r\n将按规范默认值执行。", "约束指标文件异常",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return new Acquisition.CalibrationThresholds();
            }
        }

        /// <summary>构造带 thresholds 的引擎执行器(§6.2：所有引擎调用带 --thresholds)。</summary>
        private EngineRunner MakeRunner()
        {
            return new EngineRunner(_enginePath.Text)
            {
                ThresholdsPath = Acquisition.ConfigLoader.ThresholdsPathFor(_configPath.Text)
            };
        }

        private void BuildUi()
        {
            int y = 12;
            AddLabeled("设备编号", _deviceId, 12, ref y, "AT1");
            _deviceId.Text = "AT1";

            AddLabeled("设备根目录(device_info 上级)", _deviceRoot, 12, ref y, "");
            AddBrowseFolder(_deviceRoot, 12, y - 30);

            AddLabeled("校准引擎(CalibrationEngine.exe)", _enginePath, 12, ref y, "");
            AddBrowseFile(_enginePath, 12, y - 30, "可执行程序|*.exe");

            AddLabeled("配置文件(calibration_config.json)", _configPath, 12, ref y, "");
            AddBrowseFile(_configPath, 12, y - 30, "JSON|*.json");

            var grp = new GroupBox { Text = "校准步骤(选择输入 JSON 并执行)", Left = 12, Top = y + 4, Width = 900, Height = 96 };
            AddStepButton(grp, "Step 0A 相机内参", "0A", 16);
            AddStepButton(grp, "Step 0B 安装角", "0B", 236);
            AddStepButton(grp, "Step 0C 航向", "0C", 456);
            AddStepButton(grp, "Step 0D 综合验证", "0D", 676);
            var bOpenReport = new Button { Text = "打开最新报告", Left = 676, Top = 58, Width = 200, Height = 26 };
            bOpenReport.Click += (s, e) => OpenLatestReport();
            grp.Controls.Add(bOpenReport);
            var tip = new Label { Left = 16, Top = 58, Width = 650, Height = 30,
                Text = "手动模式：选择输入 JSON 执行。0A/0B/0C 合格后写入 calibration_config.json；0D 生成放行结果并自动产出报告。" };
            grp.Controls.Add(tip);
            Controls.Add(grp);

            var acq = new GroupBox { Text = "采集编排(数据源可切换：模拟 / 真实驱动)", Left = 12, Top = y + 108, Width = 900, Height = 140 };
            AddNumericF(acq, "方位间隔°", _azStep, 45, 5, 90, 16, 26, 0);
            AddNumericF(acq, "方位数", _azCount, 8, 3, 24, 176, 26, 0);
            AddNumericF(acq, "每方位帧数", _framesPerAz, 25, 1, 200, 316, 26, 0);
            AddNumericF(acq, "稳定秒", _settleSec, 1, 0, 60, 496, 26, 0);
            AddNumericF(acq, "0B静止帧数", _mountingFrames, 20, 5, 200, 616, 26, 0);
            // 台基准量(T1)：真实数据源下 0C/0D 必填，采集前二次确认
            AddNumericF(acq, "α板方位°", _alphaBoard, 0, 0, 360, 16, 60, 1);
            AddNumericF(acq, "磁偏角D°", _declination, 0, -30, 30, 176, 60, 1);
            var lbBench = new Label { Left = 296, Top = 63, Width = 480, Height = 18,
                Text = "↑ 真实数据源必填：α按台基准证书(0~360)，D东偏为正；采集前将二次确认" };
            lbBench.ForeColor = Color.DimGray;
            acq.Controls.Add(lbBench);
            var bMount = new Button { Text = "采集 0B(静止)", Left = 636, Top = 22, Width = 120, Height = 28 };
            bMount.Click += (s, e) => RunAcquireMounting();
            var bRot = new Button { Text = "采集 0C/0D(多方位)", Left = 766, Top = 22, Width = 130, Height = 28 };
            bRot.Click += (s, e) => RunAcquireRotation();
            acq.Controls.Add(bMount); acq.Controls.Add(bRot);
            var lbSrc = new Label { Left = 16, Top = 62, Width = 52, Text = "数据源" };
            _dataSource.Left = 68; _dataSource.Top = 59; _dataSource.Width = 130;
            _dataSource.DropDownStyle = ComboBoxStyle.DropDownList;
            _dataSource.Items.AddRange(new object[] { "模拟(无硬件)", "真实(硬件驱动)" });
            _dataSource.SelectedIndex = 0;
            var lbPort = new Label { Left = 210, Top = 62, Width = 84, Text = "旋转台串口" };
            _stagePort.Left = 296; _stagePort.Top = 59; _stagePort.Width = 80; _stagePort.Text = "COM3";
            var lbIp = new Label { Left = 392, Top = 62, Width = 60, Text = "相机IP" };
            _cameraIp.Left = 456; _cameraIp.Top = 59; _cameraIp.Width = 100; _cameraIp.Text = "192.168.0.38";
            var lbImu = new Label { Left = 566, Top = 62, Width = 70, Text = "IMU名称" };
            _imuName.Left = 640; _imuName.Top = 59; _imuName.Width = 120; _imuName.Text = "WT901BLE68";
            var bSelfTest = new Button { Text = "连接自检", Left = 782, Top = 58, Width = 110, Height = 26 };
            bSelfTest.Click += (s, e) => RunSelfTest();
            acq.Controls.Add(lbSrc); acq.Controls.Add(_dataSource);
            acq.Controls.Add(lbPort); acq.Controls.Add(_stagePort);
            acq.Controls.Add(lbIp); acq.Controls.Add(_cameraIp);
            acq.Controls.Add(lbImu); acq.Controls.Add(_imuName);
            acq.Controls.Add(bSelfTest);
            Controls.Add(acq);

            var man = new GroupBox { Text = "手动挪位采样(无旋转台：人工转/挪到各位置逐站触发)", Left = 12, Top = y + 216, Width = 900, Height = 92 };
            var lbMa = new Label { Left = 16, Top = 28, Width = 64, Text = "名义方位°" };
            _manualAz.Left = 84; _manualAz.Top = 25; _manualAz.Width = 60; _manualAz.Minimum = 0; _manualAz.Maximum = 360; _manualAz.Value = 0;
            var bStation = new Button { Text = "采集本站(0C/0D)", Left = 156, Top = 22, Width = 130, Height = 28 };
            bStation.Click += (s, e) => ManualStation();
            var bManMount = new Button { Text = "追加0B(静止)", Left = 292, Top = 22, Width = 110, Height = 28 };
            bManMount.Click += (s, e) => ManualMounting();
            var bGenCD = new Button { Text = "生成0C/0D", Left = 408, Top = 22, Width = 100, Height = 28 };
            bGenCD.Click += (s, e) => ManualSaveRotation();
            var bGenB = new Button { Text = "生成0B", Left = 514, Top = 22, Width = 80, Height = 28 };
            bGenB.Click += (s, e) => ManualSaveMounting();
            var bReset = new Button { Text = "重置会话", Left = 600, Top = 22, Width = 90, Height = 28 };
            bReset.Click += (s, e) => ManualReset();
            man.Controls.Add(lbMa); man.Controls.Add(_manualAz);
            man.Controls.Add(bStation); man.Controls.Add(bManMount);
            man.Controls.Add(bGenCD); man.Controls.Add(bGenB); man.Controls.Add(bReset);
            var mtip = new Label { Left = 16, Top = 58, Width = 870, Height = 26,
                Text = "每采一站站数+1(每站取『每方位帧数』帧)；转到下一方位改『名义方位』再采；采够后生成 JSON，用上方步骤按钮执行。" };
            man.Controls.Add(mtip);
            Controls.Add(man);

            var zeroA = new GroupBox { Text = "Step 0A 相机内参自动标定(棋盘格，本进程内 Zhang 标定，无需外部 Python)", Left = 12, Top = y + 316, Width = 900, Height = 92 };
            // 板参数(T2)：必须与实物一致，采集前二次确认
            AddNumericF(zeroA, "板列数", _boardCellsX, 10, 2, 30, 430, 22, 0);
            AddNumericF(zeroA, "板行数", _boardCellsY, 7, 2, 30, 560, 22, 0);
            AddNumericF(zeroA, "格距mm", _boardSquareMm, 20.0m, 1m, 100m, 690, 22, 1);
            AddNumericF(zeroA, "目标张数", _intrinsicsImages, 15, 8, 60, 430, 52, 0);
            var bCalibStart = new Button { Text = "开始 0A 标定", Left = 16, Top = 22, Width = 120, Height = 28 };
            bCalibStart.Click += (s, e) => Calib0AStart();
            var bCalibOne = new Button { Text = "采集一张", Left = 146, Top = 22, Width = 90, Height = 28 };
            bCalibOne.Click += (s, e) => Calib0ACaptureOne();
            var bCalibRun = new Button { Text = "执行标定并写 0A_input", Left = 246, Top = 22, Width = 170, Height = 28 };
            bCalibRun.Click += (s, e) => Calib0ARun();
            var lbCalibN = _calibN;
            lbCalibN.Left = 560; lbCalibN.Top = 55; lbCalibN.Width = 180; lbCalibN.Text = "已采集 0 张";
            zeroA.Controls.Add(bCalibStart); zeroA.Controls.Add(bCalibOne);
            zeroA.Controls.Add(bCalibRun); zeroA.Controls.Add(lbCalibN);
            var ctip = new Label { Left = 16, Top = 58, Width = 400, Height = 26,
                Text = "板参数须与实物一致(录错内参全错)；开始采集前会弹确认。" };
            zeroA.Controls.Add(ctip);
            Controls.Add(zeroA);

            // 向导入口(T5)：分步引导 0A/0B/0C/0D(前置检查→交互录入→采集→确认写 config)
            var wzd = new GroupBox { Text = "分步向导(推荐：前置检查→交互录入→采集→结果确认→写 config)", Left = 12, Top = y + 412, Width = 900, Height = 60 };
            var bW0A = new Button { Text = "向导 0A", Left = 16, Top = 20, Width = 110, Height = 28 };
            var bW0B = new Button { Text = "向导 0B", Left = 136, Top = 20, Width = 110, Height = 28 };
            var bW0C = new Button { Text = "向导 0C", Left = 256, Top = 20, Width = 110, Height = 28 };
            var bW0D = new Button { Text = "向导 0D", Left = 376, Top = 20, Width = 110, Height = 28 };
            var bSup = new Button { Text = "报告补充信息…", Left = 496, Top = 20, Width = 130, Height = 28 };
            var bThr = new Button { Text = "约束指标…", Left = 636, Top = 20, Width = 110, Height = 28 };
            bW0A.Click += (s, e) => RunWizard0A();
            bW0B.Click += (s, e) => RunWizard0B();
            bW0C.Click += (s, e) => RunWizard0C();
            bW0D.Click += (s, e) => RunWizard0D();
            bSup.Click += (s, e) => RunSupplement();
            bThr.Click += (s, e) => RunThresholds();
            wzd.Controls.AddRange(new Control[] { bW0A, bW0B, bW0C, bW0D, bSup, bThr });
            Controls.Add(wzd);

            var meta = new GroupBox { Text = "采集元数据(固化进 0D 输入，留痕不参与解算)", Left = 12, Top = y + 476, Width = 900, Height = 78 };
            var lbCam = new Label { Left = 16, Top = 22, Width = 64, Text = "相机序列号" };
            _metaCamera.Left = 84; _metaCamera.Top = 19; _metaCamera.Width = 120;
            var lbLens = new Label { Left = 216, Top = 22, Width = 56, Text = "镜头型号" };
            _metaLens.Left = 276; _metaLens.Top = 19; _metaLens.Width = 110;
            var lbBoard = new Label { Left = 400, Top = 22, Width = 56, Text = "板编号" };
            _metaBoard.Left = 460; _metaBoard.Top = 19; _metaBoard.Width = 110;
            var lbOper = new Label { Left = 588, Top = 22, Width = 56, Text = "操作员" };
            _metaOperator.Left = 648; _metaOperator.Top = 19; _metaOperator.Width = 130;
            var lbH = new Label { Left = 16, Top = 52, Width = 64, Text = "H实测mm" };
            _metaH.Left = 84; _metaH.Top = 49; _metaH.Width = 70; _metaH.Minimum = 0; _metaH.Maximum = 10000; _metaH.DecimalPlaces = 1; _metaH.Value = 0;
            var lbTemp = new Label { Left = 170, Top = 52, Width = 56, Text = "温度°C" };
            _metaTemp.Left = 230; _metaTemp.Top = 49; _metaTemp.Width = 70; _metaTemp.Minimum = -50; _metaTemp.Maximum = 60; _metaTemp.DecimalPlaces = 1;
            var lbHum = new Label { Left = 320, Top = 52, Width = 56, Text = "湿度%" };
            _metaHum.Left = 380; _metaHum.Top = 49; _metaHum.Width = 70; _metaHum.Minimum = 0; _metaHum.Maximum = 100; _metaHum.DecimalPlaces = 1;
            meta.Controls.Add(lbCam); meta.Controls.Add(_metaCamera);
            meta.Controls.Add(lbLens); meta.Controls.Add(_metaLens);
            meta.Controls.Add(lbBoard); meta.Controls.Add(_metaBoard);
            meta.Controls.Add(lbOper); meta.Controls.Add(_metaOperator);
            meta.Controls.Add(lbH); meta.Controls.Add(_metaH);
            meta.Controls.Add(lbTemp); meta.Controls.Add(_metaTemp);
            meta.Controls.Add(lbHum); meta.Controls.Add(_metaHum);
            Controls.Add(meta);

            _status.Left = 12; _status.Top = y + 560; _status.Width = 900; _status.Height = 22;
            _status.Text = "就绪"; _status.ForeColor = Color.DimGray;
            Controls.Add(_status);

            _log.Left = 12; _log.Top = y + 586; _log.Width = 900; _log.Height = 250;
            _log.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Bottom;
            _log.ReadOnly = true; _log.BackColor = Color.White; _log.Font = new Font("Consolas", 9f);
            Controls.Add(_log);
        }

        /// <summary>带小数位参数的数字输入(AddNumeric 的扩展)。</summary>
        private void AddNumericF(GroupBox g, string cap, NumericUpDown nud, decimal val, decimal min, decimal max, int left, int top, int decimals)
        {
            var lb = new Label { Left = left, Top = top + 2, Width = 84, Text = cap };
            nud.Left = left + 86; nud.Top = top; nud.Width = 62;
            nud.Minimum = min; nud.Maximum = max; nud.Value = val; nud.DecimalPlaces = decimals;
            g.Controls.Add(lb); g.Controls.Add(nud);
        }

        private void AddLabeled(string caption, TextBox tb, int x, ref int y, string def)
        {
            var lb = new Label { Left = x, Top = y, Width = 260, Text = caption };
            Controls.Add(lb);
            tb.Left = x + 270; tb.Top = y - 3; tb.Width = 560; tb.Text = def;
            Controls.Add(tb);
            y += 34;
        }

        private void AddBrowseFolder(TextBox tb, int x, int top)
        {
            var b = new Button { Left = x + 838, Top = top, Width = 60, Height = 24, Text = "..." };
            b.Click += (s, e) => { using (var d = new FolderBrowserDialog()) { if (d.ShowDialog() == DialogResult.OK) { tb.Text = d.SelectedPath; AutoConfigFromRoot(); } } };
            Controls.Add(b);
        }

        private void AddBrowseFile(TextBox tb, int x, int top, string filter)
        {
            var b = new Button { Left = x + 838, Top = top, Width = 60, Height = 24, Text = "..." };
            b.Click += (s, e) => { using (var d = new OpenFileDialog { Filter = filter }) { if (d.ShowDialog() == DialogResult.OK) tb.Text = d.FileName; } };
            Controls.Add(b);
        }

        private void AddStepButton(GroupBox grp, string text, string step, int left)
        {
            var b = new Button { Text = text, Left = left, Top = 22, Width = 200, Height = 30 };
            b.Click += (s, e) => RunStep(step);
            grp.Controls.Add(b);
        }

        private void AutoDetectPaths()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string eng = Path.Combine(baseDir, "CalibrationEngine.exe");
            if (File.Exists(eng)) _enginePath.Text = eng;
            _deviceRoot.Text = baseDir.TrimEnd('\\');
            AutoConfigFromRoot();
        }

        private void AutoConfigFromRoot()
        {
            if (!string.IsNullOrEmpty(_deviceRoot.Text))
                _configPath.Text = Path.Combine(_deviceRoot.Text, "calibration_config.json");
        }

        private void RunStep(string step)
        {
            try
            {
                using (var d = new OpenFileDialog { Filter = "JSON|*.json", Title = "选择 " + step + " 输入 JSON" })
                {
                    if (d.ShowDialog() != DialogResult.OK) return;
                    string input = d.FileName;
                    string outDir = Path.Combine(Path.GetDirectoryName(input), "output");
                    Directory.CreateDirectory(outDir);
                    string output = Path.Combine(outDir, step + "_output.json");

                    var runner = MakeRunner();
                    Log("▶ 执行 " + step + " ...", Color.Black);
                    var r = runner.Run(step, input, output, _configPath.Text, _deviceRoot.Text, _deviceId.Text);

                    if (!string.IsNullOrWhiteSpace(r.StdOut)) Log(r.StdOut.TrimEnd(), Color.Black);
                    if (!string.IsNullOrWhiteSpace(r.StdErr)) Log(r.StdErr.TrimEnd(), Color.Firebrick);

                    if (r.ExitCode == 0) { SetStatus(step + " 合格", Color.Green); Log("✔ 合格，输出: " + output, Color.Green); }
                    else if (r.ExitCode == 2) { SetStatus(step + " 未通过判据", Color.DarkOrange); Log("✖ 未通过判据，输出: " + output, Color.DarkOrange); }
                    else { SetStatus(step + " 执行错误", Color.Firebrick); Log("✖ 执行错误(退出码 " + r.ExitCode + ")", Color.Firebrick); }
                    Log("", Color.Black);
                }
            }
            catch (Exception ex)
            {
                SetStatus("异常: " + ex.Message, Color.Firebrick);
                Log("异常: " + ex.Message, Color.Firebrick);
            }
        }

        private void AddNumeric(GroupBox g, string cap, NumericUpDown nud, decimal val, decimal min, decimal max, int left, int top)
        {
            var lb = new Label { Left = left, Top = top + 2, Width = 64, Text = cap };
            nud.Left = left + 66; nud.Top = top; nud.Width = 56;
            nud.Minimum = min; nud.Maximum = max; nud.Value = val; nud.DecimalPlaces = 0;
            g.Controls.Add(lb); g.Controls.Add(nud);
        }

        private Acquisition.AcquisitionSettings BuildSettings()
        {
            return new Acquisition.AcquisitionSettings
            {
                DeviceId = _deviceId.Text,
                AzimuthStepDeg = (double)_azStep.Value,
                AzimuthCount = (int)_azCount.Value,
                FramesPerAzimuth = (int)_framesPerAz.Value,
                SettleSeconds = (double)_settleSec.Value,
                MountingFrames = (int)_mountingFrames.Value,
                // 0A 板参数(T2)：来自界面，采集前二次确认
                BoardCellsX = (int)_boardCellsX.Value,
                BoardCellsY = (int)_boardCellsY.Value,
                BoardSquareMm = (double)_boardSquareMm.Value,
                IntrinsicsImageCount = (int)_intrinsicsImages.Value,
                // 台基准量(T1)：真实数据源专用
                RealAlphaBoardDeg = (double)_alphaBoard.Value,
                RealDeclinationDeg = (double)_declination.Value,
                // 数据源模式(依赖检查用)
                SimulationMode = _dataSource.SelectedIndex == 0,
                // 真实硬件连接参数
                CameraIp = _cameraIp.Text,
                CameraSaveDir = "",
                ImuNameFilter = _imuName.Text,
                // 采集元数据(固化进 0D 输入)
                MetaCameraSerial = _metaCamera.Text,
                MetaLensModel = _metaLens.Text,
                MetaBoardId = _metaBoard.Text,
                MetaHeightH_mm = (double)_metaH.Value,
                MetaTemperatureC = (double)_metaTemp.Value,
                MetaHumidityPct = (double)_metaHum.Value,
                MetaOperator = _metaOperator.Text
            };
        }

        /// <summary>供向导读取：当前数据源是否模拟(T5)。</summary>
        public bool IsSimulationSource { get { return _dataSource.SelectedIndex == 0; } }

        /// <summary>供向导读取：当前 config 路径(T5/T8)。</summary>
        public string ConfigFilePath { get { return _configPath.Text; } }

        /// <summary>供向导读取：当前采集设置(依赖检查用，只读快照)。</summary>
        public Acquisition.AcquisitionSettings BuildSettingsForWizard()
        {
            return BuildSettings();
        }

        private string AcqDir()
        {
            string root = string.IsNullOrEmpty(_deviceRoot.Text) ? AppDomain.CurrentDomain.BaseDirectory : _deviceRoot.Text;
            string dir = Path.Combine(root, "acquired");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private Acquisition.ISceneCapture MakeScene(Acquisition.AcquisitionSettings s)
        {
            if (_dataSource.SelectedIndex == 1) // 真实驱动
            {
                var k = Acquisition.ConfigLoader.LoadIntrinsics(_configPath.Text);
                if (k != null) Log(string.Format("数据源=真实：内参取自 config (fx={0:F1}, cx={1:F1})", k.Fx, k.Cx), Color.DimGray);
                else { k = s.SimIntrinsics(); Log("警告：未从 config 读到内参，暂用占位内参，请先完成 Step 0A。", Color.DarkOrange); }
                Log("相机=WiFi(CameraManager)，IMU=BWT901BLE，PnP=CharucoPnpSolver(CalibrationVision)。", Color.DimGray);
                // T1：真实源用界面录入的台基准量(不再是模拟真值)
                return new Acquisition.Real.RealSceneCapture(
                    new Acquisition.Real.WifiCameraSource(s.CameraIp, s.CameraSaveDir),
                    new Acquisition.Real.CharucoPnpSolver(s.BoardCellsX - 1, s.BoardCellsY - 1, s.BoardSquareMm),
                    new Acquisition.Real.BleImuSource(s.ImuNameFilter),
                    k,
                    s.RealAlphaBoardDeg);
            }
            return new Acquisition.SimulatedBench(s);
        }

        private Acquisition.IRotaryStage MakeStage(Acquisition.AcquisitionSettings s, Acquisition.ISceneCapture scene)
        {
            if (_dataSource.SelectedIndex == 1)
            {
                Log("旋转台串口 " + _stagePort.Text + "(可用实现)。", Color.DimGray);
                return new Acquisition.Real.RealRotaryStage(_stagePort.Text);
            }
            return (Acquisition.IRotaryStage)scene; // 模拟台同时实现两接口
        }

        private void MakeBench(Acquisition.AcquisitionSettings s, out Acquisition.IRotaryStage stage, out Acquisition.ISceneCapture scene)
        {
            scene = MakeScene(s);
            stage = MakeStage(s, scene);
        }

        // ---- 手动挪位采样 ----
        private void EnsureManual()
        {
            if (_manual == null)
            {
                var s = BuildSettings();

                // T15：真实源手动采样同样绑定台基准量——二次确认(与自动采集 RunAcquireRotation 同款)
                if (!s.SimulationMode)
                {
                    var r = MessageBox.Show(this,
                        string.Format("台基准量确认(手动挪位采样)：\r\n\r\n  α_board = {0:F1}°\r\n  D = {1:F1}° (东偏为正)\r\n\r\n将绑定本次手动 0C/0D 输入写入 JSON。\r\n录错会使 ψ_offset 与 offset_pnp 真值整体错误。确认无误？",
                            s.RealAlphaBoardDeg, s.RealDeclinationDeg),
                        "台基准二次确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) throw new InvalidOperationException("已取消：请先修正 α_board/D。");
                }

                _manual = new Acquisition.ManualAcquisition(MakeScene(s), s, m => Log(m, Color.Black));
                _manual.ApplyThresholds(LoadThresholdsSafe());   // §6.2：手动/自动两链路阈值同源
                Log("▶ 新建手动采样会话。", Color.Black);
            }
        }

        private void ManualStation()
        {
            try { EnsureManual(); _manual.CaptureStation((double)_manualAz.Value, (int)_framesPerAz.Value); SetStatus("手动站数 " + _manual.StationCount, Color.Green); }
            catch (Exception ex) { SetStatus("采集异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); }
        }

        private void ManualMounting()
        {
            try { EnsureManual(); _manual.CaptureMounting((int)_framesPerAz.Value); SetStatus("0B 累计 " + _manual.MountingFrameCount + " 帧", Color.Green); }
            catch (Exception ex) { SetStatus("采集异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); }
        }

        private void ManualSaveRotation()
        {
            if (_manual == null || _manual.StationCount == 0) { SetStatus("尚无手动站点", Color.DarkOrange); Log("请先『采集本站(0C/0D)』至少 3 站。", Color.DarkOrange); return; }
            string p0c, p0d; _manual.SaveRotation(AcqDir(), out p0c, out p0d);
            SetStatus("已生成 0C/0D(" + _manual.StationCount + " 站)", Color.Green);
            Log("✔ 0C 输入：" + p0c, Color.Green);
            Log("✔ 0D 输入：" + p0d, Color.Green);
            Log("→ 用『Step 0C』『Step 0D』选对应文件执行", Color.Green); Log("", Color.Black);
        }

        private void ManualSaveMounting()
        {
            if (_manual == null || _manual.MountingFrameCount == 0) { SetStatus("尚无 0B 帧", Color.DarkOrange); Log("请先『追加0B(静止)』。", Color.DarkOrange); return; }
            string p = _manual.SaveMounting(AcqDir());
            SetStatus("已生成 0B(" + _manual.MountingFrameCount + " 帧)", Color.Green);
            Log("✔ 0B 输入：" + p + "  → 点『Step 0B』执行", Color.Green); Log("", Color.Black);
        }

        private void ManualReset()
        {
            var old = _manual; _manual = null;
            if (old != null) old.Dispose();   // T15：真实源场景(相机/IMU)随会话重置释放
            SetStatus("手动会话已重置", Color.DimGray); Log("手动采样会话已重置。", Color.DimGray);
        }

        // ---- Step 0A 相机内参自动标定 ----
        private void Calib0AStart()
        {
            try
            {
                if (_dataSource.SelectedIndex != 1)
                {
                    SetStatus("0A 自动标定需真实数据源", Color.DarkOrange);
                    Log("0A 自动标定需在『真实(硬件驱动)』数据源下进行(需相机抓帧)。", Color.DarkOrange);
                    return;
                }
                var s = BuildSettings();
                if (_calib0A != null) { _calib0A.Dispose(); _calib0A = null; }
                _calib0A = new Acquisition.ZeroA.IntrinsicsCalibration(
                    new Acquisition.Real.WifiCameraSource(s.CameraIp, s.CameraSaveDir), s, m => Log(m, Color.Black));
                _calibN.Text = "已采集 0 张";
                SetStatus("0A 标定已开始，请逐张采集", Color.Green);
                Log(string.Format("▶ 0A 标定开始：板 {0}×{1} 方格(内角点 {2}×{3})，格距 {4:F1} mm，目标 {5} 张。",
                    s.BoardCellsX, s.BoardCellsY, s.BoardCellsX - 1, s.BoardCellsY - 1,
                    s.BoardSquareMm, s.IntrinsicsImageCount), Color.Black);
            }
            catch (Exception ex) { SetStatus("0A 启动异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); }
        }

        private void Calib0ACaptureOne()
        {
            if (_calib0A == null) { SetStatus("请先点『开始 0A 标定』", Color.DarkOrange); return; }
            try
            {
                bool ok = _calib0A.CaptureOne();
                _calibN.Text = "已采集 " + _calib0A.ImageCount + " 张";
                if (ok) Log("✔ 已收录一张(" + _calib0A.ImageCount + ")。请把板换到新的朝向/距离再采。", Color.Green);
                else Log("✖ 该张未检出完整角点：" + (_calib0A.LastMessage ?? "未知"), Color.Firebrick);
                SetStatus("0A 已采集 " + _calib0A.ImageCount + " 张", ok ? Color.Green : Color.DarkOrange);
            }
            catch (Exception ex) { SetStatus("0A 采集异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); }
        }

        private void Calib0ARun()
        {
            if (_calib0A == null) { SetStatus("请先点『开始 0A 标定』", Color.DarkOrange); return; }
            try
            {
                var s = BuildSettings();
                var th = LoadThresholdsSafe();   // §6.2：0A RMS 阈值同源
                var res = _calib0A.Calibrate();
                if (!res.Ok)
                {
                    SetStatus("0A 标定失败", Color.Firebrick);
                    Log("✖ 0A 标定失败：" + (res.Message ?? "未知"), Color.Firebrick);
                    return;
                }
                var input = Acquisition.ZeroA.IntrinsicsCalibration.ToInput(_deviceId.Text, res, th.RmsLimitPx);
                string path = Acquisition.ZeroA.IntrinsicsCalibration.Save(AcqDir(), input);
                SetStatus("0A 标定完成，RMS=" + res.ReprojRms.ToString("F3") + " px",
                    res.ReprojRms <= th.RmsLimitPx ? Color.Green : Color.DarkOrange);
                Log(string.Format("✔ 0A 标定完成：{0} 张图，重投影 RMS={1:F3} px (阈 {2:F3})",
                    res.ImageCount, res.ReprojRms, th.RmsLimitPx), Color.Green);
                Log(string.Format("  fx={0:F1} fy={1:F1} cx={2:F1} cy={3:F1} k1={4:F4} k2={5:F4}",
                    input.Intrinsics.Fx, input.Intrinsics.Fy, input.Intrinsics.Cx, input.Intrinsics.Cy,
                    input.Intrinsics.K1, input.Intrinsics.K2), Color.Black);
                Log("✔ 0A 输入：" + path + "  → 点『Step 0A』选它执行写入 config", Color.Green);
            }
            catch (Exception ex) { SetStatus("0A 标定异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); }
        }

        // ---- 连接自检 ----
        private void RunSelfTest()
        {
            Log("▶ 连接自检 ...", Color.Black);
            bool real = _dataSource.SelectedIndex == 1;

            // 1) 内参
            var k = Acquisition.ConfigLoader.LoadIntrinsics(_configPath.Text);
            if (k != null) Log(string.Format("✔ 内参已加载 (fx={0:F1}, cx={1:F1})", k.Fx, k.Cx), Color.Green);
            else Log("✖ 未找到内参(calibration_config.json)，请先完成 Step 0A。", Color.DarkOrange);

            // 2) 旋转台
            if (real)
            {
                try
                {
                    using (var st = new Acquisition.Real.RealRotaryStage(_stagePort.Text))
                        Log("✔ 旋转台串口 " + _stagePort.Text + " 打开成功，STAT=" + st.IsSettled(), Color.Green);
                }
                catch (Exception ex) { Log("✖ 旋转台 " + _stagePort.Text + "：" + ex.Message, Color.Firebrick); }
            }
            else Log("· 数据源=模拟：旋转台/相机/IMU 均为模拟。", Color.DimGray);

            // 3) 场景采集一帧(相机+PnP+IMU)
            try
            {
                var scene = MakeScene(BuildSettings());
                var f = scene.Capture(0);
                Log(string.Format("✔ 场景采集一帧成功：offsetPnp=({0:F2},{1:F2})mm, H={2:F1}mm, θ_img={3:F2}°",
                    f.OffsetPnpE_mm, f.OffsetPnpN_mm, f.H_mm, f.ThetaImgBoardDeg), Color.Green);
            }
            catch (Exception ex) { Log("✖ 场景采集：" + ex.Message, Color.Firebrick); }

            Log("自检完成。", Color.Black); Log("", Color.Black);
        }

        // ---- 打开最新出厂报告 ----
        private void OpenLatestReport()
        {
            try
            {
                string root = string.IsNullOrEmpty(_deviceRoot.Text) ? AppDomain.CurrentDomain.BaseDirectory : _deviceRoot.Text;
                string baseDir = System.IO.Path.Combine(root, "device_info");
                string id = _deviceId.Text;
                var candidates = new System.Collections.Generic.List<string>();
                string idDir = System.IO.Path.Combine(baseDir, id ?? "", "factory_verification", "output");
                if (System.IO.Directory.Exists(idDir))
                    candidates.AddRange(System.IO.Directory.GetFiles(idDir, "calibration_report_*.md"));
                // 兜底：device_info 下所有设备
                if (candidates.Count == 0 && System.IO.Directory.Exists(baseDir))
                    candidates.AddRange(System.IO.Directory.GetFiles(baseDir, "calibration_report_*.md", System.IO.SearchOption.AllDirectories));

                if (candidates.Count == 0)
                {
                    SetStatus("未找到报告", Color.DarkOrange);
                    Log("未找到出厂报告(先执行 Step 0D 生成)。查找目录: " + idDir, Color.DarkOrange);
                    return;
                }
                string latest = null; DateTime best = DateTime.MinValue;
                foreach (var f in candidates) { var t = System.IO.File.GetLastWriteTime(f); if (t > best) { best = t; latest = f; } }
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(latest) { UseShellExecute = true });
                SetStatus("已打开最新报告", Color.Green);
                Log("✔ 打开报告: " + latest, Color.Green);
            }
            catch (Exception ex) { SetStatus("打开报告失败: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); }
        }

        private void RunAcquireMounting()
        {
            Acquisition.IRotaryStage stage = null; Acquisition.ISceneCapture scene = null;
            try
            {
                var s = BuildSettings();
                MakeBench(s, out stage, out scene);
                var orch = new Acquisition.AcquisitionOrchestrator(stage, scene, m => Log(m, Color.Black));
                Log("▶ 采集 0B(静止多帧) ...", Color.Black);
                string path = orch.AcquireMounting(s, AcqDir(), LoadThresholdsSafe());
                SetStatus("0B 采集完成", Color.Green);
                Log("✔ 0B 输入已生成：" + path + "  → 点『Step 0B』选它执行", Color.Green);
                Log("", Color.Black);
            }
            catch (Exception ex) { SetStatus("采集异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); Log("", Color.Black); }
            finally { DisposeBench(scene, stage); }   // T15：真实源串口/相机/IMU 必须释放
        }

        private void RunAcquireRotation()
        {
            Acquisition.IRotaryStage stage = null; Acquisition.ISceneCapture scene = null;
            try
            {
                var s = BuildSettings();

                // T1 二次确认：台基准量绑定本次 0C/0D 输入(真实源)
                if (!s.SimulationMode)
                {
                    var r = MessageBox.Show(this,
                        string.Format("台基准量确认：\r\n\r\n  α_board = {0:F1}°\r\n  D = {1:F1}° (东偏为正)\r\n\r\n将绑定本次 0C/0D 采集写入输入 JSON。\r\n录错会使 ψ_offset 与 offset_pnp 真值整体错误。确认无误？",
                            s.RealAlphaBoardDeg, s.RealDeclinationDeg),
                        "台基准二次确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) { SetStatus("已取消 0C/0D 采集", Color.DimGray); return; }
                }

                MakeBench(s, out stage, out scene);
                var orch = new Acquisition.AcquisitionOrchestrator(stage, scene, m => Log(m, Color.Black));
                Log("▶ 采集 0C/0D(多方位 step-and-stare) ...", Color.Black);
                string p0c, p0d;
                orch.AcquireRotation(s, AcqDir(), out p0c, out p0d, LoadThresholdsSafe());
                SetStatus("0C/0D 采集完成", Color.Green);
                Log("✔ 0C 输入：" + p0c, Color.Green);
                Log("✔ 0D 输入：" + p0d, Color.Green);
                Log("→ 依次点『Step 0C』『Step 0D』选对应文件执行，或用『向导 0C』『向导 0D』", Color.Green);
                Log("", Color.Black);
            }
            catch (Exception ex) { SetStatus("采集异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); Log("", Color.Black); }
            finally { DisposeBench(scene, stage); }   // T15：真实源串口/相机/IMU 必须释放
        }

        /// <summary>释放真实硬件对象(模拟台无资源，跳过)。</summary>
        private static void DisposeBench(Acquisition.ISceneCapture scene, Acquisition.IRotaryStage stage)
        {
            if (scene is IDisposable dScene) dScene.Dispose();
            if (stage is IDisposable dStage && !ReferenceEquals(scene, stage)) dStage.Dispose();
        }

        private void SetStatus(string text, Color c) { _status.Text = text; _status.ForeColor = c; }

        private void Log(string text, Color c)
        {
            _log.SelectionStart = _log.TextLength;
            _log.SelectionColor = c;
            _log.AppendText(text + Environment.NewLine);
            _log.SelectionColor = _log.ForeColor;
            _log.ScrollToCaret();
        }
    }
}
