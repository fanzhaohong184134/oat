using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace dsat.Camera
{
    /// <summary>
    /// 相机管理器 - 通过demo_jpeg_app.exe控制相机拍照
    /// 命令行格式: demo_jpeg_app.exe -i ip -d interval -f prefix [-n count]
    /// </summary>
    public class CameraManager : IDisposable
    {
        public delegate void CaptureLogHandler(CameraLogRecord record);
        public event CaptureLogHandler OnCaptureLog;

        public delegate void PreviewImageHandler(Image image);
        public event PreviewImageHandler OnPreviewImage;

        public delegate void StatusChangedHandler(string status);
        public event StatusChangedHandler OnStatusChanged;

        private Process _captureProcess;
        private bool _isCapturing;
        private int _captureCount;
        private string _cameraIp = "192.168.0.38";
        private int _interval = 5;
        private string _baseFileName = "photo";
        private string _saveDirectory;
        private bool _stopRequested;
        private CameraSamplingLogger _csvLogger;
        private DateTime _captureStartTime;
        private FileSystemWatcher _fileWatcher;
        private readonly HashSet<string> _processedFiles = new HashSet<string>();
        private readonly object _processedFilesLock = new object();
        private StreamWriter _textLogWriter;
        private readonly object _textLogLock = new object();

        // 预览相关成员
        private Process _previewProcess;
        private Process _ffmpegProcess;
        private string _previewOutputDir;
        private volatile bool _isPreviewRunning;
        private int _previewFrameCount;
        private Thread _ffmpegStarterThread;
        private Thread _pipeThread;

        public bool IsCapturing => _isCapturing;
        public int CaptureCount => _captureCount;

        /// <summary>构建指纹（部署验证用：相机日志首行会显示）。</summary>
        public const string BuildStamp = "sizestable1";

        public string CameraIp
        {
            get => _cameraIp;
            set => _cameraIp = value;
        }

        public int Interval
        {
            get => _interval;
            set { if (value > 0) _interval = value; }
        }

        public string BaseFileName
        {
            get => _baseFileName;
            set => _baseFileName = value;
        }

        public string SaveDirectory
        {
            get => _saveDirectory;
            set
            {
                if (string.IsNullOrWhiteSpace(value))
                {
                    // 清空=回到默认：新建一个时间戳会话目录
                    SessionDirectory = CreateSensorSessionFolder();
                    _saveDirectory = Path.Combine(SessionDirectory, "camera");
                }
                else
                {
                    // 在用户指定的根目录下自动创建时间戳会话目录
                    string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
                    SessionDirectory = Path.Combine(value, stamp);
                    Directory.CreateDirectory(Path.Combine(SessionDirectory, "camera"));
                    Directory.CreateDirectory(Path.Combine(SessionDirectory, "imu"));
                    _saveDirectory = Path.Combine(SessionDirectory, "camera");
                }
            }
        }

        /// <summary>记录根目录：sensor_records（时间戳会话目录在其下自动生成）。</summary>
        public string SensorRecordsRoot => Path.Combine(GetDefaultRuntimeRootDirectory(), "sensor_records");

        /// <summary>会话目录：sensor_records\{yyyyMMddHHmmss}（内含 camera / imu 两个子目录）。</summary>
        public string SessionDirectory { get; private set; }

        public string CsvLogPath
        {
            get { return _csvLogger != null ? _csvLogger.CurrentLogPath : null; }
        }

        public string TextLogPath { get; private set; }

        public CameraManager()
        {
            SessionDirectory = CreateSensorSessionFolder();
            _saveDirectory = Path.Combine(SessionDirectory, "camera");
        }

        private static string GetDefaultRuntimeRootDirectory()
        {
            string baseDirectory = AppDomain.CurrentDomain.BaseDirectory;
            if (CanWriteToDirectory(baseDirectory))
                return baseDirectory;

            string localAppData = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Wit",
                "dsat");
            if (CanWriteToDirectory(localAppData))
                return localAppData;

            string tempRoot = Path.Combine(Path.GetTempPath(), "Wit", "dsat");
            if (CanWriteToDirectory(tempRoot))
                return tempRoot;

            return baseDirectory;
        }

        /// <summary>
        /// 创建会话目录：sensor_records\{yyyyMMddHHmmss}（年月日时分秒），并预建 camera / imu 两个子目录。
        /// 相机记录写入 camera，IMU 记录由采样器写入 imu。
        /// </summary>
        public static string CreateSensorSessionFolder()
        {
            string root = Path.Combine(GetDefaultRuntimeRootDirectory(), "sensor_records");
            string stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            string session = Path.Combine(root, stamp);
            Directory.CreateDirectory(Path.Combine(session, "camera"));
            Directory.CreateDirectory(Path.Combine(session, "imu"));
            return session;
        }

        private static string GetDefaultCameraSaveDirectory()
        {
            // 保存目录：sensor_records\{时间戳会话}\camera（IMU 记录放同级 imu 子目录）
            return Path.Combine(CreateSensorSessionFolder(), "camera");
        }

        private static bool CanWriteToDirectory(string directory)
        {
            if (string.IsNullOrWhiteSpace(directory))
                return false;

            try
            {
                Directory.CreateDirectory(directory);
                string probe = Path.Combine(directory, ".write_test_" + Guid.NewGuid().ToString("N") + ".tmp");
                using (FileStream stream = File.Create(probe, 1, FileOptions.DeleteOnClose))
                {
                    // Probe file is deleted automatically on close.
                }
                return true;
            }
            catch
            {
                return false;
            }
        }

        private bool EnsureWritableSaveDirectory()
        {
            string current = _saveDirectory;
            if (CanWriteToDirectory(current))
                return true;

            // 回退到同一会话的 camera 目录（会话目录不可写则新建会话）
            string fallback = SessionDirectory != null
                ? Path.Combine(SessionDirectory, "camera")
                : GetDefaultCameraSaveDirectory();
            if (string.Equals(current, fallback, StringComparison.OrdinalIgnoreCase))
                return false;

            if (!CanWriteToDirectory(fallback))
                return false;

            _saveDirectory = fallback;
            OnStatusChanged?.Invoke("保存目录不可写，已自动切换到: " + _saveDirectory);
            return true;
        }

        /// <summary>
        /// 获取demo_jpeg_app.exe的路径
        /// 优先查找输出目录（由PostBuildEvent复制），其次查找camera子目录
        /// </summary>
        private string GetExePath()
        {
            // 1. 优先查找exe所在目录（由PostBuildEvent复制到输出目录）
            string appDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "demo_jpeg_app.exe");
            if (File.Exists(appDir))
                return appDir;

            // 2. 查找camera子目录（源码编译输出）
            string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "camera", "dlls", "x64", "Release", "demo_jpeg_app.exe");
            if (File.Exists(localPath))
                return localPath;

            return appDir;
        }

        /// <summary>
        /// 测试相机连接 - 拍一张照片验证
        /// 命令: demo_jpeg_app.exe -i {ip} -n 1 -d 1
        /// </summary>
        public bool TestConnection()
        {
            try
            {
                string exePath = GetExePath();
                if (!File.Exists(exePath))
                {
                    OnStatusChanged?.Invoke("demo_jpeg_app.exe 未找到: " + exePath);
                    return false;
                }

                if (!EnsureWritableSaveDirectory())
                {
                    OnStatusChanged?.Invoke("保存目录不可写: " + _saveDirectory);
                    return false;
                }

                OnStatusChanged?.Invoke("正在连接相机 " + _cameraIp + "...");

                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = string.Format("-i {0} -n 1 -d 1", _cameraIp),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = _saveDirectory
                };

                using (Process proc = ChildProcessGuard.Start(psi))
                {
                    // 异步读取stdout，设置10秒超时
                    var readTask = proc.StandardOutput.ReadToEndAsync();
                    int timeoutMs = 10000;

                    if (!readTask.Wait(timeoutMs))
                    {
                        try { proc.Kill(); } catch { }
                        OnStatusChanged?.Invoke("连接超时，请检查IP地址和网络");
                        return false;
                    }

                    string output = readTask.Result;

                    if (output.Contains("Saved"))
                    {
                        // 解析拍照结果用于日志
                        Match m = Regex.Match(output, @"\[1\] Saved: (\S+) \((\d+) bytes\)");
                        if (m.Success)
                        {
                            string fileName = m.Groups[1].Value;
                            int bytes = int.Parse(m.Groups[2].Value);
                            string filePath = Path.Combine(_saveDirectory, fileName);

                            OnStatusChanged?.Invoke(string.Format("连接成功! 已拍摄测试照片: {0} ({1} bytes)", fileName, bytes));
                        }
                        else
                        {
                            OnStatusChanged?.Invoke("连接成功!");
                        }
                        return true;
                    }
                    else
                    {
                        OnStatusChanged?.Invoke("连接失败: " + output.Trim());
                        return false;
                    }
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged?.Invoke("连接异常: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 单张拍照：拍一帧并返回保存的文件路径(供标定等单帧场景使用)。
        /// 命令: demo_jpeg_app.exe -i {ip} -n 1 -d 1
        /// 失败返回 null(并通过 OnStatusChanged 给出原因)。
        /// </summary>
        public string GrabSingle()
        {
            try
            {
                string exePath = GetExePath();
                if (!File.Exists(exePath))
                {
                    OnStatusChanged?.Invoke("demo_jpeg_app.exe 未找到: " + exePath);
                    return null;
                }

                if (!EnsureWritableSaveDirectory())
                {
                    OnStatusChanged?.Invoke("保存目录不可写: " + _saveDirectory);
                    return null;
                }

                ProcessStartInfo psi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = string.Format("-i {0} -n 1 -d 1", _cameraIp),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = _saveDirectory
                };

                using (Process proc = ChildProcessGuard.Start(psi))
                {
                    var readTask = proc.StandardOutput.ReadToEndAsync();
                    if (!readTask.Wait(10000))
                    {
                        try { proc.Kill(); } catch { }
                        OnStatusChanged?.Invoke("单张拍照超时，请检查IP地址和网络");
                        return null;
                    }

                    string output = readTask.Result;
                    Match m = Regex.Match(output, @"\[1\] Saved: (\S+) \((\d+) bytes\)");
                    if (!m.Success)
                    {
                        OnStatusChanged?.Invoke("单张拍照失败: " + output.Trim());
                        return null;
                    }

                    string fileName = m.Groups[1].Value;
                    string filePath = Path.Combine(_saveDirectory, fileName);
                    if (!File.Exists(filePath))
                    {
                        OnStatusChanged?.Invoke("拍照文件未生成: " + filePath);
                        return null;
                    }
                    return filePath;
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged?.Invoke("单张拍照异常: " + ex.Message);
                return null;
            }
        }

        /// <summary>
        /// 开始连续拍照
        /// 命令: demo_jpeg_app.exe -i {ip} -d {interval} -f {prefix}
        /// 通过解析stdout实时获取拍照日志
        /// </summary>
        public bool StartCapture()
        {
            if (_isCapturing)
                return true;

            string exePath = GetExePath();
            if (!File.Exists(exePath))
            {
                OnStatusChanged?.Invoke("demo_jpeg_app.exe 未找到: " + exePath);
                return false;
            }

            if (!EnsureWritableSaveDirectory())
            {
                OnStatusChanged?.Invoke("保存目录不可写: " + _saveDirectory);
                return false;
            }

            _stopRequested = false;
            _isCapturing = true;
            _captureCount = 0;
            _captureStartTime = DateTime.Now;
            lock (_processedFilesLock) { _processedFiles.Clear(); }

            StartTextLog();

            // 启动CSV日志
            string logDir = Path.Combine(_saveDirectory, "record");
            _csvLogger = new CameraSamplingLogger();
            _csvLogger.StartRecording(logDir, _cameraIp);

            // 启动FileSystemWatcher监控新图片（主检测方式，不依赖stdout缓冲）
            StartFileWatcher();

            // 启动demo_jpeg_app.exe进程 (不限次数, 持续运行)
            // 命令: demo_jpeg_app.exe -i {ip} -d {interval} -f {prefix}
            ProcessStartInfo psi = new ProcessStartInfo
            {
                FileName = exePath,
                Arguments = string.Format("-i {0} -d {1} -f {2}", _cameraIp, _interval, _baseFileName),
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WorkingDirectory = _saveDirectory
            };

            try
            {
                _captureProcess = ChildProcessGuard.Start(psi);

                // 异步读取stdout（作为备用，当exe修复后也能工作）
                _captureProcess.OutputDataReceived += CaptureProcess_OutputDataReceived;
                _captureProcess.BeginOutputReadLine();

                // 异步读取stderr
                _captureProcess.ErrorDataReceived += CaptureProcess_ErrorDataReceived;
                _captureProcess.BeginErrorReadLine();

                // 监控进程退出
                _captureProcess.EnableRaisingEvents = true;
                _captureProcess.Exited += CaptureProcess_Exited;

                WriteTextLog(string.Format("启动拍照: IP={0}, 间隔={1}s, 前缀={2}", _cameraIp, _interval, _baseFileName));
                OnStatusChanged?.Invoke(string.Format("开始拍照: IP={0}, 间隔={1}s, 前缀={2} [构建:{3}]",
                    _cameraIp, _interval, _baseFileName, BuildStamp));
                return true;
            }
            catch (Exception ex)
            {
                _isCapturing = false;
                StopFileWatcher();
                StopProcess(ref _captureProcess);
                WriteTextLog("启动拍照失败: " + ex.Message);
                StopTextLog();
                OnStatusChanged?.Invoke("启动拍照失败: " + ex.Message);
                return false;
            }
        }

        /// <summary>
        /// 停止拍照
        /// </summary>
        public void StopCapture()
        {
            bool hasCaptureResources = _isCapturing
                || _captureProcess != null
                || _fileWatcher != null
                || (_csvLogger != null && _csvLogger.IsRecording)
                || _textLogWriter != null;

            if (!hasCaptureResources)
                return;

            _stopRequested = true;
            _isCapturing = false;

            StopFileWatcher();
            StopProcess(ref _captureProcess);

            string csvPath = null;
            if (_csvLogger != null && _csvLogger.IsRecording)
            {
                csvPath = _csvLogger.StopRecording();
            }

            WriteTextLog(string.Format("拍照停止，共拍摄 {0} 张。CSV: {1}", _captureCount, csvPath ?? "无"));
            StopTextLog();

            OnStatusChanged?.Invoke(string.Format("拍照停止，共拍摄 {0} 张。日志: {1}",
                _captureCount, csvPath ?? "无"));
        }

        /// <summary>
        /// 解析stdout输出 - 匹配 [count] Saved: filename (bytes)
        /// </summary>
        private void CaptureProcess_OutputDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data) || _stopRequested)
                return;

            string line = e.Data;
            WriteTextLog("STDOUT: " + line);

            // 匹配: [1] Saved: photo_1234567890.jpeg (52480 bytes)
            Match m = Regex.Match(line, @"\[(\d+)\] Saved: (\S+) \((\d+) bytes\)");
            if (m.Success)
            {
                string fileName = m.Groups[2].Value;

                // 去重：FileSystemWatcher可能已记录过此文件
                lock (_processedFilesLock)
                {
                    if (_processedFiles.Contains(fileName))
                        return;
                    _processedFiles.Add(fileName);
                }

                int captureNo = int.Parse(m.Groups[1].Value);
                int fileSize = int.Parse(m.Groups[3].Value);
                string filePath = Path.Combine(_saveDirectory, fileName);
                DateTime now = DateTime.Now;

                _captureCount = captureNo;

                CameraLogRecord record = new CameraLogRecord
                {
                    CaptureNo = captureNo,
                    Timestamp = now,
                    ElapsedMs = (now - _captureStartTime).TotalMilliseconds,
                    FileName = fileName,
                    FilePath = filePath,
                    FileSize = fileSize,
                    Success = true
                };

                // 写入CSV
                if (_csvLogger != null && _csvLogger.IsRecording)
                {
                    _csvLogger.WriteRecord(record);
                }

                // 加载预览图
                try
                {
                    if (File.Exists(filePath))
                    {
                        byte[] imgBytes = File.ReadAllBytes(filePath);
                        using (MemoryStream ms = new MemoryStream(imgBytes))
                        using (Image img = Image.FromStream(ms))
                        {
                            // 订阅方接管该 Bitmap 的所有权（需自行 Dispose）
                            OnPreviewImage?.Invoke(new Bitmap(img));
                        }
                    }
                }
                catch { }

                OnCaptureLog?.Invoke(record);
            }
            // 匹配失败信息
            else if (line.Contains("Failed to get jpeg"))
            {
                DateTime now = DateTime.Now;
                _captureCount++;

                CameraLogRecord record = new CameraLogRecord
                {
                    CaptureNo = _captureCount,
                    Timestamp = now,
                    ElapsedMs = (now - _captureStartTime).TotalMilliseconds,
                    FileName = "N/A",
                    FilePath = "N/A",
                    FileSize = 0,
                    Success = false
                };

                if (_csvLogger != null && _csvLogger.IsRecording)
                {
                    _csvLogger.WriteRecord(record);
                }

                OnCaptureLog?.Invoke(record);
            }
        }

        private void CaptureProcess_ErrorDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (!string.IsNullOrEmpty(e.Data))
            {
                WriteTextLog("STDERR: " + e.Data);
                OnStatusChanged?.Invoke("STDERR: " + e.Data);
            }
        }

        private void CaptureProcess_Exited(object sender, EventArgs e)
        {
            if (_isCapturing && !_stopRequested)
            {
                _isCapturing = false;
                WriteTextLog("拍照进程意外退出");
                OnStatusChanged?.Invoke("拍照进程意外退出");

                string csvPath = null;
                if (_csvLogger != null && _csvLogger.IsRecording)
                {
                    csvPath = _csvLogger.StopRecording();
                }

                StopTextLog();
            }
        }

        private void StartTextLog()
        {
            try
            {
                string textLogDir = Path.Combine(_saveDirectory, "log");
                if (!Directory.Exists(textLogDir))
                    Directory.CreateDirectory(textLogDir);

                string fileName = "Camera_TextLog_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".txt";
                TextLogPath = Path.Combine(textLogDir, fileName);

                lock (_textLogLock)
                {
                    _textLogWriter = new StreamWriter(TextLogPath, false, Encoding.UTF8);
                    _textLogWriter.AutoFlush = true;
                    _textLogWriter.WriteLine("# Camera Capture Text Log");
                    _textLogWriter.WriteLine("# Start: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                    _textLogWriter.WriteLine("# Camera: " + _cameraIp);
                    _textLogWriter.WriteLine("# ============================================");
                }
            }
            catch
            {
                TextLogPath = null;
            }
        }

        private void WriteTextLog(string message)
        {
            lock (_textLogLock)
            {
                if (_textLogWriter == null)
                    return;

                _textLogWriter.WriteLine("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + "] " + message);
            }
        }

        private void StopTextLog()
        {
            lock (_textLogLock)
            {
                if (_textLogWriter == null)
                    return;

                _textLogWriter.WriteLine("# ============================================");
                _textLogWriter.WriteLine("# End: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff"));
                _textLogWriter.Flush();
                _textLogWriter.Close();
                _textLogWriter.Dispose();
                _textLogWriter = null;
            }
        }

        /// <summary>
        /// 启动FileSystemWatcher监控保存目录中的新jpeg文件
        /// </summary>
        private void StartFileWatcher()
        {
            try
            {
                _fileWatcher = new FileSystemWatcher(_saveDirectory, "*.jpeg");
                _fileWatcher.NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size;
                _fileWatcher.Created += FileWatcher_Created;
                _fileWatcher.EnableRaisingEvents = true;
            }
            catch { }
        }

        /// <summary>
        /// 停止FileSystemWatcher
        /// </summary>
        private void StopFileWatcher()
        {
            if (_fileWatcher != null)
            {
                _fileWatcher.EnableRaisingEvents = false;
                _fileWatcher.Created -= FileWatcher_Created;
                _fileWatcher.Dispose();
                _fileWatcher = null;
            }
        }

        /// <summary>
        /// FileSystemWatcher检测到新图片文件时触发
        /// </summary>
        private void FileWatcher_Created(object sender, FileSystemEventArgs e)
        {
            if (_stopRequested || !_isCapturing)
                return;

            try
            {
                // 文件创建事件时刻即采集时刻：先取时间戳，再等写入完成，
                // 避免 Thread.Sleep 把采集时刻整体后移、破坏与 IMU 的时间对齐。
                DateTime captureTime = DateTime.Now;

                // 等待文件写入完成：轮询直到大小连续两次不变且非零（最多2秒）。
                // 单纯 Sleep(200) 在机器繁忙时读到的仍是 0，导致记录显示 0 bytes。
                long fileSize = WaitFileSizeStable(e.FullPath, 2000);

                string fileName = Path.GetFileName(e.FullPath);

                // 去重：OutputDataReceived可能已记录过此文件
                lock (_processedFilesLock)
                {
                    if (_processedFiles.Contains(fileName))
                        return;
                    _processedFiles.Add(fileName);
                }

                _captureCount++;

                CameraLogRecord record = new CameraLogRecord
                {
                    CaptureNo = _captureCount,
                    Timestamp = captureTime,
                    ElapsedMs = (captureTime - _captureStartTime).TotalMilliseconds,
                    FileName = fileName,
                    FilePath = e.FullPath,
                    FileSize = fileSize,
                    Success = true
                };

                // 写入CSV
                if (_csvLogger != null && _csvLogger.IsRecording)
                {
                    _csvLogger.WriteRecord(record);
                }

                // 加载预览图
                try
                {
                    if (File.Exists(e.FullPath))
                    {
                        byte[] imgBytes = File.ReadAllBytes(e.FullPath);
                        using (MemoryStream ms = new MemoryStream(imgBytes))
                        using (Image img = Image.FromStream(ms))
                        {
                            // 订阅方接管该 Bitmap 的所有权（需自行 Dispose）
                            OnPreviewImage?.Invoke(new Bitmap(img));
                        }
                    }
                }
                catch { }

                OnCaptureLog?.Invoke(record);
            }
            catch { }
        }

        /// <summary>
        /// 轮询等待文件写入完成：大小连续两次读取不变且非零即返回；超时返回当前大小。
        /// </summary>
        private static long WaitFileSizeStable(string path, int timeoutMs)
        {
            long lastSize = -1;
            int stableCount = 0;
            int elapsed = 0;
            while (elapsed < timeoutMs)
            {
                System.Threading.Thread.Sleep(100);
                elapsed += 100;
                if (!File.Exists(path))
                    continue;
                long size = new FileInfo(path).Length;
                if (size > 0 && size == lastSize)
                {
                    if (++stableCount >= 2)
                        return size;
                }
                else
                {
                    stableCount = 0;
                    lastSize = size;
                }
            }
            return File.Exists(path) ? new FileInfo(path).Length : 0;
        }

        public void Dispose()
        {
            StopPreview();
            StopCapture();
        }

        private void StopProcess(ref Process process)
        {
            if (process == null)
                return;

            Process p = process;
            process = null;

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
                ChildProcessGuard.Unregister(p);
                try { p.Dispose(); } catch { }
            }
        }

        #region 实时预览功能

        /// <summary>
        /// 是否正在预览
        /// </summary>
        public bool IsPreviewRunning => _isPreviewRunning;

        /// <summary>
        /// 获取预览进程输出目录
        /// </summary>
        public string PreviewOutputDir => _previewOutputDir;

        /// <summary>
        /// 获取预览exe路径
        /// </summary>
        private string GetPreviewExePath()
        {
            // 1. 优先查找输出目录
            string appDir = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "demo_h264_app.exe");
            if (File.Exists(appDir))
                return appDir;

            // 2. 查找camera子目录
            string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "camera", "dlls", "x64", "Release", "demo_h264_app.exe");
            if (File.Exists(localPath))
                return localPath;

            return appDir;
        }

        private string GetFfmpegExePath()
        {
            string[] candidates = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg-8.1.2-essentials_build", "ffmpeg-8.1.2-essentials_build", "bin", "ffmpeg.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "..", "..", "ffmpeg-8.1.2-essentials_build", "ffmpeg-8.1.2-essentials_build", "bin", "ffmpeg.exe")
            };

            foreach (string path in candidates)
            {
                string fullPath = Path.GetFullPath(path);
                if (File.Exists(fullPath))
                    return fullPath;
            }

            return candidates[0];
        }

        /// <summary>
        /// 启动实时预览
        /// </summary>
        public void StartPreview(int fps = 15)
        {
            if (_isPreviewRunning)
                return;

            string exePath = GetPreviewExePath();
            if (!File.Exists(exePath))
            {
                OnStatusChanged?.Invoke("demo_h264_app.exe 未找到: " + exePath);
                return;
            }

            string ffmpegExe = GetFfmpegExePath();
            if (!File.Exists(ffmpegExe))
            {
                OnStatusChanged?.Invoke("ffmpeg.exe 未找到: " + ffmpegExe);
                return;
            }

            _previewOutputDir = Path.Combine(GetDefaultRuntimeRootDirectory(), "preview_stream");
            if (!Directory.Exists(_previewOutputDir))
                Directory.CreateDirectory(_previewOutputDir);

            _isPreviewRunning = true;
            _previewFrameCount = 0;

            try
            {
                ProcessStartInfo previewPsi = new ProcessStartInfo
                {
                    FileName = exePath,
                    Arguments = string.Format("-i {0}", _cameraIp),
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = _previewOutputDir
                };

                _previewProcess = ChildProcessGuard.Start(previewPsi);
                if (_previewProcess == null)
                {
                    _isPreviewRunning = false;
                    OnStatusChanged?.Invoke("启动预览失败: demo_h264_app.exe 启动失败");
                    return;
                }

                _previewProcess.ErrorDataReceived += PreviewProcess_ErrorDataReceived;
                _previewProcess.BeginErrorReadLine();

                Process previewProc = _previewProcess;
                _ffmpegStarterThread = new Thread(() => StartFfmpegPreview(ffmpegExe, previewProc.StandardOutput.BaseStream, fps));
                _ffmpegStarterThread.IsBackground = true;
                _ffmpegStarterThread.Start();

                OnStatusChanged?.Invoke(string.Format("预览已启动: IP={0}, FPS={1}", _cameraIp, fps));
            }
            catch (Exception ex)
            {
                _isPreviewRunning = false;
                OnStatusChanged?.Invoke("启动预览失败: " + ex.Message);
            }
        }

        /// <summary>
        /// 停止实时预览
        /// </summary>
        public void StopPreview()
        {
            bool hasPreviewResources = _isPreviewRunning
                || _ffmpegProcess != null
                || _previewProcess != null
                || _ffmpegStarterThread != null
                || _pipeThread != null;

            if (!hasPreviewResources)
                return;

            _isPreviewRunning = false;

            // 停止文件监控
            StopPreviewFileWatcher();

            // 先杀进程（让阻塞在 Read/Write 上的线程立刻返回），再等待线程退出
            StopProcess(ref _ffmpegProcess);
            StopProcess(ref _previewProcess);

            JoinThread(ref _pipeThread);
            JoinThread(ref _ffmpegStarterThread);

            OnStatusChanged?.Invoke(string.Format("预览已停止，共 {0} 帧", _previewFrameCount));
        }

        /// <summary>
        /// 等待后台线程退出（限时，避免卡死 UI）。
        /// </summary>
        private static void JoinThread(ref Thread thread)
        {
            Thread t = thread;
            thread = null;
            if (t == null) return;
            try
            {
                if (!t.Join(2000))
                {
                    Debug.WriteLine("[CameraManager] 预览线程未在 2s 内退出: " + t.Name);
                }
            }
            catch { }
        }

        /// <summary>
        /// 启动预览帧文件监控
        /// </summary>
        private void StartPreviewFileWatcher()
        {
        }

        /// <summary>
        /// 停止预览帧文件监控
        /// </summary>
        private void StopPreviewFileWatcher()
        {
        }

        private void StartFfmpegPreview(string ffmpegExe, Stream h264Stream, int fps)
        {
            try
            {
                if (!_isPreviewRunning)
                    return;

                ProcessStartInfo ffmpegPsi = new ProcessStartInfo
                {
                    FileName = ffmpegExe,
                    Arguments = string.Format("-fflags nobuffer -flags low_delay -f h264 -r {0} -i pipe:0 -vf fps={0},scale=960:-1 -f image2pipe -vcodec mjpeg -q:v 5 pipe:1", fps),
                    UseShellExecute = false,
                    RedirectStandardInput = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                    WorkingDirectory = _previewOutputDir
                };

                _ffmpegProcess = ChildProcessGuard.Start(ffmpegPsi);
                if (_ffmpegProcess == null)
                {
                    OnStatusChanged?.Invoke("[预览] FFmpeg 启动失败");
                    return;
                }

                if (!_isPreviewRunning)
                {
                    StopProcess(ref _ffmpegProcess);
                    return;
                }

                _ffmpegProcess.ErrorDataReceived += PreviewProcess_ErrorDataReceived;
                _ffmpegProcess.BeginErrorReadLine();

                Process ffmpegProc = _ffmpegProcess;
                _pipeThread = new Thread(() => PipeH264ToFfmpeg(h264Stream, ffmpegProc.StandardInput.BaseStream));
                _pipeThread.IsBackground = true;
                _pipeThread.Start();

                ReadMjpegFrames(_ffmpegProcess.StandardOutput.BaseStream);
            }
            catch (Exception ex)
            {
                OnStatusChanged?.Invoke("[预览] FFmpeg异常: " + ex.Message);
            }
        }

        private void PipeH264ToFfmpeg(Stream input, Stream output)
        {
            byte[] buffer = new byte[64 * 1024];
            try
            {
                while (_isPreviewRunning)
                {
                    int read = input.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                        break;

                    output.Write(buffer, 0, read);
                    output.Flush();
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged?.Invoke("[预览] H264 管道失败: " + ex.Message);
            }
            finally
            {
                try { output.Close(); } catch { }
            }
        }

        private void ReadMjpegFrames(Stream stream)
        {
            // 缓冲区批量读取，避免逐字节 ReadByte 的性能开销
            byte[] buf = new byte[8192];
            MemoryStream frameBuffer = new MemoryStream();
            int prev = -1;
            bool started = false;

            try
            {
                while (_isPreviewRunning)
                {
                    int read = stream.Read(buf, 0, buf.Length);
                    if (read <= 0) break;

                    for (int i = 0; i < read; i++)
                    {
                        int b = buf[i];

                        if (!started)
                        {
                            if (prev == 0xFF && b == 0xD8)
                            {
                                frameBuffer.SetLength(0);
                                frameBuffer.WriteByte(0xFF);
                                frameBuffer.WriteByte(0xD8);
                                started = true;
                            }
                        }
                        else
                        {
                            frameBuffer.WriteByte((byte)b);
                            if (prev == 0xFF && b == 0xD9)
                            {
                                byte[] jpeg = frameBuffer.ToArray();
                                using (MemoryStream ms = new MemoryStream(jpeg))
                                using (Image img = Image.FromStream(ms))
                                {
                                    _previewFrameCount++;
                                    // 订阅方接管该 Bitmap 的所有权（需自行 Dispose），此处不再释放
                                    OnPreviewImage?.Invoke(new Bitmap(img));
                                }
                                started = false;
                                frameBuffer.SetLength(0);
                            }
                        }

                        prev = b;
                    }
                }
            }
            catch (Exception ex)
            {
                OnStatusChanged?.Invoke("[预览] 读取视频帧失败: " + ex.Message);
            }
            finally
            {
                frameBuffer.Dispose();
            }
        }

        /// <summary>
        /// 处理预览进程输出
        /// </summary>
        private void PreviewProcess_OutputDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data))
                return;

            string line = e.Data;

            if (line.StartsWith("STATUS "))
            {
                string status = line.Substring(7);
                OnStatusChanged?.Invoke("[预览] " + status);
            }
        }

        /// <summary>
        /// 处理预览进程错误输出
        /// </summary>
        private void PreviewProcess_ErrorDataReceived(object sender, DataReceivedEventArgs e)
        {
            if (string.IsNullOrEmpty(e.Data))
                return;

            string line = e.Data.Trim();
            if (line.Length == 0)
                return;

            if (line.StartsWith("STATUS "))
            {
                OnStatusChanged?.Invoke("[预览] " + line.Substring(7));
                return;
            }

            if (IsPreviewInfoLog(line))
            {
                OnStatusChanged?.Invoke("[预览日志] " + line);
                return;
            }

            OnStatusChanged?.Invoke("[预览错误] " + line);
        }

        private bool IsPreviewInfoLog(string line)
        {
            if (Regex.IsMatch(line, @"^\[\d{4}/\d{2}/\d{2} .*\] [NWU]:"))
                return true;

            if (line.StartsWith("ffmpeg version ")
                || line.StartsWith("built with ")
                || line.StartsWith("configuration: ")
                || line.StartsWith("libavutil")
                || line.StartsWith("libavcodec")
                || line.StartsWith("libavformat")
                || line.StartsWith("libavdevice")
                || line.StartsWith("libavfilter")
                || line.StartsWith("libswscale")
                || line.StartsWith("libswresample")
                || line.StartsWith("Input #")
                || line.StartsWith("Output #")
                || line.StartsWith("Stream mapping:")
                || line.StartsWith("Duration:")
                || line.StartsWith("Metadata:")
                || line.StartsWith("Side data:")
                || line.StartsWith("frame=")
                || line.StartsWith("encoder         :")
                || line.StartsWith("CPB properties:"))
                return true;

            if (Regex.IsMatch(line, @"^Stream #\d+:\d+"))
                return true;

            if (Regex.IsMatch(line, @"^\[[^\]]+\] "))
                return true;

            return false;
        }

        #endregion
    }
}

