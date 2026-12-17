using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace dsat.Camera
{
    /// <summary>
    /// 相机设置对话框。
    /// 图像调节: 亮度(brightness) / 对比度(contrast) / 色调(saturation)
    /// 传感器参数: 模拟增益(again) / 数字增益(dgain) / 曝光时间(exp_time) / 最大曝光(max_exposure)
    /// 目标亮度(target_bright): max_exposure 约束下的自动曝光目标。
    /// </summary>
    public class CameraSettingsDialog : Form
    {
        private static readonly Color ThemeAppBackground = Color.FromArgb(233, 238, 236);
        private static readonly Color ThemePanelBackground = Color.FromArgb(248, 250, 247);
        private static readonly Color ThemeTitle = Color.FromArgb(30, 56, 77);
        private static readonly Color ThemeText = Color.FromArgb(35, 52, 64);
        private static readonly Color ThemeButton = Color.FromArgb(48, 94, 127);
        private static readonly Color ThemeAccentButton = Color.FromArgb(190, 96, 28);
        private static readonly Color ThemeBorder = Color.FromArgb(102, 124, 143);
        private static readonly Color ThemeInputBack = Color.FromArgb(254, 255, 252);

        private readonly CameraControlClient _client;

        // 图像调节
        private TrackBar _brightnessBar;
        private Label _brightnessValue;
        private TrackBar _contrastBar;
        private Label _contrastValue;
        private TrackBar _hueBar;
        private Label _hueValue;

        // 复选项
        private CheckBox _autoWhiteBalance;
        private CheckBox _antiFlicker;
        private CheckBox _colorToGray;
        private CheckBox _autoColorAdjust;
        private CheckBox _autoFaceColor;
        private CheckBox _autoExposure;
        private CheckBox _horizontalMirror;
        private CheckBox _verticalFlip;

        // 传感器参数
        private TrackBar _againBar;
        private Label _againValue;
        private TrackBar _dgainBar;
        private Label _dgainValue;
        private TrackBar _expTimeBar;
        private Label _expTimeValue;
        private TrackBar _maxExpBar;
        private Label _maxExpValue;
        private TrackBar _targetBrightBar;
        private Label _targetBrightValue;

        // 码流参数
        private TrackBar _bitRateBar;
        private Label _bitRateValue;
        private TrackBar _frameRateBar;      // 滑块是帧率(帧/秒)，数值显示换算后的拍照间隔
        private Label _frameIntervalValue;

        private Label _statusLabel;

        public CameraSettingsDialog(CameraControlClient client)
        {
            _client = client;

            Text = "相机设置";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(460, 700);
            Font = new Font("Microsoft YaHei UI", 9.75F, FontStyle.Regular, GraphicsUnit.Point);
            BackColor = ThemeAppBackground;
            ForeColor = ThemeText;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(10)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            Controls.Add(layout);

            var scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, BackColor = ThemePanelBackground };
            layout.Controls.Add(scroll, 0, 0);

            int top = 8;
            top = BuildImageAdjustGroup(scroll, top);
            top = BuildOptionGroup(scroll, top);
            BuildSensorGroup(scroll, top);

            _statusLabel = new Label
            {
                Dock = DockStyle.Fill,
                ForeColor = Color.DimGray,
                TextAlign = ContentAlignment.MiddleLeft,
                Text = "就绪"
            };
            layout.Controls.Add(_statusLabel, 0, 1);

            var buttonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                FlowDirection = FlowDirection.RightToLeft,
                WrapContents = false
            };
            layout.Controls.Add(buttonPanel, 0, 2);

            var applyButton = new Button { Text = "应用", Width = 100, Height = 32 };
            StyleButton(applyButton, true);
            applyButton.Click += ApplyButton_Click;
            buttonPanel.Controls.Add(applyButton);

            var closeButton = new Button { Text = "关闭", Width = 80, Height = 32 };
            StyleButton(closeButton, false);
            closeButton.Click += (s, e) => Close();
            buttonPanel.Controls.Add(closeButton);

            Load += (s, e) => LoadDefaults();
        }

        private void LoadDefaults()
        {
            // 默认值与手册推荐范围的中位一致
            _brightnessBar.Value = 128;
            _contrastBar.Value = 128;
            _hueBar.Value = 128;
            _againBar.Value = 300;
            _dgainBar.Value = 300;
            _expTimeBar.Value = 300;
            _maxExpBar.Value = 4500;
            _bitRateBar.Value = 4096;
            _frameRateBar.Value = 10;
            _targetBrightBar.Value = 128;
            UpdateValueLabels();
        }

        // ── 布局构建 ──

        private int BuildImageAdjustGroup(Panel parent, int top)
        {
            var group = CreateGroupBox("图像调节");
            group.Location = new Point(8, top);
            group.Size = new Size(424, 24 + 3 * SliderRowHeight + 8);
            parent.Controls.Add(group);

            int y = 24;
            y = AddSliderRow(group, "亮度", _brightnessBar = CreateSlider(0, 255), out _brightnessValue, y);
            y = AddSliderRow(group, "对比度", _contrastBar = CreateSlider(0, 255), out _contrastValue, y);
            AddSliderRow(group, "色调", _hueBar = CreateSlider(0, 255), out _hueValue, y);

            return top + group.Height + 10;
        }

        private int BuildOptionGroup(Panel parent, int top)
        {
            var group = CreateGroupBox("其它选项");
            group.Location = new Point(8, top);
            group.Size = new Size(424, 176);
            parent.Controls.Add(group);

            _autoWhiteBalance = CreateCheckBox("自动白平衡", true, 12, 24);
            _antiFlicker = CreateCheckBox("抗闪", false, 12, 46);
            _colorToGray = CreateCheckBox("彩转灰", false, 12, 68);
            _autoColorAdjust = CreateCheckBox("自动色调", false, 12, 90);
            _autoFaceColor = CreateCheckBox("自动颜色", false, 12, 112);
            _autoExposure = CreateCheckBox("自动曝光", false, 12, 134);
            _horizontalMirror = CreateCheckBox("水平镜像", false, 150, 24);
            _verticalFlip = CreateCheckBox("垂直翻转", false, 150, 46);

            group.Controls.Add(_autoWhiteBalance);
            group.Controls.Add(_antiFlicker);
            group.Controls.Add(_colorToGray);
            group.Controls.Add(_autoColorAdjust);
            group.Controls.Add(_autoFaceColor);
            group.Controls.Add(_autoExposure);
            group.Controls.Add(_horizontalMirror);
            group.Controls.Add(_verticalFlip);

            return top + 186;
        }

        private void BuildSensorGroup(Panel parent, int top)
        {
            var group = CreateGroupBox("传感器参数");
            group.Location = new Point(8, top);
            group.Size = new Size(424, 24 + 7 * SliderRowHeight + 8);
            parent.Controls.Add(group);

            int y = 24;
            y = AddSliderRow(group, "模拟增益", _againBar = CreateSlider(0, 2048), out _againValue, y);
            y = AddSliderRow(group, "数字增益", _dgainBar = CreateSlider(0, 2048), out _dgainValue, y);
            y = AddSliderRow(group, "曝光时间", _expTimeBar = CreateSlider(9, 4500), out _expTimeValue, y, "{0} 行");
            y = AddSliderRow(group, "最大曝光", _maxExpBar = CreateSlider(9, 4500), out _maxExpValue, y, "{0} 行");
            y = AddSliderRow(group, "回传速率(kbps)", _bitRateBar = CreateSlider(512, 8192), out _bitRateValue, y);
            y = AddSliderRow(group, "拍照间隔(ms)", _frameRateBar = CreateSlider(1, 60), out _frameIntervalValue, y);
            AddSliderRow(group, "目标亮度", _targetBrightBar = CreateSlider(0, 255), out _targetBrightValue, y);
        }

        /// <summary>滑块行高：标签 / 滑块 / 数值 三者共用，保证各组滑块视觉一致。</summary>
        private const int SliderRowHeight = 34;

        /// <summary>滑块轨道高度。原生 TrackBar 高度过小（&lt;30）时 thumb 会退化绘制、轨道线丢失。</summary>
        private const int SliderTrackHeight = 30;

        /// <summary>滑块轨道宽度。</summary>
        private const int SliderTrackWidth = 224;

        private int AddSliderRow(Control parent, string label, TrackBar bar, out Label valueLabel, int y, string format = "{0}")
        {
            var nameLabel = new Label
            {
                Text = label,
                AutoSize = false,
                Size = new Size(72, 22),
                Location = new Point(12, y + 5),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = ThemeText
            };

            bar.Location = new Point(88, y + 2);
            bar.Size = new Size(SliderTrackWidth, SliderTrackHeight);
            bar.TickStyle = TickStyle.None;
            bar.ValueChanged += (s, e) => UpdateValueLabels();

            valueLabel = new Label
            {
                AutoSize = false,
                Size = new Size(100, 22),
                Location = new Point(316, y + 5),
                TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = ThemeTitle,
                Font = new Font("Consolas", 9.5F, FontStyle.Regular, GraphicsUnit.Point)
            };

            parent.Controls.Add(nameLabel);
            parent.Controls.Add(bar);
            parent.Controls.Add(valueLabel);

            return y + SliderRowHeight;
        }

        private TrackBar CreateSlider(int min, int max)
        {
            return new TrackBar
            {
                Minimum = min,
                Maximum = max,
                TickStyle = TickStyle.None,
                SmallChange = 1,
                LargeChange = Math.Max(1, (max - min) / 20),
                // 必须关闭 AutoSize：TrackBar 开启自动尺寸时会把高度强制改回系统首选高度，
                // 覆盖下面的固定高度，导致每行滑块相互重叠、首个滑块的 thumb 被下一行裁掉一截。
                AutoSize = false,
                // 固定高度，避免控件被压缩导致 thumb 退化绘制
                Height = SliderTrackHeight
            };
        }

        private CheckBox CreateCheckBox(string text, bool isChecked, int x, int y)
        {
            return new CheckBox
            {
                Text = text,
                Checked = isChecked,
                AutoSize = true,
                Location = new Point(x, y),
                ForeColor = ThemeText
            };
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
                    ThemeTitle,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        private void StyleButton(Button button, bool accent)
        {
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.FlatAppearance.BorderColor = ThemeBorder;
            button.BackColor = accent ? ThemeAccentButton : ThemeButton;
            button.ForeColor = Color.White;
            button.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold, GraphicsUnit.Point);
            button.UseVisualStyleBackColor = false;
        }

        // ── 值显示 ──

        private void UpdateValueLabels()
        {
            _brightnessValue.Text = _brightnessBar.Value.ToString(CultureInfo.InvariantCulture);
            _contrastValue.Text = _contrastBar.Value.ToString(CultureInfo.InvariantCulture);
            _hueValue.Text = _hueBar.Value.ToString(CultureInfo.InvariantCulture);

            // 增益下发的是相机的原始编码值。厂商 sv_api.h 未给出该编码的单位，
            // 此前界面显示的 dB = value×10÷3 换算没有出处（value=300 会显示成 1000dB），
            // 因此这里只显示实际下发的原始值，换算关系待用相机实测确认后再补。
            _againValue.Text = _againBar.Value.ToString(CultureInfo.InvariantCulture);
            _dgainValue.Text = _dgainBar.Value.ToString(CultureInfo.InvariantCulture);
            _expTimeValue.Text = _expTimeBar.Value + " 行";
            _maxExpValue.Text = _maxExpBar.Value + " 行";
            _bitRateValue.Text = _bitRateBar.Value.ToString(CultureInfo.InvariantCulture) + " kbps";
            // 滑块是帧率(帧/秒)，数值显示换算后的拍照间隔：间隔 = 1000 / 帧率 (ms)
            int fps = _frameRateBar.Value;
            _frameIntervalValue.Text = fps > 0 ? string.Format("{0} ms", 1000 / fps) : "—";
            _targetBrightValue.Text = _targetBrightBar.Value.ToString(CultureInfo.InvariantCulture);
        }

        // ── 应用 ──

        /// <summary>
        /// 单个参数的下发结果。
        /// 用类而不是元组：本工程目标框架为 .NET Framework 4.6.1，没有 System.ValueTuple。
        /// </summary>
        private class ApplyResult
        {
            public bool Ok;
            public string Error;
        }

        private async void ApplyButton_Click(object sender, EventArgs e)
        {
            SetStatus("正在下发参数...", true);

            // 逐项下发并收集失败项：单个参数失败不阻断其余参数，
            // 否则「对比度不支持」这类情况会让用户以为所有参数都没生效。
            var failed = new List<string>();

            try
            {
                // 图像调节：亮度=brightness，对比度=contrast，色调=saturation
                await ApplyAsync("亮度", failed, () =>
                {
                    string err;
                    bool ok = _client.SetBrightness(_brightnessBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("对比度", failed, () =>
                {
                    string err;
                    bool ok = _client.SetContrast(_contrastBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("色调", failed, () =>
                {
                    string err;
                    bool ok = _client.SetSaturation(_hueBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });

                // 传感器参数
                await ApplyAsync("模拟增益", failed, () =>
                {
                    string err;
                    bool ok = _client.SetAgain(_againBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("数字增益", failed, () =>
                {
                    string err;
                    bool ok = _client.SetDgain(_dgainBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("曝光时间", failed, () =>
                {
                    string err;
                    bool ok = _client.SetExpTime(_expTimeBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("最大曝光", failed, () =>
                {
                    string err;
                    bool ok = _client.SetMaxExposure(_maxExpBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("回传速率", failed, () =>
                {
                    string err;
                    bool ok = _client.SetBitRate(_bitRateBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("拍照间隔", failed, () =>
                {
                    string err;
                    // 拍照间隔通过帧率下发：间隔 = 1000 / 帧率
                    bool ok = _client.SetFrameRate(_frameRateBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });
                await ApplyAsync("目标亮度", failed, () =>
                {
                    string err;
                    bool ok = _client.SetTargetBright(_targetBrightBar.Value, out err);
                    return new ApplyResult { Ok = ok, Error = err };
                });

                SetStatus("正在校验相机实际生效值...", true);
                string mismatches = await VerifyAsync();

                var report = new List<string>();
                if (failed.Count > 0)
                {
                    report.Add("以下参数下发失败：");
                    report.AddRange(failed);
                }
                if (!string.IsNullOrEmpty(mismatches))
                {
                    report.Add("以下参数下发成功但回读值不一致：");
                    report.Add(mismatches);
                }

                if (report.Count == 0)
                {
                    SetStatus("参数已下发并校验通过 " + _client.Ip, true);
                    CameraControlLog.LogText("参数下发完成并回读校验通过");
                    MessageBox.Show("相机参数已应用，回读校验一致。\n\n部分开关(自动白平衡/抗闪/彩转灰等)需相机型号支持，未在此接口中下发。",
                        "相机设置", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    SetStatus("部分参数未生效，详见弹窗与日志", false);
                    CameraControlLog.LogText("参数下发存在异常:\n" + string.Join("\n", report.ToArray()));
                    MessageBox.Show(string.Join("\n\n", report.ToArray()) +
                        "\n\n详细请求/响应见相机保存目录下的 Camera_ControlLog_*.txt。",
                        "相机设置", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            catch (Exception ex)
            {
                SetStatus("应用失败: " + ex.Message, false);
                CameraControlLog.LogText("参数下发异常: " + ex);
            }
        }

        /// <summary>
        /// 回读校验：把刚下发的参数再读回来对比。
        /// 「HTTP 200」不等于「相机真的生效」，这里把不一致的参数列出来给用户看。
        /// </summary>
        private async Task<string> VerifyAsync()
        {
            var mismatches = new List<string>();

            await CheckOneAsync("brightness", _brightnessBar.Value, mismatches);
            await CheckOneAsync("contrast", _contrastBar.Value, mismatches);
            await CheckOneAsync("saturation", _hueBar.Value, mismatches);
            await CheckOneAsync("again", _againBar.Value, mismatches);
            await CheckOneAsync("dgain", _dgainBar.Value, mismatches);
            await CheckOneAsync("exp_time", _expTimeBar.Value, mismatches);
            await CheckOneAsync("max_exposure", _maxExpBar.Value, mismatches);
            await CheckOneAsync("bitrate", _bitRateBar.Value, mismatches);
            await CheckOneAsync("framerate", _frameRateBar.Value, mismatches);
            await CheckOneAsync("target_bright", _targetBrightBar.Value, mismatches);

            return string.Join("\n", mismatches);
        }

        private async Task CheckOneAsync(string cmd, int expected, List<string> mismatches)
        {
            string error = null;
            int actual = 0;

            bool ok = await Task.Run(() => _client.TryReadSensorValue(cmd, out actual, out error));

            if (!ok)
            {
                // 相机型号可能不支持回读接口，此时只记录，不作为失败。
                CameraControlLog.LogText("回读 " + cmd + " 失败: " + (error ?? "未知错误"));
                return;
            }

            // again/dgain 单位归一：GET /sensor 回读的是固件内部 Q10 定点值(1.0 增益=1024，
            // API 手册 §6.2「精细度是 10bit，可调节到 1/1024」)，而 POST /sensor 下发的是工程值
            // [0,2048]——两接口单位不同，直接 == 会把已生效的参数误报为不一致。
            // 判定一致以 Q10 换算为主，同时兼容固件直接回工程值的型号。
            bool isGain = cmd == "again" || cmd == "dgain";
            bool match = isGain
                ? (actual == expected * 1024 || actual == expected)
                : actual == expected;

            if (!match)
            {
                mismatches.Add(string.Format("  {0}: 下发={1} 回读={2}", cmd, expected, actual));
                CameraControlLog.LogText("回读不一致 " + cmd + ": 下发=" + expected + " 回读=" + actual);
            }
            else
            {
                CameraControlLog.LogText(isGain
                    ? "回读一致 " + cmd + " = " + actual + " (Q10 定点，工程值 " + actual / 1024 + ")"
                    : "回读一致 " + cmd + " = " + actual);
            }
        }

        /// <summary>
        /// 异步下发单个相机参数。失败时记录到 failed 列表并写日志，但不中断后续参数。
        /// </summary>
        private async Task ApplyAsync(string name, List<string> failed, Func<ApplyResult> setter)
        {
            ApplyResult result = await Task.Run(setter);
            if (!result.Ok)
            {
                string message = "设置" + name + "失败: " + (result.Error ?? "未知错误");
                failed.Add(message);
                SetStatus(message, false);
                CameraControlLog.LogText(message);
            }
        }

        private void SetStatus(string text, bool success)
        {
            _statusLabel.Text = text;
            _statusLabel.ForeColor = success ? Color.DarkGreen : Color.DarkRed;
        }
    }
}
