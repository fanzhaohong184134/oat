using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using dsat_cal.UI.Acquisition;

namespace dsat_cal.UI.Wizards
{
    /// <summary>
    /// 向导壳(T5)：顶部步骤标题/说明，中部内容区，下部状态栏，底部 上一步/下一步/取消。
    /// 每步 OnValidate 返回非 null 字符串 = 校验失败(弹提示，禁止下一步)；null = 通过。
    /// </summary>
    public abstract class WizardShell : Form
    {
        private readonly Action<string, Color> _log;
        private readonly List<WizardStep> _steps = new List<WizardStep>();
        private int _idx;

        private Label _title, _instr, _status;
        private Panel _content;
        private Button _btnBack, _btnNext, _btnCancel;

        protected WizardShell(string title, Action<string, Color> log)
        {
            _log = log;
            Text = title;
            Width = 760; Height = 560;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false; MinimizeBox = false;
            Font = new Font("Microsoft YaHei UI", 9f);
        }

        private sealed class WizardStep
        {
            public string Title, Instruction;
            public Func<Control> Content;
            public Func<Control, string> OnValidate;
        }

        protected abstract void BuildSteps();

        protected override void OnLoad(EventArgs e)
        {
            BuildUi();
            BuildSteps();
            if (_steps.Count == 0) Close();
            ShowStep(0);
            base.OnLoad(e);
        }

        private void BuildUi()
        {
            _title = new Label { Left = 16, Top = 12, Width = 700, Height = 24, Font = new Font("Microsoft YaHei UI", 11f, FontStyle.Bold) };
            _instr = new Label { Left = 16, Top = 40, Width = 700, Height = 48, ForeColor = Color.DimGray };
            _content = new Panel { Left = 8, Top = 92, Width = 716, Height = 340, BorderStyle = BorderStyle.FixedSingle, AutoScroll = true };
            _status = new Label { Left = 16, Top = 440, Width = 700, Height = 22, ForeColor = Color.DimGray };
            _btnBack = new Button { Text = "上一步", Left = 320, Top = 470, Width = 90, Height = 30, Enabled = false };
            _btnNext = new Button { Text = "下一步", Left = 420, Top = 470, Width = 90, Height = 30 };
            _btnCancel = new Button { Text = "取消", Left = 620, Top = 470, Width = 90, Height = 30 };
            _btnBack.Click += (s, e) => { if (_idx > 0) ShowStep(_idx - 1); };
            _btnNext.Click += (s, e) => OnNext();
            _btnCancel.Click += (s, e) => { if (ConfirmCancel()) { DialogResult = DialogResult.Cancel; Close(); } };
            Controls.AddRange(new Control[] { _title, _instr, _content, _status, _btnBack, _btnNext, _btnCancel });
            AcceptButton = _btnNext;
        }

        private void ShowStep(int i)
        {
            _idx = i;
            var st = _steps[i];
            _title.Text = string.Format("步骤 {0}/{1}　{2}", i + 1, _steps.Count, st.Title);
            _instr.Text = st.Instruction;
            _content.Controls.Clear();
            Control c = st.Content();
            if (c != null) _content.Controls.Add(c);
            _btnBack.Enabled = i > 0;
            _btnNext.Text = i == _steps.Count - 1 ? "完成" : "下一步";
            _status.Text = "";
        }

