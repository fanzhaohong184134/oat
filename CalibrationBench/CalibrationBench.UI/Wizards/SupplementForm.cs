using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CalibrationBench.UI.Acquisition;

namespace CalibrationBench.UI.Wizards
{
    /// <summary>
    /// 报告补充信息录入(T8)：型号/序列号/环境/四组台基准证书号+有效期。
    /// 保存到 device_info/&lt;id&gt;/report_supplement.json(与引擎 ReportSupplement 字段一致)；
    /// 证书号同时同步进 calibration_config.json(复检可追溯)。有效期过期黄字警告。
    /// </summary>
    public sealed class SupplementForm : Form
    {
        private readonly string _deviceRoot;
        private readonly string _deviceId;
        private readonly Func<string> _configPath;

        private TextBox _model, _serial, _camera, _operator, _temp, _hum;
        private ComboBox _hBand;
        private TextBox[] _certNo = new TextBox[4];
        private DateTimePicker[] _certExp = new DateTimePicker[4];
        private static readonly string[] CertNames = { "靶标板几何", "板真方位 α_board", "激光测距 H", "电子水平仪/温度记录仪" };
        private Label _status;

        public SupplementForm(string deviceRoot, string deviceId, Func<string> configPath = null)
        {
            _deviceRoot = deviceRoot; _deviceId = deviceId; _configPath = configPath;
            Text = "报告补充信息 (report_supplement.json)";
            Width = 560; Height = 560;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            Font = new Font("Microsoft YaHei UI", 9f);
            BuildUi();
            LoadExisting();
        }

        private string SupplementPath()
        {
            return Path.Combine(_deviceRoot ?? AppDomain.CurrentDomain.BaseDirectory,
                "device_info", _deviceId ?? "AT1", "report_supplement.json");
        }

        private void BuildUi()
        {
            int y = 14;
            _model = AddRow("型号", y); y += 32;
            _serial = AddRow("序列号", y); y += 32;
            _camera = AddRow("相机型号 / 镜头", y); y += 32;
            _operator = AddRow("操作员", y); y += 32;
            _temp = AddRow("环境温度 (℃)", y); y += 32;
            _hum = AddRow("环境湿度 (%)", y); y += 32;

            var lbH = new Label { Text = "工作高度档 H", Left = 16, Top = y + 3, Width = 130 };
            _hBand = new ComboBox { Left = 156, Top = y, Width = 120, DropDownStyle = ComboBoxStyle.DropDownList };
            _hBand.Items.AddRange(new object[] { "0.3", "0.4", "0.5" });
            _hBand.SelectedIndex = 2;
            Controls.Add(lbH); Controls.Add(_hBand);
            y += 38;

            var lbCert = new Label { Text = "台基准溯源证书(编号 + 有效期至；过期将黄字警告)", Left = 16, Top = y, Width = 480, ForeColor = Color.DimGray };
            Controls.Add(lbCert); y += 26;

            for (int i = 0; i < 4; i++)
            {
                int idx = i;
                var lb = new Label { Text = CertNames[i], Left = 16, Top = y + 3, Width = 130 };
                _certNo[i] = new TextBox { Left = 156, Top = y, Width = 170 };
                _certExp[i] = new DateTimePicker { Left = 336, Top = y, Width = 130, Format = DateTimePickerFormat.Short, ShowCheckBox = true, Checked = false };
                Controls.Add(lb); Controls.Add(_certNo[i]); Controls.Add(_certExp[i]);
                y += 32;
            }

            var bSave = new Button { Text = "保存", Left = 340, Top = y + 10, Width = 90, Height = 30 };
            var bCancel = new Button { Text = "取消", Left = 440, Top = y + 10, Width = 90, Height = 30, DialogResult = DialogResult.Cancel };
            bSave.Click += (s, e) => Save();
            _status = new Label { Left = 16, Top = y + 14, Width = 300, Height = 22 };
            Controls.Add(bSave); Controls.Add(bCancel); Controls.Add(_status);
            CancelButton = bCancel;
        }

