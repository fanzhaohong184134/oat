using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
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
            saveDirectoryTextBox.Text = _cameraManager.SensorRecordsRoot;
            cameraIpTextBox.Text = _cameraManager.CameraIp;
            captureIntervalTextBox.Text = _cameraManager.Interval.ToString();

            // GroupBox居中文字、无边框
            groupBoxConnection.Paint += GroupBoxHeader_Paint;
            groupBoxSampling.Paint += GroupBoxHeader_Paint;
            groupBoxSettings.Paint += GroupBoxHeader_Paint;
            groupBoxCalibration.Paint += GroupBoxHeader_Paint;
            groupBoxDataProcessing.Paint += GroupBoxHeader_Paint;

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
            BuildRightSections();
            BuildDataPlotLayout();
            RebuildRightLayout();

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
        }

        // ===================== 右侧分区（传感器数据 / 相机日志 / 数据处理） =====================

        private readonly GroupBox[] _rightGroups = new GroupBox[3];
        private CheckBox _showSensorSectionCheckBox;          // 采样记录：IMU → 传感器数据分区
        private CheckBox _showCameraSectionCheckBox;          // 采样记录：相机 → 相机日志分区
        private CheckBox _showProcessingSectionCheckBox;     // 数据处理：显示数据处理分区
        private Button _sensorCloseButton, _cameraCloseButton, _plotCloseButton;

        /// <summary>构建三个右侧分区（原 GroupBox 不动，仅在右上角叠加关闭按钮）。</summary>
        private void BuildRightSections()
        {
            _rightGroups[0] = groupBoxSensorData;
            _rightGroups[1] = groupBoxCameraLog;
            _rightGroups[2] = groupBoxDataPlot;

            _sensorCloseButton = MakeSectionCloseButton(groupBoxSensorData, () => _showSensorSectionCheckBox.Checked = false);
            _cameraCloseButton = MakeSectionCloseButton(groupBoxCameraLog, () => _showCameraSectionCheckBox.Checked = false);
            _plotCloseButton = MakeSectionCloseButton(groupBoxDataPlot, () => _showProcessingSectionCheckBox.Checked = false);

            groupBoxSensorData.Resize += (s, e) => PositionSectionCloseButton(_sensorCloseButton, groupBoxSensorData);
            groupBoxCameraLog.Resize += (s, e) => PositionSectionCloseButton(_cameraCloseButton, groupBoxCameraLog);
            groupBoxDataPlot.Resize += (s, e) => PositionSectionCloseButton(_plotCloseButton, groupBoxDataPlot);

            groupBoxDataPlot.Paint += GroupBoxHeader_Paint;
            groupBoxSensorData.Paint += GroupBoxHeader_Paint;
            groupBoxCameraLog.Paint += GroupBoxHeader_Paint;

            // 告警条挂在对应分区内容顶部
            groupBoxSensorData.Controls.Add(_sensorAlertPanel);
            groupBoxSensorData.Controls.SetChildIndex(_sensorAlertPanel, 0);
            groupBoxCameraLog.Controls.Add(_cameraAlertPanel);
            groupBoxCameraLog.Controls.SetChildIndex(_cameraAlertPanel, 0);
        }

        private static Button MakeSectionCloseButton(GroupBox host, Action closeAction)
        {
            var btn = new Button
            {
                Text = "✕",
                FlatStyle = FlatStyle.Flat,
                BackColor = Color.Transparent,
                ForeColor = ThemeText,
                Font = new Font("Microsoft YaHei UI", 8F, FontStyle.Bold),
                Size = new Size(22, 18)
            };
            btn.FlatAppearance.BorderSize = 0;
            btn.Click += (s, e) => closeAction();
            host.Controls.Add(btn);
            return btn;
        }

        /// <summary>
        /// 按左侧开关重建右侧布局：可见分区用 SplitContainer 链均分高度（可拖拽调节），
        /// 只剩一个时整块铺满；全部关闭时折叠右侧，左侧自由扩展。
        /// </summary>
        private void RebuildRightLayout()
        {
            // 关闭按钮跟随各分区右上角（分区 Dock=Fill 时按右下角定位）
            PositionSectionCloseButton(_sensorCloseButton, groupBoxSensorData);
            PositionSectionCloseButton(_cameraCloseButton, groupBoxCameraLog);
            PositionSectionCloseButton(_plotCloseButton, groupBoxDataPlot);

            // 清掉旧的分割容器（先摘除分区再 Dispose，避免连带释放 GroupBox）
            var oldSplits = new List<SplitContainer>();
            CollectRightSplits(rightPanel, oldSplits);
            foreach (var sp in oldSplits)
            {
                sp.Panel1.Controls.Clear();
                sp.Panel2.Controls.Clear();
                rightPanel.Controls.Remove(sp);
                sp.Dispose();
            }
            foreach (var g in _rightGroups) rightPanel.Controls.Remove(g);

            // 数据处理勾选时：整个右侧就是「数据处理」一个大框；IMU/相机开关灰掉不可点
            if (_showProcessingSectionCheckBox.Checked)
            {
                _showSensorSectionCheckBox.Enabled = false;
                _showCameraSectionCheckBox.Enabled = false;
                groupBoxDataPlot.Dock = DockStyle.Fill;
                rightPanel.Controls.Add(groupBoxDataPlot);
                mainSplitContainer.Panel2Collapsed = false;
                return;
            }
            _showSensorSectionCheckBox.Enabled = true;
            _showCameraSectionCheckBox.Enabled = true;

            var visible = new List<GroupBox>();
            if (_showSensorSectionCheckBox.Checked) visible.Add(_rightGroups[0]);
            if (_showCameraSectionCheckBox.Checked) visible.Add(_rightGroups[1]);

            if (visible.Count == 0)
            {
                mainSplitContainer.Panel2Collapsed = true;   // 全关：右侧不显示，左边铺满
                return;
            }
            mainSplitContainer.Panel2Collapsed = false;

            foreach (var g in visible) rightPanel.Controls.Add(g);

            if (visible.Count == 1)
            {
                visible[0].Dock = DockStyle.Fill;
                return;
            }

            // 多个分区：SplitContainer 链，第 k 个分割条上方有 k+1 个分区
            SplitContainer split = null;
            for (int i = 0; i < visible.Count; i++)
            {
                var section = visible[i];
                section.Dock = DockStyle.Fill;

                if (i == 0)
                {
                    split = NewRightSplit();
                    split.Panel1.Controls.Add(section);
                    rightPanel.Controls.Add(split);
                }
                else if (i == visible.Count - 1)
                {
                    split.Panel2.Controls.Add(section);
                }
                else
                {
                    var next = NewRightSplit();
                    split.Panel2.Controls.Add(next);
                    split = next;
                }
            }

            // 均分高度：每个分割条的距离 = 单个分区高度 h/n（嵌套分割条的实际可用高度更小，
            // 直接按整高算会被钳到 MinSize，导致分区被挤成一条缝、看起来像某个窗口消失）
            BeginInvoke((Action)(() =>
            {
                int n = visible.Count;
                int h = rightPanel.ClientSize.Height;
                if (h <= 0) return;
                int sectionH = Math.Max(60, h / n);
                var splits = new List<SplitContainer>();
                CollectRightSplits(rightPanel, splits);
                foreach (var sp in splits)
                {
                    sp.SplitterDistance = Math.Min(sp.Height - 60, sectionH);
                }
            }));
        }

        private static void PositionSectionCloseButton(Button btn, GroupBox host)
        {
            if (host == null || btn == null) return;
            btn.Location = new Point(host.ClientSize.Width - btn.Width - 4, 2);
        }

        private static SplitContainer NewRightSplit()
        {
            return new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterWidth = 6,
                Panel1MinSize = 60,
                Panel2MinSize = 60
            };
        }

        private static void CollectRightSplits(Control parent, List<SplitContainer> sink)
        {
            foreach (Control c in parent.Controls)
            {
                var split = c as SplitContainer;
                if (split != null) { sink.Add(split); CollectRightSplits(split.Panel1, sink); CollectRightSplits(split.Panel2, sink); }
            }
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
                RowCount = 5,
                Margin = new Padding(0),
                Padding = new Padding(6, 2, 6, 4)
            };

            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(32)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(30)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(22)));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, Dpi(36)));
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

            // 显示开关行：显示采样状态(IMU / 相机) → 控制右侧对应分区（整行一个面板，标签+两勾选框全宽排布）
            var displayPanel = new Panel { Dock = DockStyle.Fill, BackColor = Color.Transparent };
            var showStatusLabel = new Label
            {
                AutoSize = true,
                Text = "显示采样状态",
                ForeColor = ThemeText,
                Location = new Point(0, 3)
            };
            _showSensorSectionCheckBox = new CheckBox
            {
                AutoSize = true,
                Text = "IMU",
                Checked = true,
                ForeColor = ThemeText
            };
            _showCameraSectionCheckBox = new CheckBox
            {
                AutoSize = true,
                Text = "相机",
                Checked = true,
                ForeColor = ThemeText
            };
            displayPanel.Controls.Add(showStatusLabel);
            displayPanel.Controls.Add(_showSensorSectionCheckBox);
            displayPanel.Controls.Add(_showCameraSectionCheckBox);
            _showSensorSectionCheckBox.CheckedChanged += (s, e) => RebuildRightLayout();
            _showCameraSectionCheckBox.CheckedChanged += (s, e) => RebuildRightLayout();
            // 显式定位：标签靠左、IMU 紧跟、相机靠右（面板宽度变化时重算，避免互相遮挡/裁切）
            displayPanel.Resize += (s, e) =>
            {
                int y = Math.Max(3, (displayPanel.ClientSize.Height - 20) / 2);
                showStatusLabel.Location = new Point(0, y);
                _showSensorSectionCheckBox.Location = new Point(showStatusLabel.Right + 8, y);
                _showCameraSectionCheckBox.Location = new Point(
                    Math.Max(_showSensorSectionCheckBox.Right + 8,
                        displayPanel.ClientSize.Width - _showCameraSectionCheckBox.Width - 2), y);
            };
            grid.Controls.Add(displayPanel, 0, 3);
            grid.SetColumnSpan(displayPanel, 2);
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
                RowCount = 7,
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

            _showProcessingSectionCheckBox = new CheckBox
            {
                AutoSize = false,
                Dock = DockStyle.Fill,
                Text = "显示数据处理",
                Checked = false,
                ForeColor = ThemeText,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 1, 0, 0)
            };
            _showProcessingSectionCheckBox.CheckedChanged += (s, e) => RebuildRightLayout();
            grid.Controls.Add(_showProcessingSectionCheckBox, 0, 4);
            grid.SetColumnSpan(_showProcessingSectionCheckBox, 3);

            processButton.Dock = DockStyle.Fill;
            processButton.Margin = new Padding(0, 4, 0, 1);
            grid.Controls.Add(processButton, 0, 5);
            grid.SetColumnSpan(processButton, 3);

            reportLabel.Dock = DockStyle.Fill;
            reportLabel.AutoEllipsis = true;
            reportLabel.Margin = new Padding(0, 2, 0, 0);
            grid.Controls.Add(reportLabel, 0, 6);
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

            importCalibButton = new Button { Text = "导入出厂校准" };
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
            int[] floorHeights = { Dpi(94), Dpi(92), Dpi(300), Dpi(122), Dpi(64) };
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
                double[] weights = { 0.85, 1.3, 1.2, 0.8, 0.5 };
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
            rightPanel.BackColor = ThemeAppBackground;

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
            catch { }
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
            catch { }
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
                    catch { }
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
            StringBuilder builder = new StringBuilder();
            // 显示采样时间戳
            builder.Append("采样时间: ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff")).Append("\n");
            if (_isLogging && _samplingLogger != null)
            {
                builder.Append("采样编号: #").Append(_samplingLogger.SampleCount).Append("\n");
            }
            builder.Append(BWT901BLE.GetDeviceName()).Append("\n");
            // 加速度
            // Acc
            builder.Append("AccX").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AccX)).Append("g \t");
            builder.Append("AccY").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AccY)).Append("g \t");
            builder.Append("AccZ").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AccZ)).Append("g \n");
            // 角速度
            // Gyro
            builder.Append("GyroX").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AsX)).Append("°/s \t");
            builder.Append("GyroY").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AsY)).Append("°/s \t");
            builder.Append("GyroZ").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AsZ)).Append("°/s \n");
            // 角度
            // Angle
            builder.Append("AngleX").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AngleX)).Append("° \t");
            builder.Append("AngleY").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AngleY)).Append("° \t");
            builder.Append("AngleZ").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.AngleZ)).Append("° \n");
            // 磁场
            // Mag
            builder.Append("MagX").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.HX)).Append("uT \t");
            builder.Append("MagY").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.HY)).Append("uT \t");
            builder.Append("MagZ").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.HZ)).Append("uT \n");
            // 版本号
            // VersionNumber
            builder.Append("VersionNumber").Append(":").Append(BWT901BLE.GetDeviceData(WitSensorKey.VersionNumber)).Append("\n");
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
                    // 30s 超时：TestConnection 卡住(网络不可达/防火墙丢包)时不再一直等
                    var connTask = Task.Run(() => _cameraManager.TestConnection());
                    var timeoutTask = Task.Delay(TimeSpan.FromSeconds(30));
                    Task completed = await Task.WhenAny(connTask, timeoutTask);

                    bool result;
                    if (completed == timeoutTask)
                    {
                        try { connTask.Wait(2000); } catch { }   // 尽力收尾遗留任务
                        result = false;
                        cameraStatusLight.BackColor = Color.Red;
                        MessageBox.Show("连接相机超时（30秒无响应），请检查IP地址和网络", "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else
                    {
                        result = connTask.Result;
                    }

                    if (result)
                    {
                        _isCameraConnected = true;
                        cameraConnectButton.Text = "断开";
                        cameraConnectButton.Enabled = true;
                        cameraStatusLight.BackColor = Color.Green;
                    }
                    else if (completed != timeoutTask)
                    {
                        cameraStatusLight.BackColor = Color.Red;
                        MessageBox.Show("连接相机失败，请检查IP地址和网络", "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                }
                catch (Exception ex)
                {
                    cameraStatusLight.BackColor = Color.Red;
                    MessageBox.Show("连接相机异常: " + ex.Message, "连接失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                finally
                {
                    // 失败/超时后可重试：恢复按钮为「连接」
                    if (!_isCameraConnected)
                    {
                        cameraConnectButton.Text = "连接";
                        cameraConnectButton.Enabled = true;
                    }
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
                // IMU 记录写入相机会话目录的 imu 子目录：sensor_records\{时间戳}\imu
                string logDir = Path.Combine(_cameraManager.SessionDirectory, "imu");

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
            _cameraManager.Interval = interval;

            // 开始拍照
            _cameraManager.StartCapture();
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

            // 相机控制日志与拍照文本日志放到同一个 log 目录，便于现场一起取回。
            CameraControlLog.SetLogDirectory(Path.Combine(_cameraManager.SaveDirectory, "log"));

            // 相机参数设置界面（C# CameraSettingsDialog，通过 HTTP 与相机通信）
            var client = new CameraControlClient(ip);
            using (var dlg = new CameraSettingsDialog(client))
            {
                dlg.ShowDialog();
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
            catch { }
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
            catch { }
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
            catch { }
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

        /// <summary>
        /// 右侧「数据处理」图：时间(X) - X偏移/Y偏移(两条曲线，单位 mm，两曲线视觉分开约 10cm)。
        /// X 轴标离散采样点时刻；鼠标在图上移动/拖动时吸附到最近采样点，
        /// 下半左侧显示该点 X/Y 偏移数据，下半右侧显示该帧照片。
        /// </summary>
        private List<dsat.DataProcessing.PostProcessing.ProcessingReport.CenterPointSample> _centerSamples =
            new List<dsat.DataProcessing.PostProcessing.ProcessingReport.CenterPointSample>();
        private int _snappedIndex = -1;
        private double _plotScaleMmPerPixel = 0.14;   // px → mm
        private System.Windows.Forms.TableLayoutPanel _plotLayout;
        private System.Windows.Forms.Panel _plotInfoPanel;
        private System.Windows.Forms.Label _plotTimeLabel;
        private System.Windows.Forms.Label _plotXOffsetLabel;
        private System.Windows.Forms.Label _plotYOffsetLabel;
        private System.Windows.Forms.PictureBox _frameImageBox;
        private Bitmap _frameImageCache;   // 当前吸附帧图片（按索引缓存，避免拖动时反复解码）

        /// <summary>绘图区边距（紧凑：上半区被 60/40 分割后高度有限）。</summary>
        private const int PlotLeft = 46, PlotRight = 10, PlotTop = 10, PlotBottom = 26;

        /// <summary>绘图用 px→mm 尺度：优先角标尺度，否则 H/fx（与 OffsetCalculator 默认高度一致）。</summary>
        private static double PlotScaleMmPerPixel(CalibrationConfig config)
        {
            if (config != null && Math.Abs(config.ScaleMmPerPixel) > 1e-9) return config.ScaleMmPerPixel;
            double fx = config != null && config.Fx > 0 ? config.Fx : 2200;
            return 400.0 / fx;
        }

        public void RenderCenterPointPlot(List<dsat.DataProcessing.PostProcessing.ProcessingReport.CenterPointSample> samples,
            double scaleMmPerPixel)
        {
            _centerSamples = samples ?? new List<dsat.DataProcessing.PostProcessing.ProcessingReport.CenterPointSample>();
            _plotScaleMmPerPixel = scaleMmPerPixel > 0 ? scaleMmPerPixel : 0.14;
            _snappedIndex = _centerSamples.Count > 0 ? 0 : -1;
            DrawPlot();
            UpdateSnappedInfo();
        }

        private void DrawPlot()
        {
            if (dataPlotPictureBox == null || dataPlotPictureBox.Width <= 0 || dataPlotPictureBox.Height <= 0)
            {
                PlotDebugLog("DrawPlot skip: box W=" + (dataPlotPictureBox == null ? -1 : dataPlotPictureBox.Width)
                    + " H=" + (dataPlotPictureBox == null ? -1 : dataPlotPictureBox.Height));
                return;
            }
            try
            {
            // bmp 所有权移交 PictureBox（SetPlotImage 释放旧帧），不能放进 using
            var bmp = new Bitmap(dataPlotPictureBox.Width, dataPlotPictureBox.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.White);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;

                int w = bmp.Width - PlotLeft - PlotRight;
                int h = bmp.Height - PlotTop - PlotBottom;

                // 坐标轴先画：即使绘图区很小也能看到 X/Y 轴
                g.DrawLine(new Pen(ThemeBorder, 1), PlotLeft, PlotTop, PlotLeft, PlotTop + h);
                g.DrawLine(new Pen(ThemeBorder, 1), PlotLeft, PlotTop + h, PlotLeft + w, PlotTop + h);
                g.DrawString("偏移(mm)", _sectionFontOrUi(), new SolidBrush(ThemeTitle), bmp.Width - 64, 2);
                g.DrawString("时间", _uiFontOrUi(), new SolidBrush(ThemeText), PlotLeft + w / 2 - 16, PlotTop + h + 14);

                var samples = _centerSamples;
                int n = samples.Count;
                if (n == 0 || w < 40 || h < 30)
                {
                    if (n == 0)
                        g.DrawString("暂无数据：完成数据处理后在此绘制时间-投影偏移曲线", _codeFontOrUi(), new SolidBrush(ThemeText), new RectangleF(8, PlotTop, w, h));
                    SetPlotImage(bmp);
                    return;
                }

                double mmPerPx = _plotScaleMmPerPixel;
                // X偏移 / Y偏移 均取绝对值绘制，Y 轴不出现负数；尺度自适应数据
                double minY = double.MaxValue, maxY = double.MinValue;
                for (int i = 0; i < n; i++)
                {
                    minY = Math.Min(minY, Math.Abs(samples[i].XOffset) * mmPerPx);
                    maxY = Math.Max(maxY, Math.Abs(samples[i].XOffset) * mmPerPx);
                    minY = Math.Min(minY, Math.Abs(samples[i].YOffset) * mmPerPx);
                    maxY = Math.Max(maxY, Math.Abs(samples[i].YOffset) * mmPerPx);
                }
                if (maxY - minY < 20) { minY = 0; maxY = Math.Max(maxY, 20); }
                double padY = (maxY - minY) * 0.08;
                minY = Math.Max(0, minY - padY);   // 绝对值绘制：Y 轴下限不低于 0
                maxY += padY;

                // Y 轴自适应刻度值（5 档）
                using (var tickBrush2 = new SolidBrush(ThemeText))
                {
                    for (int k = 0; k <= 4; k++)
                    {
                        double v = minY + (maxY - minY) * k / 4.0;
                        int ty2 = PlotTop + h - (int)((v - minY) / (maxY - minY) * h);
                        g.DrawString(v.ToString("F0", CultureInfo.InvariantCulture), _uiFontOrUi(), tickBrush2, 4, ty2 - 7);
                    }
                }

                double minT = samples[0].Time.Ticks, maxT = samples[n - 1].Time.Ticks;
                if (maxT <= minT) maxT = minT + 1;
                double tSpan = maxT - minT;
                Func<double, int> X = t => PlotLeft + (int)((t - minT) / tSpan * w);
                Func<double, int> Y = v => PlotTop + h - (int)((v - minY) / (maxY - minY) * h);

                // X 轴离散采样点刻度（标具体时间，密集时隔 N 个）
                int step = Math.Max(1, n / 8);
                // 注意：tickFont 是缓存字体，绝不能 using/Dispose——否则后续绘图拿到已释放字体，DrawString 抛"参数无效"
                var tickFont = _uiFontOrUi();
                using (var tickBrush = new SolidBrush(ThemeText))
                {
                    for (int i = 0; i < n; i += step)
                    {
                        int x = X(samples[i].Time.Ticks);
                        g.DrawLine(new Pen(ThemeBorder, 1), x, PlotTop + h, x, PlotTop + h + 4);
                        g.DrawString(samples[i].Time.ToString("HH:mm:ss"), tickFont, tickBrush, x - 18, PlotTop + h + 6);
                    }
                }

                // 两条曲线（过离散采样点，均为真实绝对值）
                Pen penX = new Pen(Color.FromArgb(48, 94, 127), 1.6f);
                Pen penY = new Pen(Color.FromArgb(189, 97, 22), 1.6f);
                PointF[] ptsX = new PointF[n];
                PointF[] ptsY = new PointF[n];
                for (int i = 0; i < n; i++)
                {
                    ptsX[i] = new PointF(X(samples[i].Time.Ticks), Y(Math.Abs(samples[i].XOffset) * mmPerPx));
                    ptsY[i] = new PointF(X(samples[i].Time.Ticks), Y(Math.Abs(samples[i].YOffset) * mmPerPx));
                }
                g.DrawLines(penX, ptsX);
                g.DrawLines(penY, ptsY);

                // 离散采样点
                using (var brushX = new SolidBrush(Color.FromArgb(48, 94, 127)))
                using (var brushY = new SolidBrush(Color.FromArgb(189, 97, 22)))
                {
                    for (int i = 0; i < n; i++)
                    {
                        g.FillEllipse(brushX, ptsX[i].X - 2f, ptsX[i].Y - 2f, 5f, 5f);
                        g.FillEllipse(brushY, ptsY[i].X - 2f, ptsY[i].Y - 2f, 5f, 5f);
                    }
                }

                // 图例（色块 + 文字：GDI+ DrawString 不支持 ● 字符，会抛"参数无效"）
                g.FillRectangle(new SolidBrush(Color.FromArgb(48, 94, 127)), PlotLeft + 8, PlotTop + 6, 10, 10);
                g.DrawString("X偏移", _uiFontOrUi(), new SolidBrush(Color.FromArgb(48, 94, 127)), PlotLeft + 22, PlotTop + 4);
                g.FillRectangle(new SolidBrush(Color.FromArgb(189, 97, 22)), PlotLeft + 82, PlotTop + 6, 10, 10);
                g.DrawString("Y偏移", _uiFontOrUi(), new SolidBrush(Color.FromArgb(189, 97, 22)), PlotLeft + 96, PlotTop + 4);

                // X/Y 偏移均值水平虚线：直观对比每个采样点离均值多远
                double meanXmm = 0, meanYmm = 0;
                for (int i = 0; i < n; i++)
                {
                    meanXmm += Math.Abs(samples[i].XOffset) * mmPerPx;
                    meanYmm += Math.Abs(samples[i].YOffset) * mmPerPx;
                }
                if (n > 0) { meanXmm /= n; meanYmm /= n; }
                using (var penMeanX = new Pen(Color.FromArgb(48, 94, 127), 1.2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                using (var penMeanY = new Pen(Color.FromArgb(189, 97, 22), 1.2f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                {
                    g.DrawLine(penMeanX, PlotLeft, Y(meanXmm), PlotLeft + w, Y(meanXmm));
                    g.DrawLine(penMeanY, PlotLeft, Y(meanYmm), PlotLeft + w, Y(meanYmm));
                }
                // 均值标签（画在虚线右端，避免遮挡数据点）
                g.DrawString("X均值 " + meanXmm.ToString("F2", CultureInfo.InvariantCulture) + " mm", _uiFontOrUi(), new SolidBrush(Color.FromArgb(48, 94, 127)), PlotLeft + w - 92, Y(meanXmm) - 16);
                g.DrawString("Y均值 " + meanYmm.ToString("F2", CultureInfo.InvariantCulture) + " mm", _uiFontOrUi(), new SolidBrush(Color.FromArgb(189, 97, 22)), PlotLeft + w - 92, Y(meanYmm) + 2);

                // 吸附引导线 + 高亮采样点
                if (_snappedIndex >= 0 && _snappedIndex < n)
                {
                    int sx = X(samples[_snappedIndex].Time.Ticks);
                    using (var guide = new Pen(Color.FromArgb(90, 90, 90), 1f) { DashStyle = System.Drawing.Drawing2D.DashStyle.Dash })
                    {
                        g.DrawLine(guide, sx, PlotTop, sx, PlotTop + h);
                    }
                    g.FillEllipse(Brushes.Red, ptsX[_snappedIndex].X - 4f, ptsX[_snappedIndex].Y - 4f, 9f, 9f);
                    g.FillEllipse(Brushes.Red, ptsY[_snappedIndex].X - 4f, ptsY[_snappedIndex].Y - 4f, 9f, 9f);
                }

                SetPlotImage(bmp);
                if (_centerSamples.Count > 0)
                {
                    try
                    {
                        string debugPng = Path.Combine(
                            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dsat", "plot_debug.png");
                        Directory.CreateDirectory(Path.GetDirectoryName(debugPng));
                        bmp.Save(debugPng, System.Drawing.Imaging.ImageFormat.Png);
                    }
                    catch { }
                }
            }
            }
            catch (Exception ex)
            {
                PlotDebugLog("DrawPlot EX: " + ex.GetType().Name + ": " + ex.Message
                    + "\n" + ex.StackTrace);
            }
        }

        /// <summary>绘图诊断日志（%LOCALAPPDATA%\dsat\plot_debug.log）。</summary>
        private static void PlotDebugLog(string msg)
        {
            try
            {
                string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "dsat", "plot_debug.log");
                Directory.CreateDirectory(Path.GetDirectoryName(log));
                File.AppendAllText(log, DateTime.Now.ToString("HH:mm:ss.fff") + " " + msg + "\r\n");
            }
            catch { }
        }

        private void dataPlotPictureBox_MouseMove(object sender, MouseEventArgs e)
        {
            SnapFromMouse(e.X);
        }

        private void dataPlotPictureBox_MouseDown(object sender, MouseEventArgs e)
        {
            SnapFromMouse(e.X);
        }

        /// <summary>鼠标 X → 吸附到最近采样点：重绘曲线 + 更新数据标签 + 显示该帧图片。</summary>
        private void SnapFromMouse(int mx)
        {
            var samples = _centerSamples;
            if (samples.Count == 0) return;
            int w = dataPlotPictureBox.Width - PlotLeft - PlotRight;
            if (w <= 0) return;
            int idx = (int)Math.Round((mx - PlotLeft) / (double)w * (samples.Count - 1));
            idx = Math.Max(0, Math.Min(samples.Count - 1, idx));
            if (idx != _snappedIndex)
            {
                _snappedIndex = idx;
                DrawPlot();
                UpdateSnappedInfo();
            }
        }

        private void UpdateSnappedInfo()
        {
            var s = _snappedIndex >= 0 && _snappedIndex < _centerSamples.Count ? _centerSamples[_snappedIndex] : null;
            double mmPerPx = _plotScaleMmPerPixel;
            if (_plotTimeLabel != null)
            {
                _plotTimeLabel.Text = s != null ? "时间: " + s.Time.ToString("HH:mm:ss.fff") : "时间: --";
                _plotXOffsetLabel.Text = s != null ? "X偏移: " + Math.Abs(s.XOffset * mmPerPx).ToString("F2", CultureInfo.InvariantCulture) + " mm" : "X偏移: --";
                _plotYOffsetLabel.Text = s != null ? "Y偏移: " + Math.Abs(s.YOffset * mmPerPx).ToString("F2", CultureInfo.InvariantCulture) + " mm" : "Y偏移: --";
            }
            ShowFrameImage(s);
        }

        private void ShowFrameImage(dsat.DataProcessing.PostProcessing.ProcessingReport.CenterPointSample s)
        {
            if (_frameImageBox == null || _frameImageBox.IsDisposed) return;
            try
            {
                if (_snappedIndex == _lastShownImageIndex && _frameImageCache != null) return;
                _lastShownImageIndex = _snappedIndex;

                Bitmap newImg = null;
                string path = s != null ? s.FilePath : null;
                // 优先显示 north_annotated 目录下的处理标注图，找不到才回退原图
                string usePath = path;
                if (!string.IsNullOrEmpty(path) && !string.IsNullOrEmpty(_annotatedImageDir))
                {
                    string anno = Path.Combine(_annotatedImageDir,
                        Path.GetFileNameWithoutExtension(path) + "_north.jpg");
                    if (File.Exists(anno)) usePath = anno;
                }
                if (!string.IsNullOrEmpty(usePath) && File.Exists(usePath))
                {
                    try { newImg = new Bitmap(usePath); } catch { }
                }
                // 先赋新图再释放旧图：PictureBox 任何时刻持有的都是有效位图
                var prev = _frameImageBox.Image;
                _frameImageBox.Image = newImg;
                _frameImageCache = newImg;
                if (prev != null) prev.Dispose();
            }
            catch { }
        }
        private int _lastShownImageIndex = -2;
        private string _annotatedImageDir;   // north_annotated 输出目录，供帧图显示标注图

        /// <summary>
        /// 重建「数据处理」面板：上半 = 曲线图，下半左 = 吸附点数据 / 下半右 = 当前帧图片。
        /// </summary>
        private void BuildDataPlotLayout()
        {
            if (groupBoxDataPlot == null || dataPlotPictureBox == null) return;
            groupBoxDataPlot.SuspendLayout();
            groupBoxDataPlot.Controls.Clear();
            groupBoxDataPlot.Padding = new Padding(3);

            _plotLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 2,
                Margin = Padding.Empty,
                Padding = Padding.Empty,
            };
            _plotLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 38F));
            _plotLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 62F));
            _plotLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 60F));
            _plotLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 40F));

            dataPlotPictureBox.Dock = DockStyle.Fill;
            dataPlotPictureBox.BorderStyle = BorderStyle.FixedSingle;
            dataPlotPictureBox.MouseMove += dataPlotPictureBox_MouseMove;
            dataPlotPictureBox.MouseDown += dataPlotPictureBox_MouseDown;
            _plotLayout.Controls.Add(dataPlotPictureBox, 0, 0);
            _plotLayout.SetColumnSpan(dataPlotPictureBox, 2);

            // 下半左：吸附点数据
            _plotInfoPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8, 0, 0, 0) };
            _plotTimeLabel = MakePlotLabel("时间: --", 14);
            _plotXOffsetLabel = MakePlotLabel("X偏移: -- mm", 38);
            _plotYOffsetLabel = MakePlotLabel("Y偏移: -- mm", 62);
            _plotInfoPanel.Controls.Add(_plotTimeLabel);
            _plotInfoPanel.Controls.Add(_plotXOffsetLabel);
            _plotInfoPanel.Controls.Add(_plotYOffsetLabel);
            _plotLayout.Controls.Add(_plotInfoPanel, 0, 1);

            // 下半右：当前帧图片
            _frameImageBox = new PictureBox
            {
                Dock = DockStyle.Fill,
                BorderStyle = BorderStyle.FixedSingle,
                SizeMode = PictureBoxSizeMode.Zoom,
            };
            _plotLayout.Controls.Add(_frameImageBox, 1, 1);

            groupBoxDataPlot.Controls.Add(_plotLayout);
            // 分区关闭按钮被 Controls.Clear 摘除，重挂并置顶
            if (_plotCloseButton != null)
            {
                groupBoxDataPlot.Controls.Add(_plotCloseButton);
                _plotCloseButton.BringToFront();
            }
            groupBoxDataPlot.ResumeLayout();
        }

        private Label MakePlotLabel(string text, int y)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Location = new Point(8, y),
                Font = _codeFontOrUi(),
                ForeColor = ThemeText,
                BackColor = Color.Transparent,
            };
        }

        /// <summary>
        /// PictureBox.Image 赋值并释放旧帧：bmp 由 using 释放前必须移交 PictureBox，
        /// 否则 PictureBox 持有已 dispose 的位图，OnPaint 时 Image.get_Size() 抛"参数无效"。
        /// </summary>
        private void SetPlotImage(Bitmap bmp)
        {
            var prev = dataPlotPictureBox.Image;
            dataPlotPictureBox.Image = bmp;
            if (prev != null) prev.Dispose();
        }

        private Font _uiFontCache, _sectionFontCache, _codeFontCache;

        private Font _uiFontOrUi()
        {
            return _uiFontCache ?? (_uiFontCache = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular, GraphicsUnit.Point));
        }

        private Font _sectionFontOrUi()
        {
            return _sectionFontCache ?? (_sectionFontCache = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point));
        }

        private Font _codeFontOrUi()
        {
            return _codeFontCache ?? (_codeFontCache = new Font("Consolas", 9F, FontStyle.Regular, GraphicsUnit.Point));
        }

        private void RenderSensorData(string data)
        {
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

        /// <summary>
        /// 刷新数据线程
        /// Refresh Data Thread
        /// </summary>
        private void RefreshDataTh()
        {
            while (EnableRefreshDataTh)
            {
                try
                {
                    // 多设备的展示数据
                    string DeviceData = "";
                    Thread.Sleep(100);

                    bool hasOpenDevice = false;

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
                            DeviceData += "═══════════════════════════════════════════\n";
                            DeviceData += "设备: " + bWT901BLE.GetDeviceName() + "  MAC: " + keyValue.Key + "\n";
                            DeviceData += "推送计数: " + currentRecordCount + " 条\n";
                            DeviceData += "───────────────────────────────────────────\n";
                            DeviceData += GetDeviceData(bWT901BLE) + "\r\n";
                        }
                        else
                        {
                            // 设备已找到但GATT未打开，显示诊断信息
                            DeviceData += "═══════════════════════════════════════════\n";
                            DeviceData += "设备: " + bWT901BLE.GetDeviceName() + "  MAC: " + keyValue.Key + "\n";
                            DeviceData += "状态: GATT连接中... (IsOpen=False)\n";
                        }
                    }

                    // 如果没有找到任何设备，显示提示
                    if (DeviceCount() == 0 && _isSensorConnected)
                    {
                        DeviceData = "正在搜索传感器...\n";
                    }

                    // 更新传感器状态灯颜色
                    try
                    {
                        sensorStatusLight.Invoke(new Action(() =>
                        {
                            sensorStatusLight.BackColor = hasOpenDevice ? Color.Green : (_isSensorConnected ? Color.Yellow : Color.Red);
                        }));
                    }
                    catch { }

                    try
                    {
                        dataRichTextBox.Invoke(new Action(() =>
                        {
                            RenderSensorData(DeviceData);
                        }));
                    }
                    catch { }

                    // 采样状态/计数独立刷新：不依赖 dataRichTextBox 的 Invoke，避免被其异常吞掉
                    try
                    {
                        Invoke(new Action(() =>
                        {
                            if (_isLogging && _samplingLogger != null)
                            {
                                logStatusLabel.Text = "状态: 记录中";
                                logStatusLabel.ForeColor = ThemeWarn;
                                logCountLabel.Text = string.Format("已记录: {0} 条", _samplingLogger.SampleCount);
                            }
                        }));
                    }
                    catch { }
                }
                catch
                {
                    // 防止线程因异常退出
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
                dlg.InitialDirectory = Path.Combine(GetRuntimeDataRoot(), "sensor_records");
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
                dlg.InitialDirectory = Path.Combine(GetRuntimeDataRoot(), "sensor_records");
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

                // 显示核心报告（与测试报告一致的完整字段）
                reportLabel.Text = string.Format(
                    "总帧数:  {0}\n有效帧:  {1}\n靶标帧: {2} 可用 / {3} 失败\n" +
                    "解析:    IMU {4} (警告 {5}) / 相机 {6} (警告 {7})\n" +
                    "ΔE:      {8:F4} mm\nΔN:      {9:F4} mm\nσE:      {10:F4} mm\nσN:      {11:F4} mm\n" +
                    "ΔH:      {12:F4} mm\n方位:    {13:F2}°",
                    report.TotalFrames, report.ValidFrames,
                    report.TargetUsableFrames, report.TargetDetectFailedFrames,
                    report.ImuParsedSamples, report.ImuParseWarnings,
                    report.CameraParsedFrames, report.CameraParseWarnings,
                    report.DeltaE, report.DeltaN, report.SigmaE, report.SigmaN,
                    report.DeltaH, report.Azimuth);
                reportLabel.ForeColor = Color.DarkGreen;
                // 尺寸错配警告（配置来自仿真/其他相机）
                if (!string.IsNullOrEmpty(report.DimensionWarning))
                {
                    reportLabel.Text += "\n" + report.DimensionWarning;
                    reportLabel.ForeColor = Color.Red;
                }

                // 右侧「数据处理」图：时间-X偏移/Y偏移曲线 + 吸附点数据 + 当前帧标注图
                _annotatedImageDir = report.AnnotatedImageDirectory;
                _lastShownImageIndex = -2;   // 新数据集：强制重新加载帧图
                RenderCenterPointPlot(report.PerFrameCenters, PlotScaleMmPerPixel(config));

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

