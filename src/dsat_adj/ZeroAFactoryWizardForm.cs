using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using dsat.DataProcessing.Calibration;
using dsat_cal.UI.Acquisition;
using dsat_cal.UI.Acquisition.ZeroA;
using dsat_cal.Shared.Vision;

namespace dsat_adj
{
    /// <summary>
    /// 0A 相机内参标定向导（校准台专用，傻瓜式）：
    ///   步骤1 板参数确认（与实物一致，录错内参全错）
    ///   步骤2 拍照采集（弹出拍照框：预览+一键拍摄+进度计数，采 15 张后返回）
    ///   步骤3 执行标定（本进程 Zhang 标定，显示 RMS 与内参）
    ///   步骤4 确认并写入 calibration_config.json（含归档留痕），0B/0C/0D 随即可用
    /// </summary>
    public sealed class ZeroAFactoryWizardForm : Form
    {
        private static readonly Color ThemeAppBackground = Color.FromArgb(233, 238, 236);
        private static readonly Color ThemeTitle = Color.FromArgb(30, 56, 77);
        private static readonly Color ThemeText = Color.FromArgb(35, 52, 64);
        private static readonly Color ThemeBorder = Color.FromArgb(102, 124, 143);
        private static readonly Color ThemeAccent = Color.FromArgb(190, 96, 28);
        private static readonly Color ThemeButton = Color.FromArgb(48, 94, 127);

        private readonly string _cameraIp;
        private readonly string _configPath;
        private readonly string _deviceRoot;
        private readonly Action<string> _log;

        // 步骤1 控件
        private NumericUpDown _nudCellsX, _nudCellsY, _nudSquare, _nudMarker, _nudCount;

        // 步骤2 会话
        private IntrinsicsCaptureDialog _capture;

        // 步骤2 采集结果快照（拍照对话框关闭后仍需保留内角点数据用于标定）
        private List<IList<double[]>> _capturedObj;
        private List<IList<double[]>> _capturedImg;
        private int _capturedWidth, _capturedHeight;
        private int _capturedCellsX, _capturedCellsY;
        private double _capturedSquareMm, _capturedMarkerMm;

        // 步骤3 结果
        private CalibrationResult _result;
        private TextBox _calibBox;
        private Button _btnCalib;

        // 步骤4
        private TextBox _finalBox;
        private string _archivedInput;

        private int _cellsX = 14, _cellsY = 9;
        private double _squareMm = 20.0;
        private double _markerMm = 15.0;
        private int _target = 15;

        private int _step;
        private readonly Label _lbStep, _lbInstr, _lbStatus;
        private readonly Panel _content;
        private readonly Button _btnBack, _btnNext, _btnCancel;

