using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;

namespace dsat.Camera
{
    /// <summary>
    /// 子进程守护：把所有由本程序拉起的外部进程（demo_jpeg_app / demo_h264_app / ffmpeg）
    /// 登记到 Windows Job Object，并在进程退出时兜底终止仍存活的子进程。
    ///
    /// 背景：这些相机/转码工具是第三方 exe，若主程序异常退出或 Kill 不彻底，
    /// 会在任务管理器里留下孤儿进程（"多次打开后退出有残留"）。
    /// Job Object 配合 JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE 可保证：
    /// 持有 Job 句柄的进程一旦结束，其下所有子进程被系统内核直接终止。
    /// </summary>
    public static class ChildProcessGuard
    {
        private const int JobObjectExtendedLimitInformation = 9;
        private const uint JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE = 0x00002000;

        [StructLayout(LayoutKind.Sequential)]
        private struct IO_COUNTERS
        {
            public ulong ReadOperationCount;
            public ulong WriteOperationCount;
            public ulong OtherOperationCount;
            public ulong ReadTransferCount;
            public ulong WriteTransferCount;
            public ulong OtherTransferCount;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_BASIC_LIMIT_INFORMATION
        {
            public long PerProcessUserTimeLimit;
            public long PerJobUserTimeLimit;
            public uint LimitFlags;
            // 以下为指针宽度字段（x64 下是 8 字节），必须用 UIntPtr，
            // 否则结构体大小不对，SetInformationJobObject 会返回 ERROR_BAD_LENGTH(24)，
            // 导致 KILL_ON_JOB_CLOSE 根本没生效。
            public UIntPtr MinimumWorkingSetSize;
            public UIntPtr MaximumWorkingSetSize;
            public uint ActiveProcessLimit;
            public UIntPtr Affinity;
            public uint PriorityClass;
            public uint SchedulingClass;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION
        {
            public JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation;
            public IO_COUNTERS IoInfo;
            public UIntPtr ProcessMemoryLimit;
            public UIntPtr JobMemoryLimit;
            public UIntPtr PeakProcessMemoryUsed;
            public UIntPtr PeakJobMemoryUsed;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr CreateJobObject(IntPtr lpJobAttributes, string lpName);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetInformationJobObject(IntPtr hJob, int JobObjectInformationClass,
            IntPtr lpJobObjectInformation, uint cbJobObjectInformationLength);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AssignProcessToJobObject(IntPtr hJob, IntPtr hProcess);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool CloseHandle(IntPtr hObject);

        private static readonly object _lock = new object();
        private static IntPtr _jobHandle = IntPtr.Zero;
        private static bool _jobUnavailable;

        // 已在 Job Object 内但仍需显式登记的进程（用于退出时逐个 Kill 兜底）
        private static readonly List<Process> _tracked = new List<Process>();

        /// <summary>
        /// 启动一个子进程并登记到守护列表。
        /// </summary>
        public static Process Start(ProcessStartInfo psi)
        {
            Process p = Process.Start(psi);
            if (p != null)
            {
                Register(p);
            }
            return p;
        }

        /// <summary>
        /// 把已启动的进程登记到守护列表。
        /// </summary>
        public static void Register(Process process)
        {
            if (process == null) return;

            try
            {
                AssignToJob(process);
            }
            catch { }

            lock (_lock)
            {
                _tracked.Add(process);
            }
        }

        /// <summary>
        /// 主动解除登记（进程已被正常终止后调用，避免列表无限增长）。
        /// </summary>
        public static void Unregister(Process process)
        {
            if (process == null) return;
            lock (_lock)
            {
                _tracked.Remove(process);
            }
        }

        private static void AssignToJob(Process process)
        {
            lock (_lock)
            {
                if (_jobUnavailable) return;

                if (_jobHandle == IntPtr.Zero)
                {
                    _jobHandle = CreateJobObject(IntPtr.Zero, null);
                    if (_jobHandle == IntPtr.Zero)
                    {
                        _jobUnavailable = true;
                        return;
                    }

                    var info = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION();
                    info.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
                    int len = Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION));
                    IntPtr p = Marshal.AllocHGlobal(len);
                    try
                    {
                        Marshal.StructureToPtr(info, p, false);
                        if (!SetInformationJobObject(_jobHandle, JobObjectExtendedLimitInformation, p, (uint)len))
                        {
                            int err = Marshal.GetLastWin32Error();
                            Debug.WriteLine("[ChildProcessGuard] SetInformationJobObject 失败, err=" + err +
                                           "（子进程将无法被内核兜底终止）");
                            _jobUnavailable = true;
                            return;
                        }
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(p);
                    }
                }

                try
                {
                    AssignProcessToJobObject(_jobHandle, process.Handle);
                }
                catch
                {
                    // 进程可能已退出，或当前进程本身已在 Job 中（部分环境不允许嵌套）——忽略
                }
            }
        }

        /// <summary>
        /// 终止所有仍存活的被守护子进程。在主窗体关闭时调用。
        /// </summary>
        public static void KillAll()
        {
            List<Process> snapshot;
            lock (_lock)
            {
                snapshot = new List<Process>(_tracked);
                _tracked.Clear();
            }

            foreach (Process p in snapshot)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        p.Kill();
                        p.WaitForExit(2000);
                    }
                }
                catch { }
                finally
                {
                    try { p.Dispose(); } catch { }
                }
            }
        }

        /// <summary>
        /// 关闭 Job 句柄。配合 JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE，
        /// 句柄关闭时内核会终止 Job 内所有存活进程。
        /// </summary>
        public static void Shutdown()
        {
            KillAll();

            lock (_lock)
            {
                if (_jobHandle != IntPtr.Zero)
                {
                    try { CloseHandle(_jobHandle); } catch { }
                    _jobHandle = IntPtr.Zero;
                }
            }
        }
    }
}
