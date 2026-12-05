using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Wit.SDK.Modular.WitSensorApi.Modular.BWT901BLE;
using Wit.SDK.Modular.Sensor.Modular.DataProcessor.Constant;
using Wit.SDK.Device.Device.Device.DKey;
using Wit.Bluetooth.WinBlue.Utils;
using Wit.Bluetooth.WinBlue.Interface;
using dsat.CalibrationPanels;
using dsat.Camera;

namespace dsat_adj
{
    /// <summary>
    /// dsat_adj 主窗口 —— 出厂校验标定工具。
    /// 提供 BLE 传感器连接、相机连接，以及全部标定/校准功能入口。
    /// </summary>
    public class AdjMainForm : Form
    {
        private static readonly Color ThemeAppBackground = Color.FromArgb(233, 238, 236);
        private static readonly Color ThemePanelBackground = Color.FromArgb(248, 250, 247);
        private static readonly Color ThemeBorder = Color.FromArgb(102, 124, 143);
        private static readonly Color ThemeTitle = Color.FromArgb(30, 56, 77);
        private static readonly Color ThemeText = Color.FromArgb(35, 52, 64);
        private static readonly Color ThemeButton = Color.FromArgb(48, 94, 127);
        private static readonly Color ThemeButtonHover = Color.FromArgb(62, 112, 148);
        private static readonly Color ThemeButtonActive = Color.FromArgb(53, 122, 58);
        private static readonly Color ThemeAccentButton = Color.FromArgb(190, 96, 28);
        private static readonly Color ThemeInputBack = Color.FromArgb(254, 255, 252);

        private readonly IWinBlueManager _bluetoothManager = WinBlueFactory.GetInstance();
        private readonly Dictionary<string, Bwt901ble> _foundDevices = new Dictionary<string, Bwt901ble>();
        private readonly Dictionary<string, string> _deviceMacMap = new Dictionary<string, string>();
        private readonly object _foundDeviceLock = new object();
        private readonly CameraManager _cameraManager = new CameraManager();

        /// <summary>线程安全地取当前已发现设备快照（供 UI/刷新线程遍历）。</summary>
        private List<KeyValuePair<string, Bwt901ble>> SnapshotDevices()
        {
            lock (_foundDeviceLock)
            {
                return new List<KeyValuePair<string, Bwt901ble>>(_foundDevices);
            }
        }

        /// <summary>线程安全地取设备数量。</summary>
        private int DeviceCount()
        {
            lock (_foundDeviceLock)
            {
                return _foundDevices.Count;
            }
        }

        private bool _isSensorConnected;
        private bool _isCameraConnected;
        private bool _isSensorConnecting;
        private bool _isCameraConnecting;
        private bool _isMagCalibrating;
        private bool _isLogging;
        private string _bluetoothFilterName = "WT901BLE68";
        private long _recordCount;
        private float _dpiScale = 1f;
        private dsat.Sampling.SamplingLogger _samplingLogger;

        private TextBox sensorNameTextBox;
        private Button sensorConnectButton;
        private Panel sensorStatusLight;
        private Label sensorStatusLabel;
        private Button samplingStartButton;
        private Button samplingStopButton;
        private Label samplingStatusLabel;

        private TextBox cameraIpTextBox;
        private Button cameraConnectButton;
        private Panel cameraStatusLight;
        private Label cameraStatusLabel;

        private RichTextBox sensorDataBox;

        private Button magCalibrationButton;
        private Button appliedCalibrationButton;
        private Button chipTimeCalibrationButton;
        private Button cameraCalibButton;
        private Button mountingCalibButton;
        private Button instrumentCalibButton;
        private Button importCalibButton;
        private Button genFactoryReportButton;

        private System.Windows.Forms.Timer _refreshTimer;

        public AdjMainForm()
        {
            Text = "数字对中调节仪校准台";
            StartPosition = FormStartPosition.CenterScreen;
            Font = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = ThemeAppBackground;
            ForeColor = ThemeText;
            ClientSize = new Size(1020, 760);
            MinimumSize = new Size(900, 640);

            BuildLayout();
            BuildConnectionGroup();
            BuildCalibrationGroup();
            BuildSensorDataGroup();
            ApplyTheme();

            using (Graphics g = CreateGraphics())
                _dpiScale = g.DpiY / 96f;

            Load += AdjMainForm_Load;
            FormClosing += AdjMainForm_FormClosing;
        }

