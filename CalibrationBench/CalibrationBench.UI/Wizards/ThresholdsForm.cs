using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using CalibrationBench.UI.Acquisition;

namespace CalibrationBench.UI.Wizards
{
    /// <summary>
    /// 约束指标录入（§6.2.3）：标定开始前录入/确认判据阈值，落盘 calibration_thresholds.json。
    /// 最终精度要求 R 改动可整体联动重算推荐值；逐项放宽(新值>默认)二次确认并记 Overridden 留痕进报告。
    /// </summary>
    public sealed class ThresholdsForm : Form
    {
        private readonly string _configPath;

        private NumericUpDown _r;
        private NumericUpDown _rmsPx, _tolB, _tolC, _azMin;
        private NumericUpDown _sigRot, _cloMax, _cloMean, _absDev, _predRef;
        private Label _diffLabel;
        private Button _btnRecalc, _btnReset, _btnSave, _btnCancel;

        private static readonly string[] OverriddenNames =
        {
            "RmsLimitPx", "ToleranceDegB", "ToleranceDegC", "AzimuthCountMin",
            "SigmaRotLimit_mm", "ClosureLimit_mm", "ClosureMeanLimit_mm", "AbsDevLimit_mm", "PredictedErrRef_mm"
        };

        public static string PathFor(string configPath) { return Acquisition.ConfigLoader.ThresholdsPathFor(configPath); }

        public ThresholdsForm(string configPath)
        {
            _configPath = configPath;
            Text = "约束指标（判据阈值）";
            Width = 560; Height = 620;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            Font = new Font("Microsoft YaHei UI", 9f);
            BuildUi();
            LoadExistingOrDefaults();
        }

        private int Y = 14;
        private Control AddRow(string caption, NumericUpDown nud, decimal min, decimal max, int decimals, string note = null)
        {
            var lb = new Label { Text = caption, Left = 16, Top = Y + 3, Width = 200, AutoSize = false };
            nud.Left = 226; nud.Top = Y; nud.Width = 90;
            nud.Minimum = min; nud.Maximum = max; nud.DecimalPlaces = decimals;
            Controls.Add(lb); Controls.Add(nud);
            if (!string.IsNullOrEmpty(note))
            {
                var ln = new Label { Text = note, Left = 330, Top = Y + 3, Width = 200, ForeColor = Color.DimGray, AutoSize = false };
                Controls.Add(ln);
            }
            Y += 30;
            return nud;
        }

        private void AddSep(string text)
        {
            var lb = new Label { Text = text, Left = 16, Top = Y, Width = 500, ForeColor = Color.DarkSlateGray, Font = new Font("Microsoft YaHei UI", 9f, FontStyle.Bold) };
            Controls.Add(lb);
            Y += 26;
        }

