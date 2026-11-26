using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CalibrationBench.UI;
using CalibrationBench.UI.Acquisition;
using CalibrationBench.UI.Acquisition.Real;
using CalibrationBench.UI.Acquisition.ZeroA;

namespace dsat_adj
{
    /// <summary>
    /// 校准台工作区面板。
    /// 集成 CalibrationBench 的采集编排(0B/0C/0D)与四步解算，并支持
    /// 「生成设备出厂校准报告」。解算与报告均由 CalibrationEngine.exe 进程执行(仅进程边界)。
    /// </summary>
    public sealed class CalibrationBenchPanel : UserControl
    {
        private static readonly Color ThemeAppBackground = Color.FromArgb(233, 238, 236);
        private static readonly Color ThemePanelBackground = Color.FromArgb(248, 250, 247);
        private static readonly Color ThemeTitle = Color.FromArgb(30, 56, 77);
        private static readonly Color ThemeText = Color.FromArgb(35, 52, 64);
        private static readonly Color ThemeButton = Color.FromArgb(48, 94, 127);
        private static readonly Color ThemeButtonHover = Color.FromArgb(62, 112, 148);
        private static readonly Color ThemeAccentButton = Color.FromArgb(190, 96, 28);
        private static readonly Color ThemeBorder = Color.FromArgb(102, 124, 143);
        private static readonly Color ThemeInputBack = Color.FromArgb(254, 255, 252);

        // 设备与路径
        private readonly TextBox _deviceId = new TextBox();
        private readonly TextBox _deviceRoot = new TextBox();
        private readonly TextBox _enginePath = new TextBox();
        private readonly TextBox _configPath = new TextBox();

        // 采集参数
        private readonly NumericUpDown _azStep = new NumericUpDown();
        private readonly NumericUpDown _azCount = new NumericUpDown();
        private readonly NumericUpDown _framesPerAz = new NumericUpDown();
        private readonly NumericUpDown _settleSec = new NumericUpDown();
        private readonly NumericUpDown _alphaBoard = new NumericUpDown();
        private readonly NumericUpDown _declination = new NumericUpDown();
        private readonly ComboBox _dataSource = new ComboBox();
        private readonly TextBox _stagePort = new TextBox();
        private readonly TextBox _cameraIp = new TextBox();
        private readonly TextBox _imuName = new TextBox();
        // 采集元数据(固化进 0D 输入)
        private readonly TextBox _metaCamera = new TextBox();
        private readonly TextBox _metaLens = new TextBox();
        private readonly TextBox _metaBoard = new TextBox();
        private readonly NumericUpDown _metaH = new NumericUpDown();
        private readonly NumericUpDown _metaTemp = new NumericUpDown();
        private readonly NumericUpDown _metaHum = new NumericUpDown();
        private readonly TextBox _metaOperator = new TextBox();
        private readonly NumericUpDown _manualAz = new NumericUpDown();

        // 0A 标定靶标板参数
        private readonly NumericUpDown _boardX = new NumericUpDown();
        private readonly NumericUpDown _boardY = new NumericUpDown();
        private readonly NumericUpDown _boardSquare = new NumericUpDown();
        private readonly NumericUpDown _calibCount = new NumericUpDown();
        private readonly Label _calibN = new Label();

        // 日志与状态
        private readonly RichTextBox _log = new RichTextBox();
        private readonly Label _status = new Label();

        private ManualAcquisition _manual;
        private IntrinsicsCalibration _calib0A;

        public CalibrationBenchPanel()
        {
            Dock = DockStyle.Fill;
            BackColor = ThemeAppBackground;
            Font = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            BuildUi();
            AutoDetectPaths();
            ApplyThresholdsToUi();   // §6.2：方位数下限与生效阈值联动
        }

        // ── 界面构建 ──

        private void BuildUi()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(8),
                BackColor = ThemeAppBackground
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(root);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = ThemeAppBackground };
            root.Controls.Add(scroll, 0, 0);

            int y = 6;

            // ── 1. 设备与路径 ──
            var grpPaths = CreateGroupBox("设备与路径");
            grpPaths.Location = new Point(4, y);
            grpPaths.Width = 940;
            grpPaths.Height = 132;
            scroll.Controls.Add(grpPaths);

            AddLabeled(grpPaths, "设备编号", _deviceId, 12, 22, "AT1");
            AddLabeled(grpPaths, "设备根目录(device_info 上级)", _deviceRoot, 12, 48, "");
            AddLabeled(grpPaths, "校准引擎(CalibrationEngine.exe)", _enginePath, 12, 74, "");
            AddLabeled(grpPaths, "配置文件(calibration_config.json)", _configPath, 12, 100, "");

            y += 140;

            // ── 2. 校准步骤 ──
            var grpSteps = CreateGroupBox("校准步骤(选择输入 JSON 并执行)");
            grpSteps.Location = new Point(4, y);
            grpSteps.Width = 940;
            grpSteps.Height = 100;
            scroll.Controls.Add(grpSteps);

            AddStepButton(grpSteps, "Step 0A 相机内参", "0A", 12);
            AddStepButton(grpSteps, "Step 0B 安装角", "0B", 232);
            AddStepButton(grpSteps, "Step 0C 航向", "0C", 452);
            AddStepButton(grpSteps, "Step 0D 综合验证", "0D", 672);

            var bReport = CreateButton("生成设备出厂校准报告", 200, true);
            bReport.Location = new Point(672, 58);
            bReport.Height = 26;
            bReport.Click += (s, e) => RunReport();
            grpSteps.Controls.Add(bReport);