        private void AdjMainForm_Load(object sender, EventArgs e)
        {
            string ver = "V1.0";
            Text = "数字对中调节仪校准台 " + ver;

            sensorStatusLight.BackColor = Color.Red;
            cameraStatusLight.BackColor = Color.Red;

            _refreshTimer = new System.Windows.Forms.Timer { Interval = 200 };
            _refreshTimer.Tick += RefreshTimer_Tick;
            _refreshTimer.Start();
        }

        private void BuildLayout()
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Padding = new Padding(10),
                BackColor = ThemeAppBackground
            };
            root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            _connectionPanel = new Panel { Dock = DockStyle.Top, AutoSize = true, BackColor = ThemeAppBackground };
            _calibPanel = new Panel { Dock = DockStyle.Fill, BackColor = ThemeAppBackground };
            _dataPanel = new Panel { Dock = DockStyle.Bottom, Height = 220, BackColor = ThemeAppBackground };

            root.Controls.Add(_connectionPanel, 0, 0);

            // 标签页：① 设备标定(原有功能) ② 校准台工作区(采集编排/四步/出厂报告)
            _tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold, GraphicsUnit.Point)
            };

            var tabDevice = new TabPage("设备标定") { BackColor = ThemeAppBackground, Padding = new Padding(6) };
            var deviceHost = new Panel { Dock = DockStyle.Fill, BackColor = ThemeAppBackground };
            deviceHost.Controls.Add(_calibPanel);
            deviceHost.Controls.Add(_dataPanel);
            _calibPanel.Dock = DockStyle.Fill;
            _dataPanel.Dock = DockStyle.Bottom;
            tabDevice.Controls.Add(deviceHost);

            var tabBench = new TabPage("校准台工作区") { BackColor = ThemeAppBackground, Padding = new Padding(6) };
            _benchPanel = new CalibrationBenchPanel();
            tabBench.Controls.Add(_benchPanel);

            _tabs.TabPages.Add(tabDevice);
            _tabs.TabPages.Add(tabBench);
            root.Controls.Add(_tabs, 0, 1);
        }

        private TabControl _tabs;
        private CalibrationBenchPanel _benchPanel;
        private Panel _connectionPanel;
        private Panel _calibPanel;
        private Panel _dataPanel;

        private void BuildConnectionGroup()
        {
            var group = CreateGroupBox("设备连接");
            _connectionPanel.Controls.Add(group);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 5,
                Padding = new Padding(6, 4, 6, 4)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 90));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 80));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            group.Controls.Add(grid);

            // 传感器行
            sensorStatusLabel = new Label
            {
                Text = "传感器:",
                AutoSize = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            };
            sensorStatusLight = new Panel { Size = new Size(14, 14) };
            sensorStatusLight.Paint += StatusLight_Paint;
            sensorStatusLight.BackColorChanged += (s, e) => sensorStatusLight.Invalidate();

            var sensorRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false
            };
            sensorRow.Controls.Add(sensorStatusLabel);
            sensorRow.Controls.Add(sensorStatusLight);
            grid.Controls.Add(sensorRow, 0, 0);
            grid.SetColumnSpan(sensorRow, 3);

            sensorNameTextBox = CreateTextBox(_bluetoothFilterName);
            sensorNameTextBox.Dock = DockStyle.Fill;
            sensorNameTextBox.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(sensorNameTextBox, 0, 1);
            grid.SetColumnSpan(sensorNameTextBox, 2);

            sensorConnectButton = CreateButton("连接", 74, false);
            sensorConnectButton.Dock = DockStyle.Fill;
            sensorConnectButton.Margin = new Padding(0, 1, 0, 1);
            sensorConnectButton.Click += SensorConnectButton_Click;
            grid.Controls.Add(sensorConnectButton, 2, 1);

            // 相机行
            cameraStatusLabel = new Label
            {
                Text = "相机:",
                AutoSize = true,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            };
            cameraStatusLight = new Panel { Size = new Size(14, 14) };
            cameraStatusLight.Paint += StatusLight_Paint;
            cameraStatusLight.BackColorChanged += (s, e) => cameraStatusLight.Invalidate();

            var cameraRow = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false
            };
            cameraRow.Controls.Add(cameraStatusLabel);
            cameraRow.Controls.Add(cameraStatusLight);
            grid.Controls.Add(cameraRow, 0, 2);
            grid.SetColumnSpan(cameraRow, 3);

            cameraIpTextBox = CreateTextBox(_cameraManager.CameraIp);
            cameraIpTextBox.Dock = DockStyle.Fill;
            cameraIpTextBox.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(cameraIpTextBox, 0, 3);
            grid.SetColumnSpan(cameraIpTextBox, 2);

            cameraConnectButton = CreateButton("连接", 74, false);
            cameraConnectButton.Dock = DockStyle.Fill;
            cameraConnectButton.Margin = new Padding(0, 1, 0, 1);
            cameraConnectButton.Click += CameraConnectButton_Click;
            grid.Controls.Add(cameraConnectButton, 2, 3);

            // 采样行
            samplingStartButton = CreateButton("开始采样", 90, true);
            samplingStartButton.Dock = DockStyle.Fill;
            samplingStartButton.Margin = new Padding(0, 1, 2, 1);
            samplingStartButton.Click += SamplingStartButton_Click;
            grid.Controls.Add(samplingStartButton, 0, 4);
            grid.SetColumnSpan(samplingStartButton, 1);

            samplingStopButton = CreateButton("停止采样", 90, false);
            samplingStopButton.Dock = DockStyle.Fill;
            samplingStopButton.Margin = new Padding(2, 1, 0, 1);
            samplingStopButton.Enabled = false;
            samplingStopButton.Click += SamplingStopButton_Click;
            grid.Controls.Add(samplingStopButton, 1, 4);

            samplingStatusLabel = new Label
            {
                Text = "采样: 未开始",
                AutoSize = false,
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft
            };
            grid.Controls.Add(samplingStatusLabel, 2, 4);
        }

        private void BuildCalibrationGroup()
        {
            var group = CreateGroupBox("校准与标定");
            _calibPanel.Controls.Add(group);

            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 6,
                Padding = new Padding(6, 4, 6, 4)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int i = 0; i < 4; i++)
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(40)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(34)));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            group.Controls.Add(grid);

            // 现场项
            magCalibrationButton = CreateButton("磁场校准", 102, false);
            magCalibrationButton.Dock = DockStyle.Fill;
            magCalibrationButton.Click += MagCalibrationButton_Click;
            grid.Controls.Add(magCalibrationButton, 0, 0);

            // 出厂标定项：相机标定 / 安装角标定 / 航向标定 按 Step 0A→0B→0C 自上而下排列
            cameraCalibButton = CreateButton("Step 0A 相机标定", 102, false);
            cameraCalibButton.Dock = DockStyle.Fill;
            cameraCalibButton.Click += CameraCalibButton_Click;
            grid.Controls.Add(cameraCalibButton, 1, 0);

            chipTimeCalibrationButton = CreateButton("Chip Time 校准", 102, false);
            chipTimeCalibrationButton.Dock = DockStyle.Fill;
            chipTimeCalibrationButton.Click += ChipTimeCalibrationButton_Click;
            grid.Controls.Add(chipTimeCalibrationButton, 0, 1);

            mountingCalibButton = CreateButton("Step 0B 安装角标定", 102, false);
            mountingCalibButton.Dock = DockStyle.Fill;
            mountingCalibButton.Click += MountingCalibButton_Click;
            grid.Controls.Add(mountingCalibButton, 1, 1);

            appliedCalibrationButton = CreateButton("加计校准", 102, false);
            appliedCalibrationButton.Dock = DockStyle.Fill;
            appliedCalibrationButton.Click += AppliedCalibrationButton_Click;
            grid.Controls.Add(appliedCalibrationButton, 0, 2);

            instrumentCalibButton = CreateButton("Step 0C 航向标定", 102, false);
            instrumentCalibButton.Dock = DockStyle.Fill;
            instrumentCalibButton.Click += InstrumentCalibButton_Click;
            grid.Controls.Add(instrumentCalibButton, 1, 2);

            importCalibButton = CreateButton("导入出厂校准 / 现场参数(H·D)", 0, false);
            importCalibButton.Dock = DockStyle.Fill;
            importCalibButton.Click += ImportCalibButton_Click;
            grid.Controls.Add(importCalibButton, 0, 3);
            grid.SetColumnSpan(importCalibButton, 2);

            genFactoryReportButton = CreateButton("生成设备出厂校准报告", 0, false);
            genFactoryReportButton.Dock = DockStyle.Fill;
            genFactoryReportButton.Click += GenFactoryReportButton_Click;
            grid.Controls.Add(genFactoryReportButton, 0, 4);
            grid.SetColumnSpan(genFactoryReportButton, 2);

            var tip = new Label
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                ForeColor = ThemeText,
                Margin = new Padding(2, 4, 2, 2),
                Text = "『生成设备出厂校准报告』按已归档的 0D 结果重新出报告（不重算），用于测量回检。"
            };
            grid.Controls.Add(tip, 0, 5);
            grid.SetColumnSpan(tip, 2);
        }

        private void BuildSensorDataGroup()
        {
            var group = CreateGroupBox("传感器数据");
            _dataPanel.Controls.Add(group);

            sensorDataBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                ScrollBars = RichTextBoxScrollBars.Vertical,
                BackColor = ThemeInputBack,
                ForeColor = ThemeText,
                Font = new Font("Consolas", 9F, FontStyle.Regular, GraphicsUnit.Point),
                Height = 140
            };
            group.Controls.Add(sensorDataBox);
        }

        // ── 控件创建辅助 ──

        private GroupBox CreateGroupBox(string title)
        {
            var gb = new GroupBox
            {
                Text = title,
                Dock = DockStyle.Fill,
                BackColor = ThemePanelBackground,
                ForeColor = ThemeTitle,
                Font = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold, GraphicsUnit.Point)
            };
            gb.Paint += GroupBoxHeader_Paint;
            return gb;
        }

        private TextBox CreateTextBox(string text)
        {
            return new TextBox
            {
                Text = text,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = ThemeInputBack,
                ForeColor = ThemeText,
                Font = Font
            };
        }

        private Button CreateButton(string text, int width, bool accent)
        {
            var btn = new Button { Text = text, Height = 30, UseVisualStyleBackColor = false };
            if (width > 0) btn.Width = width;
            StyleButton(btn, accent);
            return btn;
        }

        private void StyleButton(Button button, bool accent)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = ThemeBorder;
            button.BackColor = accent ? ThemeAccentButton : ThemeButton;
            button.ForeColor = Color.White;
            button.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            button.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(212, 115, 44) : ThemeButtonHover;
            button.FlatAppearance.MouseDownBackColor = accent ? Color.FromArgb(165, 82, 22) : Color.FromArgb(42, 81, 110);
        }

        private int Dpi(int designPixels)
        {
            return (int)Math.Ceiling(designPixels * _dpiScale);
        }

        private void ApplyTheme()
        {
            SuspendLayout();
            foreach (Control ctrl in Controls)
                ApplyThemeRecursive(ctrl);
            ResumeLayout();
        }

        private void ApplyThemeRecursive(Control parent)
        {
            foreach (Control ctrl in parent.Controls)
            {
                if (ctrl is GroupBox)
                {
                    ctrl.BackColor = ThemePanelBackground;
                    ctrl.ForeColor = ThemeTitle;
                }
                else if (ctrl is Button)
                {
                    // 按钮样式在创建时已设置
                }
                else if (ctrl is TextBox)
                {
                    ctrl.BackColor = ThemeInputBack;
                    ctrl.ForeColor = ThemeText;
                }
                else if (ctrl is RichTextBox)
                {
                    ctrl.BackColor = ThemeInputBack;
                    ctrl.ForeColor = ThemeText;
                }
                else if (ctrl is Label)
                {
                    ctrl.ForeColor = ThemeText;
                }

                if (ctrl.HasChildren)
                    ApplyThemeRecursive(ctrl);
            }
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
                    ThemeTitle,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private void StatusLight_Paint(object sender, PaintEventArgs e)
        {
            Panel light = (Panel)sender;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle ring = new Rectangle(1, 1, light.Width - 3, light.Height - 3);
            Rectangle fill = new Rectangle(3, 3, light.Width - 7, light.Height - 7);

            using (SolidBrush fillBrush = new SolidBrush(light.BackColor))
            using (Pen ringPen = new Pen(ThemeBorder, 2f))
            {
                e.Graphics.FillEllipse(fillBrush, fill);
                e.Graphics.DrawEllipse(ringPen, ring);
            }
        }

        // ── 传感器连接 ──

        private void SensorConnectButton_Click(object sender, EventArgs e)
        {
            if (!_isSensorConnected && !_isSensorConnecting)
            {
                string filterName = sensorNameTextBox.Text.Trim();
                if (string.IsNullOrEmpty(filterName))
                {
                    MessageBox.Show("请输入蓝牙名称关键字", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _bluetoothFilterName = filterName;

                lock (_foundDeviceLock)
                {
                    _foundDevices.Clear();
                    _deviceMacMap.Clear();
                }
                System.Threading.Interlocked.Exchange(ref _recordCount, 0);

                _isSensorConnecting = true;
                sensorConnectButton.Enabled = false;
                sensorConnectButton.Text = "连接中";
                sensorStatusLight.BackColor = Color.Yellow;

                _bluetoothManager.OnDeviceFound -= BluetoothManager_OnDeviceFound;
                _bluetoothManager.OnDeviceFound += BluetoothManager_OnDeviceFound;
                _bluetoothManager.StartScan();

                System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 5000 };
                timer.Tick += (s, ev) =>
                {
                    timer.Stop();
                    timer.Dispose();
                    _isSensorConnecting = false;

                    if (DeviceCount() > 0)
                    {
                        _isSensorConnected = true;
                        sensorConnectButton.Text = "已连接";
                        sensorConnectButton.Enabled = false;
                        sensorStatusLight.BackColor = Color.Green;
                        System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 800 };
                        t.Tick += (ts, te) =>
                        {
                            t.Stop();
                            t.Dispose();
                            sensorConnectButton.Text = "断开";
                            sensorConnectButton.Enabled = true;
                        };
                        t.Start();
                    }
                    else
                    {
                        sensorConnectButton.Text = "连接";
                        sensorConnectButton.Enabled = true;
                        sensorStatusLight.BackColor = Color.Red;
                        MessageBox.Show("未搜索到设备，请检查蓝牙是否开启", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                };
                timer.Start();
            }
            else if (_isSensorConnected)
            {
                var snapshot = SnapshotDevices();
                foreach (var kv in snapshot)
                {
                    kv.Value.Close();
                }
                lock (_foundDeviceLock)
                {
                    _foundDevices.Clear();
                    _deviceMacMap.Clear();
                }
                _bluetoothManager.StopScan();

                _isSensorConnected = false;
                sensorConnectButton.Text = "连接";
                sensorConnectButton.Enabled = true;
                sensorStatusLight.BackColor = Color.Red;
            }
        }

        private void BluetoothManager_OnDeviceFound(string mac, string deviceName)
        {
            if (deviceName != null && deviceName.Contains(_bluetoothFilterName))
            {
                Bwt901ble device = null;
                lock (_foundDeviceLock)
                {
                    if (!_foundDevices.ContainsKey(mac))
                    {
                        device = new Bwt901ble(mac, deviceName);
                        _foundDevices.Add(mac, device);
                        _deviceMacMap[device.GetDeviceName()] = mac;
                    }
                }

                if (device != null)
                {
                    // WinRT 的 GetGattServicesForUuidAsync 必须在 UI 线程调用，
                    // 蓝牙回调在后台线程，需投递到 UI 线程执行 Open()
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            device.Open();
                            device.OnRecord += Bwt901ble_OnRecord;
                            sensorStatusLight.BackColor = Color.Green;
                        }));
                    }
                    catch
                    {
                        // 回退：直接调用
                        device.Open();
                        device.OnRecord += Bwt901ble_OnRecord;
                    }
                }
            }
        }

        private void Bwt901ble_OnRecord(Bwt901ble device)
        {
            System.Threading.Interlocked.Increment(ref _recordCount);

            if (_isLogging && _samplingLogger != null && _samplingLogger.IsRecording)
            {
                var record = new dsat.Sampling.SamplingRecord
                {
                    DeviceMAC = _deviceMacMap.ContainsKey(device.GetDeviceName()) ? _deviceMacMap[device.GetDeviceName()] : "",
                    DeviceName = device.GetDeviceName(),
                    AccX = device.GetDeviceData(WitSensorKey.AccX),
                    AccY = device.GetDeviceData(WitSensorKey.AccY),
                    AccZ = device.GetDeviceData(WitSensorKey.AccZ),
                    GyroX = device.GetDeviceData(WitSensorKey.AsX),
                    GyroY = device.GetDeviceData(WitSensorKey.AsY),
                    GyroZ = device.GetDeviceData(WitSensorKey.AsZ),
                    AngleX = device.GetDeviceData(WitSensorKey.AngleX),
                    AngleY = device.GetDeviceData(WitSensorKey.AngleY),
                    AngleZ = device.GetDeviceData(WitSensorKey.AngleZ),
                    MagX = device.GetDeviceData(WitSensorKey.HX),
                    MagY = device.GetDeviceData(WitSensorKey.HY),
                    MagZ = device.GetDeviceData(WitSensorKey.HZ),
                    MagM = device.GetDeviceData(WitSensorKey.HM),
                    Q0 = device.GetDeviceData(WitSensorKey.Q0),
                    Q1 = device.GetDeviceData(WitSensorKey.Q1),
                    Q2 = device.GetDeviceData(WitSensorKey.Q2),
                    Q3 = device.GetDeviceData(WitSensorKey.Q3),
                    Temperature = device.GetDeviceData(WitSensorKey.T),
                    PowerPercent = device.GetDeviceData(WitSensorKey.PowerPercent),
                    ChipTime = device.GetDeviceData(WitSensorKey.ChipTime) ?? "",
                    VersionNumber = device.GetDeviceData(WitSensorKey.VersionNumber) ?? "",
                    SerialNumber = device.GetDeviceData(WitSensorKey.SerialNumber) ?? ""
                };
                _samplingLogger.WriteRecord(record);
            }
        }

        // ── 相机连接 ──

        private async void CameraConnectButton_Click(object sender, EventArgs e)
        {
            if (_isCameraConnected)
            {
                _isCameraConnected = false;
                cameraConnectButton.Text = "连接";
                cameraConnectButton.Enabled = true;
                cameraStatusLight.BackColor = Color.Red;
                return;
            }
            if (_isCameraConnecting) return;

            string ip = cameraIpTextBox.Text.Trim();
            if (string.IsNullOrEmpty(ip))
            {
                MessageBox.Show("请输入相机IP地址", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _cameraManager.CameraIp = ip;
            _isCameraConnecting = true;
            cameraConnectButton.Enabled = false;
            cameraConnectButton.Text = "连接中";
            cameraStatusLight.BackColor = Color.Yellow;

            try
            {
                bool result = await System.Threading.Tasks.Task.Run(() => _cameraManager.TestConnection());
                _isCameraConnecting = false;

                if (result)
                {
                    _isCameraConnected = true;
                    cameraStatusLight.BackColor = Color.Green;
                    cameraConnectButton.Text = "已连接";
                    cameraConnectButton.Enabled = false;
                    System.Windows.Forms.Timer t = new System.Windows.Forms.Timer { Interval = 800 };
                    t.Tick += (ts, te) =>
                    {
                        t.Stop();
                        t.Dispose();
                        cameraConnectButton.Text = "断开";
                        cameraConnectButton.Enabled = true;
                    };
                    t.Start();
                }
                else
                {
                    cameraConnectButton.Text = "连接";
                    cameraConnectButton.Enabled = true;
                    cameraStatusLight.BackColor = Color.Red;
                    MessageBox.Show("连接相机失败，请检查IP地址和网络", "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                _isCameraConnecting = false;
                _isCameraConnected = false;
                cameraConnectButton.Text = "连接";
                cameraConnectButton.Enabled = true;
                cameraStatusLight.BackColor = Color.Red;
                MessageBox.Show("连接相机异常: " + ex.Message, "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ── 采样控制 ──

        private void SamplingStartButton_Click(object sender, EventArgs e)
        {
            if (_isLogging) return;
            try
            {
                _samplingLogger = new dsat.Sampling.SamplingLogger();
                string logDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IMU_sample", "record");
                Directory.CreateDirectory(logDir);
                string deviceInfo = "BWT901BLE";
                if (DeviceCount() > 0)
                    deviceInfo = SnapshotDevices().First().Value.GetDeviceName();
                _samplingLogger.StartRecording(logDir, deviceInfo);
                _isLogging = true;
                samplingStartButton.Enabled = false;
                samplingStopButton.Enabled = true;
                samplingStatusLabel.Text = "采样: 记录中...";
                samplingStatusLabel.ForeColor = Color.DarkGreen;
            }
            catch (Exception ex)
            {
                MessageBox.Show("开始采样失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SamplingStopButton_Click(object sender, EventArgs e)
        {
            if (!_isLogging || _samplingLogger == null) return;
            try
            {
                string path = _samplingLogger.StopRecording();
                int count = _samplingLogger.SampleCount;
                _isLogging = false;
                samplingStartButton.Enabled = true;
                samplingStopButton.Enabled = false;
                samplingStatusLabel.Text = string.Format("采样: 已停止 ({0} 条, {1})", count,
                    path != null ? System.IO.Path.GetFileName(path) : "");
                samplingStatusLabel.ForeColor = Color.DimGray;
                MessageBox.Show(string.Format("采样完成: {0} 条\n保存到: {1}", count, path),
                    "采样停止", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("停止采样失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        // ── 数据刷新 ──

        private void RefreshTimer_Tick(object sender, EventArgs e)
        {
            var data = new System.Text.StringBuilder();
            bool hasOpen = false;
            var devices = SnapshotDevices();

            foreach (var kv in devices)
            {
                Bwt901ble dev = kv.Value;
                if (dev.IsOpen())
                {
                    hasOpen = true;
                    data.Append("═══════════════════════════════════════════\n");
                    data.Append("设备: ").Append(dev.GetDeviceName()).Append("  MAC: ").Append(kv.Key).Append("\n");
                    data.Append("───────────────────────────────────────────\n");
                    data.Append(GetDeviceData(dev)).Append("\r\n");
                }
                else
                {
                    data.Append("═══════════════════════════════════════════\n");
                    data.Append("设备: ").Append(dev.GetDeviceName()).Append("  MAC: ").Append(kv.Key).Append("\n");
                    data.Append("状态: GATT连接中... (IsOpen=False)\n");
                }
            }

            if (devices.Count == 0 && _isSensorConnected)
                data.Clear().Append("正在搜索传感器...\n");

            try
            {
                sensorStatusLight.BackColor = hasOpen ? Color.Green : (_isSensorConnected ? Color.Yellow : Color.Red);
            }
            catch { }

            try
            {
                sensorDataBox.Invoke(new Action(() => sensorDataBox.Text = data.ToString()));
            }
            catch { }
        }

        private string GetDeviceData(Bwt901ble dev)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("采样时间: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("\n");
            sb.Append(dev.GetDeviceName()).Append("\n");
            sb.Append("BLE诊断: ").Append(dev.GetConnectionDiag()).Append("\n");
            long count = System.Threading.Interlocked.Read(ref _recordCount);
            sb.Append("推送计数: ").Append(count).Append(" 条\n");
            double? accX = dev.GetDeviceData(WitSensorKey.AccX);
            if (accX == null)
                sb.Append("AccX:等待数据...").Append("\n");
            else
            {
                sb.Append("AccX:").Append(accX.Value.ToString("F3")).Append("g \t");
                sb.Append("AccY:").Append(dev.GetDeviceData(WitSensorKey.AccY).Value.ToString("F3")).Append("g \t");
                sb.Append("AccZ:").Append(dev.GetDeviceData(WitSensorKey.AccZ).Value.ToString("F3")).Append("g \n");
                sb.Append("GyroX:").Append(dev.GetDeviceData(WitSensorKey.AsX).Value.ToString("F3")).Append("°/s \t");
                sb.Append("GyroY:").Append(dev.GetDeviceData(WitSensorKey.AsY).Value.ToString("F3")).Append("°/s \t");
                sb.Append("GyroZ:").Append(dev.GetDeviceData(WitSensorKey.AsZ).Value.ToString("F3")).Append("°/s \n");
                sb.Append("AngleX:").Append(dev.GetDeviceData(WitSensorKey.AngleX).Value.ToString("F3")).Append("° \t");
                sb.Append("AngleY:").Append(dev.GetDeviceData(WitSensorKey.AngleY).Value.ToString("F3")).Append("° \t");
                sb.Append("AngleZ:").Append(dev.GetDeviceData(WitSensorKey.AngleZ).Value.ToString("F3")).Append("° \n");
                sb.Append("MagX:").Append(dev.GetDeviceData(WitSensorKey.HX).Value.ToString("F1")).Append("uT \t");
                sb.Append("MagY:").Append(dev.GetDeviceData(WitSensorKey.HY).Value.ToString("F1")).Append("uT \t");
                sb.Append("MagZ:").Append(dev.GetDeviceData(WitSensorKey.HZ).Value.ToString("F1")).Append("uT \n");
            }
            return sb.ToString();
        }

        // ── 校准/标定按钮 ──

        private void AppliedCalibrationButton_Click(object sender, EventArgs e)
        {
            foreach (var kv in SnapshotDevices())
            {
                Bwt901ble dev = kv.Value;
                if (!dev.IsOpen()) return;
                try
                {
                    dev.UnlockReg();
                    dev.AppliedCalibration();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                    return;
                }
            }
        }

        private void ChipTimeCalibrationButton_Click(object sender, EventArgs e)
        {
            if (DeviceCount() == 0)
            {
                MessageBox.Show("没有已连接的设备", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            DateTime now = DateTime.Now;
            foreach (var kv in SnapshotDevices())
            {
                Bwt901ble dev = kv.Value;
                if (!dev.IsOpen()) continue;
                try
                {
                    dev.UnlockReg();
                    dev.SetChipTime(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second, now.Millisecond);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                    return;
                }
            }
            MessageBox.Show("ChipTime 校准完成，已同步为: " + now.ToString("yyyy-MM-dd HH:mm:ss.fff"), "校准成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void MagCalibrationButton_Click(object sender, EventArgs e)
        {
            if (!_isMagCalibrating)
            {
                foreach (var kv in SnapshotDevices())
                {
                    Bwt901ble dev = kv.Value;
                    if (!dev.IsOpen()) return;
                    try
                    {
                        dev.UnlockReg();
                        dev.StartFieldCalibration();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message);
                        return;
                    }
                }

                _isMagCalibrating = true;
                magCalibrationButton.BackColor = ThemeButtonActive;
                magCalibrationButton.Text = "磁场校准中... (再次点击停止)";
                MessageBox.Show("开始磁场校准,请绕传感器XYZ三轴各转一圈,转完以后再次点击按钮结束校准");
            }
            else
            {
                foreach (var kv in SnapshotDevices())
                {
                    Bwt901ble dev = kv.Value;
                    if (!dev.IsOpen()) return;
                    try
                    {
                        dev.UnlockReg();
                        dev.EndFieldCalibration();
                    }
                    catch (Exception ex)
                    {
                        MessageBox.Show(ex.Message);
                        return;
                    }
                }

                _isMagCalibrating = false;
                magCalibrationButton.BackColor = ThemeButton;
                magCalibrationButton.Text = "磁场校准";
                MessageBox.Show("磁场校准完成。软硬铁参数已写入 IMU。", "磁场校准", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        private void CameraCalibButton_Click(object sender, EventArgs e)
        {
            // 傻瓜式出厂 0A 向导：板参数确认 → 拍照15张(预览+一键拍摄) → 标定 → 确认写入 config
            string configPath = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "calibration_config.json");
            using (var wizard = new ZeroAFactoryWizardForm(
                cameraIpTextBox.Text.Trim(),
                configPath,
                AppDomain.CurrentDomain.BaseDirectory,
                msg => AppendCalibLog(msg)))
            {
                wizard.ShowDialog(this);
            }
        }

        /// <summary>向主界面数据框追加一行日志(线程安全)。</summary>
        private void AppendCalibLog(string msg)
        {
            try
            {
                if (sensorDataBox.IsDisposed) return;
                if (sensorDataBox.InvokeRequired)
                {
                    sensorDataBox.BeginInvoke(new Action<string>(AppendCalibLog), msg);
                    return;
                }
                sensorDataBox.AppendText(DateTime.Now.ToString("HH:mm:ss") + " " + msg + Environment.NewLine);
            }
            catch { }
        }

        private void InstrumentCalibButton_Click(object sender, EventArgs e)
        {
            using (var panel = new HeadingCalibrationPanelForm(AppDomain.CurrentDomain.BaseDirectory, TryGetCurrentImuAngles))
            {
                panel.ShowDialog(this);
            }
        }

        private void MountingCalibButton_Click(object sender, EventArgs e)
        {
            using (var panel = new MountingCalibrationPanelForm(AppDomain.CurrentDomain.BaseDirectory, TryGetCurrentImuAngles))
            {
                panel.ShowDialog(this);
            }
        }

        private void ImportCalibButton_Click(object sender, EventArgs e)
        {
            using (var panel = new CalibrationImportPanelForm(AppDomain.CurrentDomain.BaseDirectory))
            {
                panel.ShowDialog(this);
            }
        }

        /// <summary>
        /// 生成设备出厂校准报告：转到校准台工作区执行（按已归档 0D 结果出报告，不重算）。
        /// </summary>
        private void GenFactoryReportButton_Click(object sender, EventArgs e)
        {
            if (_tabs != null && _benchPanel != null)
            {
                foreach (TabPage page in _tabs.TabPages)
                {
                    if (page.Text == "校准台工作区")
                    {
                        _tabs.SelectedTab = page;
                        break;
                    }
                }
                _benchPanel.RunReportFromUi();
            }
        }

        private bool TryGetCurrentImuAngles(out double angleX, out double angleY, out double angleZ)
        {
            angleX = 0;
            angleY = 0;
            angleZ = 0;

            if (DeviceCount() == 0)
                return false;

            var first = SnapshotDevices().First().Value;
            if (first == null || !first.IsOpen())
                return false;

            angleX = first.GetDeviceData(WitSensorKey.AngleX) ?? 0;
            angleY = first.GetDeviceData(WitSensorKey.AngleY) ?? 0;
            angleZ = first.GetDeviceData(WitSensorKey.AngleZ) ?? 0;
            return true;
        }

        private void AdjMainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (_refreshTimer != null)
            {
                _refreshTimer.Stop();
                _refreshTimer.Dispose();
                _refreshTimer = null;
            }

            foreach (var kv in SnapshotDevices())
            {
                try { kv.Value.Close(); } catch { }
            }
            lock (_foundDeviceLock)
            {
                _foundDevices.Clear();
                _deviceMacMap.Clear();
            }

            _bluetoothManager.OnDeviceFound -= BluetoothManager_OnDeviceFound;
            _bluetoothManager.StopScan();
            _bluetoothManager.Dispose();

            if (_cameraManager != null)
                _cameraManager.Dispose();

            // 兜底终止残留子进程（demo_jpeg_app / demo_h264_app / ffmpeg）
            ChildProcessGuard.Shutdown();
        }
    }
}
