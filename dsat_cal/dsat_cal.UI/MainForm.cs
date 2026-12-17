using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace dsat_cal.UI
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
        private readonly TextBox _cameraIp = new TextBox();
        private readonly TextBox _imuName = new TextBox();
        // 台基准量(真实数据源使用，T1)
        private readonly NumericUpDown _alphaBoard = new NumericUpDown();
        private readonly NumericUpDown _declination = new NumericUpDown();
        private readonly NumericUpDown _scaleMmPerPixel = new NumericUpDown();   // 角标反推尺度(真实源 0D 解算用)
        // 0A 板参数(T2)
        private readonly NumericUpDown _boardCellsX = new NumericUpDown();
        private readonly NumericUpDown _boardCellsY = new NumericUpDown();
        private readonly NumericUpDown _boardSquareMm = new NumericUpDown();
        private readonly NumericUpDown _boardMarkerMm = new NumericUpDown();
        private readonly NumericUpDown _intrinsicsImages = new NumericUpDown();
        private readonly NumericUpDown _mountingFrames = new NumericUpDown();
        // 采集元数据(固化进 0D 输入)
        private readonly TextBox _metaCamera = new TextBox();
        private readonly TextBox _metaLens = new TextBox();
        private readonly TextBox _metaBoard = new TextBox();
        private readonly NumericUpDown _metaCross = new NumericUpDown();
        private readonly NumericUpDown _metaCrossArm = new NumericUpDown();
        private readonly NumericUpDown _metaTemp = new NumericUpDown();
        private readonly NumericUpDown _metaHum = new NumericUpDown();
        private readonly TextBox _metaOperator = new TextBox();
        private readonly NumericUpDown _manualAz = new NumericUpDown();
        private Acquisition.ManualAcquisition _manual;
        private Acquisition.ZeroA.IntrinsicsCalibration _calib0A;
        private readonly Label _calibN = new Label();

        // ── 统一界面：两栏布局 ──
        private readonly Panel _leftPanel = new Panel();          // 第一栏：输入信息(滚动)
        private readonly Panel _rightPanel = new Panel();         // 第二栏：分步计算
        private readonly Panel _stepStrip = new Panel();          // 流程总览 0A→0B→0C→0D
        private readonly Panel[] _stepLights = new Panel[4];      // 各步状态灯
        private readonly Label[] _stepTitles = new Label[4];      // 各步名称
        private readonly Panel _stepHost = new Panel();           // 直接操作：四步操作面板容器
        private readonly Panel[] _stepPanels = new Panel[4];      // 0A/0B/0C/0D 操作面板
        private readonly Label[] _stepResults = new Label[4];     // 各步结果摘要
        private readonly Panel _wizardHost = new Panel();         // 向导引导：四向导按钮容器
        private readonly RadioButton _modeDirect = new RadioButton();
        private readonly RadioButton _modeWizard = new RadioButton();
        private int _curStep = 0;                                  // 当前选中步骤(0=0A..3=0D)
        private readonly TextBox[] _stepInputs = new TextBox[4];   // 各步输入JSON文本框
        private readonly TextBox[] _stepOutputs = new TextBox[4];  // 各步输出JSON文本框
        private readonly TextBox _thrSummary = new TextBox();      // 约束指标摘要(左栏G7，多行可读)
        private readonly TextBox _wizThrSummary = new TextBox();   // 约束指标摘要(向导引导首行，多行可读)

        public MainForm()
        {
            Text = "数字对中仪 出厂校准工装 V1.0";
            Width = 1180;
            // 高度按屏幕工作区自适应：左栏内容超出时靠左栏滚动，不撑破窗口
            Height = Math.Min(1310, Screen.PrimaryScreen.WorkingArea.Height);
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9f);
            BuildUi();
            AutoDetectPaths();
            Acquisition.ConfigLoader.ConfigPath = _configPath.Text;
            _configPath.TextChanged += (s, e) =>
            {
                Acquisition.ConfigLoader.ConfigPath = _configPath.Text;
                RefreshStepLights();
            };
            RefreshStepLights();
            // UI 退出时强杀引擎子进程：遗留子进程会锁住安装目录文件，导致卸载失败
            FormClosing += (s, e) => EngineRunner.KillAll();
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
                RefreshThresholdSummary();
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
            // 底部：状态条 + 全宽日志
            _status.Text = "就绪"; _status.ForeColor = Color.DimGray;
            _log.ReadOnly = true; _log.BackColor = Color.White; _log.Font = new Font("Consolas", 9f);

            // 两栏：左输入信息(滚动) / 右分步计算
            _leftPanel.AutoScroll = true;

            BuildLeftColumn();
            BuildRightColumn();

            Controls.Add(_leftPanel);
            Controls.Add(_rightPanel);
            Controls.Add(_status);
            Controls.Add(_log);
        }

        /// <summary>
        /// 按窗口真实客户区重排三区(左栏 / 右栏 / 底部日志)。
        /// <para>必须等句柄创建后才有真实 ClientSize：构造函数里 ClientSize 仍是默认 200x100，
        /// 直接拿来算布局会把左栏压成几十像素高，内容被裁掉。</para>
        /// </summary>
        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            ApplyLayout();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (IsHandleCreated) ApplyLayout();
        }

        /// <summary>按当前客户区尺寸重排两栏与日志区高度。</summary>
        private void ApplyLayout()
        {
            const int leftW = 519, rightX = 525, rightW = 650;
            int clientW = ClientSize.Width;
            int clientH = ClientSize.Height;

            // 底部日志区：固定占用底部(最少 120px，最多 220px)；其余全给上面两栏
            // 左栏 7 个分组约需 800px 高，日志区不宜挤占过多，否则左栏要靠滚动才能看全
            int logHeight = Math.Max(120, Math.Min(220, clientH / 7));
            int logTop = clientH - logHeight;
            int upperH = Math.Max(300, logTop - 26);

            _status.Bounds = new Rectangle(0, logTop - 24, clientW, 22);
            _log.Bounds = new Rectangle(0, logTop, clientW, logHeight);

            _leftPanel.Bounds = new Rectangle(0, 0, leftW, upperH);
            _rightPanel.Bounds = new Rectangle(rightX, 0, Math.Max(400, clientW - rightX), upperH);

            LayoutRightColumn();
        }

        /// <summary>重排右栏内容区高度(直接操作 / 向导引导两种模式各自的内容区起点不同)。</summary>
        private void LayoutRightColumn()
        {
            if (_stepHost == null || _wizardHost == null) return;
            bool direct = _stepHost.Visible;
            int hostTop = direct ? 88 : 34;
            int hostH = Math.Max(400, _rightPanel.Height - hostTop);
            _stepHost.Bounds = new Rectangle(0, hostTop, _rightPanel.Width, hostH);
            _wizardHost.Bounds = new Rectangle(0, hostTop, _rightPanel.Width, hostH);
            foreach (var sp in _stepPanels)
            {
                if (sp != null) sp.Bounds = new Rectangle(0, 0, _rightPanel.Width, hostH);
            }
        }

        // ── 第一栏：用户输入信息(7 分组) ──
        private void BuildLeftColumn()
        {
            const int x = 6, w = 500;
            int y = 8;

            // G1 设备与路径（配置文件 calibration_config.json 为最终产出：由设备根目录自动派生，
            // 右侧 0A→0D 全部通过后由引擎写入，不在输入区手工指定）
            var g1 = new GroupBox { Text = "设备与路径", Left = x, Top = y, Width = w, Height = 104 };
            int yy = 22;
            AddLabeled(g1, "设备编号", _deviceId, 12, ref yy, "AT1");
            AddLabeled(g1, "设备根目录", _deviceRoot, 12, ref yy, "");
            AddBrowseFolder(g1, _deviceRoot);
            AddLabeled(g1, "校准引擎", _enginePath, 12, ref yy, "");
            AddBrowseFile(g1, _enginePath, "可执行程序|*.exe");
            _leftPanel.Controls.Add(g1);
            y += g1.Height + 4;

            // G2 数据源与硬件
            var g2 = new GroupBox { Text = "数据源与硬件", Left = x, Top = y, Width = w, Height = 106 };
            LayoutTextField(g2, "数据源", _dataSource, 12, 20, 130);
            _dataSource.DropDownStyle = ComboBoxStyle.DropDownList;
            _dataSource.Items.AddRange(new object[] { "模拟(无硬件)", "真实(硬件驱动)" });
            _dataSource.SelectedIndex = 0;
            LayoutTextField(g2, "相机IP", _cameraIp, 12, 48, 110);
            _cameraIp.Text = "192.168.0.38";
            LayoutTextField(g2, "IMU名称", _imuName, 232, 48, 100);
            _imuName.Text = "WT901BLE68";
            var bSelfTest = new Button { Text = "连接自检", Left = 390, Top = 46, Width = 90, Height = 26 };
            bSelfTest.Click += (s, e) => RunSelfTest();
            var tip2 = new Label { Left = 12, Top = 78, Width = w - 24, Height = 24,
                Text = "0A 自动标定需『真实(硬件驱动)』数据源；模拟源用于流程演练。" };
            tip2.ForeColor = Color.DimGray;
            g2.Controls.Add(bSelfTest); g2.Controls.Add(tip2);
            _leftPanel.Controls.Add(g2);
            y += g2.Height + 4;

            // G3 采集编排
            var g3 = new GroupBox { Text = "采集编排", Left = x, Top = y, Width = w, Height = 128 };
            // 列宽 160：每行放 2~3 个字段(标签+框约 100px)，行高 26 避免上下行压叠
            LayoutFields(g3, 20, 12, w - 24, 160, 26,
                new object[] { "方位间隔°", _azStep, 45m, 5m, 90m, 0 },
                new object[] { "方位数", _azCount, 8m, 3m, 24m, 0 },
                new object[] { "每方位帧数", _framesPerAz, 25m, 1m, 200m, 0 },
                new object[] { "稳定秒", _settleSec, 1m, 0m, 60m, 0 },
                new object[] { "0B静止帧数", _mountingFrames, 20m, 5m, 200m, 0 });
            var bMount = new Button { Text = "采集 0B(静止)", Left = 12, Top = 74, Width = 120, Height = 26 };
            bMount.Click += (s, e) => RunAcquireMounting();
            var bRot = new Button { Text = "采集 0C/0D(多方位)", Left = 142, Top = 74, Width = 140, Height = 26 };
            bRot.Click += (s, e) => RunAcquireRotation();
            // 提示行独占一行(排在按钮下方)，避免与按钮压叠
            var tip3 = new Label { Left = 12, Top = 104, Width = w - 24, Height = 20,
                Text = "方位间隔/方位数决定 0C/0D 采样网格；每方位帧数用于去噪平均。" };
            tip3.ForeColor = Color.DimGray;
            g3.Controls.Add(bMount); g3.Controls.Add(bRot); g3.Controls.Add(tip3);
            _leftPanel.Controls.Add(g3);
            y += g3.Height + 4;

            // G4 台基准量(T1)
            var g4 = new GroupBox { Text = "台基准量(真实数据源必填)", Left = x, Top = y, Width = w, Height = 96 };
            LayoutFields(g4, 20, 12, w - 24, 200, 26,
                new object[] { "α板方位°", _alphaBoard, 0m, 0m, 360m, 1 },
                new object[] { "磁偏角D°", _declination, 0m, -30m, 30m, 1 },
                new object[] { "角标尺度mm/px", _scaleMmPerPixel, 0m, 0m, 10m, 3 });
            var tip4 = new Label { Left = 12, Top = 66, Width = w - 24, Height = 20,
                Text = "α 按台基准证书(0~360°)，D 东偏为正；采集前二次确认。角标尺度 = 角标点距mm ÷ 角标像素间距(对点方案 0D 解算必填)。" };
            tip4.ForeColor = Color.DimGray;
            g4.Controls.Add(tip4);
            _leftPanel.Controls.Add(g4);
            y += g4.Height + 4;

            // G5 0A 靶标板参数(T2)
            var g5 = new GroupBox { Text = "0A 靶标板参数(须与实物一致)", Left = x, Top = y, Width = w, Height = 128 };
            LayoutFields(g5, 20, 12, w - 24, 160, 26,
                new object[] { "板列数", _boardCellsX, 14m, 2m, 30m, 0 },
                new object[] { "板行数", _boardCellsY, 9m, 2m, 30m, 0 },
                new object[] { "格距mm", _boardSquareMm, 20.0m, 1m, 100m, 1 },
                new object[] { "markermm", _boardMarkerMm, 15.0m, 1m, 60m, 1 },
                new object[] { "目标张数", _intrinsicsImages, 15m, 8m, 60m, 0 });
            // 提示行单独占一行(排在字段行之下)，避免与第 5 个数值框压叠
            var tip5 = new Label { Left = 12, Top = 104, Width = w - 24, Height = 20,
                Text = "ChArUco 板：白底+黑格内嵌 ArUco marker，棋盘错位排列；录错则内参全错。" };
            tip5.ForeColor = Color.DimGray;
            g5.Controls.Add(tip5);
            _leftPanel.Controls.Add(g5);
            y += g5.Height + 4;

            // G6 采集元数据
            var g6 = new GroupBox { Text = "采集元数据(固化进 0D 输入，留痕不参与解算)", Left = x, Top = y, Width = w, Height = 122 };
            // 标签宽度按实际字体测量后紧贴输入框，杜绝右侧输入框压住标题尾部
            LayoutTextField(g6, "相机序列号", _metaCamera, 12, 18, 140);
            LayoutTextField(g6, "镜头型号", _metaLens, 250, 18, 150);
            LayoutTextField(g6, "板编号", _metaBoard, 12, 46, 140);
            LayoutTextField(g6, "操作员", _metaOperator, 250, 46, 150);
            LayoutTextField(g6, "角标点距mm", _metaCross, 12, 72, 66);
            _metaCross.Minimum = 0; _metaCross.Maximum = 1000; _metaCross.DecimalPlaces = 3; _metaCross.Value = 40m;
            LayoutTextField(g6, "十字长宽mm", _metaCrossArm, 12, 98, 66);
            _metaCrossArm.Minimum = 0; _metaCrossArm.Maximum = 100; _metaCrossArm.DecimalPlaces = 1; _metaCrossArm.Value = 6m;
            LayoutTextField(g6, "温度°C", _metaTemp, 180, 72, 66);
            _metaTemp.Minimum = -50; _metaTemp.Maximum = 60; _metaTemp.DecimalPlaces = 1;
            LayoutTextField(g6, "湿度%", _metaHum, 348, 72, 66);
            _metaHum.Minimum = 0; _metaHum.Maximum = 100; _metaHum.DecimalPlaces = 1;
            _leftPanel.Controls.Add(g6);
            y += g6.Height + 4;

            // G7 约束指标
            var g7 = new GroupBox { Text = "约束指标(标定放行判据)", Left = x, Top = y, Width = w, Height = 138 };
            // 摘要共 5 行(每行约 16px)，高度取 88px 避免末行被裁切
            _thrSummary.Left = 12; _thrSummary.Top = 18; _thrSummary.Width = w - 24; _thrSummary.Height = 88;
            _thrSummary.Multiline = true; _thrSummary.ReadOnly = true;
            _thrSummary.WordWrap = true;
            _thrSummary.BorderStyle = BorderStyle.FixedSingle; _thrSummary.BackColor = Color.White;
            _thrSummary.ScrollBars = ScrollBars.None;   // 内容已按行排好，无需滚动
            var bThr = new Button { Text = "约束指标…", Left = 12, Top = 110, Width = 110, Height = 24 };
            bThr.Click += (s, e) => RunThresholds();
            var bSup = new Button { Text = "报告补充信息…", Left = 132, Top = 110, Width = 120, Height = 24 };
            bSup.Click += (s, e) => RunSupplement();
            var bOpen = new Button { Text = "打开最新报告", Left = 262, Top = 110, Width = 120, Height = 24 };
            bOpen.Click += (s, e) => OpenLatestReport();
            g7.Controls.Add(_thrSummary); g7.Controls.Add(bThr); g7.Controls.Add(bSup); g7.Controls.Add(bOpen);
            _leftPanel.Controls.Add(g7);

            RefreshThresholdSummary();
        }

        // ── 第二栏：模式切换(第一排) + 步骤卡(第二排) + 内容区(第三排) ──
        private void BuildRightColumn()
        {
            // 第一排：模式切换(直接操作 / 向导引导，互斥选框)
            var modeBar = new Panel { Left = 0, Top = 0, Width = 650, Height = 30 };
            _modeDirect.Text = "直接操作"; _modeDirect.Left = 8; _modeDirect.Top = 4; _modeDirect.Width = 90; _modeDirect.Checked = true;
            _modeWizard.Text = "向导引导"; _modeWizard.Left = 100; _modeWizard.Top = 4; _modeWizard.Width = 90;
            _modeDirect.CheckedChanged += (s, e) => { if (_modeDirect.Checked) ShowMode(true); };
            _modeWizard.CheckedChanged += (s, e) => { if (_modeWizard.Checked) ShowMode(false); };
            modeBar.Controls.Add(_modeDirect); modeBar.Controls.Add(_modeWizard);
            _rightPanel.Controls.Add(modeBar);

            // 第二排：流程总览 0A→0B→0C→0D 步骤卡(仅『直接操作』模式可见——向导逐窗引导，无需手动切步)
            BuildStepStrip();

            // 第三排：内容区(直接操作四步面板 / 向导引导面板)
            for (int i = 0; i < 4; i++)
            {
                BuildStepPanel(i);
                _stepPanels[i].Visible = (i == 0);
                _stepHost.Controls.Add(_stepPanels[i]);
            }
            _rightPanel.Controls.Add(_stepHost);

            _wizardHost.Visible = false;
            BuildWizardHost();
            _rightPanel.Controls.Add(_wizardHost);

            ShowMode(true);
        }

        /// <summary>载入模拟样例输入(无实物演练用)：从程序目录 samples\SIM_DEV\input 下找 0X_input.json。</summary>
        private void LoadSample(string step, int idx)
        {
            try
            {
                string file = Path.Combine(SamplesDir(), step + "_input.json");
                if (!File.Exists(file))
                {
                    SetStatus("未找到模拟样例", Color.DarkOrange);
                    Log("未找到模拟样例：" + file + "（样例随安装包分发于程序目录 samples\\SIM_DEV\\input\\）", Color.DarkOrange);
                    return;
                }
                _stepInputs[idx].Text = file;
                _stepOutputs[idx].Text = "";
                _stepResults[idx].Text = "已载入样例"; _stepResults[idx].ForeColor = Color.DimGray;
                SetStatus(step + " 已载入模拟样例", Color.Green);
                Log("✔ 已载入模拟样例：" + file, Color.Green);
                Log("  点『执行 " + step + "』即可用该输入跑通本步(无需实物)。", Color.DimGray);
            }
            catch (Exception ex) { SetStatus("载入样例异常: " + ex.Message, Color.Firebrick); Log("异常: " + ex.Message, Color.Firebrick); }
        }

        /// <summary>模拟样例目录：程序目录 samples\SIM_DEV\input（随安装包分发）。</summary>
        private static string SamplesDir()
        {
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "samples", "SIM_DEV", "input");
        }

        /// <summary>流程总览：0A→0B→0C→0D 状态灯，点击切换当前步骤。</summary>
        private void BuildStepStrip()
        {
            _stepStrip.Bounds = new Rectangle(0, 34, 650, 48);
            var names = new[] { "0A 相机内参", "0B 天底点标定", "0C 航向", "0D 综合验证" };
            int cw = 152;
            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                // 点击事件必须同时绑到卡片与卡片内的子控件：WinForms 中点击子控件不会冒泡到父容器，
                // 只绑 card 会导致点到状态灯/文字时无响应。
                EventHandler onClick = (s, e) => SelectStep(idx);

                var card = new Panel { Left = 4 + i * (cw + 4), Top = 4, Width = cw, Height = 40,
                    BackColor = Color.White, BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand };
                _stepLights[i] = new Panel { Left = 8, Top = 13, Width = 14, Height = 14,
                    BackColor = Color.DimGray, BorderStyle = BorderStyle.FixedSingle, Cursor = Cursors.Hand };
                _stepTitles[i] = new Label { Left = 28, Top = 11, Width = cw - 34, Height = 20, Text = names[i],
                    Cursor = Cursors.Hand };
                card.Controls.Add(_stepLights[i]);
                card.Controls.Add(_stepTitles[i]);
                card.Click += onClick;
                _stepLights[i].Click += onClick;
                _stepTitles[i].Click += onClick;
                _stepStrip.Controls.Add(card);
            }
            _rightPanel.Controls.Add(_stepStrip);
        }

        /// <summary>单步操作面板：采集(生成输入JSON) → 执行(引擎) → 结果。</summary>
        private void BuildStepPanel(int i)
        {
            string step = new[] { "0A", "0B", "0C", "0D" }[i];
            string title = new[] { "Step 0A 相机内参", "Step 0B 天底点标定", "Step 0C 航向", "Step 0D 综合验证" }[i];
            var p = new Panel { Width = 650, Height = 786 };
            _stepPanels[i] = p;

            var g = new GroupBox { Text = title, Left = 0, Top = 0, Width = 650, Height = 786 };

            // 采集区
            var acq = new GroupBox { Text = "采集(生成输入 JSON)", Left = 12, Top = 28, Width = 626, Height = 150 };
            if (i == 0)
            {
                var bStart = new Button { Text = "开始 0A 标定", Left = 16, Top = 24, Width = 120, Height = 28 };
                bStart.Click += (s, e) => Calib0AStart();
                var bOne = new Button { Text = "采集一张", Left = 146, Top = 24, Width = 90, Height = 28 };
                bOne.Click += (s, e) => Calib0ACaptureOne();
                var bCalibRun = new Button { Text = "执行标定并写 0A_input", Left = 246, Top = 24, Width = 170, Height = 28 };
                bCalibRun.Click += (s, e) => Calib0ARun();
                _calibN.Left = 426; _calibN.Top = 28; _calibN.Width = 190; _calibN.Text = "已采集 0 张";
                var tip = new Label { Left = 16, Top = 66, Width = 590, Height = 70,
                    Text = "棋盘格多姿态逐张采集(本进程内 Zhang 标定)；板参数见左栏 G5。\r\n采集够后点『执行标定并写 0A_input』生成输入 JSON，再点下方『执行 0A』写入 config。" };
                tip.ForeColor = Color.DimGray;
                acq.Controls.Add(bStart); acq.Controls.Add(bOne);
                acq.Controls.Add(bCalibRun); acq.Controls.Add(_calibN); acq.Controls.Add(tip);
            }
            else if (i == 1)
            {
                var bMount = new Button { Text = "采集 0B(铅垂线)", Left = 16, Top = 24, Width = 130, Height = 28 };
                bMount.Click += (s, e) => RunAcquireMounting();
                var tip = new Label { Left = 16, Top = 66, Width = 590, Height = 70,
                    Text = "铅垂线会话(0B)：设备铅垂悬挂、铅垂线成像于天底点，固定姿态采帧(不转方向——天底点像素与方位角无关)。\r\n写入 config 的主要是天底点坐标均值(现场算法替代主点)，δ 安装角由像素换算一并写入。" };
                tip.ForeColor = Color.DimGray;
                acq.Controls.Add(bMount); acq.Controls.Add(tip);
            }
            else if (i == 2)
            {
                var bRot = new Button { Text = "采集 0C/0D(多方位)", Left = 16, Top = 24, Width = 150, Height = 28 };
                bRot.Click += (s, e) => RunAcquireRotation();
                var lbAz = new Label { Left = 176, Top = 28, Width = 70, Text = "名义方位°" };
                _manualAz.Left = 250; _manualAz.Top = 24; _manualAz.Width = 60;
                _manualAz.Minimum = 0; _manualAz.Maximum = 360; _manualAz.Value = 0; _manualAz.Increment = 45;
                var bStation = new Button { Text = "采集本站", Left = 318, Top = 24, Width = 90, Height = 28 };
                bStation.Click += (s, e) => ManualStation();
                var bGen = new Button { Text = "生成0C/0D", Left = 416, Top = 24, Width = 100, Height = 28 };
                bGen.Click += (s, e) => ManualSaveRotation();
                var bReset = new Button { Text = "重置会话", Left = 526, Top = 24, Width = 90, Height = 28 };
                bReset.Click += (s, e) => ManualReset();
                var tip = new Label { Left = 16, Top = 66, Width = 590, Height = 70,
                    Text = "自动：旋转台按左栏 G3 网格 step-and-stare；手动：无法电动转台时人工转/挪到各位置，改『名义方位』逐站采集(大致 8 个方向：0/45/90/135/180/225/270/315°，每次转多少度无法精确确定，各方向都转一下即可)。\r\n生成 0C 输入 JSON 后点下方『执行 0C』解算航向偏置并写入 config。" };
                tip.ForeColor = Color.DimGray;
                acq.Controls.Add(bRot); acq.Controls.Add(lbAz); acq.Controls.Add(_manualAz);
                acq.Controls.Add(bStation); acq.Controls.Add(bGen); acq.Controls.Add(bReset); acq.Controls.Add(tip);
            }
            else
            {
                var bOpen = new Button { Text = "打开最新报告", Left = 16, Top = 24, Width = 130, Height = 28 };
                bOpen.Click += (s, e) => OpenLatestReport();
                var tip = new Label { Left = 16, Top = 66, Width = 590, Height = 70,
                    Text = "0D 无独立采集：复用 0C 同批多方位数据做综合验证(σ_rot 旋转一致性 + 外部真值绝对偏差，外部真值必选)。\r\n确认 0A/0B/0C 已写入 config 后，选择 0D 输入 JSON 执行，生成放行结果与出厂报告。" };
                tip.ForeColor = Color.DimGray;
                acq.Controls.Add(bOpen); acq.Controls.Add(tip);
            }

            // 执行区
            var run = new GroupBox { Text = "执行(引擎 " + step + ")", Left = 12, Top = 186, Width = 626, Height = 200 };
            var lbIn = new Label { Left = 12, Top = 32, Width = 84, Text = "输入JSON" };
            _stepInputs[i] = new TextBox { Left = 100, Top = 30, Width = 440, Height = 24 };
            var bPick = new Button { Text = "浏览…", Left = 548, Top = 28, Width = 60, Height = 26 };
            bPick.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "JSON|*.json", Title = "选择 " + step + " 输入 JSON" })
                {
                    if (d.ShowDialog() == DialogResult.OK) _stepInputs[i].Text = d.FileName;
                }
            };
            var bSim = new Button { Text = "载入模拟样例", Left = 100, Top = 96, Width = 110, Height = 26 };
            bSim.Click += (s, e) => LoadSample(step, i);
            var bRun = new Button { Text = "执行 " + step, Left = 220, Top = 62, Width = 110, Height = 28 };
            bRun.Click += (s, e) => RunStep(step, _stepInputs[i].Text.Trim());
            _stepResults[i] = new Label { Left = 340, Top = 66, Width = 280, Height = 22, Text = "待执行" };
            _stepResults[i].ForeColor = Color.DimGray;
            var lbOut = new Label { Left = 12, Top = 132, Width = 84, Text = "输出JSON" };
            _stepOutputs[i] = new TextBox { Left = 100, Top = 130, Width = 508, Height = 24, ReadOnly = true };
            var tipRun = new Label { Left = 12, Top = 166, Width = 600, Height = 30,
                Text = "0A/0B/0C 合格后写入 calibration_config.json；0D 生成放行结果并自动产出报告。" };
            tipRun.ForeColor = Color.DimGray;
            run.Controls.Add(lbIn); run.Controls.Add(_stepInputs[i]); run.Controls.Add(bPick);
            run.Controls.Add(bSim);
            run.Controls.Add(bRun); run.Controls.Add(_stepResults[i]);
            run.Controls.Add(lbOut); run.Controls.Add(_stepOutputs[i]);
            run.Controls.Add(tipRun);

            g.Controls.Add(acq); g.Controls.Add(run);
            p.Controls.Add(g);
        }

        /// <summary>向导引导面板：四步向导 + 报告补充 + 约束指标。</summary>
        private void BuildWizardHost()
        {
            // 第 1 行：约束指标(放行门，必须在标定前定稿，单独列出并置顶)
            var gThr = new GroupBox { Text = "① 约束指标(放行判据，标定前须定稿)", Left = 12, Top = 8, Width = 626, Height = 136 };
            // 摘要 5 行 + 录入状态 1 行 ≈ 100px，高度取 104px 避免末行被裁切
            _wizThrSummary.Left = 14; _wizThrSummary.Top = 22; _wizThrSummary.Width = 430; _wizThrSummary.Height = 104;
            _wizThrSummary.Multiline = true; _wizThrSummary.ReadOnly = true; _wizThrSummary.WordWrap = true;
            _wizThrSummary.BorderStyle = BorderStyle.FixedSingle; _wizThrSummary.BackColor = Color.White;
            _wizThrSummary.ScrollBars = ScrollBars.None;
            var bThr = new Button { Text = "录入/修改约束指标…", Left = 452, Top = 22, Width = 158, Height = 28 };
            bThr.Click += (s, e) => { RunThresholds(); RefreshWizardThresholdSummary(); };
            var lbThrNote = new Label { Left = 452, Top = 56, Width = 160, Height = 48, ForeColor = Color.DimGray,
                Text = "未录入时按规范默认值(R=1mm)执行。" };
            gThr.Controls.Add(_wizThrSummary); gThr.Controls.Add(bThr); gThr.Controls.Add(lbThrNote);
            _wizardHost.Controls.Add(gThr);

            // 第 2 行：四个步骤向导
            var gSteps = new GroupBox { Text = "② 分步向导(前置检查→交互录入→采集→结果确认→写 config)", Left = 12, Top = 152, Width = 626, Height = 130 };
            var bW0A = new Button { Text = "向导 0A 相机内参", Left = 16, Top = 26, Width = 140, Height = 32 };
            var bW0B = new Button { Text = "向导 0B 天底点标定", Left = 166, Top = 26, Width = 140, Height = 32 };
            var bW0C = new Button { Text = "向导 0C 航向", Left = 316, Top = 26, Width = 140, Height = 32 };
            var bW0D = new Button { Text = "向导 0D 综合验证", Left = 466, Top = 26, Width = 146, Height = 32 };
            var bSup = new Button { Text = "报告补充信息…", Left = 16, Top = 68, Width = 140, Height = 30 };
            var bOpen = new Button { Text = "打开最新报告", Left = 166, Top = 68, Width = 140, Height = 30 };
            var bSimAll = new Button { Text = "载入模拟样例(无实物演练)", Left = 316, Top = 68, Width = 200, Height = 30 };
            bW0A.Click += (s, e) => RunWizard0A();
            bW0B.Click += (s, e) => RunWizard0B();
            bW0C.Click += (s, e) => RunWizard0C();
            bW0D.Click += (s, e) => RunWizard0D();
            bSup.Click += (s, e) => RunSupplement();
            bOpen.Click += (s, e) => OpenLatestReport();
            bSimAll.Click += (s, e) =>
            {
                ShowMode(true);
                LoadSample("0A", 0); LoadSample("0B", 1); LoadSample("0C", 2); LoadSample("0D", 3);
                Log("→ 切到『直接操作』，按 0A→0B→0C→0D 依次点『执行 0X』即可完成全流程模拟校准。", Color.Green);
            };
            gSteps.Controls.AddRange(new Control[] { bW0A, bW0B, bW0C, bW0D, bSup, bOpen, bSimAll });

            // 第 3 行：推荐流程说明
            var gGuide = new GroupBox { Text = "推荐执行顺序", Left = 12, Top = 290, Width = 626, Height = 484 };
            var tip = new Label { Left = 16, Top = 24, Width = 594, Height = 450,
                Text = "1. 约束指标：先录入放行判据阈值(标定开始前定稿；未录入按规范默认 R=1mm 执行)。\r\n" +
                       "2. 向导 0A：板参数录入→逐张采集→Zhang 标定→结果确认→写内参。\r\n" +
                       "3. 向导 0B：前置检查→静止多帧采集→解算安装角→结果确认→写 config。\r\n" +
                       "4. 向导 0C：前置检查→多方位采集→解算航向偏置 ψ_offset→结果确认→写 config。\r\n" +
                       "5. 向导 0D：前置检查→综合验证→放行判定→生成出厂报告。\r\n" +
                       "6. 报告补充信息：补录证书号/环境/操作员等留痕项(随报告固化)。\r\n\r\n" +
                       "每一步向导内部完成前置检查、交互录入、采集与结果确认；\r\n" +
                       "也可用『直接操作』模式手动分步执行(见上方模式切换)。\r\n\r\n" +
                       "提示：各向导的第 1 步均会显示『当前生效阈值』，\r\n" +
                       "若与本次要求不符，回到第 ① 行修改后重新开始该步向导。" };
            tip.ForeColor = Color.DimGray;
            gGuide.Controls.Add(tip);
            _wizardHost.Controls.Add(gSteps);
            _wizardHost.Controls.Add(gGuide);

            RefreshWizardThresholdSummary();
        }

        /// <summary>刷新向导模式的约束指标摘要，并提示是否尚未录入。</summary>
        private void RefreshWizardThresholdSummary()
        {
            if (_wizThrSummary == null) return;
            try
            {
                var t = LoadThresholdsSafe();
                string path = Acquisition.ConfigLoader.ThresholdsPathFor(_configPath.Text);
                bool exists = File.Exists(path);
                _wizThrSummary.Text = t.Summary() + "\r\n" + (exists
                    ? "✔ 已录入(" + System.IO.Path.GetFileName(path) + ")"
                    : "⚠ 尚未录入，将按规范默认值执行");
                _wizThrSummary.ForeColor = exists ? Color.Black : Color.DarkOrange;
            }
            catch { _wizThrSummary.Text = "(指标文件异常，请检查)"; _wizThrSummary.ForeColor = Color.Firebrick; }
        }

        /// <summary>切换直接操作 / 向导引导两种模式。</summary>
        private void ShowMode(bool direct)
        {
            _stepHost.Visible = direct;
            _wizardHost.Visible = !direct;
            // 步骤卡仅属『直接操作』：向导逐窗引导，不需手动切步，隐藏避免混淆
            _stepStrip.Visible = direct;
            // 内容区按当前模式重新定位：向导模式上移填满步骤卡让出的空间
            LayoutRightColumn();
            if (!direct) RefreshWizardThresholdSummary();   // 向导首行展示生效判据与录入状态
        }

        /// <summary>选中某一步：显示对应操作面板并刷新流程总览高亮。</summary>
        private void SelectStep(int i)
        {
            _curStep = i;
            for (int k = 0; k < 4; k++) _stepPanels[k].Visible = (k == i);
            for (int k = 0; k < _stepStrip.Controls.Count; k++)
            {
                var card = (Panel)_stepStrip.Controls[k];
                card.BackColor = (k == i) ? Color.LightSteelBlue : Color.White;
            }
        }

        /// <summary>刷新流程总览状态灯：0A/0B/0C 读 config 的 Has* 标志，0D 查最新报告。</summary>
        private void RefreshStepLights()
        {
            bool h0a = false, h0b = false, h0c = false;
            try
            {
                var flags = Acquisition.ConfigLoader.LoadProgressFlags(_configPath.Text);
                h0a = flags[0]; h0b = flags[1]; h0c = flags[2];
            }
            catch { /* 状态灯容错：读不到按未完成显示 */ }
            bool h0d = FindLatestReport() != null;

            bool[] done = { h0a, h0b, h0c, h0d };
            for (int i = 0; i < 4; i++)
            {
                _stepLights[i].BackColor = done[i] ? Color.Green : Color.DimGray;
                _stepTitles[i].ForeColor = done[i] ? Color.Green : Color.Black;
            }
        }

        /// <summary>刷新左栏约束指标摘要。</summary>
        private void RefreshThresholdSummary()
        {
            try { _thrSummary.Text = LoadThresholdsSafe().Summary(); }
            catch { _thrSummary.Text = "(指标文件异常)"; }
        }

        /// <summary>查找最新出厂报告路径；无则返回 null。</summary>
        private string FindLatestReport()
        {
            try
            {
                string root = string.IsNullOrEmpty(_deviceRoot.Text) ? AppDomain.CurrentDomain.BaseDirectory : _deviceRoot.Text;
                string baseDir = System.IO.Path.Combine(root, "device_info");
                string idDir = System.IO.Path.Combine(baseDir, _deviceId.Text ?? "", "output");
                var candidates = new System.Collections.Generic.List<string>();
                if (System.IO.Directory.Exists(idDir))
                    candidates.AddRange(System.IO.Directory.GetFiles(idDir, "calibration_report_*.md"));
                if (candidates.Count == 0 && System.IO.Directory.Exists(baseDir))
                    candidates.AddRange(System.IO.Directory.GetFiles(baseDir, "calibration_report_*.md", System.IO.SearchOption.AllDirectories));
                if (candidates.Count == 0) return null;
                string latest = null; DateTime best = DateTime.MinValue;
                foreach (var f in candidates) { var t = System.IO.File.GetLastWriteTime(f); if (t > best) { best = t; latest = f; } }
                return latest;
            }
            catch { return null; }
        }

        /// <summary>
        /// 排布一组"标签+数值框"字段：按列宽自动换行，标签宽度自适应，杜绝相邻字段互相遮挡。
        /// <para>每项为 object[]{ 标签, NumericUpDown, 值, 最小, 最大, 小数位 }。</para>
        /// </summary>
        private void LayoutFields(GroupBox g, int top, int left, int width, int colWidth, int rowHeight, params object[] fields)
        {
            int col = 0, row = 0;
            foreach (var f in fields)
            {
                var a = (object[])f;
                // 标签必须先挂到父容器再测量：未挂父容器的控件测的是系统默认字体(更窄)，
                // 会把中文标题算窄，导致右侧输入框压住标题尾部(如『方位数』『格距mm』被遮)。
                var lb = new Label { Text = (string)a[0], AutoSize = true };
                g.Controls.Add(lb);
                lb.Font = g.Font;
                int capW = lb.PreferredWidth;

                int need = capW + 6 + 62;   // 标签 + 间距 + 数值框
                if (col > 0 && col * colWidth + need > width) { col = 0; row++; }

                int x = left + col * colWidth;
                int y = top + row * rowHeight;
                lb.Left = x; lb.Top = y + 3;
                var nud = (NumericUpDown)a[1];
                nud.Minimum = (decimal)a[3]; nud.Maximum = (decimal)a[4]; nud.Value = (decimal)a[2];
                nud.DecimalPlaces = (int)a[5];
                nud.Left = x + capW + 6; nud.Top = y; nud.Width = 62;
                g.Controls.Add(nud);
                col++;
            }
        }

        /// <summary>
        /// 排布"标签+输入框"字段：标签宽度按实际渲染字体测量后紧贴输入框，避免互相遮挡。
        /// </summary>
        private static void LayoutTextField(Control parent, string caption, Control input, int left, int top, int inputWidth)
        {
            var lb = new Label { Text = caption, AutoSize = true };
            parent.Controls.Add(lb);
            lb.Font = parent.Font;   // 先入父容器再测量，宽度才与实际渲染一致
            lb.Left = left; lb.Top = top + 3;
            parent.Controls.Add(input);
            input.Left = left + lb.PreferredWidth + 6;
            input.Top = top;
            input.Width = inputWidth;
        }

        private void AddLabeled(Control parent, string caption, TextBox tb, int x, ref int y, string def)
        {
            // 标签宽度按实际字体测量，避免右侧输入框压住标题尾部
            LayoutTextField(parent, caption, tb, x, y - 3, 250);
            tb.Text = def;
            y += 28;
        }

        private void AddBrowseFolder(Control parent, TextBox tb)
        {
            // 按钮紧贴输入框右侧并与输入框对齐，避免留空或压叠
            var b = new Button { Left = tb.Left + tb.Width + 6, Top = tb.Top - 2, Width = 60, Height = 26, Text = "..." };
            b.Click += (s, e) => { using (var d = new FolderBrowserDialog()) { if (d.ShowDialog() == DialogResult.OK) { tb.Text = d.SelectedPath; AutoConfigFromRoot(); } } };
            parent.Controls.Add(b);
        }

        private void AddBrowseFile(Control parent, TextBox tb, string filter)
        {
            var b = new Button { Left = tb.Left + tb.Width + 6, Top = tb.Top - 2, Width = 60, Height = 26, Text = "..." };
            b.Click += (s, e) => { using (var d = new OpenFileDialog { Filter = filter }) { if (d.ShowDialog() == DialogResult.OK) tb.Text = d.FileName; } };
            parent.Controls.Add(b);
        }

        private void AutoDetectPaths()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string eng = Path.Combine(baseDir, "dsat_cal.Engine.exe");
            if (File.Exists(eng)) _enginePath.Text = eng;
            // 模拟源：演练数据自包含在 samples\SIM_DEV(避免写 Program Files 权限不足静默失败)。
            // 目录约定：根下仅 input(采集/样例输入)、output(引擎输出)、calibration_config.json 三项。
            if (_dataSource != null && _dataSource.SelectedIndex == 0)
            {
                _deviceRoot.Text = Path.Combine(baseDir, "samples", "SIM_DEV");
                _configPath.Text = Path.Combine(_deviceRoot.Text, "calibration_config.json");
            }
            else
            {
                _deviceRoot.Text = baseDir.TrimEnd('\\');
                AutoConfigFromRoot();
            }
        }

        private void AutoConfigFromRoot()
        {
            if (!string.IsNullOrEmpty(_deviceRoot.Text))
                _configPath.Text = Path.Combine(_deviceRoot.Text, "device_info", _deviceId.Text, "calibration_config.json");
        }

        private void RunStep(string step, string inputPath)
        {
            try
            {
                if (string.IsNullOrWhiteSpace(inputPath))
                {
                    using (var d = new OpenFileDialog { Filter = "JSON|*.json", Title = "选择 " + step + " 输入 JSON" })
                    {
                        if (d.ShowDialog() != DialogResult.OK) return;
                        inputPath = d.FileName;
                    }
                }
                string input = inputPath;
                // 样例输入在 samples\SIM_DEV\input\ 时，输出放 samples\SIM_DEV\output\(与 input 平级)
                string inputDir = Path.GetDirectoryName(input);
                // 输出与输入同级 output\：模拟源=samples\SIM_DEV\output；真实源=device_info\<设备号>\output
                string outDir = Path.Combine(inputDir, "output");
                Directory.CreateDirectory(outDir);
                string output = Path.Combine(outDir, step + "_output.json");

                var runner = MakeRunner();
                Log("▶ 执行 " + step + " ...", Color.Black);
                // 模拟源：不传 device-root——引擎跳过归档，保持 samples\SIM_DEV 根下仅 input/output/config；
                // 真实源：传 device-root，引擎归档到 device_info\<设备号>\input|output(扁平)。
                // 0D 报告：模拟源落 samples\SIM_DEV\output；真实源落 device_info\<设备号>\output。
                bool sim = _dataSource != null && _dataSource.SelectedIndex == 0;
                string reportPath = null;
                if (step == "0D")
                {
                    string reportDir = sim ? SamplesDir() : Path.Combine(_deviceRoot.Text, "device_info", _deviceId.Text);
                    Directory.CreateDirectory(Path.Combine(reportDir, "output"));
                    reportPath = Path.Combine(reportDir, "output", "calibration_report_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".md");
                }
                var r = runner.Run(step, input, output, _configPath.Text,
                    sim ? null : _deviceRoot.Text, _deviceId.Text, reportPath);

                if (!string.IsNullOrWhiteSpace(r.StdOut)) Log(r.StdOut.TrimEnd(), Color.Black);
                if (!string.IsNullOrWhiteSpace(r.StdErr)) Log(r.StdErr.TrimEnd(), Color.Firebrick);

                int idx = step == "0A" ? 0 : step == "0B" ? 1 : step == "0C" ? 2 : 3;
                _stepOutputs[idx].Text = output;

                if (r.ExitCode == 0)
                {
                    SetStatus(step + " 合格", Color.Green);
                    Log("✔ 合格，输出: " + output, Color.Green);
                    if (step == "0D")
                        Log("→ dsat『导入出厂校准』请选此配置: " + _configPath.Text, Color.DarkGreen);
                    _stepResults[idx].Text = "✔ 合格"; _stepResults[idx].ForeColor = Color.Green;
                }
                else if (r.ExitCode == 2)
                {
                    SetStatus(step + " 未通过判据", Color.DarkOrange);
                    Log("✖ 未通过判据，输出: " + output, Color.DarkOrange);
                    _stepResults[idx].Text = "✖ 未通过判据"; _stepResults[idx].ForeColor = Color.DarkOrange;
                }
                else
                {
                    SetStatus(step + " 执行错误", Color.Firebrick);
                    Log("✖ 执行错误(退出码 " + r.ExitCode + ")", Color.Firebrick);
                    _stepResults[idx].Text = "✖ 执行错误"; _stepResults[idx].ForeColor = Color.Firebrick;
                }
                Log("", Color.Black);
                RefreshStepLights();
            }
            catch (Exception ex)
            {
                SetStatus("异常: " + ex.Message, Color.Firebrick);
                Log("异常: " + ex.Message, Color.Firebrick);
            }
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
                // 丢帧判据的 RMS 阈值与约束指标同源(§6.2)：此前硬编码 0.5，改阈值后采集端不同步
                RmsLimitPx = LoadThresholdsSafe().RmsLimitPx,
                // 0A 板参数(T2)：来自界面，采集前二次确认
                BoardCellsX = (int)_boardCellsX.Value,
                BoardCellsY = (int)_boardCellsY.Value,
                BoardSquareMm = (double)_boardSquareMm.Value,
                BoardMarkerMm = (double)_boardMarkerMm.Value,
                IntrinsicsImageCount = (int)_intrinsicsImages.Value,
                // 台基准量(T1)：真实数据源专用
                RealAlphaBoardDeg = (double)_alphaBoard.Value,
                RealDeclinationDeg = (double)_declination.Value,
                RealScaleMmPerPixel = (double)_scaleMmPerPixel.Value,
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
                MetaCrosshairSpacingMm = (double)_metaCross.Value,
                MetaCrossArmMm = (double)_metaCrossArm.Value,
                MetaTemperatureC = (double)_metaTemp.Value,
                MetaHumidityPct = (double)_metaHum.Value,
                MetaOperator = _metaOperator.Text
            };
        }

        /// <summary>供向导读取：当前数据源是否模拟(T5)。</summary>
        public bool IsSimulationSource { get { return _dataSource.SelectedIndex == 0; } }

        /// <summary>供向导读取：当前 config 路径(T5/T8)。</summary>
        public string ConfigFilePath { get { return _configPath.Text; } }

        /// <summary>供向导读取：当前设备号(采集/归档目录定位)。</summary>
        public string DeviceIdText { get { return _deviceId.Text; } }

        /// <summary>供向导读取：当前采集设置(依赖检查用，只读快照)。</summary>
        public Acquisition.AcquisitionSettings BuildSettingsForWizard()
        {
            return BuildSettings();
        }

        private string AcqDir()
        {
            string root = string.IsNullOrEmpty(_deviceRoot.Text) ? AppDomain.CurrentDomain.BaseDirectory : _deviceRoot.Text;
            // 模拟源：采集输入与样例同目录(input)，SIM_DEV 根下仅 input/output/config；
            // 真实源：采集输入直接落 device_info\<设备号>\input(与引擎归档同目录，设备目录下仅 input/output/config)
            if (_dataSource != null && _dataSource.SelectedIndex == 0)
                return Path.Combine(root, "input");
            return Path.Combine(root, "device_info", _deviceId.Text, "input");
        }

        private Acquisition.ISceneCapture MakeScene(Acquisition.AcquisitionSettings s)
        {
            if (_dataSource.SelectedIndex == 1) // 真实驱动
            {
                var k = Acquisition.ConfigLoader.LoadIntrinsics(_configPath.Text);
                if (k != null) Log(string.Format("数据源=真实：内参取自 config (fx={0:F1}, cx={1:F1})", k.Fx, k.Cx), Color.DimGray);
                else { k = s.SimIntrinsics(); Log("警告：未从 config 读到内参，暂用占位内参，请先完成 Step 0A。", Color.DarkOrange); }
                Log("相机=WiFi(CameraManager)，IMU=BWT901BLE，PnP=CharucoPnpSolver(ChArUco+OpenCvSharp)。", Color.DimGray);
                // T1：真实源用界面录入的台基准量(不再是模拟真值)
                return new Acquisition.Real.RealSceneCapture(
                    new Acquisition.Real.WifiCameraSource(s.CameraIp, s.CameraSaveDir),
                    new Acquisition.Real.CharucoPnpSolver(s.BoardCellsX, s.BoardCellsY, s.BoardSquareMm, s.BoardMarkerMm),
                    new Acquisition.Real.BleImuSource(s.ImuNameFilter),
                    k,
                    s.RealAlphaBoardDeg);
            }
            return new Acquisition.SimulatedBench(s);
        }

        private Acquisition.IRotaryStage MakeStage(Acquisition.AcquisitionSettings s, Acquisition.ISceneCapture scene)
        {
            if (s.SimulationMode) return (Acquisition.IRotaryStage)scene; // 模拟台同时实现两接口(演练)
            // 真实源无电动旋转台(现场只能手动转)，stage=null：多方位采集用手动挪位采样。
            return null;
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

        private void ManualSaveRotation()
        {
            if (_manual == null || _manual.StationCount == 0) { SetStatus("尚无手动站点", Color.DarkOrange); Log("请先『采集本站(0C/0D)』至少 3 站。", Color.DarkOrange); return; }
            string p0c, p0d; _manual.SaveRotation(AcqDir(), out p0c, out p0d);
            SetStatus("已生成 0C/0D(" + _manual.StationCount + " 站)", Color.Green);
            Log("✔ 0C 输入：" + p0c, Color.Green);
            Log("✔ 0D 输入：" + p0d, Color.Green);
            Log("→ 用『Step 0C』『Step 0D』选对应文件执行", Color.Green); Log("", Color.Black);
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
                Log(string.Format("▶ 0A 标定开始：ChArUco 板 {0}×{1} 方格(内角点 {2}×{3})，格距 {4:F1} mm，marker {6:F1} mm，目标 {5} 张。",
                    s.BoardCellsX, s.BoardCellsY, s.BoardCellsX - 1, s.BoardCellsY - 1,
                    s.BoardSquareMm, s.IntrinsicsImageCount, s.BoardMarkerMm), Color.Black);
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

            // 1) 内参
            var k = Acquisition.ConfigLoader.LoadIntrinsics(_configPath.Text);
            if (k != null) Log(string.Format("✔ 内参已加载 (fx={0:F1}, cx={1:F1})", k.Fx, k.Cx), Color.Green);
            else Log("✖ 未找到内参(calibration_config.json)，请先完成 Step 0A。", Color.DarkOrange);

            // 2) 旋转台：无电动旋转台，跳过(多方位采集用手动挪位采样)
            Log("· 无电动旋转台：多方位采集请用手动挪位采样(各方向都转一下)。", Color.DimGray);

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
                string latest = FindLatestReport();
                if (latest == null)
                {
                    SetStatus("未找到报告", Color.DarkOrange);
                    Log("未找到出厂报告(先执行 Step 0D 生成)。", Color.DarkOrange);
                    return;
                }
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
