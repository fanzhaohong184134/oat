using System;
using System.Windows.Forms;

namespace dsat_adj
{
    static class Program
    {
        [STAThread]
        static void Main()
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new AdjMainForm());
        }
    }
}