        private void OnNext()
        {
            var st = _steps[_idx];
            string err = null;
            try { err = st.OnValidate != null ? st.OnValidate(_content.Controls.Count > 0 ? _content.Controls[0] : null) : null; }
            catch (Exception ex) { err = ex.Message; }

            if (err != null)
            {
                _status.ForeColor = Color.Firebrick;
                _status.Text = "✖ " + err.Replace("\r\n", " / ");
                MessageBox.Show(this, err, "无法继续", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            _status.ForeColor = Color.Green;
            _status.Text = "✔ 本步通过";
            if (_idx == _steps.Count - 1)
            {
                DialogResult = DialogResult.OK;
                _log?.Invoke("✔ " + Text + " 完成。", Color.Green);
                Close();
            }
            else ShowStep(_idx + 1);
        }

        private bool ConfirmCancel()
        {
            return MessageBox.Show(this, "确定取消本向导？已归档的数据保留，config 不变。",
                "取消", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;
        }

        protected void AddStep(string title, string instruction, Func<Control> content, Func<Control, string> onValidate)
        {
            _steps.Add(new WizardStep { Title = title, Instruction = instruction, Content = content, OnValidate = onValidate });
        }

        /// <summary>向导关闭时的资源清理钩子。</summary>
        protected virtual void OnWizardClosed() { }

        protected override void OnClosed(EventArgs e)
        {
            OnWizardClosed();
            base.OnClosed(e);
        }

        // ── 给子类用的公共工具 ──

        protected static NumericUpDown MakeNumeric(decimal value, decimal min, decimal max, int decimals)
        {
            return new NumericUpDown { Value = Clamp(value, min, max), Minimum = min, Maximum = max, DecimalPlaces = decimals, Width = 120 };
        }

        protected static decimal Clamp(decimal v, decimal min, decimal max) { return v < min ? min : (v > max ? max : v); }

        /// <summary>按 (行,列) 从 TableLayoutPanel 取 NumericUpDown。</summary>
        protected static NumericUpDown GetNud(Control root, int row, int col)
        {
            var tlp = root as TableLayoutPanel;
            if (tlp == null)
            {
                foreach (Control c in root.Controls) { tlp = c as TableLayoutPanel; if (tlp != null) break; }
            }
            if (tlp == null) throw new InvalidOperationException("找不到参数表。");
            foreach (Control c in tlp.Controls)
            {
                var nud = c as NumericUpDown;
                if (nud == null) continue;
                var pos = tlp.GetPositionFromControl(c);
                if (pos.Column == col && pos.Row == row) return nud;
            }
            throw new InvalidOperationException("找不到参数输入项 (" + row + "," + col + ")。");
        }

        protected bool IsSimulation()
        {
            var main = Application.OpenForms.OfType<MainForm>().FirstOrDefault();
            return main == null || main.IsSimulationSource;
        }

        protected string ConfigPathOf()
        {
            var main = Application.OpenForms.OfType<MainForm>().FirstOrDefault();
            return main != null ? main.ConfigFilePath
                : Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "device_info", "AT1", "calibration_config.json");
        }

        /// <summary>把前置缺失项列表转成展示文本。</summary>
        protected string MissingText(string step = null)
        {
            try
            {
                var s = MainSettings();
                s.SimulationMode = IsSimulation();
                ConfigLoader.ConfigPath = ConfigPathOf();
                var miss = ConfigLoader.CheckPrerequisites(s, step ?? "0D");
                return miss.Count == 0 ? "(全部满足)" : "- " + string.Join("\r\n- ", miss.ToArray());
            }
            catch (Exception ex) { return "(检查失败: " + ex.Message + ")"; }
        }

        /// <summary>主界面当前采集设置(供依赖检查读取台基准量等)。</summary>
        protected AcquisitionSettings MainSettings()
        {
            var main = Application.OpenForms.OfType<MainForm>().FirstOrDefault();
            if (main != null) return main.BuildSettingsForWizard();
            return new AcquisitionSettings();
        }

        /// <summary>加载生效约束指标(§6.2；损坏弹窗、缺失用默认)。</summary>
        protected Acquisition.CalibrationThresholds Thresholds()
        {
            try { return ConfigLoader.LoadThresholds(ConfigPathOf()); }
            catch (Exception ex)
            {
                MessageBox.Show(this, ex.Message + "\r\n\r\n将按规范默认值执行。", "约束指标文件异常",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return new Acquisition.CalibrationThresholds();
            }
        }

        /// <summary>『当前生效阈值』只读文本(§6.2.3：向导步骤1 显示 + 修改入口指引)。</summary>
        protected string ThresholdsText()
        {
            var t = Thresholds();
            return "当前生效阈值：0A RMS≤" + t.RmsLimitPx.ToString("F2") + "px | 0B≤" + t.ToleranceDegB.ToString("F2")
                + "° | 0C≤" + t.ToleranceDegC.ToString("F2") + "°/≥" + t.AzimuthCountMin + "方位 | 0D σ≤"
                + t.SigmaRotLimit_mm.ToString("F2") + "mm | R=" + t.FinalAccuracyReq_mm.ToString("F1") + "mm\r\n"
                + "(经主界面『约束指标…』修改；文件: " + ConfigLoader.ThresholdsPathFor(ConfigPathOf()) + ")";
        }

        /// <summary>采集输入目录：模拟源=device_root\input；真实源=device_root\device_info\<设备号>\input(扁平)。</summary>
        protected string AcqDir(string deviceRoot)
        {
            string root = string.IsNullOrEmpty(deviceRoot) ? AppDomain.CurrentDomain.BaseDirectory : deviceRoot;
            string dir = IsSimulation()
                ? Path.Combine(root, "input")
                : Path.Combine(root, "device_info", MainFormDeviceId(), "input");
            Directory.CreateDirectory(dir);
            return dir;
        }

        /// <summary>设备成果根目录：模拟源=device_root；真实源=device_root\device_info\<设备号>(下仅 input/output/config)。</summary>
        protected string DeviceDir(string deviceRoot)
        {
            string root = string.IsNullOrEmpty(deviceRoot) ? AppDomain.CurrentDomain.BaseDirectory : deviceRoot;
            return IsSimulation() ? root : Path.Combine(root, "device_info", MainFormDeviceId());
        }

        private static string MainFormDeviceId()
        {
            var main = Application.OpenForms.OfType<MainForm>().FirstOrDefault();
            string id = main != null ? main.DeviceIdText : null;
            return string.IsNullOrWhiteSpace(id) ? "AT1" : id;
        }
    }

    internal static class WizardExtensions
    {
        /// <summary>链式配置控件后原样返回(便于内联构造)。</summary>
        public static T Then<T>(this T c, Func<T, T> f) where T : Control { return f(c); }
    }
}
