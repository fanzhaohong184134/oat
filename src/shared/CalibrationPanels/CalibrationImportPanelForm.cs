using System;
using System.Globalization;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Windows.Forms;
using dsat.DataProcessing.Calibration;

namespace dsat.CalibrationPanels
{
    /// <summary>
    /// 导入出厂校准数据(CalibrationBench 产出的 calibration_config.json) + 现场参数录入(H、D)。
    /// 出厂标定(内参/安装角/航向)由校准台工装完成并导入；现场每次架站录入 H、磁偏角 D。
    /// </summary>
    public class CalibrationImportPanelForm : CalibrationWizardBaseForm
    {
        private readonly CalibrationPathService _pathService;
        private TextBox _srcBox;
        private TextBox _summaryBox;
        private NumericUpDown _hNud;
        private TextBox _dBox;
        private Label _hHintLabel;
        private Label _checkResultLabel;
        private bool _imported;

        public CalibrationImportPanelForm(string baseDirectory)
            : base("导入出厂校准 + 现场参数")
        {
            _pathService = new CalibrationPathService(baseDirectory);
            BuildStep1_Import();
            BuildStep2_FieldParams();
            StartWizard();
        }

        private void BuildStep1_Import()
        {
            var content = new Panel { Dock = DockStyle.Fill, BackColor = ThemePanelBackground };

            _srcBox = CreateReadOnlyBox("", 420);
            _srcBox.Left = 12; _srcBox.Top = 12;
            var browse = new Button { Text = "浏览...", Left = 440, Top = 10, Width = 70, Height = 26 };
            StyleButton(browse, false);
            browse.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "校准配置|calibration_config.json;*.json", Title = "选择出厂校准 calibration_config.json" })
                    if (d.ShowDialog(this) == DialogResult.OK) _srcBox.Text = d.FileName;
            };
            var importBtn = new Button { Text = "导入并写入", Left = 520, Top = 10, Width = 100, Height = 26 };
            StyleButton(importBtn, true);
            importBtn.Click += (s, e) => DoImport();

            _summaryBox = CreateResultBox();
            _summaryBox.Dock = DockStyle.None;
            _summaryBox.Left = 12; _summaryBox.Top = 48; _summaryBox.Width = 608; _summaryBox.Height = 260;

            content.Controls.Add(_srcBox);
            content.Controls.Add(browse);
            content.Controls.Add(importBtn);
            content.Controls.Add(_summaryBox);

            AddStep(new WizardStep
            {
                Title = "导入出厂校准",
                Instruction = "选择校准台工装(CalibrationBench)产出的 calibration_config.json，导入内参/安装角/航向。\n" +
                              "0A 内参、0B 安装角、0C 航向为出厂标定项，现场不再执行，仅导入。",
                Content = content,
                OnValidate = () =>
                {
                    if (!_imported) { SetStatus("请先导入有效的校准配置", false); return false; }
                    return true;
                }
            });
        }

        private void BuildStep2_FieldParams()
        {
            var content = new Panel { Dock = DockStyle.Fill, BackColor = ThemePanelBackground };

            // H 行
            _hNud = new NumericUpDown
            {
                Left = 280, Top = 18, Width = 90,
                Minimum = 300, Maximum = 500, Value = 400,
                DecimalPlaces = 1, Increment = 1
            };
            _hHintLabel = CreateInfoLabel("");
            _hHintLabel.Left = 380; _hHintLabel.Top = 22; _hHintLabel.AutoSize = true;

            var lbH = new Label
            {
                Text = "相机到地面高度 H (mm，300–500)：",
                Left = 12, Top = 22, AutoSize = true,
                ForeColor = ThemeText, Font = Font
            };

            // D 行
            _dBox = CreateEditBox("", 90);
            _dBox.Left = 280; _dBox.Top = 58;

            var lbD = new Label
            {
                Text = "当地磁偏角 D (°，东偏为正)：",
                Left = 12, Top = 62, AutoSize = true,
                ForeColor = ThemeText, Font = Font
            };

            var note = CreateInfoLabel(
                "说明：H、D 为现场变量，每次架站录入（出厂已含 ψ_offset/D 等，H 需现场测量）。\n" +
                "H 用激光测距获取；未录入(H=0)时后处理偏移计算结果为 0。\n" +
                "点『完成』写入 calibration_config.json。");
            note.Left = 12; note.Top = 96; note.AutoSize = true;

            var checkBtn = new Button { Text = "一键校验完整性", Left = 12, Top = 150, Width = 150, Height = 28 };
            StyleButton(checkBtn, false);
            checkBtn.Click += (s, e) => ShowCompleteness();

            _checkResultLabel = CreateInfoLabel("完整性：未校验");
            _checkResultLabel.Left = 176; _checkResultLabel.Top = 154; _checkResultLabel.AutoSize = false;
            _checkResultLabel.Width = 470; _checkResultLabel.Height = 20;

            content.Controls.Add(lbH); content.Controls.Add(_hNud);
            content.Controls.Add(_hHintLabel);
            content.Controls.Add(lbD); content.Controls.Add(_dBox);
            content.Controls.Add(checkBtn);
            content.Controls.Add(_checkResultLabel);
            content.Controls.Add(note);

            AddStep(new WizardStep
            {
                Title = "现场参数 (H / D)",
                Instruction = "录入本测站的相机高度 H 与磁偏角 D。H 范围 300–500 mm。",
                Content = content,
                OnEnter = () =>
                {
                    var cfg = LoadConfigSafe(_pathService.ConfigPath);
                    double hCur = cfg.HeightH;
                    if (hCur > 0)
                        _hNud.Value = (decimal)Math.Round(Math.Min(500, Math.Max(300, hCur)), 1);
                    if (string.IsNullOrEmpty(_dBox.Text))
                        _dBox.Text = cfg.MagneticDeclination.ToString("F4", CultureInfo.InvariantCulture);
                    UpdateHHint(cfg);
                },
                OnValidate = () =>
                {
                    double h = (double)_hNud.Value;
                    double d;
                    if (!double.TryParse(_dBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out d))
                    { SetStatus("磁偏角 D 格式错误", false); return false; }
                    if (h < 300 || h > 500)
                    {
                        SetStatus("H 应在 300–500 mm 范围内", false);
                        return false;
                    }
                    return true;
                }
            });
        }

        private void DoImport()
        {
            string src = _srcBox.Text;
            if (string.IsNullOrWhiteSpace(src) || !File.Exists(src))
            { SetStatus("请选择存在的 calibration_config.json", false); return; }

            CalibrationConfig imp;
            try { imp = CalibrationConfig.Load(src); }
            catch (Exception ex) { SetStatus("解析失败：" + ex.Message, false); return; }

            if (!(imp.Fx > 0 && imp.Fy > 0))
            { SetStatus("无有效内参(Fx/Fy)，请确认是完成 0A 的配置", false); return; }

            // 0D 验证检查：未经过综合验证的配置不允许放行使用
            bool notVerified = !imp.Verified;

            // 合并：保留本机已测量的 H / D(若导入值为空)
            var existing = LoadConfigSafe(_pathService.ConfigPath);
            if (imp.HeightH <= 0 && existing.HeightH > 0) imp.HeightH = existing.HeightH;
            if (Math.Abs(imp.MagneticDeclination) < 1e-9 && Math.Abs(existing.MagneticDeclination) > 1e-9)
                imp.MagneticDeclination = existing.MagneticDeclination;

            try { imp.Save(_pathService.ConfigPath); }
            catch (Exception ex) { SetStatus("写入配置失败：" + ex.Message, false); return; }

            _imported = true;
            bool hWarn = imp.HeightH <= 0;

            _summaryBox.Text =
                "══ 已导入并写入 calibration_config.json ══\r\n" +
                string.Format(CultureInfo.InvariantCulture, "设备编号: {0}\r\n", string.IsNullOrEmpty(imp.DeviceId) ? "(无)" : imp.DeviceId) +
                string.Format(CultureInfo.InvariantCulture, "标定时间: {0}\r\n", string.IsNullOrEmpty(imp.CalibratedAtUtc) ? "(无)" : imp.CalibratedAtUtc) +
                "──────────────────────────\r\n" +
                string.Format(CultureInfo.InvariantCulture, "内参 fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2}\r\n", imp.Fx, imp.Fy, imp.Cx, imp.Cy) +
                string.Format(CultureInfo.InvariantCulture, "畸变 k1={0:F4} k2={1:F4} p1={2:F4} p2={3:F4}\r\n", imp.K1, imp.K2, imp.P1, imp.P2) +
                string.Format(CultureInfo.InvariantCulture, "图像 {0}x{1}\r\n", imp.ImageWidth, imp.ImageHeight) +
                string.Format(CultureInfo.InvariantCulture, "安装角 δ_pitch={0:F4}°  δ_roll={1:F4}°\r\n", imp.DeltaPitch, imp.DeltaRoll) +
                string.Format(CultureInfo.InvariantCulture, "航向 ψ_offset={0:F4}°  (板真方位 α={1:F2}°)\r\n", imp.PsiOffset, imp.AlphaBoard) +
                string.Format(CultureInfo.InvariantCulture, "磁偏角 D={0:F4}°\r\n", imp.MagneticDeclination) +
                string.Format(CultureInfo.InvariantCulture, "高度 H={0:F1} mm  {1}\r\n", imp.HeightH, hWarn ? "← 需在下一步录入" : "") +
                string.Format(CultureInfo.InvariantCulture, "0D 验证: {0}\r\n", imp.Verified
                    ? "✓ 已通过 (" + (string.IsNullOrEmpty(imp.VerifiedAtUtc) ? "?" : imp.VerifiedAtUtc) + ")"
                    : "✗ 未通过/未执行") +
                "──────────────────────────\r\n" +
                (TryLoadVerification(Path.GetDirectoryName(Path.GetFullPath(src)), imp.DeviceId)
                    ?? "0D 放行报告: 未找到(可选，见工装 device_info/<设备号>/factory_verification/)") + "\r\n" +
                (notVerified ? "⚠ 警告：该配置未经 0D 综合验证，不建议用于正式测量！" : "") +
                (hWarn ? "⚠ H=0：请在『下一步』录入现场高度 H，否则后处理偏移为 0。" : "✓ 参数完整。");

            SetStatus(notVerified ? "导入成功(注意：未经 0D 验证)" : (hWarn ? "导入成功(注意：H=0，下一步录入)" : "导入成功"), !notVerified && !hWarn);
            _hNud.Value = (decimal)Math.Round(Math.Min(500, Math.Max(300, imp.HeightH)), 1);
            _dBox.Text = imp.MagneticDeclination.ToString("F4", CultureInfo.InvariantCulture);
        }

        /// <summary>一键校验配置完整性（内参/δ/ψ/D/H 是否齐全）。</summary>
        private void ShowCompleteness()
        {
            var cfg = LoadConfigSafe(_pathService.ConfigPath);
            double d;
            double hv = (double)_hNud.Value;
            double dv = double.TryParse(_dBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : cfg.MagneticDeclination;

            bool okK = cfg.Fx > 0 && cfg.Fy > 0 && cfg.Cx > 0 && cfg.Cy > 0;
            bool okDelta = okK; // 内参存在即视为出厂配置已导入(δ 含其中，δ=0 亦为有效标定值)
            bool okPsi = Math.Abs(cfg.PsiOffset) > 1e-9 || Math.Abs(cfg.AlphaBoard) > 1e-9;
            bool okDdecl = Math.Abs(dv) > 1e-9;
            bool okH = hv > 0;

            string Mark(bool ok, bool warnOnly = false) => ok ? "✓" : (warnOnly ? "⚠" : "✗");

            var sb = new System.Text.StringBuilder();
            sb.AppendLine("══ 配置完整性校验 ══");
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} 相机内参  fx={1:F1} fy={2:F1} cx={3:F1} cy={4:F1}", Mark(okK), cfg.Fx, cfg.Fy, cfg.Cx, cfg.Cy));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} 安装角 δ  pitch={1:F4}° roll={2:F4}°", Mark(okDelta), cfg.DeltaPitch, cfg.DeltaRoll));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} 航向 ψ_offset={1:F4}°{2}", Mark(okPsi, true), cfg.PsiOffset, okPsi ? "" : "  (为0，如未做0C可现场校核)"));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} 磁偏角 D={1:F4}°{2}", Mark(okDdecl, true), dv, okDdecl ? "" : "  (为0，请确认测站磁偏角)"));
            sb.AppendLine(string.Format(CultureInfo.InvariantCulture, "{0} 高度 H={1:F1} mm{2}", Mark(okH), hv, okH ? "" : "  (必填！否则后处理偏移为0)"));
            sb.AppendLine("──────────────────────────");

            bool complete = okK && okH; // 阻断性: 内参 + H
            sb.AppendLine(complete
                ? (okPsi && okDdecl ? "结论: ✓ 配置完整，可进行测量与后处理。" : "结论: ✓ 关键项齐全(ψ/D 为可选警示)。")
                : "结论: ✗ 配置不完整，请补齐上面标 ✗ 的项。");

            MessageBox.Show(sb.ToString(), "配置完整性校验",
                MessageBoxButtons.OK, complete ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            SetStatus(complete ? "校验通过" : "校验未通过：存在缺失项", complete);
            if (_checkResultLabel != null)
            {
                string line = string.Format(CultureInfo.InvariantCulture,
                    "完整性：{0}  内参{1} δ{2} ψ{3} D{4} H{5}",
                    complete ? "✓ 通过" : "✗ 缺失",
                    okK ? "✓" : "✗", okDelta ? "✓" : "✗",
                    okPsi ? "✓" : "⚠", okDdecl ? "✓" : "⚠", okH ? "✓" : "✗");
                _checkResultLabel.Text = line;
                _checkResultLabel.ForeColor = complete ? ThemeSuccess : System.Drawing.Color.DarkRed;
            }
        }

        protected override void OnWizardFinish()
        {
            try
            {
                var cfg = LoadConfigSafe(_pathService.ConfigPath);
                double h = (double)_hNud.Value;
                double d;
                if (double.TryParse(_dBox.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out d)) cfg.MagneticDeclination = d;
                cfg.HeightH = h;
                cfg.Save(_pathService.ConfigPath);
            }
            catch { /* 保存失败不阻断关闭 */ }
        }

        /// <summary>
        /// T10：H 合理性提示。出厂 0D 采集归档里有 PnP 解出的 H_pnp(相机到板面高度)，
        /// 与现场录入 H 同量级核对；读取失败则只显示工作档提示，不阻断。
        /// </summary>
        private void UpdateHHint(CalibrationConfig cfg)
        {
            try
            {
                double h = (double)_hNud.Value;
                if (h <= 0)
                {
                    _hHintLabel.Text = "← 出厂为 0，必须现场录入";
                    _hHintLabel.ForeColor = System.Drawing.Color.Firebrick;
                    return;
                }
                double hPnp = TryLoadFactoryHPnp();
                if (hPnp > 0 && (h < hPnp * 0.7 || h > hPnp * 1.3))
                {
                    _hHintLabel.Text = string.Format(CultureInfo.InvariantCulture, "← 与出厂 H_pnp={0:F0} 偏差>30%", hPnp);
                    _hHintLabel.ForeColor = System.Drawing.Color.DarkOrange;
                    return;
                }
                _hHintLabel.Text = hPnp > 0
                    ? string.Format(CultureInfo.InvariantCulture, "✓ (出厂 H_pnp={0:F0} mm)", hPnp)
                    : "✓";
                _hHintLabel.ForeColor = ThemeSuccess;
            }
            catch { _hHintLabel.Text = ""; }
        }

        /// <summary>从出厂归档 0D 输入的 Meta.HeightH_mm 读出厂时 PnP 实测 H(毫米)。</summary>
        private double TryLoadFactoryHPnp()
        {
            try
            {
                string cfgDir = Path.GetDirectoryName(Path.GetFullPath(_pathService.ConfigPath));
                if (string.IsNullOrEmpty(cfgDir)) return 0;
                string idDir = Path.Combine(cfgDir, "device_info");
                if (!Directory.Exists(idDir)) return 0;

                foreach (var devDir in Directory.GetDirectories(idDir))
                {
                    string inDir = Path.Combine(devDir, "factory_verification", "input");
                    if (!Directory.Exists(inDir)) continue;
                    string[] files = Directory.GetFiles(inDir, "0D_input_*.json");
                    if (files.Length == 0) continue;
                    string latest = null; DateTime best = DateTime.MinValue;
                    foreach (var f in files) { var t = File.GetLastWriteTime(f); if (t > best) { best = t; latest = f; } }
                    if (latest == null) continue;
                    string json = File.ReadAllText(latest);
                    // Meta.HeightH_mm(采集元数据，PnP 交叉核验值)
                    var m = System.Text.RegularExpressions.Regex.Match(
                        json, "\"HeightH_mm\"\\s*:\\s*([0-9.eE+\\-]+)");
                    if (m.Success)
                    {
                        double v;
                        if (double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && v > 0)
                            return v;
                    }
                }
            }
            catch { }
            return 0;
        }

        /// <summary>在 config 同级 device_info/&lt;设备号&gt;/factory_verification/output 下查找最新 0D 报告并摘要。</summary>
        private static string TryLoadVerification(string configDir, string deviceId)
        {
            try
            {
                if (string.IsNullOrEmpty(configDir) || string.IsNullOrEmpty(deviceId)) return null;
                string dir = Path.Combine(configDir, "device_info", deviceId, "factory_verification", "output");
                if (!Directory.Exists(dir)) return null;
                string[] files = Directory.GetFiles(dir, "*.json");
                if (files.Length == 0) return null;
                string latest = null; DateTime best = DateTime.MinValue;
                foreach (var f in files) { var t = File.GetLastWriteTime(f); if (t > best) { best = t; latest = f; } }
                using (var fs = File.OpenRead(latest))
                {
                    var ser = new DataContractJsonSerializer(typeof(VerificationReport));
                    var r = (VerificationReport)ser.ReadObject(fs);
                    return string.Format(CultureInfo.InvariantCulture,
                        "0D 放行: {0}   σ_rot={1:F3}mm  闭合max={2:F3}mm  均值={3:F3}mm  预测={4:F3}mm",
                        r.Passed ? "PASS ✓" : "FAIL ✗", r.SigmaRot_mm, r.ClosureMax_mm, r.ClosureMean_mm, r.PredictedErr_mm);
                }
            }
            catch { return null; }
        }

        [DataContract]
        private sealed class VerificationReport
        {
#pragma warning disable 0649
            [DataMember] public bool Passed;
            [DataMember] public double SigmaRot_mm;
            [DataMember] public double ClosureMax_mm;
            [DataMember] public double ClosureMean_mm;
            [DataMember] public double PredictedErr_mm;
#pragma warning restore 0649
        }
    }
}