        public ZeroAFactoryWizardForm(string cameraIp, string configPath, string deviceRoot, Action<string> log)
        {
            _cameraIp = cameraIp; _configPath = configPath; _deviceRoot = deviceRoot; _log = log ?? (_ => { });

            Text = "相机内参标定 (Step 0A) — 出厂校准台";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            Size = new Size(780, 620);
            Font = new Font("Microsoft YaHei UI", 9.75F);
            BackColor = ThemeAppBackground;

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(12), BackColor = ThemeAppBackground
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 34));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 64));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44));
            Controls.Add(layout);

            _lbStep = new Label
            {
                Dock = DockStyle.Fill,
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                ForeColor = ThemeTitle,
                TextAlign = ContentAlignment.MiddleLeft
            };
            layout.Controls.Add(_lbStep, 0, 0);

            _lbInstr = new Label
            {
                Dock = DockStyle.Fill, ForeColor = ThemeText, TextAlign = ContentAlignment.TopLeft
            };
            layout.Controls.Add(_lbInstr, 0, 1);

            _content = new Panel
            {
                Dock = DockStyle.Fill, BackColor = Color.FromArgb(248, 250, 247),
                BorderStyle = BorderStyle.FixedSingle, AutoScroll = true
            };
            layout.Controls.Add(_content, 0, 2);

            _lbStatus = new Label { Dock = DockStyle.Fill, ForeColor = Color.DimGray, TextAlign = ContentAlignment.MiddleLeft };
            layout.Controls.Add(_lbStatus, 0, 3);

            var btns = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false
            };
            _btnCancel = WizardBtn("取消", 80, false); _btnCancel.Click += (s, e) => Close();
            _btnNext = WizardBtn("下一步 >>", 110, true); _btnNext.Click += (s, e) => GoNext();
            _btnBack = WizardBtn("<< 上一步", 110, false); _btnBack.Click += (s, e) => GoBack(); _btnBack.Enabled = false;
            btns.Controls.Add(_btnCancel); btns.Controls.Add(_btnNext); btns.Controls.Add(_btnBack);
            layout.Controls.Add(btns, 0, 4);

            ShowStep(0);
        }

        private static Button WizardBtn(string text, int width, bool accent)
        {
            return new Button
            {
                Text = text, Width = width, Height = 32,
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 1, BorderColor = ThemeBorder },
                BackColor = accent ? ThemeAccent : ThemeButton,
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
                UseVisualStyleBackColor = false
            };
        }

        // ── 步骤 1：板参数 ──
        private Control BuildStep1Content()
        {
            var grid = new TableLayoutPanel
            {
                Dock = DockStyle.Top, ColumnCount = 2, AutoSize = true, Padding = new Padding(10)
            };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));

            _nudCellsX = new NumericUpDown { Minimum = 2, Maximum = 30, Value = _cellsX, Width = 90 };
            _nudCellsY = new NumericUpDown { Minimum = 2, Maximum = 30, Value = _cellsY, Width = 90 };
            _nudSquare = new NumericUpDown { Minimum = 1m, Maximum = 100m, Value = (decimal)_squareMm, DecimalPlaces = 1, Increment = 0.5m, Width = 90 };
            _nudMarker = new NumericUpDown { Minimum = 1m, Maximum = 60m, Value = (decimal)_markerMm, DecimalPlaces = 1, Increment = 0.5m, Width = 90 };
            _nudCount = new NumericUpDown { Minimum = 5, Maximum = 60, Value = _target, Width = 90 };

            AddRow(grid, 0, "ChArUco 板列数（整格数）", _nudCellsX);
            AddRow(grid, 1, "ChArUco 板行数（整格数）", _nudCellsY);
            AddRow(grid, 2, "格距 mm（marker 中心间距）", _nudSquare);
            AddRow(grid, 3, "marker 边长 mm", _nudMarker);
            AddRow(grid, 4, "目标拍照张数（建议 15）", _nudCount);

            var note = new Label
            {
                Dock = DockStyle.Top, Padding = new Padding(10, 8, 0, 0),
                ForeColor = Color.Firebrick,
                Text = "注意：内角点数 = 整格数 − 1。板参数必须与手中实物一致——错一个格距，标定出的内参整体错误。\n例：14×9 整格的 ChArUco 板，内角点为 13×8，格距 20.0 mm、marker 15.0 mm。"
            };

            var host = new Panel { Dock = DockStyle.Fill };
            host.Controls.Add(grid);
            host.Controls.Add(note);
            return host;
        }

        private static void AddRow(TableLayoutPanel grid, int row, string caption, Control ctrl)
        {
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.Controls.Add(new Label { Text = caption, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 8, 3, 3) }, 0, row);
            ctrl.Anchor = AnchorStyles.Left;
            grid.Controls.Add(ctrl, 1, row);
        }

        // ── 步骤 2：拍照（嵌 IntrinsicsCaptureDialog）──
        private Control BuildStep2Content()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            var info = new Label
            {
                Dock = DockStyle.Top, Height = 120, Padding = new Padding(10, 8, 0, 0),
                ForeColor = ThemeText,
                Text = "点击下方按钮弹出拍照框：\n\n" +
                       "  ① 连接相机并预览（画面实时显示）\n" +
                       "  ② 手持 ChArUco 板，每换一个姿态点一次『拍摄并收录』——倾斜 ±20~35°、面内旋转 0°/30°/60°、距离覆盖 0.3~0.5 m、板完整入画\n" +
                       "  ③ 某张失败（红字提示）直接重拍即可，不计入\n" +
                       "  ④ 采满 " + _target + " 张后点『完成，去标定』自动返回本页"
            };
            var btn = WizardBtn("弹出拍照框（预览 + 一键拍摄）", 260, true);
            btn.Dock = DockStyle.None;
            btn.Location = new Point(30, 140);
            btn.Click += (s, e) =>
            {
                using (var cap = new IntrinsicsCaptureDialog(_cameraIp, _cellsX, _cellsY, _squareMm, _markerMm, _target))
                {
                    cap.ShowDialog(FindForm() ?? this);
                    if (cap.Accepted && cap.ObjPoints.Count >= 3)
                    {
                        _cellsX = cap.CellsX;
                        _cellsY = cap.CellsY;
                        _squareMm = cap.SquareMm;
                        _markerMm = cap.MarkerMm;
                        _target = Math.Max(cap.ObjPoints.Count, _target);

                        // 快照采集结果（对话框 Dispose 后对象不可用）
                        _capturedObj = new List<IList<double[]>>(cap.ObjPoints);
                        _capturedImg = new List<IList<double[]>>(cap.ImagePoints);
                        _capturedWidth = cap.ImageWidth;
                        _capturedHeight = cap.ImageHeight;
                        _capturedCellsX = cap.CellsX;
                        _capturedCellsY = cap.CellsY;
                        _capturedSquareMm = cap.SquareMm;
                        _capturedMarkerMm = cap.MarkerMm;

                        SetStatus("已收录 " + cap.ObjPoints.Count + " 张，点『下一步』执行标定。", true);
                    }
                    else
                    {
                        SetStatus("拍照未完成或张数不足（至少 3 张）。", false);
                    }
                }
            };
            panel.Controls.Add(info);
            panel.Controls.Add(btn);
            return panel;
        }

        // ── 步骤 3：标定 ──
        private Control BuildStep3Content()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            _btnCalib = WizardBtn("执行标定（Zhang 三阶段）", 200, true);
            _btnCalib.Location = new Point(30, 16);
            _btnCalib.Click += (s, e) => RunCalibration();

            _calibBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Location = new Point(30, 60), Size = new Size(660, 220),
                BackColor = Color.FromArgb(254, 255, 252), ForeColor = ThemeText,
                Font = new Font("Consolas", 9.75F)
            };
            panel.Controls.Add(_btnCalib);
            panel.Controls.Add(_calibBox);
            return panel;
        }

        private void RunCalibration()
        {
            if (_capturedObj == null || _capturedObj.Count < 3)
            {
                MessageBox.Show(this, "没有已收录的内角点数据（至少 3 张）。请回上一步拍照。", "数据不足",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            _btnCalib.Enabled = false;
            _calibBox.Text = "标定中（线性解 K → 畸变估计 → LM 精化），请稍候 ...";
            Application.DoEvents();

            try
            {
                var res = CalibrateFromPoints(
                    _capturedObj, _capturedImg,
                    _capturedWidth, _capturedHeight);
                _result = res;

                if (res.Ok)
                {
                    bool pass = res.ReprojRms <= 0.5;
                    _calibBox.Text = string.Format(CultureInfo.InvariantCulture,
                        "标定完成：{0} 张图\r\n重投影 RMS = {1:F4} px   [合格线 0.5]  {2}\r\n\r\n" +
                        "fx = {3:F3}\r\nfy = {4:F3}\r\ncx = {5:F2}\r\ncy = {6:F2}\r\n" +
                        "k1 = {7:F5}\r\nk2 = {8:F5}\r\np1 = {9:F6}\r\np2 = {10:F6}\r\n图像: {11} × {12}\r\n\r\n{13}",
                        res.ImageCount, res.ReprojRms, pass ? "✔ 合格" : "✗ 未达合格线",
                        res.Intrinsics.Fx, res.Intrinsics.Fy, res.Intrinsics.Cx, res.Intrinsics.Cy,
                        res.Intrinsics.K1, res.Intrinsics.K2, res.Intrinsics.P1, res.Intrinsics.P2,
                        res.Intrinsics.ImageWidth, res.Intrinsics.ImageHeight,
                        res.Diagnostics ?? "");
                    SetStatus(pass ? "标定合格，点『下一步』确认写入。" : "RMS 未达 0.5 px，建议回上一步按配比重拍（正对3+倾斜9+面内旋转3）。", pass);
                }
                else
                {
                    _calibBox.Text = "标定失败: " + res.Message + "\r\n\r\n" + (res.Diagnostics ?? "");
                    SetStatus("标定失败：请增加不同角度/距离的图像后重拍。", false);
                }
            }
            catch (Exception ex)
            {
                _calibBox.Text = "标定异常: " + ex.Message;
                SetStatus("标定异常: " + ex.Message, false);
            }
            finally { _btnCalib.Enabled = true; }
        }

        /// <summary>把采集到的内角点(工程板系 3D + 像素)交给 ZhangCalibrator。
        /// ChArUco 的 marker 带唯一编码，无 180° 方向歧义，故直接标定，无需相位表决。</summary>
        private static CalibrationResult CalibrateFromPoints(
            List<IList<double[]>> objPoints, List<IList<double[]>> imagePoints,
            int imageWidth, int imageHeight)
        {
            var cal = new ZhangCalibrator { MinImages = 3, MinPointsPerImage = 4, Verbose = false };
            return cal.Calibrate(objPoints, imagePoints, imageWidth, imageHeight);
        }

        // ── 步骤 4：确认写入 ──
        private Control BuildStep4Content()
        {
            var panel = new Panel { Dock = DockStyle.Fill };
            _finalBox = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                Dock = DockStyle.Fill,
                BackColor = Color.FromArgb(254, 255, 252), ForeColor = ThemeText,
                Font = new Font("Consolas", 9.75F)
            };
            _finalBox.Text = _result == null ? "" : string.Format(CultureInfo.InvariantCulture,
                "即将写入: {0}\r\n\r\nfx = {1:F3}\r\nfy = {2:F3}\r\ncx = {3:F2}\r\ncy = {4:F2}\r\n" +
                "k1 = {5:F5}\r\nk2 = {6:F5}\r\np1 = {7:F6}\r\np2 = {8:F6}\r\n图像: {9} × {10}\r\n" +
                "重投影 RMS = {11:F4} px\r\n",
                _configPath,
                _result.Intrinsics.Fx, _result.Intrinsics.Fy, _result.Intrinsics.Cx, _result.Intrinsics.Cy,
                _result.Intrinsics.K1, _result.Intrinsics.K2, _result.Intrinsics.P1, _result.Intrinsics.P2,
                _result.Intrinsics.ImageWidth, _result.Intrinsics.ImageHeight, _result.ReprojRms);
            panel.Controls.Add(_finalBox);
            return panel;
        }

        private bool WriteConfig()
        {
            if (_result == null || !_result.Ok)
            {
                MessageBox.Show(this, "尚无有效的标定结果。", "无法写入", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
            var r = MessageBox.Show(this,
                "确认把以上内参写入 calibration_config.json？\r\n写入后 0B/0C/0D 与测量链路立即使用该内参。",
                "写入确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
            if (r != DialogResult.Yes) { SetStatus("已取消写入。", false); return false; }

            try
            {
                var cfg = File.Exists(_configPath) ? CalibrationConfig.Load(_configPath) : new CalibrationConfig();
                cfg.Fx = _result.Intrinsics.Fx;
                cfg.Fy = _result.Intrinsics.Fy;
                cfg.Cx = _result.Intrinsics.Cx;
                cfg.Cy = _result.Intrinsics.Cy;
                cfg.K1 = _result.Intrinsics.K1;
                cfg.K2 = _result.Intrinsics.K2;
                cfg.P1 = _result.Intrinsics.P1;
                cfg.P2 = _result.Intrinsics.P2;
                cfg.ImageWidth = _result.Intrinsics.ImageWidth;
                cfg.ImageHeight = _result.Intrinsics.ImageHeight;
                cfg.HasIntrinsics = true;
                cfg.CalibratedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                cfg.Save(_configPath);

                // 归档 0A 输入留痕（与引擎归档目录一致）
                try
                {
                    string dir = Path.Combine(_deviceRoot ?? "", "device_info", string.IsNullOrEmpty(cfg.DeviceId) ? "AT1" : cfg.DeviceId, "camera_calibration", "input");
                    Directory.CreateDirectory(dir);
                    string ts = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    _archivedInput = Path.Combine(dir, "0A_input_" + ts + ".json");
                    File.WriteAllText(_archivedInput, BuildArchiveJson(), new System.Text.UTF8Encoding(false));
                }
                catch { _archivedInput = null; }

                _log("✔ 0A 内参已写入 " + _configPath + (_archivedInput != null ? "；归档: " + _archivedInput : ""));
                SetStatus("内参已写入。0B/0C/0D 可直接使用。", true);
                return true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "写入失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        private string BuildArchiveJson()
        {
            var k = _result.Intrinsics;
            return string.Format(CultureInfo.InvariantCulture,
                "{{\"DeviceId\":\"{0}\",\"Intrinsics\":{{\"Fx\":{1},\"Fy\":{2},\"Cx\":{3},\"Cy\":{4},\"K1\":{5},\"K2\":{6},\"P1\":{7},\"P2\":{8},\"ImageWidth\":{9},\"ImageHeight\":{10}}},\"ReprojRms\":{11},\"RmsLimitPx\":0.5}}",
                "AT1",
                k.Fx.ToString("R", CultureInfo.InvariantCulture), k.Fy.ToString("R", CultureInfo.InvariantCulture),
                k.Cx.ToString("R", CultureInfo.InvariantCulture), k.Cy.ToString("R", CultureInfo.InvariantCulture),
                k.K1.ToString("R", CultureInfo.InvariantCulture), k.K2.ToString("R", CultureInfo.InvariantCulture),
                k.P1.ToString("R", CultureInfo.InvariantCulture), k.P2.ToString("R", CultureInfo.InvariantCulture),
                k.ImageWidth, k.ImageHeight,
                _result.ReprojRms.ToString("R", CultureInfo.InvariantCulture));
        }

        // ── 步骤机 ──

        private void ShowStep(int i)
        {
            _step = i;
            string title, instr;
            Control c = null;

            switch (i)
            {
                case 0:
                    title = "步骤 1/4　确认板参数";
                    instr = "按实物 ChArUco 标定板填写。内角点数 = 整格数 − 1；格距/marker 边长用卡尺实测。";
                    c = FindExisting(BuildStep1Content);
                    break;
                case 1:
                    title = "步骤 2/4　拍照采集 " + _target + " 张";
                    instr = "弹出拍照框：连接预览 → 每换一个姿态点『拍摄并收录』→ 采满后『完成，去标定』返回。";
                    c = BuildStep2Content();
                    break;
                case 2:
                    title = "步骤 3/4　执行标定";
                    instr = "点『执行标定』，几秒后显示 RMS 与内参。RMS < 0.5 px 为合格。";
                    c = BuildStep3Content();
                    break;
                default:
                    title = "步骤 4/4　确认并写入";
                    instr = "核对内参后确认写入 calibration_config.json（含归档留痕）。";
                    c = BuildStep4Content();
                    break;
            }

            _lbStep.Text = title;
            _lbInstr.Text = instr;
            _content.Controls.Clear();
            if (c != null) _content.Controls.Add(c);

            _btnBack.Enabled = i > 0 && i != 2;   // 标定页不允许回退(会丢会话)
            _btnNext.Text = i == 3 ? "写入并完成" : "下一步 >>";
            _lbStatus.Text = "";
        }

        // 步骤1 的控件需要保活(回退时保留已填值)
        private Control _step1Cache;
        private Control FindExisting(Func<Control> build)
        {
            if (_step1Cache == null) _step1Cache = build();
            return _step1Cache;
        }

        private void GoNext()
        {
            switch (_step)
            {
                case 0:
                    _cellsX = (int)_nudCellsX.Value;
                    _cellsY = (int)_nudCellsY.Value;
                    _squareMm = (double)_nudSquare.Value;
                    _markerMm = (double)_nudMarker.Value;
                    _target = (int)_nudCount.Value;
                    var confirm = MessageBox.Show(this,
                        string.Format(CultureInfo.InvariantCulture,
                            "请核对实物：\r\n\r\n  ChArUco 板 {0}×{1} 整格（内角点 {2}×{3}）\r\n  格距 {4:F1} mm，marker {6:F1} mm\r\n  目标拍照 {5} 张\r\n\r\n确认无误？",
                            _cellsX, _cellsY, _cellsX - 1, _cellsY - 1, _squareMm, _target, _markerMm),
                        "板参数确认", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (confirm != DialogResult.Yes) { SetStatus("请修正板参数后再继续。", false); return; }
                    ShowStep(1);
                    break;

                case 1:
                    if (_capturedObj == null || _capturedObj.Count < 3)
                    {
                        SetStatus("请先点『弹出拍照框』完成采集（至少 3 张，建议 " + _target + " 张）。", false);
                        return;
                    }
                    ShowStep(2);
                    break;

                case 2:
                    if (_result == null || !_result.Ok)
                    {
                        SetStatus("请先点『执行标定』并得到合格结果。", false);
                        return;
                    }
                    if (_result.ReprojRms > 0.5)
                    {
                        var r = MessageBox.Show(this,
                            string.Format(CultureInfo.InvariantCulture, "RMS={0:F4} px 未达 0.5 px 合格线。\r\n仍要继续写入吗？（不建议）", _result.ReprojRms),
                            "RMS 未达标", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                        if (r != DialogResult.Yes) return;
                    }
                    ShowStep(3);
                    break;

                case 3:
                    if (WriteConfig())
                    {
                        MessageBox.Show(this, "相机内参标定完成，配置已写入。\n\n后续 0B/0C/0D 直接执行即可。",
                            "完成", MessageBoxButtons.OK, MessageBoxIcon.Information);
                        DialogResult = DialogResult.OK;
                        Close();
                    }
                    break;
            }
        }

        private void GoBack()
        {
            if (_step > 0 && _step != 2) ShowStep(_step - 1);
        }

        private void SetStatus(string text, bool ok)
        {
            _lbStatus.Text = text;
            _lbStatus.ForeColor = ok ? Color.Green : (text == "" ? Color.DimGray : Color.Firebrick);
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _capture?.Dispose();
            _capture = null;
            _capturedObj = null;
            _capturedImg = null;
            base.OnFormClosed(e);
        }
    }
}
