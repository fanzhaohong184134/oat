using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Text;

namespace dsat.Camera
{
    /// <summary>
    /// 优微视（侦侦拍）图传相机 HTTP 控制客户端。
    /// 等价于 C 库 sv_api.h 提供的接口，使用 HTTP 直接访问相机内置 Web 服务：
    ///   图像参数: POST /sensor        JSON: {"cmd":"&lt;名称&gt;","value":V}
    ///   编码参数: POST /vod/webstream+set+1   JSON: {"&lt;名称&gt;":V}
    ///   触发:     GET  /trigger
    ///   取图:     GET  /acquire (JPEG) / /acquireimg (YUV420)
    /// 所有请求附带 HTTP 头 Accept: Agent-007。
    /// </summary>
    public class CameraControlClient
    {
        private const string AgentHeader = "Agent-007";
        private const int LowSpeedTimeSeconds = 60;
        private const int LowSpeedLimitBytesPerSecond = 30;

        private string _ip;

        public CameraControlClient(string ip)
        {
            _ip = ip;
        }

        /// <summary>当前相机 IP。</summary>
        public string Ip
        {
            get { return _ip; }
            set { _ip = value; }
        }

        // ── 图像参数（POST /sensor） ──

        /// <summary>图像亮度 brightness，范围 [0,255]。</summary>
        public bool SetBrightness(int value, out string error)
        {
            return SetSensorValue("brightness", value, out error);
        }

        /// <summary>对比度 contrast，范围 [0,255]。</summary>
        public bool SetContrast(int value, out string error)
        {
            return SetSensorValue("contrast", value, out error);
        }

        /// <summary>饱和度 saturation，范围 [0,255]。</summary>
        public bool SetSaturation(int value, out string error)
        {
            return SetSensorValue("saturation", value, out error);
        }

        /// <summary>模拟增益 again，范围 [0,2048]，增益(dB) = value × 10 ÷ 3。</summary>
        public bool SetAgain(int value, out string error)
        {
            return SetSensorValue("again", value, out error);
        }

        /// <summary>数字增益 dgain，范围 [0,2048]，增益(dB) = value × 10 ÷ 3。</summary>
        public bool SetDgain(int value, out string error)
        {
            return SetSensorValue("dgain", value, out error);
        }

        /// <summary>曝光时间 exp_time，扫描线为单位，范围 [9,4500]。</summary>
        public bool SetExpTime(int value, out string error)
        {
            return SetSensorValue("exp_time", value, out error);
        }

        /// <summary>最大曝光 max_exposure。</summary>
        public bool SetMaxExposure(int value, out string error)
        {
            return SetSensorValue("max_exposure", value, out error);
        }

        /// <summary>目标亮度 target_bright，max_exposure 约束下的自动曝光目标，范围 [0,255]。</summary>
        public bool SetTargetBright(int value, out string error)
        {
            return SetSensorValue("target_bright", value, out error);
        }

        /// <summary>触发模式：true=软触发(值1)，false=自由运行(值3)。</summary>
        public bool SetTriggerMode(bool enabled, out string error)
        {
            return SetSensorValue("trigger", enabled ? 1 : 3, out error);
        }

        /// <summary>
        /// 回读相机当前值（GET /sensor?cmd=&lt;名称&gt;）。
        /// 用于确认「下发成功」不等于「相机真的生效」——回读值与下发值不一致时说明相机未接受该参数。
        /// </summary>
        /// <param name="cmd">参数名，如 target_bright / contrast。</param>
        /// <param name="value">读回的值。</param>
        /// <param name="error">失败原因。</param>
        public bool TryReadSensorValue(string cmd, out int value, out string error)
        {
            value = 0;
            error = null;

            Stopwatch sw = Stopwatch.StartNew();
            string requestUrl = BuildUrl("/sensor?cmd=" + cmd);
            string responseBody = null;

            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(requestUrl);
                PrepareRequest(request);

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    responseBody = ReadResponseBody(response);
                    if (status < 200 || status >= 300)
                    {
                        error = "HTTP " + status;
                        return false;
                    }
                }