            var tip = new Label
            {
                Left = 12,
                Top = 58,
                Width = 640,
                Height = 32,
                Text = "0A/0B/0C 合格后写入 calibration_config.json；0D 用该配置覆盖参数后解算并自动产出报告。\n" +
                       "『生成设备出厂校准报告』按已归档的 0D 结果重新出报告，不重算。"
            };
            grpSteps.Controls.Add(tip);

            y += 108;

            // ── 3. 采集编排 ──
            var grpAcq = CreateGroupBox("采集编排(数据源可切换：模拟 / 真实驱动)");
            grpAcq.Location = new Point(4, y);
            grpAcq.Width = 940;
            grpAcq.Height = 140;
            scroll.Controls.Add(grpAcq);

            AddNumeric(grpAcq, "方位间隔°", _azStep, 45, 5, 90, 12, 22);
            AddNumeric(grpAcq, "方位数", _azCount, 8, 3, 24, 172, 22);
            AddNumeric(grpAcq, "每方位帧数", _framesPerAz, 25, 1, 200, 312, 22);
            AddNumeric(grpAcq, "稳定秒", _settleSec, 1, 0, 60, 492, 22);

            // 板真方位 α_board 与 磁偏角 D：由台基准给出，0C/0D 都要用
            AddNumericDec(grpAcq, "α板方位°", _alphaBoard, 30, 0, 360, 12, 56, 2);
            AddNumericDec(grpAcq, "磁偏角D°", _declination, -6.5m, -30m, 30m, 172, 56, 3);

            var bMount = CreateButton("采集 0B(静止)", 120, false);
            bMount.Location = new Point(612, 18);
            bMount.Height = 28;
            bMount.Click += (s, e) => RunAcquireMounting();
            grpAcq.Controls.Add(bMount);

            var bRot = CreateButton("采集 0C/0D(多方位)", 130, false);
            bRot.Location = new Point(740, 18);
            bRot.Height = 28;
            bRot.Click += (s, e) => RunAcquireRotation();
            grpAcq.Controls.Add(bRot);

            var lbSrc = new Label { Left = 312, Top = 60, Width = 52, Text = "数据源" };
            _dataSource.Left = 368; _dataSource.Top = 57; _dataSource.Width = 130;
            _dataSource.DropDownStyle = ComboBoxStyle.DropDownList;
            _dataSource.Items.AddRange(new object[] { "模拟(无硬件)", "真实(硬件驱动)" });
            _dataSource.SelectedIndex = 0;

            var lbPort = new Label { Left = 506, Top = 60, Width = 84, Text = "旋转台串口" };
            _stagePort.Left = 592; _stagePort.Top = 57; _stagePort.Width = 70; _stagePort.Text = "COM3";

            var atip = new Label
            {
                Left = 668, Top = 56, Width = 158, Height = 34,
                Text = "相机WiFi / IMU蓝牙"
            };

            var bSelfTest = CreateButton("连接自检", 100, false);
            bSelfTest.Location = new Point(832, 56);
            bSelfTest.Height = 26;
            bSelfTest.Click += (s, e) => RunSelfTest();

            var bThresholds = CreateButton("约束指标…", 96, false);
            bThresholds.Location = new Point(832, 86);
            bThresholds.Height = 26;
            bThresholds.Click += (s, e) => RunThresholds();

            // 真实硬件连接参数(第三行)
            var lbIp = new Label { Left = 12, Top = 96, Width = 60, Text = "相机IP", ForeColor = ThemeText };
            _cameraIp.Left = 74; _cameraIp.Top = 93; _cameraIp.Width = 110; _cameraIp.Text = "192.168.0.38";
            _cameraIp.BorderStyle = BorderStyle.FixedSingle; _cameraIp.BackColor = ThemeInputBack; _cameraIp.ForeColor = ThemeText;
            var lbImu = new Label { Left = 196, Top = 96, Width = 70, Text = "IMU名称", ForeColor = ThemeText };
            _imuName.Left = 268; _imuName.Top = 93; _imuName.Width = 130; _imuName.Text = "WT901BLE68";
            _imuName.BorderStyle = BorderStyle.FixedSingle; _imuName.BackColor = ThemeInputBack; _imuName.ForeColor = ThemeText;

            grpAcq.Controls.Add(lbSrc); grpAcq.Controls.Add(_dataSource);
            grpAcq.Controls.Add(lbPort); grpAcq.Controls.Add(_stagePort);
            grpAcq.Controls.Add(atip); grpAcq.Controls.Add(bSelfTest);
            grpAcq.Controls.Add(lbIp); grpAcq.Controls.Add(_cameraIp);
            grpAcq.Controls.Add(lbImu); grpAcq.Controls.Add(_imuName);

            y += 148;

            // ── 4. 手动挪位采样 ──
            var grpMan = CreateGroupBox("手动挪位采样(无旋转台：人工转/挪到各位置逐站触发)");
            grpMan.Location = new Point(4, y);
            grpMan.Width = 940;
            grpMan.Height = 92;
            scroll.Controls.Add(grpMan);

            var lbMa = new Label { Left = 16, Top = 26, Width = 64, Text = "名义方位°" };
            _manualAz.Left = 84; _manualAz.Top = 23; _manualAz.Width = 60;
            _manualAz.Minimum = 0; _manualAz.Maximum = 360; _manualAz.Value = 0;

            var bStation = CreateButton("采集本站(0C/0D)", 130, false);
            bStation.Location = new Point(156, 19); bStation.Height = 28;
            bStation.Click += (s, e) => ManualStation();

