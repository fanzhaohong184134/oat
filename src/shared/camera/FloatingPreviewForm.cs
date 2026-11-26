using System;
using System.Drawing;
using System.Windows.Forms;

namespace dsat.Camera
{
    /// <summary>
    /// 浮动窗口 - 显示相机实时预览画面
    /// </summary>
    public class FloatingPreviewForm : Form
    {
        private PictureBox _pictureBox;
        private Label _statusLabel;
        private Image _currentImage;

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

            // 图片显示
            _pictureBox = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(30, 30, 30),
                BorderStyle = BorderStyle.None
            };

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

