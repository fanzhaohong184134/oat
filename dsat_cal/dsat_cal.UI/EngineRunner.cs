using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace dsat_cal.UI
{
    /// <summary>通过启动无界面引擎 exe 执行校准，完全解耦(仅进程调用)。</summary>
    public sealed class EngineRunner
    {
        public string EnginePath { get; set; }

        /// <summary>约束指标文件路径(§6.2)；非空时所有引擎调用带 --thresholds(含 REPORT——报告判据列需显示实际阈值)。</summary>
        public string ThresholdsPath { get; set; }

        public EngineRunner(string enginePath) { EnginePath = enginePath; }

        // 跟踪引擎子进程：UI 退出时 KillAll() 强杀，避免子进程残留锁住安装目录文件(卸载失败根因)
        private static readonly System.Collections.Generic.List<System.Diagnostics.Process> _children =
            new System.Collections.Generic.List<System.Diagnostics.Process>();

        /// <summary>UI 退出时强杀所有引擎子进程(遗留子进程会锁住安装目录文件，导致卸载失败)。</summary>
        public static void KillAll()
        {
            foreach (var p in _children)
            {
                try { if (!p.HasExited) p.Kill(); } catch { }
            }
            _children.Clear();
        }

        public sealed class RunResult
        {
            public int ExitCode;
            public string StdOut;
            public string StdErr;
            public bool Passed { get { return ExitCode == 0; } }
            public bool Executed { get { return ExitCode == 0 || ExitCode == 2; } }
        }

        public RunResult Run(string step, string inputPath, string outputPath,
                             string configPath, string deviceRoot, string deviceId)
        {
            return Run(step, inputPath, outputPath, configPath, deviceRoot, deviceId, null);
        }

        public RunResult Run(string step, string inputPath, string outputPath,
                             string configPath, string deviceRoot, string deviceId, string reportPath)
        {
            return RunCore(step, inputPath, outputPath, configPath, deviceRoot, deviceId, reportPath, false);
        }

        /// <summary>
        /// T4 结果确认流程第一步：执行 0A/0B/0C 但不写 config(--no-config)。
        /// 用户在界面确认结果后，用 ApplyConfig 把已归档输出回填 config。
        /// </summary>
        public RunResult RunNoConfig(string step, string inputPath, string outputPath,
                                     string deviceRoot, string deviceId)
        {
            return RunCore(step, inputPath, outputPath, null, deviceRoot, deviceId, null, true);
        }

        /// <summary>
        /// T4 结果确认流程第二步：把 0A/0B/0C 的(归档)输出 JSON 回填 calibration_config.json。
        /// 引擎侧 Passed=false 时拒绝写入(退出码 2)。
        /// inputJsonPath：0C 原始输入 JSON 路径(供引擎回读 α_board/D，与输出不同目录时必须传)。
        /// </summary>
        public RunResult ApplyConfig(string stepOutputJsonPath, string configPath, string deviceId, string inputJsonPath = null)
        {
            if (!File.Exists(EnginePath))
                throw new FileNotFoundException("未找到校准引擎: " + EnginePath);

            var sb = new StringBuilder();
            sb.Append("--step APPLY_CONFIG");
            sb.Append(" --input ").Append(Q(stepOutputJsonPath));
            if (!string.IsNullOrEmpty(inputJsonPath)) sb.Append(" --input-json ").Append(Q(inputJsonPath));
            if (!string.IsNullOrEmpty(configPath)) sb.Append(" --config ").Append(Q(configPath));
            if (!string.IsNullOrEmpty(deviceId)) sb.Append(" --device-id ").Append(Q(deviceId));

            var psi = new ProcessStartInfo
            {
                FileName = EnginePath,
                Arguments = sb.ToString(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                _children.Add(p);
                string so = p.StandardOutput.ReadToEnd();
                string se = p.StandardError.ReadToEnd();
                p.WaitForExit();
                return new RunResult { ExitCode = p.ExitCode, StdOut = so, StdErr = se };
            }
        }

        private RunResult RunCore(string step, string inputPath, string outputPath,
                                  string configPath, string deviceRoot, string deviceId,
                                  string reportPath, bool noConfig)
        {
            if (!File.Exists(EnginePath))
                throw new FileNotFoundException("未找到校准引擎: " + EnginePath);

            var sb = new StringBuilder();
            sb.Append("--step ").Append(step);
            sb.Append(" --input ").Append(Q(inputPath));
            sb.Append(" --output ").Append(Q(outputPath));
            if (!string.IsNullOrEmpty(configPath)) sb.Append(" --config ").Append(Q(configPath));
            if (!string.IsNullOrEmpty(deviceRoot)) sb.Append(" --device-root ").Append(Q(deviceRoot));
            if (!string.IsNullOrEmpty(deviceId)) sb.Append(" --device-id ").Append(Q(deviceId));
            if (!string.IsNullOrEmpty(reportPath)) sb.Append(" --report ").Append(Q(reportPath));
            if (!string.IsNullOrEmpty(ThresholdsPath)) sb.Append(" --thresholds ").Append(Q(ThresholdsPath)); // §6.2
            if (noConfig) sb.Append(" --no-config true");

            var psi = new ProcessStartInfo
            {
                FileName = EnginePath,
                Arguments = sb.ToString(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                _children.Add(p);
                string so = p.StandardOutput.ReadToEnd();
                string se = p.StandardError.ReadToEnd();
                p.WaitForExit();
                return new RunResult { ExitCode = p.ExitCode, StdOut = so, StdErr = se };
            }
        }

        /// <summary>
        /// REPORT 步骤：仅生成出厂校准报告(不重算 0D)。
        /// inputPath 指向 0D 输出 JSON；报告路径由引擎决定(写入 device_info/&lt;id&gt;/factory_verification/output)。
        /// </summary>
        public RunResult RunReport(string zeroDOutputPath, string configPath, string deviceRoot, string deviceId, string reportPath = null)
        {
            if (!File.Exists(EnginePath))
                throw new FileNotFoundException("未找到校准引擎: " + EnginePath);

            var sb = new StringBuilder();
            sb.Append("--step REPORT");
            sb.Append(" --input ").Append(Q(zeroDOutputPath));
            if (!string.IsNullOrEmpty(configPath)) sb.Append(" --config ").Append(Q(configPath));
            // 模拟源：不传 device-root(引擎跳过 device_info 归档)，报告落 reportPath
            if (!string.IsNullOrEmpty(deviceRoot)) sb.Append(" --device-root ").Append(Q(deviceRoot));
            if (!string.IsNullOrEmpty(deviceId)) sb.Append(" --device-id ").Append(Q(deviceId));
            if (!string.IsNullOrEmpty(reportPath)) sb.Append(" --report ").Append(Q(reportPath));
            if (!string.IsNullOrEmpty(ThresholdsPath)) sb.Append(" --thresholds ").Append(Q(ThresholdsPath)); // §6.2：报告判据列需显示实际阈值

            var psi = new ProcessStartInfo
            {
                FileName = EnginePath,
                Arguments = sb.ToString(),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                _children.Add(p);
                string so = p.StandardOutput.ReadToEnd();
                string se = p.StandardError.ReadToEnd();
                p.WaitForExit();
                return new RunResult { ExitCode = p.ExitCode, StdOut = so, StdErr = se };
            }
        }

        private static string Q(string s) { return "\"" + s + "\""; }
    }
}
