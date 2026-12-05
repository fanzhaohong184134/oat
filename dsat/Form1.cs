using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Wit.SDK.Modular.Sensor.Modular.DataProcessor.Constant;
using Wit.SDK.Modular.WitSensorApi.Modular.BWT901BLE;
using Wit.SDK.Device.Device.Device.DKey;
using Wit.Bluetooth.WinBlue.Utils;
using Wit.Bluetooth.WinBlue.Interface;
using dsat.Sampling;
using dsat.Camera;
using dsat.CalibrationPanels;
using dsat.DataProcessing.Calibration;
using dsat.DataProcessing.PostProcessing;

namespace dsat
{   
    /// <summary>
    /// 程序主窗口
    /// 说明：
    /// 1.本程序是维特智能开发的BWT901BLE九轴传感器示例程序
    /// 2.适用示例程序前请咨询技术支持,询问本示例程序是否支持您的传感器
    /// 3.使用前请了解传感器的通信协议
    /// 4.本程序只有一个窗口,所有逻辑都在这里
    /// 
    /// Program Main Window
    /// Explanation:
    /// 1. This program is an example program for the BWT901BLE nine axis sensor developed by Weite Intelligence
    /// 2. Before applying the sample program, please consult technical support and ask if this sample program supports your sensor
    /// 3. Please understand the communication protocol of the sensor before use
    /// 4. This program only has one window, all logic is here
    /// </summary>
    public partial class Form1 : Form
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
        private static readonly Color ThemeWarn = Color.FromArgb(189, 97, 22);
        private static readonly Color ThemeError = Color.FromArgb(160, 43, 43);
        private const int CameraLogMaxLines = 1400;
        private const int CameraLogTrimToLines = 1100;

