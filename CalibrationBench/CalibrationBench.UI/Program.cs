using System;
using System.Windows.Forms;
using dsat.Camera;

namespace CalibrationBench.UI
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 兜底保证子进程不残留（demo_jpeg_app / demo_h264_app / ffmpeg）
            Application.ApplicationExit += (s, e) => ChildProcessGuard.Shutdown();

            Application.Run(new MainForm());
        }
    }
}
