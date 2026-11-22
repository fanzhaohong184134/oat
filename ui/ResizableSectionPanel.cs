using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace dsat.Ui
{
    /// <summary>
    /// 纵向分区面板：多个区块自上而下排列，区块之间有可用鼠标拖拽的分隔条。
    /// 各区块高度既可由外部按内容自适应设置，也可由用户拖拽调整。
    /// </summary>
    public sealed class ResizableSectionPanel : Panel
    {
        /// <summary>分隔条厚度（像素）。</summary>
        public const int SplitterThickness = 6;

        private readonly List<Control> _sections = new List<Control>();
        private readonly List<SplitterBar> _bars = new List<SplitterBar>();
        private int[] _heights = new int[0];

        public ResizableSectionPanel()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint
                | ControlStyles.OptimizedDoubleBuffer
                | ControlStyles.ResizeRedraw, true);
            Dock = DockStyle.Top;
            AutoScroll = true;
        }

        /// <summary>用户拖拽分隔条调整了高度时触发。</summary>
        public event EventHandler UserAdjusted;

        public int SectionCount { get { return _sections.Count; } }

        public Control GetSection(int index) { return _sections[index]; }

        public void AddSection(Control section)
        {
            if (section == null) throw new ArgumentNullException("section");

            _sections.Add(section);
            section.Dock = DockStyle.None;
            Controls.Add(section);

            if (_sections.Count > 1)
            {
                var bar = new SplitterBar(this, _sections.Count - 2);
                _bars.Add(bar);
                Controls.Add(bar);
                bar.BringToFront();
            }
        }

        /// <summary>设置各区块高度（绝对像素）。</summary>
        public void SetHeights(int[] heights)
        {
            _heights = heights ?? new int[0];
            Height = GetTotalHeight();
            PerformSectionLayout();
        }

        /// <summary>读取各区块当前高度。</summary>
        public int[] GetHeights()
        {
            return (int[])_heights.Clone();
        }

        /// <summary>含分隔条在内的总高度。</summary>
        public int GetTotalHeight()
        {
            int total = 0;
            for (int i = 0; i < _heights.Length; i++) total += _heights[i];
            return total + Math.Max(0, _bars.Count) * SplitterThickness;
        }

        internal void RaiseUserAdjusted()
        {
            EventHandler handler = UserAdjusted;
            if (handler != null) handler(this, EventArgs.Empty);
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            PerformSectionLayout();
        }

        private void PerformSectionLayout()
        {
            int y = 0;
            for (int i = 0; i < _sections.Count; i++)
            {
                int h = i < _heights.Length ? _heights[i] : 0;
                if (h < 0) h = 0;

                Control section = _sections[i];
                section.MinimumSize = new Size(0, 0);
                section.MaximumSize = new Size(0, 0);
                section.SetBounds(0, y, ClientSize.Width, h);
                y += h;

                if (i < _bars.Count)
                {
                    // 分隔条位于第 i 与第 i+1 个区块之间
                    _bars[i].SetBounds(0, y, ClientSize.Width, SplitterThickness);
                    _bars[i].BringToFront();
                    y += SplitterThickness;
                }
            }
        }

        /// <summary>区块之间的拖拽分隔条。</summary>
        private sealed class SplitterBar : Control
        {
            private readonly ResizableSectionPanel _owner;
            private readonly int _index;
            private bool _dragging;
            private int _dragStartY;
            private int _startTop;
            private int _startBottom;

            public SplitterBar(ResizableSectionPanel owner, int index)
            {
                _owner = owner;
                _index = index;
                SetStyle(ControlStyles.AllPaintingInWmPaint
                    | ControlStyles.OptimizedDoubleBuffer
                    | ControlStyles.UserPaint
                    | ControlStyles.ResizeRedraw, true);
                Cursor = Cursors.SizeNS;
                TabStop = false;
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) return;

                int[] heights = _owner.GetHeights();
                if (_index + 1 >= heights.Length) return;

                _dragStartY = e.Y;
                _startTop = heights[_index];
                _startBottom = heights[_index + 1];
                _dragging = true;
                Capture = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!_dragging) return;

                const int minHeight = 40;
                int delta = e.Y - _dragStartY;

                int newTop = _startTop + delta;
                if (newTop < minHeight) newTop = minHeight;

                int newBottom = _startBottom - delta;
                if (newBottom < minHeight)
                {
                    newBottom = minHeight;
                    newTop = _startTop + _startBottom - minHeight;
                    if (newTop < minHeight) newTop = minHeight;
                }

                int[] heights = _owner.GetHeights();
                heights[_index] = newTop;
                heights[_index + 1] = newBottom;
                _owner.SetHeights(heights);
                _owner.RaiseUserAdjusted();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                _dragging = false;
                Capture = false;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                e.Graphics.Clear(Parent != null ? Parent.BackColor : BackColor);
                using (Pen pen = new Pen(Color.FromArgb(150, 165, 178)))
                {
                    int cx = Width / 2;
                    int cy = Height / 2;
                    e.Graphics.DrawLine(pen, cx - 14, cy, cx + 14, cy);
                    e.Graphics.DrawLine(pen, cx - 14, cy + 2, cx + 14, cy + 2);
                }
            }
        }
    }
}