            var bManMount = CreateButton("追加0B(静止)", 110, false);
            bManMount.Location = new Point(292, 19); bManMount.Height = 28;
            bManMount.Click += (s, e) => ManualMounting();

            var bGenCD = CreateButton("生成0C/0D", 100, false);
            bGenCD.Location = new Point(408, 19); bGenCD.Height = 28;
            bGenCD.Click += (s, e) => ManualSaveRotation();

            var bGenB = CreateButton("生成0B", 80, false);
            bGenB.Location = new Point(514, 19); bGenB.Height = 28;
            bGenB.Click += (s, e) => ManualSaveMounting();

            var bReset = CreateButton("重置会话", 90, false);
            bReset.Location = new Point(600, 19); bReset.Height = 28;
            bReset.Click += (s, e) => ManualReset();

            grpMan.Controls.Add(lbMa); grpMan.Controls.Add(_manualAz);
            grpMan.Controls.Add(bStation); grpMan.Controls.Add(bManMount);
            grpMan.Controls.Add(bGenCD); grpMan.Controls.Add(bGenB); grpMan.Controls.Add(bReset);

            var mtip = new Label
            {
                Left = 16, Top = 54, Width = 900, Height = 28,
                Text = "每采一站站数+1(每站取『每方位帧数』帧)；转到下一方位改『名义方位』再采；采够后生成 JSON，用上方步骤按钮执行。"
            };
            grpMan.Controls.Add(mtip);

            y += 100;

            // ── 5. Step 0A 相机内参自动标定 ──
            var grp0A = CreateGroupBox("Step 0A 相机内参自动标定(棋盘格，本进程内 Zhang 标定，无需外部 Python)");
            grp0A.Location = new Point(4, y);
            grp0A.Width = 940;
            grp0A.Height = 118;
            scroll.Controls.Add(grp0A);

            AddNumeric(grp0A, "板格X", _boardX, 10, 4, 20, 12, 22);
            AddNumeric(grp0A, "板格Y", _boardY, 7, 4, 20, 120, 22);
            AddNumericDec(grp0A, "格距mm", _boardSquare, 20m, 5m, 100m, 228, 22, 1);
            AddNumeric(grp0A, "采集张数", _calibCount, 15, 3, 60, 420, 22);

            var bCalibStart = CreateButton("开始 0A 标定", 120, false);
            bCalibStart.Location = new Point(560, 18); bCalibStart.Height = 28;
            bCalibStart.Click += (s, e) => Calib0AStart();

            var bCalibOne = CreateButton("采集一张", 90, false);
            bCalibOne.Location = new Point(688, 18); bCalibOne.Height = 28;
            bCalibOne.Click += (s, e) => Calib0ACaptureOne();

            var bCalibRun = CreateButton("执行标定并写 0A_input", 170, true);
            bCalibRun.Location = new Point(786, 18); bCalibRun.Height = 28;
            bCalibRun.Click += (s, e) => Calib0ARun();

            _calibN.Left = 12; _calibN.Top = 56; _calibN.Width = 200; _calibN.ForeColor = ThemeText;
            _calibN.Text = "已采集 0 张";

            var ctip = new Label
            {
                Left = 220, Top = 56, Width = 700, Height = 44,
                Text = "操作：开始后把棋盘格板换到不同朝向/距离，点『采集一张』逐张收录；采够后点『执行标定并写 0A_input』，再用上方『Step 0A』执行写入 config。"
            };

            grp0A.Controls.Add(bCalibStart); grp0A.Controls.Add(bCalibOne);
            grp0A.Controls.Add(bCalibRun); grp0A.Controls.Add(_calibN);
            grp0A.Controls.Add(ctip);

            y += 126;

            // ── 6. 采集元数据(固化进 0D 输入) ──
            var grpMeta = CreateGroupBox("采集元数据(固化进 0D 输入，留痕不参与解算)");
            grpMeta.Location = new Point(4, y);
            grpMeta.Width = 940;
            grpMeta.Height = 78;
            scroll.Controls.Add(grpMeta);

            var lbCam = new Label { Left = 12, Top = 18, Width = 70, Text = "相机序列号", ForeColor = ThemeText };
            _metaCamera.Left = 84; _metaCamera.Top = 15; _metaCamera.Width = 130;
            _metaCamera.BorderStyle = BorderStyle.FixedSingle; _metaCamera.BackColor = ThemeInputBack; _metaCamera.ForeColor = ThemeText;
            var lbLens = new Label { Left = 226, Top = 18, Width = 60, Text = "镜头型号", ForeColor = ThemeText };
            _metaLens.Left = 290; _metaLens.Top = 15; _metaLens.Width = 120;
            _metaLens.BorderStyle = BorderStyle.FixedSingle; _metaLens.BackColor = ThemeInputBack; _metaLens.ForeColor = ThemeText;
            var lbBoard = new Label { Left = 422, Top = 18, Width = 56, Text = "板编号", ForeColor = ThemeText };
            _metaBoard.Left = 480; _metaBoard.Top = 15; _metaBoard.Width = 110;
            _metaBoard.BorderStyle = BorderStyle.FixedSingle; _metaBoard.BackColor = ThemeInputBack; _metaBoard.ForeColor = ThemeText;
            var lbOper = new Label { Left = 598, Top = 18, Width = 56, Text = "操作员", ForeColor = ThemeText };
            _metaOperator.Left = 656; _metaOperator.Top = 15; _metaOperator.Width = 130;
            _metaOperator.BorderStyle = BorderStyle.FixedSingle; _metaOperator.BackColor = ThemeInputBack; _metaOperator.ForeColor = ThemeText;
            AddNumericDec(grpMeta, "H实测mm", _metaH, 0m, 0m, 10000m, 12, 48, 1);
            AddNumericDec(grpMeta, "温度°C", _metaTemp, 25m, -50m, 60m, 190, 48, 1);
            AddNumericDec(grpMeta, "湿度%", _metaHum, 50m, 0m, 100m, 330, 48, 1);

