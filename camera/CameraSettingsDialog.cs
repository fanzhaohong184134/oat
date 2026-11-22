using System;
using System.Drawing;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace dsat.Camera
{
    /// <summary>
    /// 相机设置对话框。
    /// 图像调节: 亮度(target_bright) / 对比度(contrast) / 色调(saturation)
    /// 传感器参数: 模拟增益(again) / 数字增益(dgain) / 曝光时间(exp_time) / 最大曝光(max_exposure)
    /// 目标亮度(max_exposure 约束下的自动曝光目标) 复用 target_bright。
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

        private Label _statusLabel;

        /// <summary>最近一次参数下发失败的错误信息。</summary>
        private string _applyError;

        public CameraSettingsDialog(CameraControlClient client)
        {
            _client = client;

            Text = "相机设置";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ClientSize = new Size(460, 652);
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
            group.Size = new Size(424, 24 + 5 * SliderRowHeight + 8);
            parent.Controls.Add(group);

            int y = 24;
            y = AddSliderRow(group, "模拟增益", _againBar = CreateSlider(0, 2048), out _againValue, y, "dB={0:F2}");
            y = AddSliderRow(group, "数字增益", _dgainBar = CreateSlider(0, 2048), out _dgainValue, y, "dB={0:F2}");
            y = AddSliderRow(group, "曝光时间", _expTimeBar = CreateSlider(9, 4500), out _expTimeValue, y, "{0} 行");
            y = AddSliderRow(group, "最大曝光", _maxExpBar = CreateSlider(9, 4500), out _maxExpValue, y, "{0} 行");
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

            _againValue.Text = string.Format(CultureInfo.InvariantCulture, "dB={0:F2}", _againBar.Value * 10.0 / 3.0);
            _dgainValue.Text = string.Format(CultureInfo.InvariantCulture, "dB={0:F2}", _dgainBar.Value * 10.0 / 3.0);
            _expTimeValue.Text = _expTimeBar.Value + " 行";
            _maxExpValue.Text = _maxExpBar.Value + " 行";
            _targetBrightValue.Text = _targetBrightBar.Value.ToString(CultureInfo.InvariantCulture);
        }

        // ── 应用 ──

        private async void ApplyButton_Click(object sender, EventArgs e)
        {
            SetStatus("正在下发参数...", true);

            try
            {
                // 图像调节：亮度=target_bright，对比度=contrast，色调=saturation
                if (!await ApplyAsync("亮度", () => _client.SetTargetBright(_brightnessBar.Value, out _applyError)))
                {
                    return;
                }
                if (!await ApplyAsync("对比度", () => _client.SetContrast(_contrastBar.Value, out _applyError)))
                {
                    return;
                }
                if (!await ApplyAsync("色调", () => _client.SetSaturation(_hueBar.Value, out _applyError)))
                {
                    return;
                }

                // 传感器参数
                if (!await ApplyAsync("模拟增益", () => _client.SetAgain(_againBar.Value, out _applyError)))
                {
                    return;
                }
                if (!await ApplyAsync("数字增益", () => _client.SetDgain(_dgainBar.Value, out _applyError)))
                {
                    return;
                }
                if (!await ApplyAsync("曝光时间", () => _client.SetExpTime(_expTimeBar.Value, out _applyError)))
                {
                    return;
                }
                if (!await ApplyAsync("最大曝光", () => _client.SetMaxExposure(_maxExpBar.Value, out _applyError)))
                {
                    return;
                }

                SetStatus("参数已下发到相机 " + _client.Ip, true);
                MessageBox.Show("相机参数已应用。\n\n部分开关(自动白平衡/抗闪/彩转灰等)需相机型号支持，未在此接口中下发。",
                    "相机设置", MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                SetStatus("应用失败: " + ex.Message, false);
            }
        }

        /// <summary>异步下发单个相机参数，失败时更新状态栏并返回 false。</summary>
        private async Task<bool> ApplyAsync(string name, Func<bool> setter)
        {
            bool ok = await Task.Run(setter);
            if (!ok)
            {
                SetStatus("设置" + name + "失败: " + _applyError, false);
                return false;
            }
            return true;
        }

        private void SetStatus(string text, bool success)
        {
            _statusLabel.Text = text;
            _statusLabel.ForeColor = success ? Color.DarkGreen : Color.DarkRed;
        }
    }
}