        private TextBox AddRow(string caption, int y)
        {
            var lb = new Label { Text = caption, Left = 16, Top = y + 3, Width = 130 };
            var tb = new TextBox { Left = 156, Top = y, Width = 310 };
            Controls.Add(lb); Controls.Add(tb);
            return tb;
        }

        private void LoadExisting()
        {
            try
            {
                string f = SupplementPath();
                if (!File.Exists(f)) return;
                var s = Acquisition.JsonUtil.Read<ReportSupplementMirror>(f);
                _model.Text = s.Model; _serial.Text = s.SerialNumber;
                _camera.Text = s.CameraModel; _operator.Text = s.Operator;
                _temp.Text = s.AmbientTemp; _hum.Text = s.AmbientHumidity;
                if (!string.IsNullOrEmpty(s.WorkHeightH))
                {
                    int idx = _hBand.Items.IndexOf(s.WorkHeightH.TrimEnd('m'));
                    if (idx < 0) idx = _hBand.Items.IndexOf(s.WorkHeightH);
                    if (idx >= 0) _hBand.SelectedIndex = idx;
                }
                _certNo[0].Text = s.TargetBoardCertNo; _certNo[1].Text = s.AlphaBoardCertNo;
                _certNo[2].Text = s.LaserHeightCertNo; _certNo[3].Text = s.LevelMeterCertNo;
                SetExp(0, s.TargetBoardCertExpiry); SetExp(1, s.AlphaBoardCertExpiry);
                SetExp(2, s.LaserHeightCertExpiry); SetExp(3, s.LevelMeterCertExpiry);
            }
            catch { /* 首次使用，留空 */ }
        }

        private void SetExp(int i, string iso)
        {
            DateTime d;
            if (!string.IsNullOrEmpty(iso) && DateTime.TryParse(iso, out d)) { _certExp[i].Value = d; _certExp[i].Checked = true; }
        }