        private Label _cameraAlertBanner;
        private Label _sensorAlertBanner;
        private Panel _cameraAlertPanel;
        private Panel _sensorAlertPanel;
        private Button _cameraAlertClearButton;
        private Button _sensorAlertClearButton;
        private Button importCalibButton;
        private Button syncSamplingButton;
        private Button _cameraParamSettingsButton;
        private CheckBox _circleCenterOverlayCheckBox;
        private CheckBox _metadataOnlyCheckBox;
        private readonly string _processingUiPrefPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "dsat",
            "processing_ui_prefs.txt");
        private System.Windows.Forms.Timer _cameraAlertAutoClearTimer;
        private System.Windows.Forms.Timer _sensorAlertAutoClearTimer;
        private bool _leftGroupGridInitialized;
        private bool _leftSectionHeightsUserAdjusted;


        /// <summary>
        /// 蓝牙管理器
        /// Bluetooth manager
        /// </summary>
        private IWinBlueManager WitBluetoothManager = WinBlueFactory.GetInstance();

        /// <summary>
        /// 找到的设备
        /// Found device
        /// </summary>
        private Dictionary<string, Bwt901ble> FoundDeviceDict = new Dictionary<string, Bwt901ble>();

        /// <summary>
        /// FoundDeviceDict 的访问锁：蓝牙回调线程会 Add，UI/刷新线程会遍历与 Clear，
        /// 必须串行化，否则并发读写 Dictionary 可能抛异常或损坏内部结构。
        /// </summary>
        private readonly object _foundDeviceLock = new object();

        /// <summary>线程安全地取当前已发现设备快照（供 UI/刷新线程遍历）。</summary>
        private List<KeyValuePair<string, Bwt901ble>> SnapshotDevices()
        {
            lock (_foundDeviceLock)
            {
                return new List<KeyValuePair<string, Bwt901ble>>(FoundDeviceDict);
            }
        }

        /// <summary>线程安全地取设备数量。</summary>
        private int DeviceCount()
        {
            lock (_foundDeviceLock)
            {
                return FoundDeviceDict.Count;
            }
        }

        /// <summary>
        /// 控制自动刷新数据线程是否工作
        /// Control whether the automatic refresh data thread works
        /// </summary>
        public bool EnableRefreshDataTh { get; private set; }

        /// <summary>
        /// 采样日志管理器
        /// Sampling log manager
        /// </summary>
        private SamplingLogger _samplingLogger;

        /// <summary>
        /// 是否正在记录采样日志
        /// </summary>
        private bool _isLogging = false;

        /// <summary>
        /// 记录每个设备的MAC地址（用于日志记录）
        /// </summary>
        private Dictionary<string, string> _deviceMacMap = new Dictionary<string, string>();

        /// <summary>
        /// 相机管理器
        /// </summary>
        private CameraManager _cameraManager;
        private CalibrationPathService _calibrationPathService;

        /// <summary>
        /// 浮动预览窗口
        /// </summary>
        private FloatingPreviewForm _previewForm;

        /// <summary>
        /// 是否正在IMU采样
        /// </summary>
        private bool _isImuSampling = false;

        /// <summary>
        /// 是否正在相机采样
        /// </summary>
        private bool _isCameraSampling = false;

        /// <summary>
        /// 蓝牙名称过滤关键字（从输入框读取）
        /// </summary>
        private string _bluetoothFilterName = "WT901BLE68";

        /// <summary>
        /// 传感器是否已连接
        /// </summary>
        private bool _isSensorConnected = false;
        private bool _isCameraConnected = false;

        /// <summary>
        /// OnRecord回调计数（用于诊断数据推送是否正常）
        /// </summary>
        private long _recordCount = 0;

        /// <summary>
        /// 各GroupBox内控件的初始Y比例（用于垂直等比缩放）
        /// </summary>
        private Dictionary<Control, float> _controlYRatios = new Dictionary<Control, float>();
        private Dictionary<GroupBox, int> _origGroupBoxHeights = new Dictionary<GroupBox, int>();
        private float _dpiScale = 1f;

        /// <summary>
        /// 构造
        /// Structure
        /// </summary>
        public Form1()
        {
            InitializeComponent();
            // 同步采样按钮在 BuildSamplingGridLayout 中被使用，须在此之前创建。
            syncSamplingButton = new Button { Text = "同步采样(IMU+相机)" };
            syncSamplingButton.Click += syncSamplingButton_Click;
        }

        /// <summary>
        /// 窗体加载时
        /// When the form is loaded
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Form1_Load(object sender, EventArgs e)
        {
            // 版本号
            string ver = string.IsNullOrEmpty(GitVersion.CommitHash) ? "V1.0" : "V1.0-" + GitVersion.CommitHash;
            this.Text = "数字对中调节仪-" + ver;
            versionLabel.Text = string.Empty;
            versionLabel.Visible = false;

            using (Graphics g = CreateGraphics())
                _dpiScale = g.DpiY / 96f;
            this.MinimumSize = new Size(Dpi(800), Dpi(680));

            Rectangle workArea = Screen.FromControl(this).WorkingArea;
            if (Width > workArea.Width * 0.95 || Height > workArea.Height * 0.95)
                WindowState = FormWindowState.Maximized;

            ApplySurveyingTheme();

            // 初始化 device_info 目录与默认设备编号
            _calibrationPathService = new CalibrationPathService(AppDomain.CurrentDomain.BaseDirectory);
            string deviceId = _calibrationPathService.EnsureAndPersistDeviceId(_calibrationPathService.GetDefaultDeviceId());
            string inputDir, outputDir;
            _calibrationPathService.EnsureCalibrationDirs(deviceId, "camera_calibration", out inputDir, out outputDir);
            _calibrationPathService.EnsureCalibrationDirs(deviceId, "mounting_calibration", out inputDir, out outputDir);
            _calibrationPathService.EnsureCalibrationDirs(deviceId, "heading_calibration", out inputDir, out outputDir);

            // 初始化相机管理器
            _cameraManager = new CameraManager();
            _cameraManager.OnCaptureLog += _cameraManager_OnCaptureLog;
            _cameraManager.OnPreviewImage += _cameraManager_OnPreviewImage;
            _cameraManager.OnStatusChanged += _cameraManager_OnStatusChanged;

            // 初始化浮动预览窗口
            _previewForm = new FloatingPreviewForm();

            // 设置默认保存目录
            saveDirectoryTextBox.Text = _cameraManager.SaveDirectory;
            cameraIpTextBox.Text = _cameraManager.CameraIp;
            captureIntervalTextBox.Text = _cameraManager.Interval.ToString();

            // GroupBox居中文字、无边框
            groupBoxConnection.Paint += GroupBoxHeader_Paint;
            groupBoxSampling.Paint += GroupBoxHeader_Paint;
            groupBoxSettings.Paint += GroupBoxHeader_Paint;
            groupBoxCalibration.Paint += GroupBoxHeader_Paint;
            groupBoxDataProcessing.Paint += GroupBoxHeader_Paint;
            groupBoxSensorData.Paint += GroupBoxHeader_Paint;
            groupBoxCameraLog.Paint += GroupBoxHeader_Paint;
            baseFileNameTextBox.Text = _cameraManager.BaseFileName;

            ApplyStatusLightStyling(sensorStatusLight);
            ApplyStatusLightStyling(cameraStatusLight);
            HarmonizeKeyButtonLayout();
            imuSamplingButton.Text = "IMU采样";
            InitializeLeftGroupGridLayouts();
            // 分区面板中的按钮为主题应用后才创建，需在此统一套用样式
            if (_cameraParamSettingsButton != null)
                StyleActionButton(_cameraParamSettingsButton, false);
            LoadProcessingUiPreferences();
            ApplyAdaptiveLeftLayout();
            leftPanel.Resize += (s, args) => ApplyAdaptiveLeftLayout();
            InitializeAlertBanners();
            InitializeLogLegends();

            // 开启数据刷新线程
            // Enable data refresh thread
            Thread thread = new Thread(RefreshDataTh);
            thread.IsBackground = true;
            EnableRefreshDataTh = true;
            thread.Start();
        }

        private void InitializeAlertBanners()
        {
            _cameraAlertAutoClearTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            _cameraAlertAutoClearTimer.Tick += (s, e) =>
            {
                _cameraAlertAutoClearTimer.Stop();
                ResetCameraAlertBanner();
            };

            _sensorAlertAutoClearTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            _sensorAlertAutoClearTimer.Tick += (s, e) =>
            {
                _sensorAlertAutoClearTimer.Stop();
                ResetSensorAlertBanner();
            };

            _cameraAlertPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 24,
                BackColor = Color.FromArgb(242, 246, 244)
            };

            _cameraAlertClearButton = new Button
            {
                Dock = DockStyle.Right,
                Width = 54,
                Text = "清除",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(224, 232, 228),
                ForeColor = ThemeTitle,
                Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold, GraphicsUnit.Point)
            };
            _cameraAlertClearButton.FlatAppearance.BorderSize = 1;
            _cameraAlertClearButton.FlatAppearance.BorderColor = ThemeBorder;
            _cameraAlertClearButton.Click += (s, e) => ResetCameraAlertBanner();

            _cameraAlertBanner = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 0, 0),
                ForeColor = ThemeText
            };

            _cameraAlertPanel.Controls.Add(_cameraAlertBanner);
            _cameraAlertPanel.Controls.Add(_cameraAlertClearButton);

            _sensorAlertPanel = new Panel
            {
                Dock = DockStyle.Top,
                Height = 24,
                BackColor = Color.FromArgb(242, 246, 244)
            };

            _sensorAlertClearButton = new Button
            {
                Dock = DockStyle.Right,
                Width = 54,
                Text = "清除",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(224, 232, 228),
                ForeColor = ThemeTitle,
                Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold, GraphicsUnit.Point)
            };
            _sensorAlertClearButton.FlatAppearance.BorderSize = 1;
            _sensorAlertClearButton.FlatAppearance.BorderColor = ThemeBorder;
            _sensorAlertClearButton.Click += (s, e) => ResetSensorAlertBanner();

            _sensorAlertBanner = new Label
            {
                Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 0, 0),
                ForeColor = ThemeText
            };

            _sensorAlertPanel.Controls.Add(_sensorAlertBanner);
            _sensorAlertPanel.Controls.Add(_sensorAlertClearButton);

            ResetCameraAlertBanner();
            ResetSensorAlertBanner();

            groupBoxCameraLog.Controls.Add(_cameraAlertPanel);
            groupBoxCameraLog.Controls.SetChildIndex(_cameraAlertPanel, 0);
            groupBoxSensorData.Controls.Add(_sensorAlertPanel);
            groupBoxSensorData.Controls.SetChildIndex(_sensorAlertPanel, 0);
        }

        private void ResetCameraAlertBanner()
        {
            if (_cameraAlertBanner == null) return;
            _cameraAlertBanner.Text = "告警: 无";
            _cameraAlertBanner.ForeColor = ThemeText;
            if (_cameraAlertPanel != null)
                _cameraAlertPanel.BackColor = Color.FromArgb(242, 246, 244);
            if (_cameraAlertAutoClearTimer != null)
                _cameraAlertAutoClearTimer.Stop();
        }

        private void ResetSensorAlertBanner()
        {
            if (_sensorAlertBanner == null) return;
            _sensorAlertBanner.Text = "状态: 正常";
            _sensorAlertBanner.ForeColor = Color.FromArgb(33, 110, 52);
            if (_sensorAlertPanel != null)
                _sensorAlertPanel.BackColor = Color.FromArgb(232, 246, 235);
            if (_sensorAlertAutoClearTimer != null)
                _sensorAlertAutoClearTimer.Stop();
        }

        private void ApplyStatusLightStyling(Panel light)
        {
            light.Size = new Size(16, 16);
            light.Paint -= StatusLight_Paint;
            light.Paint += StatusLight_Paint;
            light.BackColorChanged -= StatusLight_BackColorChanged;
            light.BackColorChanged += StatusLight_BackColorChanged;
        }

        private int Dpi(int designPixels)
        {
            return (int)Math.Ceiling(designPixels * _dpiScale);
        }

        private void InitializeLeftGroupGridLayouts()
        {
            if (_leftGroupGridInitialized) return;

            BuildConnectionGridLayout();
            BuildSamplingGridLayout();
            BuildSettingsGridLayout();
            BuildCalibrationGridLayout();
            BuildDataProcessingGridLayout();

            // 五个区块放入可拖拽分隔的纵向分区面板
            leftSectionsPanel.Controls.Clear();
            leftSectionsPanel.AddSection(groupBoxConnection);
            leftSectionsPanel.AddSection(groupBoxSampling);
            leftSectionsPanel.AddSection(groupBoxSettings);
            leftSectionsPanel.AddSection(groupBoxCalibration);
            leftSectionsPanel.AddSection(groupBoxDataProcessing);
            leftSectionsPanel.UserAdjusted += (s, e) => _leftSectionHeightsUserAdjusted = true;

            _leftGroupGridInitialized = true;
        }

        private void BuildConnectionGridLayout()
        {
            TableLayoutPanel grid = new TableLayoutPanel
            {
                Name = "connectionGridLayout",
                Dock = DockStyle.Fill,
                ColumnCount = 4,
                RowCount = 3,
                Margin = new Padding(0),
                Padding = new Padding(6, 2, 6, 4)
            };

            // 标签列 / 状态灯列 / 输入列(自适应伸展) / 按钮列(两个连接按钮等宽)
            // 四列独立，保证「传感器」「相机」后的状态灯、输入框、连接按钮逐列对齐
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi(56)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi(22)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi(78)));

            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(32)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(32)));
            // 末尾占位行：剩余高度由它吸收，保证两个连接按钮所在行高度一致
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            groupBoxConnection.Controls.Add(grid);

            // 传感器行
            sensorLabel.AutoSize = false;
            sensorLabel.TextAlign = ContentAlignment.MiddleLeft;
            sensorLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(sensorLabel, 0, 0);

            sensorStatusLight.Dock = DockStyle.Fill;
            sensorStatusLight.Margin = new Padding(3, 7, 3, 7);
            grid.Controls.Add(sensorStatusLight, 1, 0);

            sensorNameTextBox.Dock = DockStyle.Fill;
            sensorNameTextBox.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(sensorNameTextBox, 2, 0);

            sensorConnectButton.Dock = DockStyle.Fill;
            sensorConnectButton.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(sensorConnectButton, 3, 0);

            // 相机行
            cameraLabel.AutoSize = false;
            cameraLabel.TextAlign = ContentAlignment.MiddleLeft;
            cameraLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(cameraLabel, 0, 1);

            cameraStatusLight.Dock = DockStyle.Fill;
            cameraStatusLight.Margin = new Padding(3, 7, 3, 7);
            grid.Controls.Add(cameraStatusLight, 1, 1);

            cameraIpTextBox.Dock = DockStyle.Fill;
            cameraIpTextBox.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(cameraIpTextBox, 2, 1);

            cameraConnectButton.Dock = DockStyle.Fill;
            cameraConnectButton.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(cameraConnectButton, 3, 1);

            // 输入框按内容宽度自适应，保证蓝牙名/IP 完整可见
            FitConnectionInputWidths();
        }

        /// <summary>
        /// 按文本内容计算输入框所需宽度，避免「连接」框内信息被截断。
        /// </summary>
        private void FitConnectionInputWidths()
        {
            var inputs = new[] { sensorNameTextBox, cameraIpTextBox };
            foreach (TextBox tb in inputs)
            {
                if (tb == null) continue;
                int textWidth = TextRenderer.MeasureText(tb.Text, tb.Font).Width;
                tb.MinimumSize = new Size(textWidth + 14, 0);
            }
        }

        private void BuildSamplingGridLayout()
        {
            TableLayoutPanel grid = new TableLayoutPanel
            {
                Name = "samplingGridLayout",
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 4,
                Margin = new Padding(0),
                Padding = new Padding(6, 2, 6, 4)
            };

            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(32)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(30)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(22)));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            groupBoxSampling.Controls.Add(grid);

            imuSamplingButton.Dock = DockStyle.Fill;
            imuSamplingButton.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(imuSamplingButton, 0, 0);

            cameraSamplingButton.Dock = DockStyle.Fill;
            cameraSamplingButton.Margin = new Padding(4, 2, 0, 2);
            grid.Controls.Add(cameraSamplingButton, 1, 0);

            StyleActionButton(syncSamplingButton, false);
            syncSamplingButton.Dock = DockStyle.Fill;
            syncSamplingButton.Margin = new Padding(0, 2, 0, 2);
            syncSamplingButton.Text = "同步采样(IMU+相机)";
            grid.Controls.Add(syncSamplingButton, 0, 1);
            grid.SetColumnSpan(syncSamplingButton, 2);

            logStatusLabel.AutoSize = false;
            logStatusLabel.TextAlign = ContentAlignment.MiddleLeft;
            logStatusLabel.Dock = DockStyle.Fill;
            logStatusLabel.Margin = new Padding(0, 2, 4, 0);
            grid.Controls.Add(logStatusLabel, 0, 2);

            logCountLabel.AutoSize = false;
            logCountLabel.TextAlign = ContentAlignment.MiddleRight;
            logCountLabel.Dock = DockStyle.Fill;
            logCountLabel.Margin = new Padding(4, 2, 0, 0);
            grid.Controls.Add(logCountLabel, 1, 2);
        }

        private void BuildSettingsGridLayout()
        {
            TableLayoutPanel grid = new TableLayoutPanel
            {
                Name = "settingsGridLayout",
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 12,
                Margin = new Padding(0),
                Padding = new Padding(6, 2, 6, 4)
            };

            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi(74)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi(30)));

            for (int i = 0; i < 5; i++)
            {
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(24)));
            }
            // Spacer between capture interval row and save-directory block.
            // Spacer between save directory row and base file name row.
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(6)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(24)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(24)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(6)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(24)));
            // 相机预览与相机参数设置并排一行，行高留足以免按钮文字被裁切
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(34)));
            // 其余高度留白，避免相机预览被拉伸成大块区域
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            groupBoxSettings.Controls.Add(grid);

            imuSettingsHeaderLabel.AutoSize = false;
            imuSettingsHeaderLabel.TextAlign = ContentAlignment.MiddleLeft;
            imuSettingsHeaderLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(imuSettingsHeaderLabel, 0, 0);
            grid.SetColumnSpan(imuSettingsHeaderLabel, 3);

            returnRateLabel.AutoSize = false;
            returnRateLabel.TextAlign = ContentAlignment.MiddleLeft;
            returnRateLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(returnRateLabel, 0, 1);

            returnRateComboBox.Dock = DockStyle.Fill;
            returnRateComboBox.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(returnRateComboBox, 1, 1);
            grid.SetColumnSpan(returnRateComboBox, 2);

            bandWidthLabel.AutoSize = false;
            bandWidthLabel.TextAlign = ContentAlignment.MiddleLeft;
            bandWidthLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(bandWidthLabel, 0, 2);

            bandWidthComboBox.Dock = DockStyle.Fill;
            bandWidthComboBox.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(bandWidthComboBox, 1, 2);
            grid.SetColumnSpan(bandWidthComboBox, 2);

            cameraSettingsHeaderLabel.AutoSize = false;
            cameraSettingsHeaderLabel.TextAlign = ContentAlignment.MiddleLeft;
            cameraSettingsHeaderLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(cameraSettingsHeaderLabel, 0, 3);
            grid.SetColumnSpan(cameraSettingsHeaderLabel, 3);

            captureIntervalLabel.AutoSize = false;
            captureIntervalLabel.TextAlign = ContentAlignment.MiddleLeft;
            captureIntervalLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(captureIntervalLabel, 0, 4);

            captureIntervalTextBox.Dock = DockStyle.Fill;
            captureIntervalTextBox.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(captureIntervalTextBox, 1, 4);
            grid.SetColumnSpan(captureIntervalTextBox, 2);

            saveDirectoryLabel.AutoSize = false;
            saveDirectoryLabel.TextAlign = ContentAlignment.MiddleLeft;
            saveDirectoryLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(saveDirectoryLabel, 0, 6);
            grid.SetColumnSpan(saveDirectoryLabel, 3);

            saveDirectoryTextBox.Dock = DockStyle.Fill;
            saveDirectoryTextBox.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(saveDirectoryTextBox, 0, 7);
            grid.SetColumnSpan(saveDirectoryTextBox, 2);

            browseSaveDirButton.Dock = DockStyle.Fill;
            browseSaveDirButton.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(browseSaveDirButton, 2, 7);

            baseFileNameLabel.AutoSize = false;
            baseFileNameLabel.TextAlign = ContentAlignment.MiddleLeft;
            baseFileNameLabel.Dock = DockStyle.Fill;
            baseFileNameLabel.Margin = new Padding(0, 3, 4, 1);
            grid.Controls.Add(baseFileNameLabel, 0, 9);

            baseFileNameTextBox.Dock = DockStyle.Fill;
            baseFileNameTextBox.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(baseFileNameTextBox, 1, 9);
            grid.SetColumnSpan(baseFileNameTextBox, 2);

            // 相机预览与相机参数设置并排，共享一行功能栏
            var cameraBar = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(0)
            };
            cameraBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            cameraBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            cameraBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
            grid.Controls.Add(cameraBar, 0, 10);
            grid.SetColumnSpan(cameraBar, 3);

            // 两个按钮统一走同一套样式，保证配色、字体、边框完全一致
            // 两列各占 50%，按钮 margin 左右对称，保证两个按钮等宽
            showPreviewButton.Dock = DockStyle.Fill;
            showPreviewButton.Margin = new Padding(0, 3, 4, 3);
            StyleActionButton(showPreviewButton, false);
            cameraBar.Controls.Add(showPreviewButton, 0, 0);

            _cameraParamSettingsButton = new Button { Text = "相机参数设置" };
            StyleActionButton(_cameraParamSettingsButton, false);
            _cameraParamSettingsButton.Dock = DockStyle.Fill;
            _cameraParamSettingsButton.Margin = new Padding(4, 3, 0, 3);
            _cameraParamSettingsButton.Click += cameraParamSettingsButton_Click;
            cameraBar.Controls.Add(_cameraParamSettingsButton, 1, 0);
        }

        private void BuildDataProcessingGridLayout()
        {
            TableLayoutPanel grid = new TableLayoutPanel
            {
                Name = "dataProcessingGridLayout",
                Dock = DockStyle.Fill,
                ColumnCount = 3,
                RowCount = 6,
                Margin = new Padding(0),
                Padding = new Padding(6, 2, 6, 4)
            };

            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi(64)));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi(30)));

            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(24)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(24)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(22)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(22)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(32)));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            groupBoxDataProcessing.Controls.Add(grid);

            imuCsvLabel.AutoSize = false;
            imuCsvLabel.TextAlign = ContentAlignment.MiddleLeft;
            imuCsvLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(imuCsvLabel, 0, 0);

            imuCsvTextBox.Dock = DockStyle.Fill;
            imuCsvTextBox.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(imuCsvTextBox, 1, 0);

            browseImuCsvButton.Dock = DockStyle.Fill;
            browseImuCsvButton.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(browseImuCsvButton, 2, 0);

            cameraCsvLabel.AutoSize = false;
            cameraCsvLabel.TextAlign = ContentAlignment.MiddleLeft;
            cameraCsvLabel.Dock = DockStyle.Fill;
            grid.Controls.Add(cameraCsvLabel, 0, 1);

            cameraCsvTextBox.Dock = DockStyle.Fill;
            cameraCsvTextBox.Margin = new Padding(0, 2, 4, 2);
            grid.Controls.Add(cameraCsvTextBox, 1, 1);

            browseCameraCsvButton.Dock = DockStyle.Fill;
            browseCameraCsvButton.Margin = new Padding(0, 2, 0, 2);
            grid.Controls.Add(browseCameraCsvButton, 2, 1);

            _circleCenterOverlayCheckBox = new CheckBox
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Text = "显示圆心识别边界",
                Checked = true,
                ForeColor = ThemeText,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 1, 0, 0)
            };
            grid.Controls.Add(_circleCenterOverlayCheckBox, 0, 2);
            grid.SetColumnSpan(_circleCenterOverlayCheckBox, 3);

            _metadataOnlyCheckBox = new CheckBox
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Text = "仅写JPG元数据(不在图上绘制)",
                Checked = false,
                ForeColor = ThemeText,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 1, 0, 0)
            };
            grid.Controls.Add(_metadataOnlyCheckBox, 0, 3);
            grid.SetColumnSpan(_metadataOnlyCheckBox, 3);

            processButton.Dock = DockStyle.Fill;
            processButton.Margin = new Padding(0, 4, 0, 1);
            grid.Controls.Add(processButton, 0, 4);
            grid.SetColumnSpan(processButton, 3);

            reportLabel.Dock = DockStyle.Fill;
            reportLabel.AutoEllipsis = true;
            reportLabel.Margin = new Padding(0, 2, 0, 0);
            grid.Controls.Add(reportLabel, 0, 5);
            grid.SetColumnSpan(reportLabel, 3);
        }

        private void BuildCalibrationGridLayout()
        {
            TableLayoutPanel grid = new TableLayoutPanel
            {
                Name = "calibrationGridLayout",
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0),
                Padding = new Padding(6, 2, 6, 4)
            };

            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(30)));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));

            groupBoxCalibration.Controls.Add(grid);

            importCalibButton = new Button { Text = "导入出厂校准 / 现场参数(H·D)" };
            StyleActionButton(importCalibButton, false);
            importCalibButton.Dock = DockStyle.Fill;
            importCalibButton.Margin = new Padding(0, 2, 0, 2);
            importCalibButton.Height = 28;
            importCalibButton.Click += importCalibButton_Click;
            grid.Controls.Add(importCalibButton, 0, 0);
        }

        private void StatusLight_BackColorChanged(object sender, EventArgs e)
        {
            Panel panel = sender as Panel;
            if (panel != null) panel.Invalidate();
        }

        private void StatusLight_Paint(object sender, PaintEventArgs e)
        {
            Panel light = sender as Panel;
            if (light == null) return;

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

        private void HarmonizeKeyButtonLayout()
        {
            Button[] keyButtons =
            {
                sensorConnectButton, cameraConnectButton,
                imuSamplingButton, cameraSamplingButton,
                showPreviewButton, processButton
            };

            foreach (Button btn in keyButtons)
            {
                btn.Height = 28;
            }

            int dualButtonWidth = 102;
            imuSamplingButton.Width = dualButtonWidth;
            cameraSamplingButton.Width = dualButtonWidth;
            sensorConnectButton.Width = 74;
            cameraConnectButton.Width = 74;
        }

        private void ApplyAdaptiveLeftLayout()
        {
            if (leftSectionsPanel == null || leftSectionsPanel.SectionCount < 5) return;

            GroupBox[] groups =
            {
                groupBoxConnection,
                groupBoxSampling,
                groupBoxSettings,
                groupBoxCalibration,
                groupBoxDataProcessing
            };

            // 宽度始终跟随左侧面板
            leftSectionsPanel.Width = Math.Max(1, leftPanel.ClientSize.Width);

            // 用户手动拖拽过后不再自动改高度，尊重用户选择
            if (_leftSectionHeightsUserAdjusted) return;

            int[] desiredHeights = groups.Select(g => CalculateGroupMinimumHeight(g)).ToArray();
            int[] floorHeights = { Dpi(94), Dpi(78), Dpi(300), Dpi(122), Dpi(186) };
            int available = Math.Max(0, leftPanel.ClientSize.Height);
            if (available <= 0) return;

            int totalFloor = floorHeights.Sum();

            // 最小内容高度超出可用空间时按内容高度铺开，由左侧面板滚动
            if (totalFloor > available)
            {
                int[] scrollHeights = new int[groups.Length];
                for (int i = 0; i < groups.Length; i++)
                {
                    scrollHeights[i] = Math.Max(desiredHeights[i], floorHeights[i]);
                }
                ApplySectionHeights(groups, scrollHeights);
                return;
            }

            // 正常模式：按内容自适应，剩余空间按权重分给各区块
            int[] targetHeights = (int[])desiredHeights.Clone();
            int totalTarget = targetHeights.Sum();

            if (totalTarget > available)
            {
                int deficit = totalTarget - available;
                int[] compressible = targetHeights
                    .Select((h, i) => Math.Max(0, h - floorHeights[i]))
                    .ToArray();
                int totalCompressible = compressible.Sum();

                if (totalCompressible > 0)
                {
                    for (int i = 0; i < targetHeights.Length; i++)
                    {
                        int reduce = (int)Math.Floor(deficit * (compressible[i] / (double)totalCompressible));
                        targetHeights[i] = Math.Max(floorHeights[i], targetHeights[i] - reduce);
                    }
                }
            }
            else if (totalTarget < available)
            {
                int extra = available - totalTarget;
                double[] weights = { 0.85, 1.15, 1.2, 0.8, 2.5 };
                double weightSum = weights.Sum();

                for (int i = 0; i < targetHeights.Length; i++)
                {
                    int bonus = (int)Math.Round(extra * (weights[i] / weightSum));
                    targetHeights[i] += bonus;
                }
            }

            int diff = available - targetHeights.Sum();
            targetHeights[targetHeights.Length - 1] += diff;
            if (targetHeights[targetHeights.Length - 1] < floorHeights[targetHeights.Length - 1])
            {
                targetHeights[targetHeights.Length - 1] = floorHeights[targetHeights.Length - 1];
            }

            ApplySectionHeights(groups, targetHeights);
        }

        private void ApplySectionHeights(GroupBox[] groups, int[] heights)
        {
            // 注意：不能给 GroupBox 设 MinimumSize，否则 SetBounds 时会被钳制回最小值，
            // 导致拖拽缩小某个区块无效。
            for (int i = 0; i < groups.Length; i++)
            {
                groups[i].MinimumSize = new Size(0, 0);
            }

            leftSectionsPanel.SetHeights(heights);
            leftSectionsPanel.Width = Math.Max(1, leftPanel.ClientSize.Width);
        }

        /// <summary>
        /// 按内容计算各区块所需高度：表格布局按首选高度，文本框按内容宽度自适应，
        /// 使「连接」等框内的信息完整显示而不是被裁切。
        /// </summary>
        private int CalculateGroupMinimumHeight(GroupBox group)
        {
            int maxBottom = 0;
            foreach (Control c in group.Controls)
            {
                if (c is TableLayoutPanel tlp && c.Dock == DockStyle.Fill)
                {
                    int pref = tlp.GetPreferredSize(new Size(group.ClientSize.Width, 0)).Height + tlp.Margin.Vertical;
                    maxBottom = Math.Max(maxBottom, pref);
                    continue;
                }

                maxBottom = Math.Max(maxBottom, c.Bottom);
            }

            int contentPadding = Math.Max(8, group.Padding.Bottom + 4);
            return Math.Max(72, maxBottom + contentPadding);
        }

        private void ApplySurveyingTheme()
        {
            SuspendLayout();

            Font uiFont = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            Font sectionFont = new Font("Microsoft YaHei UI", 10F, FontStyle.Bold, GraphicsUnit.Point);
            Font codeFont = new Font("Consolas", 9.75F, FontStyle.Regular, GraphicsUnit.Point);

            BackColor = ThemeAppBackground;
            ForeColor = ThemeText;
            Font = uiFont;

            leftPanel.BackColor = ThemeAppBackground;
            mainSplitContainer.BackColor = ThemeAppBackground;
            splitContainer.BackColor = ThemeAppBackground;

            ApplyThemeRecursive(this, uiFont, sectionFont, codeFont);

            imuSettingsHeaderLabel.Font = sectionFont;
            cameraSettingsHeaderLabel.Font = sectionFont;
            imuSettingsHeaderLabel.ForeColor = ThemeTitle;
            cameraSettingsHeaderLabel.ForeColor = ThemeTitle;

            StyleActionButton(processButton, true);

            ResumeLayout();
        }

        private void ApplyThemeRecursive(Control parent, Font uiFont, Font sectionFont, Font codeFont)
        {
            foreach (Control ctrl in parent.Controls)
            {
                if (ctrl is GroupBox)
                {
                    GroupBox group = (GroupBox)ctrl;
                    group.BackColor = ThemePanelBackground;
                    group.ForeColor = ThemeTitle;
                    group.Font = sectionFont;
                }
                else if (ctrl is Button)
                {
                    StyleActionButton((Button)ctrl, false);
                }
                else if (ctrl is TextBox)
                {
                    TextBox tb = (TextBox)ctrl;
                    tb.Font = uiFont;
                    tb.BorderStyle = BorderStyle.FixedSingle;
                    tb.BackColor = ThemeInputBack;
                    tb.ForeColor = ThemeText;
                }
                else if (ctrl is ComboBox)
                {
                    ComboBox cb = (ComboBox)ctrl;
                    cb.Font = uiFont;
                    cb.BackColor = ThemeInputBack;
                    cb.ForeColor = ThemeText;
                }
                else if (ctrl is RichTextBox)
                {
                    RichTextBox rb = (RichTextBox)ctrl;
                    rb.Font = codeFont;
                    rb.BackColor = ThemeInputBack;
                    rb.ForeColor = ThemeText;
                    rb.BorderStyle = BorderStyle.FixedSingle;
                }
                else if (ctrl is Label)
                {
                    Label lbl = (Label)ctrl;
                    lbl.Font = uiFont;
                    lbl.ForeColor = ThemeText;
                }
                else if (ctrl is Panel)
                {
                    Panel panel = (Panel)ctrl;
                    if (panel != sensorStatusLight && panel != cameraStatusLight)
                        panel.BackColor = ThemePanelBackground;
                }

                if (ctrl.HasChildren)
                    ApplyThemeRecursive(ctrl, uiFont, sectionFont, codeFont);
            }
        }

        private void StyleActionButton(Button button, bool accent)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = ThemeBorder;
            button.BackColor = accent ? ThemeAccentButton : ThemeButton;
            button.ForeColor = Color.White;
            button.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            button.UseVisualStyleBackColor = false;
            button.FlatAppearance.MouseOverBackColor = accent ? Color.FromArgb(212, 115, 44) : ThemeButtonHover;
            button.FlatAppearance.MouseDownBackColor = accent ? Color.FromArgb(165, 82, 22) : Color.FromArgb(42, 81, 110);
        }

        private void InitLayoutRatios(GroupBox gb)
        {
            _origGroupBoxHeights[gb] = gb.Height;
            foreach (Control c in gb.Controls)
            {
                _controlYRatios[c] = c.Location.Y / (float)gb.Height;
            }
        }

        private void GroupBox_Resize(object sender, EventArgs e)
        {
            GroupBox gb = (GroupBox)sender;
            if (!_origGroupBoxHeights.ContainsKey(gb)) return;
            int origH = _origGroupBoxHeights[gb];
            if (origH <= 0) return;
            gb.SuspendLayout();
            foreach (Control c in gb.Controls)
            {
                if (!_controlYRatios.ContainsKey(c)) continue;
                float yRatio = _controlYRatios[c];
                int newY = (int)(yRatio * gb.Height);
                c.Location = new Point(c.Location.X, newY);
            }
            gb.ResumeLayout();
        }

        private void LoadProcessingUiPreferences()
        {
            try
            {
                if (!File.Exists(_processingUiPrefPath))
                    return;

                var lines = File.ReadAllLines(_processingUiPrefPath);
                foreach (var line in lines)
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    int idx = line.IndexOf('=');
                    if (idx <= 0) continue;

                    string key = line.Substring(0, idx).Trim();
                    string val = line.Substring(idx + 1).Trim();
                    bool parsed;
                    if (!bool.TryParse(val, out parsed))
                        continue;

                    if (string.Equals(key, "DrawCircleOutline", StringComparison.OrdinalIgnoreCase) && _circleCenterOverlayCheckBox != null)
                        _circleCenterOverlayCheckBox.Checked = parsed;
                    else if (string.Equals(key, "MetadataOnlyMode", StringComparison.OrdinalIgnoreCase) && _metadataOnlyCheckBox != null)
                        _metadataOnlyCheckBox.Checked = parsed;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Form1] LoadProcessingUiPreferences failed: " + ex.Message);
            }
        }

        private void SaveProcessingUiPreferences()
        {
            try
            {
                string dir = Path.GetDirectoryName(_processingUiPrefPath);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                bool drawCircle = _circleCenterOverlayCheckBox == null || _circleCenterOverlayCheckBox.Checked;
                bool metadataOnly = _metadataOnlyCheckBox != null && _metadataOnlyCheckBox.Checked;

                File.WriteAllLines(_processingUiPrefPath, new[]
                {
                    "DrawCircleOutline=" + drawCircle,
                    "MetadataOnlyMode=" + metadataOnly
                });
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Form1] SaveProcessingUiPreferences failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 窗体关闭时
        /// When the form is closed
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void Form1_FormClosing(object sender, FormClosingEventArgs e)
        {
            SaveProcessingUiPreferences();

            // 关闭刷新数据线程
            // Close refresh data thread
            EnableRefreshDataTh = false;

            // 停止IMU采样
            if (_isLogging && _samplingLogger != null)
            {
                _samplingLogger.StopRecording();
                _isLogging = false;
            }

            // 停止相机采样
            if (_cameraManager != null)
            {
                _cameraManager.StopCapture();
                _cameraManager.Dispose();
            }

            // 关闭预览窗口
            if (_previewForm != null)
            {
                _previewForm.Dispose();
            }

            // 关闭蓝牙连接
            // Close Bluetooth connection
            foreach (var keyValue in SnapshotDevices())
            {
                keyValue.Value.Close();
            }
            lock (_foundDeviceLock)
            {
                FoundDeviceDict.Clear();
            }
            WitBluetoothManager.OnDeviceFound -= this.WitBluetoothManager_OnDeviceFound;
            WitBluetoothManager.StopScan();
            WitBluetoothManager.Dispose();

            // 兜底终止残留子进程（demo_jpeg_app / demo_h264_app / ffmpeg）
            ChildProcessGuard.Shutdown();
        }

        /// <summary>
        /// 连接/断开传感器（切换模式）
        /// Connect/Disconnect sensor (toggle mode)
        /// 流程：开启BLE广播监听 → 收到广播包 → 解析MAC+设备名 → 过滤名称 → 自动Open建立GATT连接 → 推送数据
        /// </summary>
        private void sensorConnectButton_Click(object sender, EventArgs e)
        {
            if (!_isSensorConnected)
            {
                // ── 连接流程 ──
                string filterName = sensorNameTextBox.Text.Trim();
                if (string.IsNullOrEmpty(filterName))
                {
                    MessageBox.Show("请输入蓝牙名称关键字", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                _bluetoothFilterName = filterName;

                // 清除找到的设备
                lock (_foundDeviceLock)
                {
                    FoundDeviceDict.Clear();
                }
                _deviceMacMap.Clear();
                System.Threading.Interlocked.Exchange(ref _recordCount, 0);

                sensorConnectButton.Enabled = false;
                sensorConnectButton.Text = "搜索中...";
                sensorStatusLight.BackColor = Color.Yellow;

                // 先取消订阅再订阅，避免重复注册
                WitBluetoothManager.OnDeviceFound -= this.WitBluetoothManager_OnDeviceFound;
                WitBluetoothManager.OnDeviceFound += this.WitBluetoothManager_OnDeviceFound;
                WitBluetoothManager.StartScan();

                // 5秒后检查是否找到设备
                System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
                timer.Interval = 5000;
                timer.Tick += (s, ev) =>
                {
                    if (DeviceCount() > 0)
                    {
                        _isSensorConnected = true;
                        sensorConnectButton.Text = "断开";
                        sensorConnectButton.Enabled = true;
                        sensorStatusLight.BackColor = Color.Green;
                    }
                    else
                    {
                        sensorConnectButton.Text = "连接";
                        sensorConnectButton.Enabled = true;
                        sensorStatusLight.BackColor = Color.Red;
                        MessageBox.Show("未搜索到设备，请检查蓝牙是否开启", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    timer.Stop();
                    timer.Dispose();
                };
                timer.Start();
            }
            else
            {
                // ── 断开流程 ──
                foreach (var keyValue in SnapshotDevices())
                {
                    keyValue.Value.Close();
                }
                lock (_foundDeviceLock)
                {
                    FoundDeviceDict.Clear();
                }
                _deviceMacMap.Clear();

                WitBluetoothManager.StopScan();

                _isSensorConnected = false;
                sensorConnectButton.Text = "连接";
                sensorStatusLight.BackColor = Color.Red;
            }
        }

        /// <summary>
        /// 当搜索到蓝牙设备时会回调这个方法
        /// Call back this method when Bluetooth devices are found
        /// </summary>
        /// <param name="mac"></param>
        /// <param name="deviceName"></param>
        private void WitBluetoothManager_OnDeviceFound(string mac, string deviceName)
        {
            // 名称过滤（使用输入框中的关键字）
            // Name filtering (using keyword from input box)
            if (deviceName != null && deviceName.Contains(_bluetoothFilterName))
            {
                Bwt901ble bWT901BLE = null;
                lock (_foundDeviceLock)
                {
                    if (!FoundDeviceDict.ContainsKey(mac))
                    {
                        bWT901BLE = new Bwt901ble(mac, deviceName);
                        FoundDeviceDict.Add(mac, bWT901BLE);
                        // 记录MAC地址映射
                        _deviceMacMap[bWT901BLE.GetDeviceName()] = mac;
                    }
                }

                if (bWT901BLE != null)
                {
                    // 打开这个设备（在锁外执行，避免阻塞蓝牙回调）
                    // Open this device
                    bWT901BLE.Open();
                    bWT901BLE.OnRecord += BWT901BLE_OnRecord;

                    // 更新传感器状态灯（线程安全）
                    try
                    {
                        sensorStatusLight.Invoke(new Action(() =>
                        {
                            sensorStatusLight.BackColor = Color.Green;
                        }));
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[Form1] Update sensor status light failed: " + ex.Message);
                    }
                }
            }
        }

        /// <summary>
        /// 当传感器数据刷新时会调用这里，您可以在这里记录数据
        /// This will be called when the sensor data is refreshed, where you can record the data
        /// </summary>
        /// <param name="BWT901BLE"></param>
        private void BWT901BLE_OnRecord(Bwt901ble BWT901BLE)
        {
            System.Threading.Interlocked.Increment(ref _recordCount);
            AppendUiTrace("OnRecord enter #" + _recordCount + " isLogging=" + _isLogging + " loggerRecording=" + (_samplingLogger != null && _samplingLogger.IsRecording));
            string text = GetDeviceData(BWT901BLE);
            Debug.WriteLine(text);

            // 如果正在记录，写入采样日志
            // If recording, write sampling log
            if (_isLogging && _samplingLogger != null && _samplingLogger.IsRecording)
            {
                SamplingRecord record = BuildSamplingRecord(BWT901BLE);
                _samplingLogger.WriteRecord(record);
            }
        }

        /// <summary>
        /// 设备状态发生时会调这个方法
        /// This method will be called when the device status occurs
        /// </summary>
        /// <param name="macAddr"></param>
        /// <param name="mType"></param>
        /// <param name="sMsg"></param>
        private void OnDeviceStatu(string macAddr, int mType, string sMsg)
        {
            if (mType == 20)
            {
                // 断开连接
                // Disconnect
                Debug.WriteLine(macAddr + "Disconnect");
            }

            if (mType == 11)
            {
                // 连接失败
                // Connect failed
                Debug.WriteLine(macAddr + "Connect failed");
            }

            if (mType == 10)
            {
                // 连接成功
                // Successfully connected
                Debug.WriteLine(macAddr + "Successfully connected");
            }
        }

        /// <summary>
        /// 构建采样记录
        /// Build sampling record from device data
        /// </summary>
        private SamplingRecord BuildSamplingRecord(Bwt901ble device)
        {
            string deviceName = device.GetDeviceName();
            string mac = _deviceMacMap.ContainsKey(deviceName) ? _deviceMacMap[deviceName] : "";

            return new SamplingRecord
            {
                DeviceMAC = mac,
                DeviceName = deviceName,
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
        }

        /// <summary>
        /// 获得设备的数据（带时间戳显示）
        /// Obtaining device data (with timestamp display)
        /// </summary>
        private string GetDeviceData(Bwt901ble BWT901BLE)
        {
            AppendUiTrace("GetDeviceData enter");
            StringBuilder builder = new StringBuilder();
            builder.Append("采样时间: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("\n");
            builder.Append(BWT901BLE.GetDeviceName()).Append("\n");
            // 诊断：BLE 连接状态
            builder.Append("BLE诊断: ").Append(BWT901BLE.GetConnectionDiag()).Append("\n");
            // 加速度
            double? accX = BWT901BLE.GetDeviceData(WitSensorKey.AccX);
            if (accX == null)
            {
                builder.Append("AccX:等待数据...\n");
            }
            else
            {
                builder.Append("AccX:").Append(accX.Value.ToString("F3")).Append("g \t");
                builder.Append("AccY:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AccY).Value.ToString("F3")).Append("g \t");
                builder.Append("AccZ:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AccZ).Value.ToString("F3")).Append("g \n");
                builder.Append("GyroX:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AsX).Value.ToString("F3")).Append("°/s \t");
                builder.Append("GyroY:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AsY).Value.ToString("F3")).Append("°/s \t");
                builder.Append("GyroZ:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AsZ).Value.ToString("F3")).Append("°/s \n");
                builder.Append("AngleX:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AngleX).Value.ToString("F3")).Append("° \t");
                builder.Append("AngleY:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AngleY).Value.ToString("F3")).Append("° \t");
                builder.Append("AngleZ:").Append(BWT901BLE.GetDeviceData(WitSensorKey.AngleZ).Value.ToString("F3")).Append("° \n");
                builder.Append("MagX:").Append(BWT901BLE.GetDeviceData(WitSensorKey.HX).Value.ToString("F1")).Append("uT \t");
                builder.Append("MagY:").Append(BWT901BLE.GetDeviceData(WitSensorKey.HY).Value.ToString("F1")).Append("uT \t");
                builder.Append("MagZ:").Append(BWT901BLE.GetDeviceData(WitSensorKey.HZ).Value.ToString("F1")).Append("uT \n");
            }
            return builder.ToString();
        }

        /// <summary>
        /// 读取03寄存器
        /// Read 03 register
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void readReg03Button_Click(object sender, EventArgs e)
        {
            string reg03Value = "";
            // 读取所有连接的蓝牙设备的03寄存器
            // Read the 03 register of all connected Bluetooth devices
            foreach (var keyValue in SnapshotDevices())
            {
                Bwt901ble bWT901BLE = keyValue.Value;

                if (bWT901BLE.IsOpen() == false)
                {
                    return;
                }
                try
                {
                    // 等待时长
                    // Waiting time
                    int waitTime = 3000;
                    // 发送读取命令，并且等待传感器返回数据，如果没读上来可以将 waitTime 延长，或者多读几次
                    // Send a read command and wait for the sensor to return data. If it is not read, the waitTime can be extended or read several more times
                    bWT901BLE.SendReadReg(0x03, waitTime);

                    // 下面这行和上面等价推荐使用上面的
                    // The following two lines are equivalent to the above, and it is recommended to use the above one
                    //bWT901BLE.SendProtocolData(new byte[] { 0xff, 0xaa, 0x27, 0x03, 0x00 }, waitTime);

                    // 拿到所有连接的蓝牙设备的值
                    // Get the values of all connected Bluetooth devices
                    reg03Value += bWT901BLE.GetDeviceName() + "的寄存器03值为 :" + bWT901BLE.GetDeviceData(new ShortKey("03")) + "\r\n";
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            }
            MessageBox.Show(reg03Value);
        }

        /// <summary>
        /// 回传速率 Hz 到寄存器值的映射
        /// Return rate Hz to register value mapping
        /// </summary>
        private static readonly Dictionary<double, byte> ReturnRateMap = new Dictionary<double, byte>
        {
            { 0.1, 0x01 }, { 0.5, 0x02 }, { 1, 0x03 }, { 2, 0x04 },
            { 5, 0x05 }, { 10, 0x06 }, { 20, 0x07 }, { 50, 0x08 }, { 100, 0x09 }
        };

        /// <summary>
        /// 带宽 Hz 到寄存器值的映射
        /// Bandwidth Hz to register value mapping
        /// </summary>
        private static readonly Dictionary<int, byte> BandWidthMap = new Dictionary<int, byte>
        {
            { 256, 0x00 }, { 188, 0x01 }, { 98, 0x02 }, { 42, 0x03 }, { 20, 0x04 }, { 10, 0x05 }
        };

        /// <summary>
        /// 回传速率下拉框选择变化时自动设置
        /// Auto set return rate when combobox selection changes
        /// </summary>
        private void returnRateComboBox_SelectionChangeCommitted(object sender, EventArgs e)
        {
            string input = returnRateComboBox.Text.Trim();
            if (string.IsNullOrEmpty(input) || !double.TryParse(input, out double hzValue))
                return;

            if (hzValue < 10 || hzValue > 100)
            {
                MessageBox.Show("回传速率范围为 10 ~ 100 Hz", "超出范围", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            byte regValue = FindClosestReturnRate(hzValue);

            foreach (var keyValue in SnapshotDevices())
            {
                Bwt901ble bWT901BLE = keyValue.Value;
                if (bWT901BLE.IsOpen() == false) return;
                try
                {
                    bWT901BLE.UnlockReg();
                    bWT901BLE.SetReturnRate(regValue);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            }
        }

        /// <summary>
        /// 带宽下拉框选择变化时自动设置
        /// Auto set bandwidth when combobox selection changes
        /// </summary>
        private void bandWidthComboBox_SelectionChangeCommitted(object sender, EventArgs e)
        {
            string input = bandWidthComboBox.Text.Trim();
            if (string.IsNullOrEmpty(input) || !int.TryParse(input, out int hzValue))
                return;

            if (hzValue < 10 || hzValue > 512)
            {
                MessageBox.Show("带宽范围为 10 ~ 512 Hz", "超出范围", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            byte regValue = FindClosestBandWidth(hzValue);

            foreach (var keyValue in SnapshotDevices())
            {
                Bwt901ble bWT901BLE = keyValue.Value;
                if (bWT901BLE.IsOpen() == false) return;
                try
                {
                    bWT901BLE.UnlockReg();
                    bWT901BLE.SetBandWidth(regValue);
                }
                catch (Exception ex)
                {
                    MessageBox.Show(ex.Message);
                }
            }
        }

        /// <summary>
        /// 查找最接近的回传速率寄存器值
        /// </summary>
        private byte FindClosestReturnRate(double hzValue)
        {
            double closestHz = ReturnRateMap.Keys.OrderBy(k => Math.Abs(k - hzValue)).First();
            return ReturnRateMap[closestHz];
        }

        /// <summary>
        /// 查找最接近的带宽寄存器值
        /// </summary>
        private byte FindClosestBandWidth(int hzValue)
        {
            int closestHz = BandWidthMap.Keys.OrderBy(k => Math.Abs(k - hzValue)).First();
            return BandWidthMap[closestHz];
        }

        /// <summary>
        /// 连接相机
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private async void cameraConnectButton_Click(object sender, EventArgs e)
        {
            if (!_isCameraConnected)
            {
                string ip = cameraIpTextBox.Text.Trim();
                if (string.IsNullOrEmpty(ip))
                {
                    MessageBox.Show("请输入相机IP地址", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                _cameraManager.CameraIp = ip;
                cameraConnectButton.Enabled = false;
                cameraConnectButton.Text = "连接中...";
                cameraStatusLight.BackColor = Color.Yellow;

                try
                {
                    bool result = await Task.Run(() => _cameraManager.TestConnection());

                    if (result)
                    {
                        _isCameraConnected = true;
                        cameraConnectButton.Text = "断开";
                        cameraConnectButton.Enabled = true;
                        cameraStatusLight.BackColor = Color.Green;
                    }
                    else
                    {
                        cameraStatusLight.BackColor = Color.Red;
                        cameraConnectButton.Text = "连接";
                        cameraConnectButton.Enabled = true;
                        MessageBox.Show("连接相机失败，请检查IP地址和网络", "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                catch (Exception ex)
                {
                    cameraStatusLight.BackColor = Color.Red;
                    cameraConnectButton.Text = "连接";
                    cameraConnectButton.Enabled = true;
                    MessageBox.Show("连接相机异常: " + ex.Message, "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            else
            {
                _isCameraConnected = false;
                cameraConnectButton.Text = "连接";
                cameraStatusLight.BackColor = Color.Red;
            }
        }

        /// <summary>
        /// IMU采样（切换按钮）
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void imuSamplingButton_Click(object sender, EventArgs e)
        {
            if (!_isImuSampling)
            {
                if (StartImuSampling())
                {
                    ApplySamplingButtonStates();
                }
            }
            else
            {
                string savedPath;
                int count;
                if (StopImuSampling(out savedPath, out count))
                {
                    if (savedPath != null)
                    {
                        MessageBox.Show(
                            string.Format("IMU采样记录已保存!\n\n共记录 {0} 条数据\n保存路径:\n{1}", count, savedPath),
                            "记录完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    ApplySamplingButtonStates();
                }
            }
        }

        /// <summary>开始 IMU 采样；成功返回 true。</summary>
        private bool StartImuSampling()
        {
            try
            {
                _samplingLogger = new SamplingLogger();
                string logDir = Path.Combine(GetRuntimeDataRoot(), "IMU_sample", "record");

                string deviceInfo = "BWT901BLE";
                var devices = SnapshotDevices();
                if (devices.Count > 0)
                    deviceInfo = devices[0].Value.GetDeviceName();

                _samplingLogger.StartRecording(logDir, deviceInfo);
                _isLogging = true;
                _isImuSampling = true;
                UpdateSamplingStatusLabels();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("开始IMU采样失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        /// <summary>停止 IMU 采样；成功返回 true，并输出保存路径与记录条数。</summary>
        private bool StopImuSampling(out string savedPath, out int count)
        {
            savedPath = null;
            count = 0;
            try
            {
                if (_samplingLogger != null)
                {
                    count = _samplingLogger.SampleCount;
                    savedPath = _samplingLogger.StopRecording();
                }
                _isLogging = false;
                _isImuSampling = false;
                UpdateSamplingStatusLabels();
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show("停止IMU采样失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        /// <summary>
        /// 相机采样（切换按钮）
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void cameraSamplingButton_Click(object sender, EventArgs e)
        {
            if (!_isCameraSampling)
            {
                if (StartCameraSampling())
                {
                    ApplySamplingButtonStates();
                }
            }
            else
            {
                StopCameraSampling();
                ApplySamplingButtonStates();
            }
        }

        /// <summary>开始相机采样；参数校验失败返回 false。</summary>
        private bool StartCameraSampling()
        {
            // 读取UI设置
            string ip = cameraIpTextBox.Text.Trim();
            string saveDir = saveDirectoryTextBox.Text.Trim();
            string baseName = baseFileNameTextBox.Text.Trim();
            string intervalStr = captureIntervalTextBox.Text.Trim();

            if (string.IsNullOrEmpty(ip))
            {
                MessageBox.Show("请先设置相机IP地址", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (string.IsNullOrEmpty(saveDir))
            {
                MessageBox.Show("请设置保存目录", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (!int.TryParse(intervalStr, out int interval) || interval <= 0)
            {
                MessageBox.Show("请输入有效的拍照间隔（正整数，单位秒）", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            // 配置相机管理器
            _cameraManager.CameraIp = ip;
            _cameraManager.SaveDirectory = saveDir;
            _cameraManager.BaseFileName = string.IsNullOrEmpty(baseName) ? "photo" : baseName;
            _cameraManager.Interval = interval;

            // 开始拍照
            if (!_cameraManager.StartCapture())
            {
                return false;
            }
            _isCameraSampling = true;
            return true;
        }

        /// <summary>停止相机采样。</summary>
        private void StopCameraSampling()
        {
            _cameraManager.StopCapture();
            _isCameraSampling = false;
        }

        /// <summary>
        /// IMU + 相机同步采样（切换按钮）：两侧同时开始/停止，
        /// 保证两份 CSV 的采集时间区间一致(避免后处理时间不重叠)。
        /// </summary>
        private void syncSamplingButton_Click(object sender, EventArgs e)
        {
            bool anyRunning = _isImuSampling || _isCameraSampling;
            if (!anyRunning)
            {
                // 先起相机(子进程启动稍慢)，再起 IMU，缩短两者起点差。
                bool camOk = StartCameraSampling();
                bool imuOk = StartImuSampling();

                if (!camOk && !imuOk)
                {
                    MessageBox.Show("同步采样启动失败：请检查相机IP/保存目录/拍照间隔。",
                        "同步采样", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }

                if (!camOk) MessageBox.Show("相机采样未能启动(IMU 已开始)，请检查相机参数。",
                    "同步采样", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                if (!imuOk) MessageBox.Show("IMU 采样未能启动(相机 已开始)，请检查传感器连接。",
                    "同步采样", MessageBoxButtons.OK, MessageBoxIcon.Warning);

                ApplySamplingButtonStates();
            }
            else
            {
                string savedPath;
                int count;
                if (_isImuSampling) StopImuSampling(out savedPath, out count);
                if (_isCameraSampling) StopCameraSampling();
                ApplySamplingButtonStates();

                MessageBox.Show("同步采样已停止。两侧记录时间区间一致，可用于后处理。",
                    "同步采样", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
        }

        /// <summary>刷新三个采样按钮的文字与配色以匹配当前状态。</summary>
        private void ApplySamplingButtonStates()
        {
            imuSamplingButton.BackColor = _isImuSampling ? ThemeButtonActive : ThemeButton;
            imuSamplingButton.Text = _isImuSampling ? "IMU采样中..." : "IMU采样";
            cameraSamplingButton.BackColor = _isCameraSampling ? ThemeButtonActive : ThemeButton;
            cameraSamplingButton.Text = _isCameraSampling ? "相机采样中..." : "相机采样";
            syncSamplingButton.BackColor = (_isImuSampling || _isCameraSampling) ? ThemeButtonActive : ThemeButton;
            syncSamplingButton.Text = (_isImuSampling || _isCameraSampling) ? "停止同步采样" : "同步采样(IMU+相机)";
        }

        /// <summary>更新采样状态标签(状态文字 + 已记录条数)，与采样状态保持同步。</summary>
        private void UpdateSamplingStatusLabels()
        {
            if (logStatusLabel == null || logCountLabel == null) return;
            if (_isLogging && _samplingLogger != null)
            {
                logStatusLabel.Text = "状态: 记录中";
                logStatusLabel.ForeColor = ThemeWarn;
                logCountLabel.Text = string.Format("已记录: {0} 条", _samplingLogger.SampleCount);
            }
            else
            {
                logStatusLabel.Text = "状态: 未记录";
                logStatusLabel.ForeColor = Color.Black;
                logCountLabel.Text = "已记录: 0 条";
            }
        }

        /// <summary>
        /// 浏览保存目录
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void browseSaveDirButton_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = "选择相机照片保存目录";
                if (!string.IsNullOrEmpty(saveDirectoryTextBox.Text))
                {
                    dialog.SelectedPath = saveDirectoryTextBox.Text;
                }

                if (dialog.ShowDialog() == DialogResult.OK)
                {
                    saveDirectoryTextBox.Text = dialog.SelectedPath;
                }
            }
        }

        /// <summary>
        /// 显示预览窗口
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void showPreviewButton_Click(object sender, EventArgs e)
        {
            if (_cameraManager == null || _previewForm == null)
                return;

            if (_cameraManager.IsPreviewRunning)
            {
                _cameraManager.StopPreview();
                // 停止预览时一并关闭预览窗口
                if (_previewForm.Visible)
                    _previewForm.Hide();
                showPreviewButton.Text = "相机预览";
                showPreviewButton.BackColor = ThemeButton;
                return;
            }

            if (!_previewForm.Visible)
            {
                _previewForm.Show();
            }
            _previewForm.BringToFront();

            _cameraManager.StartPreview(15);
            showPreviewButton.Text = "停止预览";
            showPreviewButton.BackColor = ThemeButtonActive;
        }

        /// <summary>
        /// 相机参数设置（图像调节 / 传感器参数）
        /// </summary>
        /// <param name="sender"></param>
        /// <param name="e"></param>
        private void cameraParamSettingsButton_Click(object sender, EventArgs e)
        {
            string ip = cameraIpTextBox.Text.Trim();
            if (string.IsNullOrEmpty(ip))
            {
                MessageBox.Show("请先填写相机IP地址", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            try
            {
                var client = new dsat.Camera.CameraControlClient(ip);
                using (var dlg = new dsat.Camera.CameraSettingsDialog(client))
                {
                    dlg.ShowDialog(this);
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show("打开相机设置失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        /// <summary>
        /// GroupBox自定义绘制：保留边框线，文字居中、加粗黑色
        /// </summary>
        private void GroupBoxHeader_Paint(object sender, PaintEventArgs e)
        {
            GroupBox gb = (GroupBox)sender;
            e.Graphics.Clear(gb.BackColor);

            Size textSize = TextRenderer.MeasureText(gb.Text, gb.Font);
            int textLeft = (gb.Width - textSize.Width) / 2;
            int borderTop = (textSize.Height / 2) + 2;
            int textTop = 0;

            // 测绘外业主题：高对比边框与加粗标题，强光下可读性更好。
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
                    new Rectangle(textLeft, textTop, textSize.Width, textSize.Height),
                    ThemeTitle,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        /// <summary>
        /// 相机拍照日志回调
        /// </summary>
        /// <param name="record"></param>
        private void _cameraManager_OnCaptureLog(CameraLogRecord record)
        {
            try
            {
                if (cameraLogRichTextBox.InvokeRequired)
                {
                    cameraLogRichTextBox.Invoke(new Action(() =>
                    {
                        AppendCameraLogLine(record.ToString(), false);
                    }));
                }


                else
                {
                    AppendCameraLogLine(record.ToString(), false);
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Form1] OnCaptureLog failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 相机预览图像回调
        /// </summary>
        /// <param name="image"></param>
        private void _cameraManager_OnPreviewImage(Image image)
        {
            try
            {
                if (_previewForm != null)
                {
                    // UpdateImage 接管图像所有权并负责释放
                    _previewForm.UpdateImage(image);
                }
                else
                {
                    // 无人接收时自行释放，避免 GDI 句柄泄漏
                    try { image?.Dispose(); } catch { }
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Form1] OnPreviewImage failed: " + ex.Message);
            }
        }

        /// <summary>
        /// 相机状态变化回调
        /// </summary>
        /// <param name="status"></param>
        private void _cameraManager_OnStatusChanged(string status)
        {
            try
            {
                if (cameraLogRichTextBox.InvokeRequired)
                {
                    cameraLogRichTextBox.Invoke(new Action(() =>
                    {
                        AppendCameraLogLine("[状态] " + status, true);
                    }));
                }
                else
                {
                    AppendCameraLogLine("[状态] " + status, true);
                }

                if (_previewForm != null)
                {
                    _previewForm.UpdateStatus(status);
                }

                if ((status.Contains("启动预览失败") || status.Contains("未找到") || status.Contains("[预览错误]"))
                    && showPreviewButton.Text == "停止预览")
                {
                    showPreviewButton.Text = "相机预览";
                    showPreviewButton.BackColor = ThemeButton;
                }

                if (!_cameraManager.IsPreviewRunning && showPreviewButton.Text == "停止预览")
                {
                    showPreviewButton.Text = "相机预览";
                    showPreviewButton.BackColor = ThemeButton;
                }
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[Form1] OnStatusChanged failed: " + ex.Message);
            }
        }

        private void AppendCameraLogLine(string line, bool isStatus)
        {
            Color color = ThemeText;
            bool isError = false;
            bool isWarn = false;
            if (line.Contains("失败") || line.Contains("错误") || line.Contains("超时") || line.Contains("未找到"))
            {
                color = ThemeError;
                isError = true;
            }
            else if (line.Contains("警告") || line.Contains("重试") || line.Contains("等待"))
            {
                color = ThemeWarn;
                isWarn = true;
            }
            else if (line.Contains("成功") || line.Contains("开始") || line.Contains("启动") || line.Contains("已拍摄"))
            {
                color = Color.FromArgb(33, 110, 52);
            }
            else if (isStatus)
            {
                color = ThemeTitle;
            }

            cameraLogRichTextBox.SelectionStart = cameraLogRichTextBox.TextLength;
            cameraLogRichTextBox.SelectionLength = 0;
            cameraLogRichTextBox.SelectionColor = color;
            cameraLogRichTextBox.AppendText(line + "\n");
            cameraLogRichTextBox.SelectionColor = cameraLogRichTextBox.ForeColor;
            cameraLogRichTextBox.ScrollToCaret();

            if (isError || isWarn)
                UpdateCameraAlertBanner(line, isError);

            TrimRichTextBoxLines(cameraLogRichTextBox, CameraLogMaxLines, CameraLogTrimToLines);
        }

        private void UpdateCameraAlertBanner(string line, bool isError)
        {
            if (_cameraAlertBanner == null) return;

            string time = DateTime.Now.ToString("HH:mm:ss");
            _cameraAlertBanner.Text = string.Format("告警置顶 [{0}] {1}", time, line);
            _cameraAlertBanner.ForeColor = isError ? ThemeError : ThemeWarn;
            if (_cameraAlertPanel != null)
                _cameraAlertPanel.BackColor = isError ? Color.FromArgb(252, 232, 232) : Color.FromArgb(253, 241, 223);

            if (_cameraAlertAutoClearTimer != null)
            {
                _cameraAlertAutoClearTimer.Stop();
                _cameraAlertAutoClearTimer.Start();
            }
        }

        private static void TrimRichTextBoxLines(RichTextBox box, int maxLines, int trimToLines)
        {
            if (box.Lines.Length <= maxLines) return;

            int removeLineCount = box.Lines.Length - trimToLines;
            if (removeLineCount <= 0) return;

            string text = box.Text;
            int removeIndex = 0;
            int removed = 0;
            while (removeIndex < text.Length && removed < removeLineCount)
            {
                if (text[removeIndex] == '\n')
                {
                    removed++;
                }
                removeIndex++;
            }

            if (removeIndex > 0)
            {
                box.Select(0, removeIndex);
                box.SelectedText = string.Empty;
            }
        }

        private void InitializeLogLegends()
        {
            cameraLogRichTextBox.Clear();
            AppendLegendHeader(cameraLogRichTextBox, "图例: ");
            AppendLegendDotItem(cameraLogRichTextBox, "信息", ThemeText);
            AppendLegendDotItem(cameraLogRichTextBox, "状态", ThemeTitle);
            AppendLegendDotItem(cameraLogRichTextBox, "成功", Color.FromArgb(33, 110, 52));
            AppendLegendDotItem(cameraLogRichTextBox, "告警", ThemeWarn);
            AppendLegendDotItem(cameraLogRichTextBox, "错误", ThemeError);
            cameraLogRichTextBox.AppendText("\n");
        }

        private void AppendLegendHeader(RichTextBox box, string text)
        {
            box.SelectionStart = box.TextLength;
            box.SelectionLength = 0;
            box.SelectionColor = ThemeTitle;
            box.AppendText(text);
            box.SelectionColor = box.ForeColor;
        }

        private void AppendLegendDotItem(RichTextBox box, string name, Color color)
        {
            box.SelectionStart = box.TextLength;
            box.SelectionLength = 0;
            box.SelectionColor = color;
            box.AppendText("● ");
            box.SelectionColor = ThemeText;
            box.AppendText(name + "  ");
            box.SelectionColor = box.ForeColor;
        }

        private void RenderSensorData(string data)
        {
            AppendUiTrace("Render enter");
            dataRichTextBox.SuspendLayout();
            dataRichTextBox.Clear();

            bool hasWarn = false;
            bool hasSearching = false;

            dataRichTextBox.SelectionStart = dataRichTextBox.TextLength;
            dataRichTextBox.SelectionLength = 0;
            dataRichTextBox.SelectionColor = ThemeTitle;
            dataRichTextBox.AppendText("图例: ");
            dataRichTextBox.SelectionColor = dataRichTextBox.ForeColor;
            AppendLegendDotItem(dataRichTextBox, "普通", ThemeText);
            AppendLegendDotItem(dataRichTextBox, "计数", Color.FromArgb(33, 110, 52));
            AppendLegendDotItem(dataRichTextBox, "告警", ThemeWarn);
            AppendLegendDotItem(dataRichTextBox, "分隔", ThemeBorder);
            dataRichTextBox.AppendText("\n");

            string[] lines = data.Replace("\r", string.Empty).Split('\n');
            foreach (string rawLine in lines)
            {
                string line = rawLine;
                if (line.Length == 0) continue;

                Color color;
                if (line.StartsWith("设备:"))
                    color = ThemeTitle;
                else if (line.StartsWith("推送计数:"))
                    color = Color.FromArgb(33, 110, 52);
                else if (line.StartsWith("状态:") && line.Contains("GATT连接中"))
                {
                    color = ThemeWarn;
                    hasWarn = true;
                }
                else if (line.Contains("正在搜索传感器"))
                {
                    color = ThemeWarn;
                    hasSearching = true;
                }
                else if (line.Contains("════════") || line.Contains("────────────────"))
                    color = ThemeBorder;
                else
                    color = ThemeText;

                dataRichTextBox.SelectionStart = dataRichTextBox.TextLength;
                dataRichTextBox.SelectionLength = 0;
                dataRichTextBox.SelectionColor = color;
                dataRichTextBox.AppendText(line + "\n");
            }

            dataRichTextBox.SelectionColor = dataRichTextBox.ForeColor;
            dataRichTextBox.ResumeLayout();

            if (_sensorAlertBanner != null)
            {
                if (hasWarn)
                {
                    _sensorAlertBanner.Text = "状态: 设备连接中，请等待稳定数据";
                    _sensorAlertBanner.ForeColor = ThemeWarn;
                    if (_sensorAlertPanel != null)
                        _sensorAlertPanel.BackColor = Color.FromArgb(253, 241, 223);
                    if (_sensorAlertAutoClearTimer != null)
                    {
                        _sensorAlertAutoClearTimer.Stop();
                        _sensorAlertAutoClearTimer.Start();
                    }
                }
                else if (hasSearching)
                {
                    _sensorAlertBanner.Text = "状态: 正在搜索传感器";
                    _sensorAlertBanner.ForeColor = ThemeWarn;
                    if (_sensorAlertPanel != null)
                        _sensorAlertPanel.BackColor = Color.FromArgb(253, 241, 223);
                    if (_sensorAlertAutoClearTimer != null)
                    {
                        _sensorAlertAutoClearTimer.Stop();
                        _sensorAlertAutoClearTimer.Start();
                    }
                }
                else
                {
                    ResetSensorAlertBanner();
                }
            }
            AppendUiTrace("Render exit");
        }

        /// <summary>
        /// GroupBox边框加粗美化（浅色，标题处断开）
        /// </summary>
        private void GroupBoxBorderPaint(object sender, PaintEventArgs e)
        {
            GroupBox box = (GroupBox)sender;
            using (Pen pen = new Pen(Color.FromArgb(180, 180, 180), 2))
            {
                int top = box.Font.Height / 2 + 1;
                int left = 1;
                int right = box.Width - 3;
                int bottom = box.Height - 2;

                // 测量标题文字宽度，在文字处断开
                SizeF textSize = e.Graphics.MeasureString(box.Text, box.Font);
                int textLeft = 12;
                int textRight = (int)(textLeft + textSize.Width + 4);

                // 上边线 - 文字左侧
                e.Graphics.DrawLine(pen, left, top, textLeft, top);
                // 上边线 - 文字右侧
                e.Graphics.DrawLine(pen, textRight, top, right, top);
                // 左边线
                e.Graphics.DrawLine(pen, left, top, left, bottom);
                // 右边线
                e.Graphics.DrawLine(pen, right, top, right, bottom);
                // 下边线
                e.Graphics.DrawLine(pen, left, bottom, right, bottom);
            }
        }

        /// <summary>UI 刷新线程追踪：追加到 %LOCALAPPDATA%\Wit\dsat\ble_trace.log。</summary>
        private static void AppendUiTrace(string step)
        {
            try
            {
                string dir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "Wit", "dsat");
                Directory.CreateDirectory(dir);
                File.AppendAllText(Path.Combine(dir, "ble_trace.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " [UI th=" +
                    System.Threading.Thread.CurrentThread.ManagedThreadId + "] " + step + "\n");
            }
            catch { }
        }

        /// <summary>
        /// 刷新数据线程
        /// Refresh Data Thread
        /// </summary>
        private void RefreshDataTh()
        {
            int _uiTick = 0;
            while (EnableRefreshDataTh)
            {
                try
                {
                    Thread.Sleep(100);
                    _uiTick++;
                    AppendUiTrace("refresh begin #" + _uiTick);

                    bool hasOpenDevice = false;

                    // 用 StringBuilder 替代字符串拼接，避免每帧分配大量临时字符串
                    var sb = new StringBuilder(2048);

                    // 刷新所有连接设备的数据
                    long currentRecordCount = System.Threading.Interlocked.Read(ref _recordCount);
                    var devices = SnapshotDevices();
                    for (int i = 0; i < devices.Count; i++)
                    {
                        var keyValue = devices[i];
                        Bwt901ble bWT901BLE = keyValue.Value;
                        if (bWT901BLE.IsOpen())
                        {
                            hasOpenDevice = true;
                            sb.Append("═══════════════════════════════════════════\n");
                            sb.Append("设备: ").Append(bWT901BLE.GetDeviceName()).Append("  MAC: ").Append(keyValue.Key).Append("\n");
                            sb.Append("推送计数: ").Append(currentRecordCount).Append(" 条\n");
                            sb.Append("───────────────────────────────────────────\n");
                            sb.Append(GetDeviceData(bWT901BLE)).Append("\r\n");
                            AppendUiTrace("after GetDeviceData #" + _uiTick);
                        }
                        else
                        {
                            // 设备已找到但GATT未打开，显示诊断信息
                            sb.Append("═══════════════════════════════════════════\n");
                            sb.Append("设备: ").Append(bWT901BLE.GetDeviceName()).Append("  MAC: ").Append(keyValue.Key).Append("\n");
                            sb.Append("状态: GATT连接中... (IsOpen=False)\n");
                        }
                    }

                    // 如果没有找到任何设备，显示提示
                    if (DeviceCount() == 0 && _isSensorConnected)
                    {
                        sb.Clear().Append("正在搜索传感器...\n");
                    }

                    // 诊断：设备已连接但无数据时显示计数
                    if (hasOpenDevice && sb.Length == 0)
                    {
                        sb.Append("设备已连接但无数据推送\n");
                        sb.Append("设备数: ").Append(DeviceCount()).Append("  推送计数: ").Append(currentRecordCount).Append("\n");
                    }

                    string deviceData = sb.ToString();

                    // 更新传感器状态灯颜色（BeginInvoke 异步投递，不阻塞后台线程）
                    try
                    {
                        sensorStatusLight.BeginInvoke(new Action(() =>
                        {
                            sensorStatusLight.BackColor = hasOpenDevice ? Color.Green : (_isSensorConnected ? Color.Yellow : Color.Red);
                        }));
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[Form1] RefreshDataTh sensorStatusLight failed: " + ex.Message);
                    }

                    try
                    {
                        dataRichTextBox.BeginInvoke(new Action(() =>
                        {
                            RenderSensorData(deviceData);
                        }));
                        AppendUiTrace("after BeginInvoke render #" + _uiTick);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[Form1] RefreshDataTh RenderSensorData failed: " + ex.Message);
                        // 直接在 UI 线程显示错误，避免静默失败
                        try
                        {
                            dataRichTextBox.BeginInvoke(new Action(() =>
                            {
                                dataRichTextBox.Text = "[数据刷新异常] " + ex.Message + "\n" + deviceData;
                            }));
                        }
                        catch { }
                    }

                    // 采样状态/计数独立刷新
                    try
                    {
                        BeginInvoke(new Action(() =>
                        {
                            if (_isLogging && _samplingLogger != null)
                            {
                                logStatusLabel.Text = "状态: 记录中";
                                logStatusLabel.ForeColor = ThemeWarn;
                                logCountLabel.Text = string.Format("已记录: {0} 条", _samplingLogger.SampleCount);
                            }
                        }));
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine("[Form1] RefreshDataTh logStatus failed: " + ex.Message);
                    }
                }
                catch (Exception ex)
                {
                    // 防止线程因异常退出
                    AppendUiTrace("refresh EXCEPTION: " + ex.GetType().Name + ": " + ex.Message);
                    AppendUiTrace("  at " + (ex.StackTrace ?? "").Split('\n')[0]);
                    Thread.Sleep(500);
                }
            }
        }

        // ── 导入出厂校准 / 现场参数 ──
        private void importCalibButton_Click(object sender, EventArgs e)
        {
            using (var panel = new CalibrationImportPanelForm(AppDomain.CurrentDomain.BaseDirectory))
            {
                panel.ShowDialog(this);
            }
        }

        // ── 浏览IMU CSV文件 ──
        private void browseImuCsvButton_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择IMU采样CSV文件";
                dlg.Filter = "CSV文件 (*.csv)|*.csv|所有文件 (*.*)|*.*";
                dlg.InitialDirectory = Path.Combine(GetRuntimeDataRoot(), "IMU_sample", "record");
                if (dlg.ShowDialog() == DialogResult.OK)
                    imuCsvTextBox.Text = dlg.FileName;
            }
        }

        // ── 浏览相机CSV文件 ──
        private void browseCameraCsvButton_Click(object sender, EventArgs e)
        {
            using (OpenFileDialog dlg = new OpenFileDialog())
            {
                dlg.Title = "选择相机采样CSV文件";
                dlg.Filter = "CSV文件 (*.csv)|*.csv|所有文件 (*.*)|*.*";
                dlg.InitialDirectory = Path.Combine(GetRuntimeDataRoot(), "camera_captures", "record");
                if (dlg.ShowDialog() == DialogResult.OK)
                    cameraCsvTextBox.Text = dlg.FileName;
            }
        }

        private string GetRuntimeDataRoot()
        {
            if (_calibrationPathService != null)
                return _calibrationPathService.DataDirectory;

            return new CalibrationPathService(AppDomain.CurrentDomain.BaseDirectory).DataDirectory;
        }

        // ── 开始数据处理 ──
        private async void processButton_Click(object sender, EventArgs e)
        {
            string imuCsv = imuCsvTextBox.Text.Trim();
            string cameraCsv = cameraCsvTextBox.Text.Trim();

            if (string.IsNullOrEmpty(imuCsv) || string.IsNullOrEmpty(cameraCsv))
            {
                MessageBox.Show("请先选择IMU和相机的CSV文件", "提示", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            // 加载并校验校准配置（内参/高度缺失直接阻断，避免静默输出零偏移）。
            string configPath = (_calibrationPathService ?? new CalibrationPathService(AppDomain.CurrentDomain.BaseDirectory)).ConfigPath;
            CalibrationConfig config;
            try
            {
                config = MeasurementRunner.LoadAndValidateConfig(configPath);
            }
            catch (IncompleteConfigurationException ex)
            {
                MessageBox.Show(ex.Message, "校准配置不完整", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            processButton.Enabled = false;
            processButton.Text = "处理中...";
            reportLabel.Text = "处理中...";
            reportLabel.ForeColor = Color.Black;

            try
            {
                bool drawCircleOutline = _circleCenterOverlayCheckBox == null || _circleCenterOverlayCheckBox.Checked;
                bool metadataOnly = _metadataOnlyCheckBox != null && _metadataOnlyCheckBox.Checked;
                var result = await Task.Run(() => MeasurementRunner.Run(imuCsv, cameraCsv, config, drawCircleOutline, metadataOnly));
                ProcessingReport report = result.Report;
                string reportPath = result.ReportPath;

                // 显示核心报告
                reportLabel.Text = string.Format("ΔE={0:+0.00;-0.00}mm ΔN={1:+0.00;-0.00}mm\n偏移={2:F2}mm 方位={3:F1}° 有效帧={4}/{5}",
                    report.DeltaE, report.DeltaN, report.DeltaH, report.Azimuth, report.ValidFrames, report.TotalFrames);
                reportLabel.ForeColor = Color.DarkGreen;

                bool magneticOnlyMode = Math.Abs(config.PsiOffset) < 1e-6;
                string magneticOnlyTip = magneticOnlyMode
                    ? "\n\n提示: 当前未使用现场航向校核(ψ_offset≈0)，按磁场定位解算，精度可能受损。"
                    : string.Empty;

                string northInfo = string.Empty;
                if (!string.IsNullOrEmpty(report.AnnotatedImageDirectory))
                {
                    northInfo = string.Format("\n\n北向标注: 成功 {0} 张, 失败 {1} 张\n圆心识别: 成功 {2} 张, 回退中心点 {3} 张\n输出目录:\n{4}",
                        report.AnnotatedImageCount,
                        report.AnnotatedImageFailedCount,
                        report.CircleDetectedCount,
                        report.CircleFallbackCenterCount,
                        report.AnnotatedImageDirectory);
                    if (report.MetadataOnlyMode)
                    {
                        northInfo += "\n当前模式: 仅写元数据(无图上标线)";
                    }
                    if (!string.IsNullOrEmpty(report.AnnotatedImageManifestPath))
                    {
                        northInfo += "\n北向角清单CSV:\n" + report.AnnotatedImageManifestPath;
                    }
                }

                MessageBox.Show(report.ToSummary() + magneticOnlyTip + northInfo + "\n\n报告已保存至:\n" + reportPath, "处理完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                reportLabel.Text = "处理失败";
                reportLabel.ForeColor = Color.Red;
                MessageBox.Show("数据处理失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                processButton.Enabled = true;
                processButton.Text = "开始处理";
            }
        }
    }
}

