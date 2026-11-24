using System;
using System.IO;
using System.Text;

namespace dsat.Camera
{
    /// <summary>
    /// 相机控制（参数下发 / 触发 / 取图）操作日志。
    /// 写入「相机保存目录\log」下的 Camera_ControlLog_&lt;时间戳&gt;.txt，
    /// 记录每次请求的方法、URL、JSON 报文、耗时与结果，便于排查「参数没生效」的问题。
    /// 日志失败不影响主流程。
    /// </summary>
    public static class CameraControlLog
    {
        private static readonly object Lock = new object();
        private static StreamWriter _writer;
        private static string _logPath;
        private static string _logDirectory;

        /// <summary>当前日志文件路径（尚未初始化时为 null）。</summary>
        public static string LogPath
        {
            get { return _logPath; }
        }

        /// <summary>
        /// 指定日志目录。传入 null 时使用默认目录（&lt;相机保存目录&gt;\log）。
        /// </summary>
        public static void SetLogDirectory(string directory)
        {
            lock (Lock)
            {
                if (!string.IsNullOrEmpty(directory))
                {
                    _logDirectory = directory;
                }
            }
        }

        /// <summary>写入一条请求日志。</summary>
        /// <param name="method">HTTP 方法（GET / POST）。</param>
        /// <param name="url">完整 URL。</param>
        /// <param name="body">请求报文（GET 为 null）。</param>
        /// <param name="responseBody">相机返回报文。</param>
        /// <param name="elapsedMs">耗时（毫秒）。</param>
        /// <param name="error">失败原因，成功为 null。</param>
        public static void Log(string method, string url, string body, string responseBody, long elapsedMs, string error)
        {
            bool ok = string.IsNullOrEmpty(error);
            string line = string.Format(
                "[{0}] {1} {2} | {3} | body={4} | resp={5} | {6}ms | {7}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                method,
                url,
                ok ? "OK" : "FAIL",
                body ?? "-",
                string.IsNullOrEmpty(responseBody) ? "-" : responseBody.Replace("\r", " ").Replace("\n", " "),
                elapsedMs,
                ok ? "成功" : error);

            lock (Lock)
            {
                try
                {
                    EnsureWriter();
                    if (_writer != null)
                    {
                        _writer.WriteLine(line);
                        _writer.Flush();
                    }
                }
                catch
                {
                    // 日志失败不能影响参数下发
                }
            }
        }

        /// <summary>写入一条纯文本日志（不涉及 HTTP 细节）。</summary>
        public static void LogText(string message)
        {
            string line = string.Format(
                "[{0}] {1}",
                DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"),
                message);

            lock (Lock)
            {
                try
                {
                    EnsureWriter();
                    if (_writer != null)
                    {
                        _writer.WriteLine(line);
                        _writer.Flush();
                    }
                }
                catch
                {
                }
            }
        }

        /// <summary>获取（并创建）日志目录。</summary>
        private static string ResolveLogDirectory()
        {
            if (!string.IsNullOrEmpty(_logDirectory))
            {
                return _logDirectory;
            }

            string root = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Wit", "dsat");
            return Path.Combine(root, "camera_captures", "log");
        }

        private static void EnsureWriter()
        {
            if (_writer != null)
                return;

            string dir = ResolveLogDirectory();
            if (!Directory.Exists(dir))
                Directory.CreateDirectory(dir);

            string fileName = "Camera_ControlLog_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
            _logPath = Path.Combine(dir, fileName);

            _writer = new StreamWriter(_logPath, false, Encoding.UTF8);
            _writer.AutoFlush = true;
            _writer.WriteLine("# Camera Control Log");
            _writer.WriteLine("# Start: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
            _writer.WriteLine("# ============================================");
        }
    }
}