        private void BuildUi()
        {
            AddSep("顶层：最终精度要求 R");
            var recalc = new Button { Text = "按 R 重算推荐值", Left = 330, Top = Y - 2, Width = 130, Height = 24 };
            _r = new NumericUpDown();
            AddRow("最终精度要求 R (mm)", _r, 0.1m, 10m, 1);
            Controls.Add(recalc);
            recalc.Click += (s, e) => ApplyRDefaults();

            AddSep("Step 0A 相机内参");
            _rmsPx = new NumericUpDown(); AddRow("重投影 RMS ≤ (px)", _rmsPx, 0.01m, 5m, 2, "不随 R 缩放");

            AddSep("Step 0B 安装角");
            _tolB = new NumericUpDown(); AddRow("最大偏差 ≤ (°)", _tolB, 0.005m, 1m, 3, "随 R 近似放大");

            AddSep("Step 0C 航向");
            _tolC = new NumericUpDown(); AddRow("残差 ≤ (°)", _tolC, 0.01m, 2m, 2, "不随 R 缩放");
            _azMin = new NumericUpDown(); AddRow("方位数 ≥", _azMin, 3m, 36m, 0, "不变(覆盖一周)");

            AddSep("Step 0D 综合验证");
            _sigRot = new NumericUpDown(); AddRow("σ_rot ≤ (mm)", _sigRot, 0.05m, 5m, 2, "× R");
            _cloMax = new NumericUpDown(); AddRow("闭合 max ≤ (mm)", _cloMax, 0.05m, 5m, 2, "× R");
            _cloMean = new NumericUpDown(); AddRow("闭合均值 ≤ (mm)", _cloMean, 0.05m, 5m, 2, "× R");
            _absDev = new NumericUpDown(); AddRow("外部真值绝对偏差 ≤ (mm)", _absDev, 0.1m, 10m, 2, "× R");
            _predRef = new NumericUpDown(); AddRow("预测误差参考线 (mm)", _predRef, 0.1m, 10m, 2, "参考项，不入放行");

            _diffLabel = new Label { Left = 16, Top = Y + 4, Width = 500, Height = 40, ForeColor = Color.DarkOrange };
            Controls.Add(_diffLabel);
            Y += 46;

            _btnRecalc = new Button { Text = "按 R 重算推荐值", Left = 16, Top = Y, Width = 140, Height = 30 };
            _btnReset = new Button { Text = "恢复默认", Left = 166, Top = Y, Width = 90, Height = 30 };
            _btnSave = new Button { Text = "保存", Left = 340, Top = Y, Width = 90, Height = 30 };
            _btnCancel = new Button { Text = "取消", Left = 440, Top = Y, Width = 90, Height = 30, DialogResult = DialogResult.Cancel };
            _btnRecalc.Click += (s, e) => ApplyRDefaults();
            _btnReset.Click += (s, e) => { Fill(Defaults()); UpdateDiffLabel(Defaults()); };
            _btnSave.Click += (s, e) => Save();
            Controls.Add(_btnRecalc); Controls.Add(_btnReset); Controls.Add(_btnSave); Controls.Add(_btnCancel);
            CancelButton = _btnCancel;
        }

        // ---- §6.2.1 缩放关系：默认值对应 R=1mm ----
        private static Acquisition.CalibrationThresholds Defaults()
        {
            return new Acquisition.CalibrationThresholds();
        }

        /// <summary>按当前 R 推荐值：0D 四项 ×R、0B 按倾斜误差占比近似放大，其余不变(§6.2.1 表)。</summary>
        private void ApplyRDefaults()
        {
            double r = (double)_r.Value;
            _rmsPx.Value = 0.5m;
            _tolB.Value = (decimal)Math.Round(0.05 * Math.Max(0.25, r), 3);   // 倾斜误差占比近似等比
            _tolC.Value = 0.1m;
            _azMin.Value = 8m;
            _sigRot.Value = (decimal)Math.Round(0.3 * r, 2);
            _cloMax.Value = (decimal)Math.Round(0.5 * r, 2);
            _cloMean.Value = (decimal)Math.Round(0.3 * r, 2);
            _absDev.Value = (decimal)Math.Round(1.0 * r, 2);
            _predRef.Value = (decimal)Math.Round(1.0 * r, 2);
        }

        private void Fill(Acquisition.CalibrationThresholds t)
        {
            _r.Value = (decimal)t.FinalAccuracyReq_mm;
            _rmsPx.Value = (decimal)t.RmsLimitPx;
            _tolB.Value = (decimal)t.ToleranceDegB;
            _tolC.Value = (decimal)t.ToleranceDegC;
            _azMin.Value = (decimal)t.AzimuthCountMin;
            _sigRot.Value = (decimal)t.SigmaRotLimit_mm;
            _cloMax.Value = (decimal)t.ClosureLimit_mm;
            _cloMean.Value = (decimal)t.ClosureMeanLimit_mm;
            _absDev.Value = (decimal)t.AbsDevLimit_mm;
            _predRef.Value = (decimal)t.PredictedErrRef_mm;
        }

        private Acquisition.CalibrationThresholds Collect()
        {
            var t = new Acquisition.CalibrationThresholds
            {
                FinalAccuracyReq_mm = (double)_r.Value,
                RmsLimitPx = (double)_rmsPx.Value,
                ToleranceDegB = (double)_tolB.Value,
                ToleranceDegC = (double)_tolC.Value,
                AzimuthCountMin = (int)_azMin.Value,
                SigmaRotLimit_mm = (double)_sigRot.Value,
                ClosureLimit_mm = (double)_cloMax.Value,
                ClosureMeanLimit_mm = (double)_cloMean.Value,
                AbsDevLimit_mm = (double)_absDev.Value,
                PredictedErrRef_mm = (double)_predRef.Value
            };
            return t;
        }

