using System;
using System.Windows.Forms;
using dsat.Camera;

namespace dsat
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ApplicationExit += (s, e) => ChildProcessGuard.Shutdown();
            Application.Run(new Form1());
        }
    }
}