            grpMeta.Controls.Add(lbCam); grpMeta.Controls.Add(_metaCamera);
            grpMeta.Controls.Add(lbLens); grpMeta.Controls.Add(_metaLens);
            grpMeta.Controls.Add(lbBoard); grpMeta.Controls.Add(_metaBoard);
            grpMeta.Controls.Add(lbOper); grpMeta.Controls.Add(_metaOperator);

            // ── 状态与日志 ──
            _status.Dock = DockStyle.Fill;
            _status.Height = 22;
            _status.Text = "就绪";
            _status.ForeColor = Color.DimGray;
            root.Controls.Add(_status, 0, 1);

            _log.Dock = DockStyle.Fill;
            _log.ReadOnly = true;
            _log.BackColor = Color.White;
            _log.Font = new Font("Consolas", 9f);
            root.Controls.Add(_log, 0, 2);
        }

        private void AddLabeled(Control parent, string caption, TextBox tb, int x, int top, string def)
        {
            var lb = new Label { Left = x, Top = top, Width = 190, Text = caption, ForeColor = ThemeText };
            parent.Controls.Add(lb);
            tb.Left = x + 196; tb.Top = top - 3; tb.Width = 560; tb.Text = def;
            tb.BorderStyle = BorderStyle.FixedSingle;
            tb.BackColor = ThemeInputBack;
            tb.ForeColor = ThemeText;
            parent.Controls.Add(tb);
        }

        private void AddStepButton(Control parent, string text, string step, int left)
        {
            var b = CreateButton(text, 200, false);
            b.Location = new Point(left, 20);
            b.Height = 30;
            b.Click += (s, e) => RunStep(step);
            parent.Controls.Add(b);
        }

        private void AddNumeric(Control parent, string cap, NumericUpDown nud, decimal val, decimal min, decimal max, int left, int top)
        {
            var lb = new Label { Left = left, Top = top + 2, Width = 64, Text = cap, ForeColor = ThemeText };
            nud.Left = left + 66; nud.Top = top; nud.Width = 56;
            nud.Minimum = min; nud.Maximum = max; nud.Value = val; nud.DecimalPlaces = 0;
            parent.Controls.Add(lb); parent.Controls.Add(nud);
        }

        /// <summary>带小数位的采集参数输入项(板真方位 / 磁偏角等)。</summary>
        private void AddNumericDec(Control parent, string cap, NumericUpDown nud, decimal val, decimal min, decimal max,
                                  int left, int top, int decimals)
        {
            var lb = new Label { Left = left, Top = top + 2, Width = 64, Text = cap, ForeColor = ThemeText };
            nud.Left = left + 66; nud.Top = top; nud.Width = 72;
            nud.Minimum = min; nud.Maximum = max; nud.Value = val;
            nud.DecimalPlaces = decimals; nud.Increment = decimals > 0 ? 0.1m : 1m;
            parent.Controls.Add(lb); parent.Controls.Add(nud);
        }

        private GroupBox CreateGroupBox(string title)
        {
            var gb = new GroupBox
            {
                Text = title,
                BackColor = ThemePanelBackground,
                ForeColor = ThemeTitle,
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold, GraphicsUnit.Point)
            };
            gb.Paint += GroupBoxHeader_Paint;
            return gb;
        }

        private void GroupBoxHeader_Paint(object sender, PaintEventArgs e)
        {
            GroupBox gb = (GroupBox)sender;
            e.Graphics.Clear(gb.BackColor);
            Size textSize = TextRenderer.MeasureText(gb.Text, gb.Font);
            int textLeft = (gb.Width - textSize.Width) / 2;
            int borderTop = (textSize.Height / 2) + 2;
            using (Pen pen = new Pen(ThemeBorder, 2F))
            {
                e.Graphics.DrawLine(pen, 1, borderTop, textLeft - 6, borderTop);
                e.Graphics.DrawLine(pen, textLeft + textSize.Width + 6, borderTop, gb.Width - 2, borderTop);
                e.Graphics.DrawLine(pen, 1, borderTop, 1, gb.Height - 2);
                e.Graphics.DrawLine(pen, gb.Width - 2, borderTop, gb.Width - 2, gb.Height - 2);
                e.Graphics.DrawLine(pen, 1, gb.Height - 2, gb.Width - 2, gb.Height - 2);
            }
            using (Font boldFont = new Font(gb.Font, FontStyle.Bold))
            {
                TextRenderer.DrawText(e.Graphics, gb.Text, boldFont,
                    new Rectangle(textLeft, 0, textSize.Width, textSize.Height),
                    ThemeTitle, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private Button CreateButton(string text, int width, bool accent)
        {
            var btn = new Button { Text = text, Width = width, UseVisualStyleBackColor = false };
            btn.FlatStyle = FlatStyle.Flat;
            btn.FlatAppearance.BorderSize = 1;
            btn.FlatAppearance.BorderColor = ThemeBorder;
            btn.BackColor = accent ? ThemeAccentButton : ThemeButton;
            btn.ForeColor = Color.White;
            btn.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            btn.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(212, 115, 44) : ThemeButtonHover;
            btn.FlatAppearance.MouseDownBackColor = accent ? Color.FromArgb(165, 82, 22) : Color.FromArgb(42, 81, 110);
            return btn;
        }

        // ── 路径与设置 ──

        private void AutoDetectPaths()
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string eng = Path.Combine(baseDir, "CalibrationEngine.exe");
            if (!File.Exists(eng))
            {
                // 引擎可能在仓库根或 CalibrationEngine 输出目录
                string[] candidates =
                {
                    Path.Combine(baseDir, "CalibrationEngine.exe"),
                    Path.Combine(baseDir, "CalibrationEngine", "CalibrationEngine.exe"),
                    Path.GetFullPath(Path.Combine(baseDir, "..", "..", "CalibrationBench", "CalibrationEngine", "bin", "Release", "CalibrationEngine.exe"))
                };
                foreach (var c in candidates) { if (File.Exists(c)) { eng = c; break; } }
            }
            if (File.Exists(eng)) _enginePath.Text = eng;
            _deviceRoot.Text = baseDir.TrimEnd('\\');
            AutoConfigFromRoot();
        }

        private void AutoConfigFromRoot()
        {
            if (!string.IsNullOrEmpty(_deviceRoot.Text))
                _configPath.Text = Path.Combine(_deviceRoot.Text, "calibration_config.json");
        }

        private AcquisitionSettings BuildSettings()
        {
            var s = new AcquisitionSettings
            {
                DeviceId = _deviceId.Text,
                AzimuthStepDeg = (double)_azStep.Value,
                AzimuthCount = (int)_azCount.Value,
                FramesPerAzimuth = (int)_framesPerAz.Value,
                SettleSeconds = (double)_settleSec.Value,
                MountingFrames = (int)_framesPerAz.Value,
                // 台基准量(真实源)：界面录入值
                RealAlphaBoardDeg = (double)_alphaBoard.Value,
                RealDeclinationDeg = (double)_declination.Value,
                // 模拟真值(仅模拟源)：与界面同一组输入，保持模拟链路可跑通
                SimAlphaBoardDeg = (double)_alphaBoard.Value,
                SimDeclinationDeg = (double)_declination.Value,
                // 0A 靶标板参数
                BoardCellsX = (int)_boardX.Value,
                BoardCellsY = (int)_boardY.Value,
                BoardSquareMm = (double)_boardSquare.Value,
                IntrinsicsImageCount = (int)_calibCount.Value,
                // 数据源模式(依赖检查/阈值生效判定用；之前漏设导致真实源被当成模拟源)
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
            // §6.2：判据阈值从约束指标读(缺失用默认)；同时把 0A RMS 阈值带入设置
            var th = LoadThresholdsSafe();
            s.RmsLimitPx = th.RmsLimitPx;
            return s;
        }

        /// <summary>加载生效约束指标(§6.2；文件缺失用默认，损坏弹窗后回默认)。</summary>
        private CalibrationThresholds LoadThresholdsSafe()
        {
            try { return ConfigLoader.LoadThresholds(_configPath.Text); }
            catch (Exception ex)
            {
                Log("⚠ 约束指标文件异常，按规范默认执行：" + ex.Message, Color.DarkOrange);
                return new CalibrationThresholds();
            }
        }

        /// <summary>构造带 thresholds 的引擎执行器(§6.2：所有引擎调用带 --thresholds)。</summary>
        private EngineRunner MakeRunner()
        {
            return new EngineRunner(_enginePath.Text)
            {
                ThresholdsPath = ConfigLoader.ThresholdsPathFor(_configPath.Text)
            };
        }

        private string AcqDir()
        {
            string root = string.IsNullOrEmpty(_deviceRoot.Text) ? AppDomain.CurrentDomain.BaseDirectory : _deviceRoot.Text;
            string dir = Path.Combine(root, "acquired");
            Directory.CreateDirectory(dir);
            return dir;
        }

        private ISceneCapture MakeScene(AcquisitionSettings s)
        {
            if (_dataSource.SelectedIndex == 1)
            {
                var k = ConfigLoader.LoadIntrinsics(_configPath.Text);
                if (k == null)
                {
                    // T15：真实源必须有内参——占位内参解出的 offset_pnp/θ_img 全部作废
                    throw new InvalidOperationException(
                        "未从 config 读到相机内参(calibration_config.json 无 Fx>0)。请先完成 Step 0A 内参标定。");
                }
                Log(string.Format("数据源=真实：内参取自 config (fx={0:F1}, cx={1:F1})", k.Fx, k.Cx), Color.DimGray);
                Log("相机=WiFi(CameraManager)，IMU=BWT901BLE，PnP=CharucoPnpSolver(CalibrationVision)。", Color.DimGray);
                // T1/T15：真实源必须用界面录入的台基准量 α_board(不能传模拟真值，否则 offset_pnp 真值整体旋转偏差)
                return new RealSceneCapture(
                    new WifiCameraSource(s.CameraIp, s.CameraSaveDir),
                    new CharucoPnpSolver(s.BoardCellsX - 1, s.BoardCellsY - 1, s.BoardSquareMm),
                    new BleImuSource(s.ImuNameFilter),
                    k,
                    s.RealAlphaBoardDeg);
            }
            return new SimulatedBench(s);
        }

        private IRotaryStage MakeStage(AcquisitionSettings s, ISceneCapture scene)
        {
            if (_dataSource.SelectedIndex == 1)
            {
                Log("旋转台串口 " + _stagePort.Text + "(可用实现)。", Color.DimGray);
                return new CalibrationBench.UI.Acquisition.Real.RealRotaryStage(_stagePort.Text);
            }
            return (IRotaryStage)scene;
        }

        // ── 四步执行 ──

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

        // ── 生成出厂校准报告 ──

        /// <summary>
        /// 生成设备出厂校准报告：定位 device_info/&lt;设备号&gt;/factory_verification/output 下
        /// 最新的 0D 输出 JSON，调用引擎 REPORT 步骤重新生成报告（不重算 0D）。
        /// </summary>
        public void RunReportFromUi()
        {
            RunReport();
        }

        private void RunReport()
        {
            try
            {
                string root = string.IsNullOrEmpty(_deviceRoot.Text) ? AppDomain.CurrentDomain.BaseDirectory : _deviceRoot.Text;
                string id = string.IsNullOrWhiteSpace(_deviceId.Text) ? "AT1" : _deviceId.Text.Trim();
                string outDir = Path.Combine(root, "device_info", id, "factory_verification", "output");

                string zeroD = FindLatestFile(outDir, "0D_output_", ".json");
                if (zeroD == null)
                {
                    // 兜底：扫描 device_info 下所有设备
                    string deviceInfoRoot = Path.Combine(root, "device_info");
                    if (Directory.Exists(deviceInfoRoot))
                    {
                        string[] all = Directory.GetFiles(deviceInfoRoot, "0D_output_*.json", SearchOption.AllDirectories);
                        zeroD = PickLatest(all);
                    }
                }

                if (zeroD == null)
                {
                    SetStatus("未找到 0D 结果", Color.DarkOrange);
                    Log("未找到 0D 输出(先执行 Step 0D 生成)。查找目录: " + outDir, Color.DarkOrange);
                    Log("0D 结果 = Step 0D 综合验证的输出(0D_output_*.json)，只有跑过 0D 才会有。", Color.DarkOrange);
                    Log("操作顺序: ①『采集 0C/0D(多方位)』生成 0C/0D 输入 → ②『Step 0A/0B/0C』依次执行并写入 calibration_config.json → ③『Step 0D 综合验证』选 0D 输入执行 → 再点本按钮。", Color.DarkOrange);
                    MessageBox.Show("未找到 0D 结果文件。\n\n" +
                        "0D 结果 = Step 0D 综合验证的输出(0D_output_*.json)，只有真正执行过 0D 才会生成。\n\n" +
                        "操作顺序：\n" +
                        "  1. 『采集编排』区 → 『采集 0C/0D(多方位)』，生成 0C_input.json 与 0D_input.json\n" +
                        "  2. 『校准步骤』区 → 依次执行 Step 0A / 0B / 0C（合格后写入 calibration_config.json）\n" +
                        "  3. 『校准步骤』区 → 『Step 0D 综合验证』，选 0D_input.json 执行\n" +
                        "        （0D 会自动用 calibration_config.json 的 0A/0B/0C 成果覆盖输入参数，故须先跑完 0A/0B/0C）\n" +
                        "  4. 再点『生成设备出厂校准报告』（本按钮只出报告，不重算 0D）\n\n" +
                        "查找目录:\n" + outDir,
                        "生成出厂报告", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                Log("▶ 生成出厂校准报告（源: " + Path.GetFileName(zeroD) + "） ...", Color.Black);

                var runner = MakeRunner();
                // REPORT 步骤：输入为 0D 输出，输出由引擎写到 device_info/<id>/factory_verification/output
                var r = runner.RunReport(zeroD, _configPath.Text, _deviceRoot.Text, id);

                if (!string.IsNullOrWhiteSpace(r.StdOut)) Log(r.StdOut.TrimEnd(), Color.Black);
                if (!string.IsNullOrWhiteSpace(r.StdErr)) Log(r.StdErr.TrimEnd(), Color.Firebrick);

                string reportPath = ExtractReportPath(r.StdOut);
                if (r.ExitCode == 0 && !string.IsNullOrEmpty(reportPath))
                {
                    SetStatus("出厂报告已生成", Color.Green);
                    Log("✔ 出厂报告: " + reportPath, Color.Green);
                    var ans = MessageBox.Show("出厂校准报告已生成：\n\n" + reportPath + "\n\n是否立即打开？",
                        "生成出厂报告", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                    if (ans == DialogResult.Yes)
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(reportPath) { UseShellExecute = true });
                }
                else if (r.ExitCode == 2)
                {
                    SetStatus("报告已生成但 0D 未放行", Color.DarkOrange);
                    Log("⚠ 0D 未通过放行判据，报告已生成供复核。", Color.DarkOrange);
                    if (!string.IsNullOrEmpty(reportPath))
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(reportPath) { UseShellExecute = true });
                }
                else
                {
                    SetStatus("报告生成失败", Color.Firebrick);
                    Log("✖ 报告生成失败(退出码 " + r.ExitCode + ")", Color.Firebrick);
                }
                Log("", Color.Black);
            }
            catch (Exception ex)
            {
                SetStatus("报告生成异常: " + ex.Message, Color.Firebrick);
                Log("异常: " + ex.Message, Color.Firebrick);
            }
        }

        private static string ExtractReportPath(string stdout)
        {
            if (string.IsNullOrEmpty(stdout)) return null;
            foreach (var line in stdout.Split('\n'))
            {
                string t = line.Trim();
                if (t.StartsWith("出厂报告:"))
                    return t.Substring("出厂报告:".Length).Trim();
            }
            return null;
        }

        private static string FindLatestFile(string dir, string prefix, string suffix)
        {
            if (!Directory.Exists(dir)) return null;
            return PickLatest(Directory.GetFiles(dir, prefix + "*" + suffix));
        }

        private static string PickLatest(string[] files)
        {
            string latest = null; DateTime best = DateTime.MinValue;
            foreach (var f in files)
            {
                var t = File.GetLastWriteTime(f);
                if (t > best) { best = t; latest = f; }
            }
            return latest;
        }

        // ── 采集 ──

        private void RunAcquireMounting()
        {
            IRotaryStage stage = null; ISceneCapture scene = null;
            try
            {
                var s = BuildSettings();
                MakeBench(s, out stage, out scene);
                var orch = new AcquisitionOrchestrator(stage, scene, m => Log(m, Color.Black));
                Log("▶ 采集 0B(静止多帧) ...", Color.Black);
                string path = orch.AcquireMounting(s, AcqDir(), LoadThresholdsSafe());
                SetStatus("0B 采集完成", Color.Green);
                Log("✔ 0B 输入已生成：" + path + "  → 点『Step 0B』选它执行", Color.Green);
                Log("", Color.Black);
            }
            catch (Exception ex)
            {
                SetStatus("采集异常: " + ex.Message, Color.Firebrick);
                Log("采集异常: " + ex.Message, Color.Firebrick); Log("", Color.Black);
            }
            finally { DisposeBench(scene, stage); }   // T15：真实源串口/相机/IMU 必须释放
        }

        private void RunAcquireRotation()
        {
            IRotaryStage stage = null; ISceneCapture scene = null;
            try
            {
                var s = BuildSettings();
                // T1 二次确认：真实源台基准量绑定本次 0C/0D(录错整体旋转偏差)
                if (!s.SimulationMode)
                {
                    var r = MessageBox.Show(this,
                        string.Format("台基准量确认：\r\n\r\n  α_board = {0:F1}°\r\n  D = {1:F1}° (东偏为正)\r\n\r\n将绑定本次 0C/0D 采集写入输入 JSON。确认无误？",
                            s.RealAlphaBoardDeg, s.RealDeclinationDeg),
                        "台基准二次确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) { SetStatus("已取消 0C/0D 采集", Color.DimGray); return; }
                }
                MakeBench(s, out stage, out scene);
                var orch = new AcquisitionOrchestrator(stage, scene, m => Log(m, Color.Black));
                Log("▶ 采集 0C/0D(多方位 step-and-stare) ...", Color.Black);
                string p0c, p0d;
                orch.AcquireRotation(s, AcqDir(), out p0c, out p0d, LoadThresholdsSafe());
                SetStatus("0C/0D 采集完成", Color.Green);
                Log("✔ 0C 输入：" + p0c, Color.Green);
                Log("✔ 0D 输入：" + p0d, Color.Green);
                Log("→ 操作顺序: ①『Step 0A』②『Step 0B』③『Step 0C 航向』(选 0C 输入) ④『Step 0D 综合验证』(选 0D 输入)", Color.Green);
                Log("   说明: 0D 会自动用 calibration_config.json 里的 0A/0B/0C 成果覆盖输入文件中的参数，", Color.DimGray);
                Log("         所以必须先跑完 0A/0B/0C 再执行 0D，否则 0D 会提示无标定成果。", Color.DimGray);
                Log("", Color.Black);
            }
            catch (Exception ex)
            {
                SetStatus("采集异常: " + ex.Message, Color.Firebrick);
                Log("采集异常: " + ex.Message, Color.Firebrick); Log("", Color.Black);
            }
            finally { DisposeBench(scene, stage); }   // T15：真实源串口/相机/IMU 必须释放
        }

        /// <summary>释放真实硬件对象(模拟台无资源，跳过)。</summary>
        private static void DisposeBench(ISceneCapture scene, IRotaryStage stage)
        {
            var dScene = scene as IDisposable;
            if (dScene != null) dScene.Dispose();
            var dStage = stage as IDisposable;
            if (dStage != null && !ReferenceEquals(scene, stage)) dStage.Dispose();
        }

        private void MakeBench(AcquisitionSettings s, out IRotaryStage stage, out ISceneCapture scene)
        {
            scene = MakeScene(s);
            stage = MakeStage(s, scene);
        }

        // ── 手动挪位采样 ──

        private void EnsureManual()
        {
            if (_manual == null)
            {
                var s = BuildSettings();
                // T15：真实源手动采样同样绑定台基准量——二次确认
                if (!s.SimulationMode)
                {
                    var r = MessageBox.Show(this,
                        string.Format("台基准量确认(手动挪位采样)：\r\n\r\n  α_board = {0:F1}°\r\n  D = {1:F1}° (东偏为正)\r\n\r\n将绑定本次手动 0C/0D 输入。确认无误？",
                            s.RealAlphaBoardDeg, s.RealDeclinationDeg),
                        "台基准二次确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                    if (r != DialogResult.Yes) throw new InvalidOperationException("已取消：请先修正 α_board/D。");
                }
                _manual = new ManualAcquisition(MakeScene(s), s, m => Log(m, Color.Black));
                _manual.ApplyThresholds(LoadThresholdsSafe());   // §6.2：手动/自动两链路阈值同源
                Log("▶ 新建手动采样会话。", Color.Black);
            }
        }

        private void ManualStation()
        {
            try
            {
                EnsureManual();
                _manual.CaptureStation((double)_manualAz.Value, (int)_framesPerAz.Value);
                SetStatus("手动站数 " + _manual.StationCount, Color.Green);
            }
            catch (Exception ex)
            {
                SetStatus("采集异常: " + ex.Message, Color.Firebrick);
                Log("异常: " + ex.Message, Color.Firebrick);
            }
        }

        private void ManualMounting()
        {
            try
            {
                EnsureManual();
                _manual.CaptureMounting((int)_framesPerAz.Value);
                SetStatus("0B 累计 " + _manual.MountingFrameCount + " 帧", Color.Green);
            }
            catch (Exception ex)
            {
                SetStatus("采集异常: " + ex.Message, Color.Firebrick);
                Log("异常: " + ex.Message, Color.Firebrick);
            }
        }

        private void ManualSaveRotation()
        {
            if (_manual == null || _manual.StationCount == 0)
            {
                SetStatus("尚无手动站点", Color.DarkOrange);
                Log("请先『采集本站(0C/0D)』至少 3 站。", Color.DarkOrange);
                return;
            }
            string p0c, p0d;
            _manual.SaveRotation(AcqDir(), out p0c, out p0d);
            SetStatus("已生成 0C/0D(" + _manual.StationCount + " 站)", Color.Green);
            Log("✔ 0C 输入：" + p0c, Color.Green);
            Log("✔ 0D 输入：" + p0d, Color.Green);
            Log("→ 用『Step 0C』『Step 0D』选对应文件执行", Color.Green); Log("", Color.Black);
        }

        private void ManualSaveMounting()
        {
            if (_manual == null || _manual.MountingFrameCount == 0)
            {
                SetStatus("尚无 0B 帧", Color.DarkOrange);
                Log("请先『追加0B(静止)』。", Color.DarkOrange);
                return;
            }
            string p = _manual.SaveMounting(AcqDir());
            SetStatus("已生成 0B(" + _manual.MountingFrameCount + " 帧)", Color.Green);
            Log("✔ 0B 输入：" + p + "  → 点『Step 0B』执行", Color.Green); Log("", Color.Black);
        }

        private void ManualReset()
        {
            var old = _manual; _manual = null;
            if (old != null) old.Dispose();   // T15：真实源场景(相机/IMU)随会话释放
            SetStatus("手动会话已重置", Color.DimGray);
            Log("手动采样会话已重置。", Color.DimGray);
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
                _calib0A = new IntrinsicsCalibration(new WifiCameraSource(s.CameraIp, s.CameraSaveDir), s, m => Log(m, Color.Black));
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
                var input = IntrinsicsCalibration.ToInput(_deviceId.Text, res, th.RmsLimitPx);
                string path = IntrinsicsCalibration.Save(AcqDir(), input);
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

        // ── 连接自检 ──

        private void RunSelfTest()
        {
            Log("▶ 连接自检 ...", Color.Black);
            bool real = _dataSource.SelectedIndex == 1;

            var k = ConfigLoader.LoadIntrinsics(_configPath.Text);
            if (k != null) Log(string.Format("✔ 内参已加载 (fx={0:F1}, cx={1:F1})", k.Fx, k.Cx), Color.Green);
            else Log("✖ 未找到内参(calibration_config.json)，请先完成 Step 0A。", Color.DarkOrange);

            if (real)
            {
                try
                {
                    using (var st = new CalibrationBench.UI.Acquisition.Real.RealRotaryStage(_stagePort.Text))
                        Log("✔ 旋转台串口 " + _stagePort.Text + " 打开成功，STAT=" + st.IsSettled(), Color.Green);
                }
                catch (Exception ex) { Log("✖ 旋转台 " + _stagePort.Text + "：" + ex.Message, Color.Firebrick); }
            }
            else Log("· 数据源=模拟：旋转台/相机/IMU 均为模拟。", Color.DimGray);

            ISceneCapture selftestScene = null;
            try
            {
                selftestScene = MakeScene(BuildSettings());
                var f = selftestScene.Capture(0);
                Log(string.Format("✔ 场景采集一帧成功：offsetPnp=({0:F2},{1:F2})mm, H={2:F1}mm, θ_img={3:F2}°",
                    f.OffsetPnpE_mm, f.OffsetPnpN_mm, f.H_mm, f.ThetaImgBoardDeg), Color.Green);
            }
            catch (Exception ex) { Log("✖ 场景采集：" + ex.Message, Color.Firebrick); }
            finally
            {
                var d = selftestScene as IDisposable;
                if (d != null) d.Dispose();   // T15：真实源相机/IMU 释放
            }

            Log("自检完成。", Color.Black); Log("", Color.Black);
        }

        /// <summary>约束指标（§6.2）：标定开始前录入判据阈值，落盘 calibration_thresholds.json。</summary>
        private void RunThresholds()
        {
            using (var f = new CalibrationBench.UI.Wizards.ThresholdsForm(_configPath.Text))
            {
                f.ShowDialog(this);
            }
            // 改完后刷新界面下限与日志
            ApplyThresholdsToUi();
            Log("约束指标：" + LoadThresholdsSafe().Summary(), Color.DimGray);
        }

        /// <summary>把当前生效阈值同步到界面控件(方位数下限、0A 提示等)。</summary>
        private void ApplyThresholdsToUi()
        {
            try
            {
                var th = LoadThresholdsSafe();
                if (_azCount.Minimum != th.AzimuthCountMin) _azCount.Minimum = th.AzimuthCountMin;
                if (_azCount.Value < th.AzimuthCountMin) _azCount.Value = th.AzimuthCountMin;
            }
            catch (Exception ex) { Log("⚠ 应用阈值到界面失败：" + ex.Message, Color.DarkOrange); }
        }

        private void SetStatus(string text, Color c) { _status.Text = text; _status.ForeColor = c; }

        private void Log(string text, Color c)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => Log(text, c))); return; }
            _log.SelectionStart = _log.TextLength;
            _log.SelectionColor = c;
            _log.AppendText(text + Environment.NewLine);
            _log.SelectionColor = _log.ForeColor;
            _log.ScrollToCaret();
        }
    }
}
