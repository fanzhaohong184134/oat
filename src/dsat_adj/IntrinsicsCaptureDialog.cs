using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using dsat.Camera;
using CalibrationVision;

namespace dsat_adj
{
    /// <summary>
    /// 0A 拍照对话框（傻瓜式）：实时预览 + 『拍摄并收录』一键采集。
    /// 每按一次：单张拍照 → 棋盘格角点检测 → 通过则计数收录、叠加绿框预览；
    /// 失败则红字说明原因(离焦/板出视场/角点不足)，该张不计入，直接重拍即可。
    /// 采满目标张数后『完成』返回，角点网格随 <see cref="Calibration"/> 交给标定器。
    /// </summary>
    public sealed class IntrinsicsCaptureDialog : Form
    {
        private readonly string _cameraIp;
        private readonly int _cornerCols, _cornerRows;
        private readonly double _squareMm;
        private readonly int _targetCount;

        private CameraManager _mgr;

        private readonly List<List<List<double[]>>> _grids = new List<List<List<double[]>>>();
        private readonly List<int> _phases = new List<int>();
        private int _imgW, _imgH;

        private PictureBox _view;
        private Button _btnConnect, _btnShot, _btnDone, _btnCancel;
        private Label _lbCount, _lbHint, _lbBoard;
        private NumericUpDown _nudX, _nudY, _nudSq;
        private bool _busy;
        private volatile bool _closing;   // 窗体正在关闭：后台线程不再更新 UI

        /// <summary>已成功收录的角点网格(图 → 行 → 点)。</summary>
        public List<List<List<double[]>>> Grids { get { return _grids; } }

        /// <summary>每张图的明暗相位(0/1，消解 180° 方向歧义用)。</summary>
        public List<int> Phases { get { return _phases; } }

        /// <summary>实际图像尺寸(以第一张成功图为准)。</summary>
        public int ImageWidth { get { return _imgW; } }
        public int ImageHeight { get { return _imgH; } }

        /// <summary>本次会话实际生效的板参数(内角点数与格距)。</summary>
        public int CornerCols { get { return _cornerCols; } }
        public int CornerRows { get { return _cornerRows; } }
        public double SquareMm { get { return _squareMm; } }

        /// <summary>用户点了『完成』(而非取消)，且至少采到可用张数。</summary>
        public bool Accepted { get; private set; }

        public IntrinsicsCaptureDialog(string cameraIp, int boardCellsX, int boardCellsY, double squareMm, int targetCount)
        {
            _cameraIp = cameraIp;
            _cornerCols = boardCellsX - 1;
            _cornerRows = boardCellsY - 1;
            _squareMm = squareMm;
            _targetCount = Math.Max(3, targetCount);

            Text = "Step 0A 拍照采集（棋盘格标定板）";
            StartPosition = FormStartPosition.CenterParent;
            Size = new Size(920, 680);
            MinimumSize = new Size(760, 560);
            Font = new Font("Microsoft YaHei UI", 9.75F);
            BackColor = Color.FromArgb(233, 238, 236);
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;

            BuildUi();
        }

