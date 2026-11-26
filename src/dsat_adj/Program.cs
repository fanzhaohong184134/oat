using System;
using System.Windows.Forms;
using dsat.Camera;

namespace dsat_adj
{
    static class Program
    {
        /// <summary>
        /// 应用程序的主入口点。
        /// </summary>
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // 窗体关闭时已做资源释放；这里兜底保证子进程不残留
            Application.ApplicationExit += (s, e) => ChildProcessGuard.Shutdown();

            Application.Run(new AdjMainForm());
        }
    }
}