                if (!TryParseSensorValue(responseBody, cmd, out value))
                {
                    error = "无法从相机返回中解析出 " + cmd + " 的当前值: " + (responseBody ?? "(空)");
                    return false;
                }
                return true;
            }
            catch (WebException ex)
            {
                error = DescribeWebException(ex);
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                sw.Stop();
                CameraControlLog.Log("GET", requestUrl, null, responseBody, sw.ElapsedMilliseconds, error);
            }
        }

        /// <summary>
        /// 从回读报文中解析指定参数的数值。
        /// 相机 GET /sensor 始终返回全部传感器参数的扁平 JSON（如 {"brightness":128,...}），
        /// 忽略 ?cmd= 查询，不存在 {"cmd":"x","value":123} 结构，故按参数名取值。
        /// </summary>
        private static bool TryParseSensorValue(string responseBody, string cmd, out int value)
        {
            value = 0;
            if (string.IsNullOrEmpty(responseBody))
                return false;

            string key = "\"" + cmd + "\"";
            int idx = responseBody.IndexOf(key, StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
                return false;

            int colon = responseBody.IndexOf(':', idx + key.Length);
            if (colon < 0)
                return false;

            int start = colon + 1;
            while (start < responseBody.Length && (responseBody[start] == ' ' || responseBody[start] == '"'))
                start++;

            int end = start;
            while (end < responseBody.Length && (char.IsDigit(responseBody[end]) || responseBody[end] == '-'))
                end++;

            if (end <= start)
                return false;

            return int.TryParse(responseBody.Substring(start, end - start), out value);
        }

        // ── 编码参数（POST /vod/webstream+set+1） ──

        /// <summary>目标码率 bitrate。</summary>
        public bool SetBitRate(int value, out string error)
        {
            return SetWebStreamValue("bitrate", value, out error);
        }

        /// <summary>帧率 framerate。</summary>
        public bool SetFrameRate(int value, out string error)
        {
            return SetWebStreamValue("framerate", value, out error);
        }

        /// <summary>GOP 长度 nGOP（帧数）。</summary>
        public bool SetGop(int value, out string error)
        {
            return SetWebStreamValue("nGOP", value, out error);
        }

        /// <summary>图像宽度 width（像素）。</summary>
        public bool SetWidth(int value, out string error)
        {
            return SetWebStreamValue("width", value, out error);
        }

        /// <summary>图像高度 height（像素）。</summary>
        public bool SetHeight(int value, out string error)
        {
            return SetWebStreamValue("height", value, out error);
        }

        // ── 触发与取图 ──

        /// <summary>触发相机采集一次（GET /trigger）。</summary>
        public bool Trigger(out string error)
        {
            return Get("/trigger", out error);
        }

        /// <summary>取一帧 JPEG 图像（GET /acquire）。</summary>
        public bool TryGetJpeg(byte[] buffer, out int written, out string error)
        {
            written = 0;
            error = null;

            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(BuildUrl("/acquire"));
                PrepareRequest(request);

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                using (Stream responseStream = response.GetResponseStream())
                {
                    int read;
                    while (written < buffer.Length &&
                           (read = responseStream.Read(buffer, written, buffer.Length - written)) > 0)
                    {
                        written += read;
                    }
                }

                if (written <= 0)
                {
                    error = "相机未返回图像数据";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                written = 0;
                return false;
            }
        }

        /// <summary>测试相机连通性（触发 + 取图）。</summary>
        public bool TestConnection(out string error)
        {
            if (!Trigger(out error))
                return false;

            byte[] buffer = new byte[3840 * 2160 / 2];
            int written;
            if (!TryGetJpeg(buffer, out written, out error))
                return false;

            error = string.Format("连接成功，已获取图像 {0} 字节", written);
            return true;
        }

        // ── 内部实现 ──

        private string BuildUrl(string path)
        {
            return string.Format("http://{0}{1}", _ip, path);
        }

        private bool SetSensorValue(string cmd, int value, out string error)
        {
            string json = "{\"cmd\":\"" + cmd + "\",\"value\":" + value + "}";
            return Post("/sensor", json, out error);
        }

        private bool SetWebStreamValue(string key, int value, out string error)
        {
            string json = "{\"" + key + "\":" + value + "}";
            return Post("/vod/webstream+set+1", json, out error);
        }

        private bool Post(string path, string json, out string error)
        {
            error = null;

            Stopwatch sw = Stopwatch.StartNew();
            string requestUrl = BuildUrl(path);
            string responseBody = null;

            try
            {
                byte[] payload = Encoding.UTF8.GetBytes(json);

                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(requestUrl);
                PrepareRequest(request);
                request.Method = "POST";
                request.ContentType = "application/json";
                request.ContentLength = payload.Length;

                using (Stream requestStream = request.GetRequestStream())
                {
                    requestStream.Write(payload, 0, payload.Length);
                }

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    responseBody = ReadResponseBody(response);
                    if (status < 200 || status >= 300)
                    {
                        error = "HTTP " + status;
                        return false;
                    }

                    // 相机可能用 200 + 业务错误码表示失败，这里一并识别。
                    string businessError = DetectBusinessError(responseBody);
                    if (businessError != null)
                    {
                        error = businessError;
                        return false;
                    }
                }
                return true;
            }
            catch (WebException ex)
            {
                error = DescribeWebException(ex);
                try
                {
                    if (ex.Response is HttpWebResponse errResponse)
                    {
                        responseBody = ReadResponseBody(errResponse);
                    }
                }
                catch
                {
                }
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                sw.Stop();
                CameraControlLog.Log("POST", requestUrl, json, responseBody, sw.ElapsedMilliseconds, error);
            }
        }

        private bool Get(string path, out string error)
        {
            error = null;

            Stopwatch sw = Stopwatch.StartNew();
            string requestUrl = BuildUrl(path);
            string responseBody = null;

            try
            {
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(requestUrl);
                PrepareRequest(request);

                using (HttpWebResponse response = (HttpWebResponse)request.GetResponse())
                {
                    int status = (int)response.StatusCode;
                    responseBody = ReadResponseBody(response);
                    if (status < 200 || status >= 300)
                    {
                        error = "HTTP " + status;
                        return false;
                    }
                }
                return true;
            }
            catch (WebException ex)
            {
                error = DescribeWebException(ex);
                try
                {
                    if (ex.Response is HttpWebResponse errResponse)
                    {
                        responseBody = ReadResponseBody(errResponse);
                    }
                }
                catch
                {
                }
                return false;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
            finally
            {
                sw.Stop();
                CameraControlLog.Log("GET", requestUrl, null, responseBody, sw.ElapsedMilliseconds, error);
            }
        }

        /// <summary>
        /// 读取响应报文（限长，避免异常响应把日志撑爆）。
        /// </summary>
        private static string ReadResponseBody(HttpWebResponse response)
        {
            try
            {
                using (Stream stream = response.GetResponseStream())
                {
                    if (stream == null)
                        return null;

                    byte[] buffer = new byte[2048];
                    int read = stream.Read(buffer, 0, buffer.Length);
                    if (read <= 0)
                        return null;

                    string text = Encoding.UTF8.GetString(buffer, 0, read);
                    return text.Length > 2000 ? text.Substring(0, 2000) + "...(截断)" : text;
                }
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// 识别相机返回体中的业务错误码（不同型号的字段名不统一，逐个尝试）。
        /// 返回 null 表示未发现业务错误。
        /// </summary>
        private static string DetectBusinessError(string responseBody)
        {
            if (string.IsNullOrEmpty(responseBody))
                return null;

            string[] errorFields = { "\"error\"", "\"err\"", "\"result\"", "\"code\"", "\"status\"" };
            string[] failValues = { "-1", "1", "\"fail\"", "\"error\"", "false" };

            foreach (string field in errorFields)
            {
                int idx = responseBody.IndexOf(field, StringComparison.OrdinalIgnoreCase);
                if (idx < 0)
                    continue;

                int colon = responseBody.IndexOf(':', idx);
                if (colon < 0)
                    continue;

                int start = colon + 1;
                while (start < responseBody.Length && (responseBody[start] == ' ' || responseBody[start] == '"'))
                    start++;

                foreach (string fail in failValues)
                {
                    string token = fail.Trim('"');
                    if (start + token.Length <= responseBody.Length &&
                        string.Compare(responseBody, start, token, 0, token.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        return "相机返回业务错误: " + responseBody.Trim();
                    }
                }
            }

            return null;
        }

        private static void PrepareRequest(HttpWebRequest request)
        {
            // Accept 是 HttpWebRequest 的受限头，必须用属性赋值；
            // 用 Headers.Add / Headers["Accept"] 会抛 ArgumentException，
            // 导致所有参数下发请求在发出前就失败。
            request.Accept = AgentHeader;
            request.Timeout = 10000;
            request.ReadWriteTimeout = 20000;
            request.KeepAlive = false;
            request.ServicePoint.Expect100Continue = false;
            request.ServicePoint.ConnectionLimit = 4;
        }

        private static string DescribeWebException(WebException ex)
        {
            if (ex.Response is HttpWebResponse response)
            {
                return "HTTP " + (int)response.StatusCode + " " + response.StatusDescription;
            }
            return ex.Message;
        }
    }
}