        private void BuildUi()
        {
            // 顶部：板参数 + 连接
            var top = new FlowLayoutPanel
            {
                Dock = DockStyle.Top, Height = 40,
                FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
                Padding = new Padding(8, 6, 4, 2)
            };
            top.Controls.Add(new Label
            {
                Text = "板格X", AutoSize = true, Margin = new Padding(3, 8, 0, 0),
                ForeColor = Color.FromArgb(35, 52, 64)
            });
            _nudX = new NumericUpDown { Minimum = 2, Maximum = 30, Value = 10, Width = 48 };
            top.Controls.Add(_nudX);
            top.Controls.Add(new Label
            {
                Text = "板格Y", AutoSize = true, Margin = new Padding(10, 8, 0, 0),
                ForeColor = Color.FromArgb(35, 52, 64)
            });
            _nudY = new NumericUpDown { Minimum = 2, Maximum = 30, Value = 7, Width = 48 };
            top.Controls.Add(_nudY);
            top.Controls.Add(new Label
            {
                Text = "格距mm", AutoSize = true, Margin = new Padding(10, 8, 0, 0),
                ForeColor = Color.FromArgb(35, 52, 64)
            });
            _nudSq = new NumericUpDown { Minimum = 1m, Maximum = 100m, Value = 20m, DecimalPlaces = 1, Increment = 0.5m, Width = 60 };
            top.Controls.Add(_nudSq);

            _btnConnect = MakeButton("① 连接相机并预览", 150, false);
            _btnConnect.Click += (s, e) => ConnectAndPreview();
            top.Controls.Add(_btnConnect);

            // 中部：预览画面
            _view = new PictureBox
            {
                Dock = DockStyle.Fill,
                SizeMode = PictureBoxSizeMode.Zoom,
                BackColor = Color.FromArgb(30, 30, 30)
            };

            // 底部：提示 + 计数 + 拍摄 + 完成
            var bottom = new Panel { Dock = DockStyle.Bottom, Height = 92, BackColor = Color.FromArgb(233, 238, 236) };

            _lbHint = new Label
            {
                Left = 10, Top = 6, Width = 640, Height = 40,
                Text = "操作：点『① 连接相机并预览』→ 手持棋盘格板放入画面 → 每换一个姿态(倾斜±20~35°/面内旋转/距离0.3~0.5m)点一次『② 拍摄并收录』。",
                ForeColor = Color.FromArgb(35, 52, 64)
            };
            _lbCount = new Label
            {
                Left = 10, Top = 44, Width = 260, Height = 24,
                Text = "已收录 0 / " + _targetCount + " 张",
                Font = new Font("Microsoft YaHei UI", 11F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 56, 77)
            };
            _lbBoard = new Label
            {
                Left = 280, Top = 44, Width = 370, Height = 24,
                Text = "板参数请与实物一致（错一个格距，内参全错）",
                ForeColor = Color.Firebrick
            };

            _btnShot = MakeButton("② 拍摄并收录", 150, true);
            _btnShot.Location = new Point(660, 30);
            _btnShot.Enabled = false;
            _btnShot.Click += (s, e) => ShootAndAccept();

            _btnDone = MakeButton("③ 完成，去标定", 150, false);
            _btnDone.Location = new Point(820, 6);
            _btnDone.Enabled = false;
            _btnDone.Click += (s, e) =>
            {
                if (_grids.Count < 3)
                {
                    MessageBox.Show(this, "至少需要 3 张成功收录的图像，建议 " + _targetCount + " 张。", "张数不足",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                Accepted = true;
                DialogResult = DialogResult.OK;
                Close();
            };

            _btnCancel = MakeButton("取消", 80, false);
            _btnCancel.Location = new Point(820, 44);
            _btnCancel.Click += (s, e) => { DialogResult = DialogResult.Cancel; Close(); };

            bottom.Controls.Add(_lbHint);
            bottom.Controls.Add(_lbCount);
            bottom.Controls.Add(_lbBoard);
            bottom.Controls.Add(_btnShot);
            bottom.Controls.Add(_btnDone);
            bottom.Controls.Add(_btnCancel);

            Controls.Add(_view);
            Controls.Add(bottom);
            Controls.Add(top);
        }

        private static Button MakeButton(string text, int width, bool accent)
        {
            var b = new Button
            {
                Text = text, Width = width, Height = 32,
                FlatStyle = FlatStyle.Flat,
                FlatAppearance = { BorderSize = 1, BorderColor = Color.FromArgb(102, 124, 143) },
                BackColor = accent ? Color.FromArgb(190, 96, 28) : Color.FromArgb(48, 94, 127),
                ForeColor = Color.White,
                Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold),
                UseVisualStyleBackColor = false
            };
            return b;
        }

        private void ConnectAndPreview()
        {
            if (_mgr == null) _mgr = new CameraManager();
            _mgr.CameraIp = _cameraIp;
            _mgr.OnPreviewImage += OnPreview;
            _mgr.OnStatusChanged += st => SetHint(st, Color.DimGray);

            SetHint("正在连接相机 " + _cameraIp + " ...", Color.DimGray);
            _btnConnect.Enabled = false;

            // 连接+预览在后台线程做，避免阻塞 UI
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    bool ok = _mgr.TestConnection();
                    if (ok && !_closing) _mgr.StartPreview(10);
                    SafeHint(ok ? "已连接，预览中。把棋盘格板放入画面后点『② 拍摄并收录』。" : "连接失败，请检查相机 IP 与网络。",
                        ok ? Color.Green : Color.Firebrick);
                    SafeUi(() =>
                    {
                        _btnConnect.Enabled = !ok;
                        _btnShot.Enabled = ok;
                    });
                }
                catch (Exception ex)
                {
                    SafeHint("连接异常: " + ex.Message, Color.Firebrick);
                    SafeUi(() => { _btnConnect.Enabled = true; });
                }
            });
        }

        /// <summary>
        /// 预览帧回调。CameraManager 交出图像所有权，本窗体负责释放。
        /// </summary>
        private void OnPreview(Image img)
        {
            if (img == null) return;

            if (_view.IsDisposed || IsDisposed)
            {
                SafeDispose(img);
                return;
            }

            if (_view.InvokeRequired)
            {
                try { _view.BeginInvoke(new Action<Image>(OnPreview), img); }
                catch { SafeDispose(img); }
                return;
            }

            // UI 线程：接管图像所有权，释放被替换掉的旧帧
            var prev = _view.Image;
            _view.Image = img;
            if (prev != null) SafeDispose(prev);
        }

        private static void SafeDispose(Image img)
        {
            try { img.Dispose(); } catch { }
        }

        private void SafeHint(string text, Color color)
        {
            if (IsDisposed) return;
            try { BeginInvoke(new Action(() => SetHint(text, color))); } catch { }
        }

        /// <summary>
        /// 线程安全的 UI 更新：窗体已关闭/释放时静默忽略，避免后台线程访问已释放控件。
        /// </summary>
        private void SafeUi(Action action)
        {
            if (IsDisposed || _closing) return;
            try { BeginInvoke(action); } catch { }
        }

        private void SetHint(string text, Color color)
        {
            _lbHint.Text = text;
            _lbHint.ForeColor = color;
        }

        /// <summary>拍摄一张并做角点检测；成功收录返回 true。</summary>
        private void ShootAndAccept()
        {
            if (_busy) return;
            _busy = true;
            _btnShot.Enabled = false;

            int cellsX = (int)_nudX.Value, cellsY = (int)_nudY.Value;
            double sq = (double)_nudSq.Value;

            SetHint("正在拍照与检测角点（约 1~3 秒）...", Color.DimGray);

            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    // 单张拍照 → JPEG 路径
                    var mgr = _mgr;
                    if (mgr == null) { _busy = false; return; }
                    string path = mgr.GrabSingle();
                    if (path == null)
                    {
                        SafeHint("拍照失败：请检查相机连接后重试。", Color.Firebrick);
                        SafeUi(() => _btnShot.Enabled = true);
                        _busy = false;
                        return;
                    }

                    // 解码为 BGR8 + 棋盘格检测
                    List<List<double[]>> grid;
                    int phase;
                    int w, h;
                    string err;
                    bool ok = DetectBoard(path, cellsX, cellsY, out grid, out phase, out w, out h, out err);

                    if (!ok)
                    {
                        TryDelete(path);
                        SafeHint("该张未收录: " + err + "（调整板位/对焦后直接重拍）", Color.Firebrick);
                        SafeUi(() => _btnShot.Enabled = true);
                        _busy = false;
                        return;
                    }

                    TryDelete(path);
                    lock (_grids)
                    {
                        if (_imgW == 0) { _imgW = w; _imgH = h; }
                        _grids.Add(grid);
                        _phases.Add(phase);
                    }

                    int n = _grids.Count;
                    SafeUi(() =>
                    {
                        _lbCount.Text = "已收录 " + n + " / " + _targetCount + " 张";
                        _lbCount.ForeColor = n >= _targetCount ? Color.Green : Color.FromArgb(30, 56, 77);
                        if (n >= _targetCount)
                        {
                            SetHint("已采满 " + n + " 张！可继续补充姿态，或点『③ 完成，去标定』。", Color.Green);
                            _btnDone.Enabled = true;
                            _btnDone.BackColor = Color.FromArgb(190, 96, 28);
                        }
                        else
                        {
                            SetHint("第 " + n + " 张收录成功。请把板换到新的朝向/距离再拍。", Color.Green);
                        }
                        _btnShot.Enabled = true;
                    });
                    _busy = false;
                }
                catch (Exception ex)
                {
                    SafeHint("采集异常: " + ex.Message, Color.Firebrick);
                    SafeUi(() => _btnShot.Enabled = true);
                    _busy = false;
                }
            });
        }

        private static void TryDelete(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }

        /// <summary>JPEG → 紧凑 BGR8 → ChessboardDetector 角点网格。</summary>
        private bool DetectBoard(string jpegPath, int cellsX, int cellsY,
                                 out List<List<double[]>> grid, out int phase,
                                 out int width, out int height, out string error)
        {
            grid = null; phase = -1; width = 0; height = 0; error = null;
            try
            {
                using (var img = Image.FromFile(jpegPath))
                using (var bmp = new Bitmap(img))
                {
                    var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
                    var data = bmp.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                                            System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                    byte[] compact;
                    int rowBytes;
                    try
                    {
                        int stride = data.Stride;
                        rowBytes = bmp.Width * 3;
                        var raw = new byte[stride * bmp.Height];
                        System.Runtime.InteropServices.Marshal.Copy(data.Scan0, raw, 0, raw.Length);
                        compact = new byte[rowBytes * bmp.Height];
                        for (int y = 0; y < bmp.Height; y++)
                            Array.Copy(raw, y * stride, compact, y * rowBytes, rowBytes);
                    }
                    finally { bmp.UnlockBits(data); }

                    var det = new ChessboardDetector
                    {
                        ExpectedCols = cellsX - 1,
                        ExpectedRows = cellsY - 1
                    };
                    var d = det.DetectBgr(compact, bmp.Width, bmp.Height);
                    width = bmp.Width; height = bmp.Height;

                    if (!d.Ok || d.Grid == null || d.Grid.Count == 0)
                    {
                        error = string.IsNullOrEmpty(d.Message)
                            ? "未检出完整棋盘格角点（板需完整在视场内、对焦清晰）"
                            : d.Message;
                        return false;
                    }
                    grid = d.Grid;
                    phase = d.BoardPhase;
                    return true;
                }
            }
            catch (Exception ex)
            {
                error = "图像处理失败: " + ex.Message;
                return false;
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            _closing = true;

            try
            {
                if (_mgr != null) { _mgr.OnPreviewImage -= OnPreview; _mgr.StopPreview(); _mgr.Dispose(); _mgr = null; }
            }
            catch { }

            // 释放当前显示的帧，避免 GDI 句柄泄漏
            try
            {
                var img = _view.Image;
                _view.Image = null;
                if (img != null) img.Dispose();
            }
            catch { }

            base.OnFormClosing(e);
        }
    }
}