        private void Save()
        {
            var s = new ReportSupplementMirror
            {
                Model = _model.Text.Trim(),
                SerialNumber = _serial.Text.Trim(),
                CameraModel = _camera.Text.Trim(),
                Operator = _operator.Text.Trim(),
                AmbientTemp = _temp.Text.Trim(),
                AmbientHumidity = _hum.Text.Trim(),
                WorkHeightH = (_hBand.SelectedItem != null ? _hBand.SelectedItem.ToString() : "0.5") + " m",
                TargetBoardCertNo = _certNo[0].Text.Trim(),
                AlphaBoardCertNo = _certNo[1].Text.Trim(),
                LaserHeightCertNo = _certNo[2].Text.Trim(),
                LevelMeterCertNo = _certNo[3].Text.Trim(),
                TargetBoardCertExpiry = ExpIso(0), AlphaBoardCertExpiry = ExpIso(1),
                LaserHeightCertExpiry = ExpIso(2), LevelMeterCertExpiry = ExpIso(3),
                AzimuthCount = 0
            };

            try
            {
                string f = SupplementPath();
                Directory.CreateDirectory(Path.GetDirectoryName(f));
                Acquisition.JsonUtil.Write(f, s);
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            // 证书同步进 config(复检可追溯)
            SyncCerts(s);

            // 过期警告(不阻断)
            var expired = new System.Collections.Generic.List<string>();
            DateTime today = DateTime.Today;
            for (int i = 0; i < 4; i++)
            {
                if (_certExp[i].Checked && _certExp[i].Value.Date < today)
                    expired.Add(CertNames[i] + " (" + _certExp[i].Value.ToString("yyyy-MM-dd") + ")");
            }
            if (expired.Count > 0)
            {
                _status.ForeColor = Color.DarkOrange;
                _status.Text = "已保存(含过期证书)";
                MessageBox.Show(this, "以下证书已过期，建议送检后再标定：\r\n- " + string.Join("\r\n- ", expired.ToArray()),
                    "证书过期警告", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                _status.ForeColor = Color.Green;
                _status.Text = "已保存。";
            }
        }

        private void SyncCerts(ReportSupplementMirror s)
        {
            try
            {
                string cfg = _configPath != null ? _configPath() : null;
                if (string.IsNullOrEmpty(cfg) || !File.Exists(cfg)) return;
                // 只同步有值的证书；config 字段与引擎 CalibrationConfig 一致(镜像写)
                var json = File.ReadAllText(cfg);
                SetJsonField(ref json, "TargetBoardCertNo", s.TargetBoardCertNo);
                SetJsonField(ref json, "TargetBoardCertExpiry", s.TargetBoardCertExpiry);
                SetJsonField(ref json, "AlphaBoardCertNo", s.AlphaBoardCertNo);
                SetJsonField(ref json, "AlphaBoardCertExpiry", s.AlphaBoardCertExpiry);
                SetJsonField(ref json, "LaserHeightCertNo", s.LaserHeightCertNo);
                SetJsonField(ref json, "LaserHeightCertExpiry", s.LaserHeightCertExpiry);
                SetJsonField(ref json, "LevelMeterCertNo", s.LevelMeterCertNo);
                SetJsonField(ref json, "LevelMeterCertExpiry", s.LevelMeterCertExpiry);
                File.WriteAllText(cfg, json, new System.Text.UTF8Encoding(false));
            }
            catch { /* 同步失败不阻断保存 */ }
        }

        private static void SetJsonField(ref string json, string key, string value)
        {
            if (string.IsNullOrEmpty(value)) return;
            var rx = new System.Text.RegularExpressions.Regex(
                "\"" + key + "\"\\s*:\\s*(null|\"[^\"]*\")",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (rx.IsMatch(json))
            {
                json = rx.Replace(json, "\"" + key + "\": \"" + value + "\"", 1);
            }
            else
            {
                // 字段缺失时插入(P3：原实现依赖 config 模板以 null 起步的隐式假设)
                // 简单安全做法：在第一个 { 后插入该字段；重复保存由上面的 replace 路径覆盖
                int brace = json.IndexOf('{');
                if (brace >= 0)
                {
                    string entry = "\"" + key + "\": \"" + value + "\",";
                    int insertAt = brace + 1;
                    // 跳过换行保持可读
                    json = json.Insert(insertAt, entry);
                }
            }
        }

        private string ExpIso(int i)
        {
            return _certExp[i].Checked ? _certExp[i].Value.ToString("yyyy-MM-dd") : null;
        }

        /// <summary>与引擎 ReportSupplement 字段一致的界面侧镜像。</summary>
        [System.Runtime.Serialization.DataContract]
        private sealed class ReportSupplementMirror
        {
            [System.Runtime.Serialization.DataMember] public double ReprojRms = -1;
            [System.Runtime.Serialization.DataMember] public double RmsLimitPx = 0.5;
            [System.Runtime.Serialization.DataMember] public double MaxDeviationDeg = -1;
            [System.Runtime.Serialization.DataMember] public double ToleranceDegB = 0.05;
            [System.Runtime.Serialization.DataMember] public double HeadingResidualDeg = -1;
            [System.Runtime.Serialization.DataMember] public int AzimuthCount;
            [System.Runtime.Serialization.DataMember] public double ToleranceDegC = 0.1;
            [System.Runtime.Serialization.DataMember] public string TargetBoardCertNo;
            [System.Runtime.Serialization.DataMember] public string TargetBoardCertExpiry;
            [System.Runtime.Serialization.DataMember] public string AlphaBoardCertNo;
            [System.Runtime.Serialization.DataMember] public string AlphaBoardCertExpiry;
            [System.Runtime.Serialization.DataMember] public string LaserHeightCertNo;
            [System.Runtime.Serialization.DataMember] public string LaserHeightCertExpiry;
            [System.Runtime.Serialization.DataMember] public string LevelMeterCertNo;
            [System.Runtime.Serialization.DataMember] public string LevelMeterCertExpiry;
            [System.Runtime.Serialization.DataMember] public string Model;
            [System.Runtime.Serialization.DataMember] public string SerialNumber;
            [System.Runtime.Serialization.DataMember] public string CameraModel;
            [System.Runtime.Serialization.DataMember] public string Operator;
            [System.Runtime.Serialization.DataMember] public string AmbientTemp;
            [System.Runtime.Serialization.DataMember] public string AmbientHumidity;
            [System.Runtime.Serialization.DataMember] public string WorkHeightH;
        }
    }
}
