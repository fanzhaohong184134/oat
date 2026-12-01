using System;
using dsat_cal.Shared.Engine;

namespace dsat_cal.Engine
{
    /// <summary>
    /// 薄壳入口：核心逻辑在 dsat_cal.Shared.Engine.Program，此处仅做进程入口转发。
    /// 用法: dsat_cal.Engine.exe --step 0A|0B|0C|0D --input in.json --output out.json ...
    /// </summary>
    public static class Program
    {
        public static int Main(string[] args)
        {
            return dsat_cal.Shared.Engine.Program.Main(args);
        }
    }
}
