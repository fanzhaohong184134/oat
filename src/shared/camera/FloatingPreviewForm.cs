using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace dsat.Camera
{
    /// <summary>
    /// 浮动窗口 - 显示相机实时预览画面，叠加十字准星辅助对齐。
    /// </summary>
    public class FloatingPreviewForm : Form
    {
        private PictureBox _pictureBox;
        private Label _statusLabel;
        private Image _currentImage;
        private bool _showCrosshair = true;

        /// <summary>是否显示十字准星叠加层。</summary>
        public bool ShowCrosshair
        {
            get { return _showCrosshair; }
            set { _showCrosshair = value; _pictureBox?.Invalidate(); }
        }

        public FloatingPreviewForm()
        {
            InitializeComponent();
        }

        private void InitializeComponent()
        {
            this.SuspendLayout();

            this.Text = "相机预览 Camera Preview";
            this.Size = new Size(640, 520);
            this.StartPosition = FormStartPosition.Manual;
            this.Location = new Point(100, 100);
            this.TopMost = true;
            this.FormBorderStyle = FormBorderStyle.SizableToolWindow;
            this.MinimumSize = new Size(320, 280);

            // 图片显示（自定义绘制以叠加十字准星）
            _pictureBox = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(30, 30, 30),
                BorderStyle = BorderStyle.None
            };
            _pictureBox.Paint += PictureBox_Paint;

            _statusLabel = new Label
            {
                Dock = DockStyle.Bottom,
                Height = 24,
                Text = "等待预览帧...",
                ForeColor = Color.WhiteSmoke,
                BackColor = Color.FromArgb(45, 45, 45),
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = new Padding(8, 0, 8, 0)
            };

            this.Controls.Add(_pictureBox);
            this.Controls.Add(_statusLabel);

            this.ResumeLayout(false);
        }

        /// <summary>
        /// 在预览画面上绘制十字准星：中心圆 + 水平/垂直线 + 四角刻度。
        /// 辅助现场将相机中心对准地面十字靶标。
        /// </summary>
        private void PictureBox_Paint(object sender, PaintEventArgs e)
        {
            if (!_showCrosshair) return;

            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            var rect = _pictureBox.ClientRectangle;
            float cx = rect.Width / 2f;
            float cy = rect.Height / 2f;
            float armLen = Math.Min(rect.Width, rect.Height) * 0.38f;
            float ringR = Math.Min(rect.Width, rect.Height) * 0.06f;

            // 半透明黑色描边（保证在任何背景色上可见）
            using (var haloPen = new Pen(Color.FromArgb(120, 0, 0, 0), 5f))
            using (var crossPen = new Pen(Color.FromArgb(220, 255, 80, 80), 2.5f))
            using (var ringPen = new Pen(Color.FromArgb(200, 255, 255, 255), 2f))
            using (var tickPen = new Pen(Color.FromArgb(160, 255, 255, 255), 1.5f))
            using (var centerBrush = new SolidBrush(Color.FromArgb(240, 255, 80, 80)))
            {
                // 中心圆环
                g.DrawEllipse(ringPen, cx - ringR, cy - ringR, ringR * 2, ringR * 2);
                g.DrawEllipse(haloPen, cx - ringR, cy - ringR, ringR * 2, ringR * 2);

                // 十字线（水平 + 垂直）
                g.DrawLine(haloPen, cx - armLen, cy, cx + armLen, cy);
                g.DrawLine(crossPen, cx - armLen, cy, cx + armLen, cy);
                g.DrawLine(haloPen, cx, cy - armLen, cx, cy + armLen);
                g.DrawLine(crossPen, cx, cy - armLen, cx, cy + armLen);

                // 四角刻度（T形准星）
                float tickLen = armLen * 0.15f;
                float tickOff = armLen * 0.7f;
                // 上刻度
                g.DrawLine(tickPen, cx - tickLen, cy - tickOff, cx + tickLen, cy - tickOff);
                // 下刻度
                g.DrawLine(tickPen, cx - tickLen, cy + tickOff, cx + tickLen, cy + tickOff);
                // 左刻度
                g.DrawLine(tickPen, cx - tickOff, cy - tickLen, cx - tickOff, cy + tickLen);
                // 右刻度
                g.DrawLine(tickPen, cx + tickOff, cy - tickLen, cx + tickOff, cy + tickLen);

                // 中心点
                float dotR = ringR * 0.35f;
                g.FillEllipse(centerBrush, cx - dotR, cy - dotR, dotR * 2, dotR * 2);
            }
        }

        /// <summary>
        /// 更新预览图像（线程安全）。
        /// 调用方交出图像所有权：本窗体会复制一份并负责释放传入的那份。
        /// </summary>
        public void UpdateImage(Image image)
        {
            if (image == null) return;

            if (this.IsDisposed)
            {
                SafeDispose(image);
                return;
            }

            if (this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke(new Action(() => UpdateImage(image)));
                }
                catch
                {
                    SafeDispose(image);
                }
                return;
            }

            try
            {
                // 释放旧图像
                if (_currentImage != null)
                {
                    _currentImage.Dispose();
                }

                _currentImage = new Bitmap(image);
                _pictureBox.Image = _currentImage;
            }
            catch { }
            finally
            {
                // 无论成功与否，传入的图像都由本窗体负责释放
                SafeDispose(image);
            }
        }

        private static void SafeDispose(Image img)
        {
            try { img.Dispose(); } catch { }
        }

        /// <summary>
        /// 更新状态文本
        /// </summary>
        public void UpdateStatus(string status)
        {
            if (this.IsDisposed || _statusLabel == null) return;

            if (this.InvokeRequired)
            {
                try
                {
                    this.BeginInvoke(new Action(() => UpdateStatus(status)));
                }
                catch { }
                return;
            }

            _statusLabel.Text = string.IsNullOrWhiteSpace(status) ? "预览中" : status;
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // 点击关闭时隐藏而不是关闭
            if (e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                this.Hide();
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (_currentImage != null)
                {
                    _currentImage.Dispose();
                    _currentImage = null;
                }
            }
            base.Dispose(disposing);
        }
    }
}