        private void LoadExistingOrDefaults()
        {
            try
            {
                string p = PathFor(_configPath);
                if (File.Exists(p))
                {
                    var t = Acquisition.CalibrationThresholds.Load(p);
                    if (t != null) { t.Validate(); Fill(t); UpdateDiffLabel(t); return; }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "已存约束指标解析失败，将显示规范默认值：\r\n" + ex.Message,
                    "阈值文件异常", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Fill(Defaults());
            UpdateDiffLabel(Defaults());
        }

        private void UpdateDiffLabel(Acquisition.CalibrationThresholds t)
        {
            var names = Collect().DiffNames();
            _diffLabel.Text = names.Count == 0
                ? "与规范默认差异：无"
                : "与规范默认差异（将留痕进报告脚注）：\r\n- " + string.Join("\r\n- ", names.ToArray());
        }

        private void Save()
        {
            var t = Collect();
            try { t.Validate(); }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, "校验失败", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }

            // 放宽二次确认(§6.2.3)：任一项新值 > 规范默认
            var relaxed = t.DiffNames();
            if (relaxed.Count > 0)
            {
                var r = MessageBox.Show(this,
                    "以下判据相对规范默认已放宽：\r\n- " + string.Join("\r\n- ", relaxed.ToArray())
                    + "\r\n\r\n放宽判据将降低放行严格度，记录将进报告脚注。确认？",
                    "放宽判据确认", MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
                if (r != DialogResult.Yes) return;
                t.Overridden = relaxed;
            }
            else t.Overridden = new System.Collections.Generic.List<string>();

            try
            {
                string p = PathFor(_configPath);
                Directory.CreateDirectory(Path.GetDirectoryName(p));
                JsonUtil.Write(p, t);
                MessageBox.Show(this, "已保存：" + p + "\r\n后续所有校准执行按此判据。",
                    "保存成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    /// <summary>阈值差异计算(相对规范默认；供 ThresholdsForm 与向导展示共用)。</summary>
    internal static class ThresholdsDiff
    {
        public static System.Collections.Generic.List<string> DiffNames(this Acquisition.CalibrationThresholds t)
        {
            var d = new Acquisition.CalibrationThresholds();
            var names = new System.Collections.Generic.List<string>();
            if (t.RmsLimitPx > d.RmsLimitPx) names.Add("0A RMS(" + t.RmsLimitPx.ToString("F2") + "px > 默认)");
            if (t.ToleranceDegB > d.ToleranceDegB) names.Add("0B 偏差(" + t.ToleranceDegB.ToString("F3") + "° > 默认)");
            if (t.ToleranceDegC > d.ToleranceDegC) names.Add("0C 残差(" + t.ToleranceDegC.ToString("F2") + "° > 默认)");
            if (t.AzimuthCountMin < d.AzimuthCountMin) names.Add("方位数下限(" + t.AzimuthCountMin + " < 默认8)");
            if (t.SigmaRotLimit_mm > d.SigmaRotLimit_mm) names.Add("σ_rot(" + t.SigmaRotLimit_mm.ToString("F2") + "mm > 默认)");
            if (t.ClosureLimit_mm > d.ClosureLimit_mm) names.Add("闭合max(" + t.ClosureLimit_mm.ToString("F2") + "mm > 默认)");
            if (t.ClosureMeanLimit_mm > d.ClosureMeanLimit_mm) names.Add("闭合均值(" + t.ClosureMeanLimit_mm.ToString("F2") + "mm > 默认)");
            if (t.AbsDevLimit_mm > d.AbsDevLimit_mm) names.Add("绝对偏差(" + t.AbsDevLimit_mm.ToString("F2") + "mm > 默认)");
            if (t.PredictedErrRef_mm > d.PredictedErrRef_mm) names.Add("预测参考线(" + t.PredictedErrRef_mm.ToString("F2") + "mm > 默认)");
            return names;
        }
    }
}
