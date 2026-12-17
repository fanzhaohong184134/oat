using System;
using System.IO;
using System.Text;
using dsat_cal.Shared.Engine.Models;

namespace dsat_cal.Shared.Engine
{
    /// <summary>
    /// 无界面出厂校准引擎。用法:
    ///   dsat_cal.Engine.exe --step 0A|0B|0C|0D --input in.json --output out.json
    ///                         [--config calibration_config.json]
    ///                         [--device-root DIR] [--device-id ID]
    ///                         [--thresholds calibration_thresholds.json]
    /// 退出码: 0=合格, 2=不合格(执行成功但未达判据), 1=错误。
    /// </summary>
    public static class Program
    {
        /// <summary>当次生效的约束指标(--thresholds 加载；未提供时用内置默认)。供各 Do* 与 ReportWriter 使用。</summary>
        internal static CalibrationThresholds Thresholds = CalibrationThresholds.Defaults();

        public static int Main(string[] args)
        {
            try { Console.OutputEncoding = new UTF8Encoding(false); } catch { /* 重定向环境下忽略 */ }
            try
            {
                var a = ParseArgs(args);
                if (!a.ContainsKey("step") || !a.ContainsKey("input"))
                {
                    Console.Error.WriteLine("参数缺失: 需要 --step 与 --input。");
                    PrintUsage();
                    return 1;
                }
                // 约束指标（§6.2）：--thresholds 提供则加载(损坏文件报错退出，不允许静默回默认——改阈值=改放行门)；
                // 未提供用内置默认。文件不存在时同样回退默认（尚未录入阈值不等于文件损坏）。
                if (a.ContainsKey("thresholds"))
                {
                    var t = CalibrationThresholds.Load(a["thresholds"]);
                    if (t == null)
                    {
                        Thresholds = CalibrationThresholds.Defaults();
                        Console.WriteLine(string.Format("约束指标: 未找到 {0}，按规范默认值执行(R={1:F1} mm)", a["thresholds"], Thresholds.FinalAccuracyReq_mm));
                    }
                    else
                    {
                        t.Validate();
                        Thresholds = t;
                        Console.WriteLine(string.Format("约束指标: R={0:F1} mm{1}",
                            t.FinalAccuracyReq_mm,
                            t.Overridden != null && t.Overridden.Count > 0
                                ? " (覆盖: " + string.Join(", ", t.Overridden.ToArray()) + ")" : ""));
                    }
                }
                else Thresholds = CalibrationThresholds.Defaults();

                string step = a["step"].ToUpperInvariant();
                string inputPath = a["input"];
                string outputPath = a.ContainsKey("output") ? a["output"] : null;
                string configPath = a.ContainsKey("config") ? a["config"] : null;
                string deviceRoot = a.ContainsKey("device-root") ? a["device-root"] : null;
                string deviceId = a.ContainsKey("device-id") ? a["device-id"] : null;
                string reportPath = a.ContainsKey("report") ? a["report"] : null;
                // APPLY_CONFIG 专用的原始输入 JSON(0C 输入)：UI 流程里输入与输出不同目录，
                // 供 0C 分支回读 α_board/D，避免写 0 进 config 使 0D heading 整体偏移。
                string inputJsonPath = a.ContainsKey("input-json") ? a["input-json"] : null;
                // T4 结果确认流程：UI 先带 --no-config 执行(只解算+归档)，用户在界面确认结果
                // 后再用 APPLY_CONFIG 把已归档的输出回填 config。直接跑(不带开关)保持旧语义。
                bool noConfig = a.ContainsKey("no-config") &&
                                string.Equals(a["no-config"], "true", StringComparison.OrdinalIgnoreCase);

                if (!File.Exists(inputPath)) { Console.Error.WriteLine("输入文件不存在: " + inputPath); return 1; }
                string inputJson = File.ReadAllText(inputPath);

                bool passed; string outputJson; string summary;
                string effectiveInputJson = inputJson;
                switch (step)
                {
                    case "0A": passed = Do0A(inputPath, out outputJson, out summary, noConfig ? null : configPath, ref deviceId); break;
                    case "0B": passed = Do0B(inputPath, out outputJson, out summary, noConfig ? null : configPath, ref deviceId); break;
                    case "0C": passed = Do0C(inputPath, out outputJson, out summary, noConfig ? null : configPath, ref deviceId); break;
                    case "0D": passed = Do0D(inputPath, out outputJson, out summary, configPath, ref deviceId, reportPath, deviceRoot, out effectiveInputJson); break;
                    case "APPLY_CONFIG": return DoApplyConfig(inputPath, configPath, ref deviceId, inputJsonPath);
                    case "REPORT": return DoReport(inputPath, configPath, deviceRoot, deviceId, reportPath);
                    default: Console.Error.WriteLine("未知步骤: " + step); return 1;
                }

                if (outputPath != null) { EnsureDir(outputPath); File.WriteAllText(outputPath, outputJson); }

                if (deviceRoot != null && deviceId != null)
                {
                    Paths.Archive(deviceRoot, deviceId, step, effectiveInputJson, outputJson, out string inP, out string outP);
                    Console.WriteLine("归档输入: " + inP);
                    Console.WriteLine("归档输出: " + outP);
                }

                Console.WriteLine(summary);
                Console.WriteLine(passed ? "结果: 合格" : "结果: 未通过");
                return passed ? 0 : 2;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("执行异常: " + ex.Message);
                return 1;
            }
        }

        // ---------- 各步骤 ----------
        private static bool Do0A(string inputPath, out string outputJson, out string summary, string configPath, ref string deviceId)
        {
            var inp = Json.ReadFile<Step0AInput>(inputPath);
            if (deviceId == null) deviceId = inp.DeviceId;
            // 阈值同源(§6.2)：输入文件缺字段被填 0 时用生效阈值兜底
            if (inp.RmsLimitPx <= 0) inp.RmsLimitPx = Thresholds.RmsLimitPx;
            var o = Steps.Run0A(inp);
            outputJson = Json.ToJson(o); summary = o.Message;
            if (o.Passed && configPath != null)
                UpdateConfig(configPath, inp.DeviceId, cfg =>
                {
                    var k = o.Intrinsics;
                    cfg.Fx = k.Fx; cfg.Fy = k.Fy; cfg.Cx = k.Cx; cfg.Cy = k.Cy;
                    cfg.K1 = k.K1; cfg.K2 = k.K2; cfg.P1 = k.P1; cfg.P2 = k.P2;
                    cfg.ImageWidth = k.ImageWidth; cfg.ImageHeight = k.ImageHeight;
                    cfg.HasIntrinsics = true;
                });
            return o.Passed;
        }

        /// <summary>
        /// 用 calibration_config.json 中 0A/0B/0C 的成果覆盖 0D 输入里的标定参数。
        /// 依据 config 里的 HasIntrinsics/HasMounting/HasHeading 标记判断该项是否已标定，
        /// 避免把"未标定"误当成"标定值恰好为 0"；未标定的项保留输入文件原值并在说明中提示。
        /// </summary>
        private static void ApplyConfigTo0D(Step0DInput inp, string configPath, out string note)
        {
            note = null;
            if (configPath == null || !File.Exists(configPath)) return;

            CalibrationConfig cfg;
            try { cfg = Json.ReadFile<CalibrationConfig>(configPath); }
            catch (Exception ex)
            {
                Console.Error.WriteLine("警告: calibration_config.json 解析失败，0D 无法覆盖标定参数，将使用输入文件原值: " + ex.Message);
                return;
            }
            if (cfg == null) return;

            var parts = new System.Collections.Generic.List<string>();

            // 内参(0A)：仅当 config 里已有正的内参才覆盖
            if (cfg.HasIntrinsics && cfg.Fx > 0 && cfg.Fy > 0)
            {
                if (inp.Intrinsics == null)
                    inp.Intrinsics = new CameraIntrinsics();
                inp.Intrinsics.Fx = cfg.Fx;
                inp.Intrinsics.Fy = cfg.Fy;
                inp.Intrinsics.Cx = cfg.Cx;
                inp.Intrinsics.Cy = cfg.Cy;
                inp.Intrinsics.K1 = cfg.K1;
                inp.Intrinsics.K2 = cfg.K2;
                inp.Intrinsics.P1 = cfg.P1;
                inp.Intrinsics.P2 = cfg.P2;
                if (cfg.ImageWidth > 0) inp.Intrinsics.ImageWidth = cfg.ImageWidth;
                if (cfg.ImageHeight > 0) inp.Intrinsics.ImageHeight = cfg.ImageHeight;
                parts.Add(string.Format("内参 fx={0:F2} fy={1:F2} cx={2:F2} cy={3:F2}",
                    cfg.Fx, cfg.Fy, cfg.Cx, cfg.Cy));
            }

            // 安装角(0B)
            if (cfg.HasMounting)
            {
                inp.DeltaPitch = cfg.DeltaPitch;
                inp.DeltaRoll = cfg.DeltaRoll;
                parts.Add(string.Format("δpitch={0:F4}° δroll={1:F4}°", cfg.DeltaPitch, cfg.DeltaRoll));
            }

            // 天底点(0B)：对点方案做原点
            if (cfg.HasMounting)
            {
                inp.NadirU = cfg.NadirU;
                inp.NadirV = cfg.NadirV;
                parts.Add(string.Format("NadirU={0:F1} NadirV={1:F1}", cfg.NadirU, cfg.NadirV));
            }

            // 航向偏置(0C)
            if (cfg.HasHeading)
            {
                inp.PsiOffsetDeg = cfg.PsiOffset;
                parts.Add(string.Format("ψ_offset={0:F4}°", cfg.PsiOffset));
            }

            // 磁偏角 D 与板真方位 α_board(0C 写入 config)
            if (cfg.HasHeading)
            {
                inp.MagneticDeclinationDeg = cfg.MagneticDeclination;
                inp.AlphaBoardDeg = cfg.AlphaBoard;
                parts.Add(string.Format("D={0:F4}° α_board={1:F2}°", cfg.MagneticDeclination, cfg.AlphaBoard));
            }

            if (parts.Count > 0)
                note = "已用 calibration_config.json 覆盖 0D 标定参数: " + string.Join(" / ", parts.ToArray());
            else
                note = "警告: calibration_config.json 中无 0A/0B/0C 标定成果，0D 仍使用输入文件里的参数(可能为占位值)。";
        }

        /// <summary>
        /// 0D 判据阈值同源(§6.2)：输入 JSON 里的阈值字段缺失或非正时，用 --thresholds 的生效值兜底。
        /// <para>原因：DataContractJsonSerializer 反序列化不执行字段初始化器，输入文件缺字段会被填 0，
        /// 若直接使用会把"未提供阈值"当成"阈值为 0"，导致判据恒失败或参考线显示为 0。</para>
        /// </summary>
        private static void ApplyThresholdsTo0D(Step0DInput inp)
        {
            if (inp.SigmaRotLimit_mm <= 0) inp.SigmaRotLimit_mm = Thresholds.SigmaRotLimit_mm;
            if (inp.AbsDevLimit_mm <= 0) inp.AbsDevLimit_mm = Thresholds.AbsDevLimit_mm;
            if (inp.PredictedErrRef_mm <= 0) inp.PredictedErrRef_mm = Thresholds.PredictedErrRef_mm;
        }

        private static bool Do0B(string inputPath, out string outputJson, out string summary, string configPath, ref string deviceId)
        {
            var inp = Json.ReadFile<Step0BInput>(inputPath);
            if (deviceId == null) deviceId = inp.DeviceId;
            // 0B 铅垂线方案需要内参(δ 由天底点像素换算)：输入缺内参时从 config 补
            if (inp.Intrinsics == null && configPath != null)
            {
                var cfg = Json.ReadFile<CalibrationConfig>(configPath);
                if (cfg != null)
                    inp.Intrinsics = new CameraIntrinsics
                    {
                        Fx = cfg.Fx, Fy = cfg.Fy, Cx = cfg.Cx, Cy = cfg.Cy,
                        K1 = cfg.K1, K2 = cfg.K2, P1 = cfg.P1, P2 = cfg.P2,
                        ImageWidth = cfg.ImageWidth, ImageHeight = cfg.ImageHeight
                    };
            }
            // 阈值同源(§6.2)：输入文件缺字段被填 0 时用生效阈值兜底
            if (inp.ToleranceDeg <= 0) inp.ToleranceDeg = Thresholds.ToleranceDegB;
            var o = Steps.Run0B(inp);
            outputJson = Json.ToJson(o); summary = o.Message;
            if (o.Passed && configPath != null)
                UpdateConfig(configPath, inp.DeviceId, cfg =>
                {
                    cfg.NadirU = o.NadirU; cfg.NadirV = o.NadirV;   // 主交付量：现场算法用天底点替代主点
                    cfg.DeltaPitch = o.DeltaPitch; cfg.DeltaRoll = o.DeltaRoll;
                    cfg.HasMounting = true;
                });
            return o.Passed;
        }

        private static bool Do0C(string inputPath, out string outputJson, out string summary, string configPath, ref string deviceId)
        {
            var inp = Json.ReadFile<Step0CInput>(inputPath);
            if (deviceId == null) deviceId = inp.DeviceId;
            // 阈值同源(§6.2)：输入文件缺字段被填 0 时用生效阈值兜底
            if (inp.ToleranceDeg <= 0) inp.ToleranceDeg = Thresholds.ToleranceDegC;
            if (inp.AzimuthCountMin <= 0) inp.AzimuthCountMin = Thresholds.AzimuthCountMin;
            var o = Steps.Run0C(inp);
            outputJson = Json.ToJson(o); summary = o.Message;
            if (o.Passed && configPath != null)
                UpdateConfig(configPath, inp.DeviceId, cfg =>
                {
                    cfg.PsiOffset = o.PsiOffsetDeg;
                    cfg.AlphaBoard = inp.AlphaBoardDeg;
                    cfg.MagneticDeclination = inp.MagneticDeclinationDeg;
                    cfg.HasHeading = true;
                });
            return o.Passed;
        }

        private static bool Do0D(string inputPath, out string outputJson, out string summary, string configPath, ref string deviceId,
                                 string reportPath, string deviceRoot, out string effectiveInputJson)
        {
            var inp = Json.ReadFile<Step0DInput>(inputPath);
            if (deviceId == null) deviceId = inp.DeviceId;

            // 标定参数以 config 为准：0D 输入文件里带的可能是采集时刻的旧值/占位值，
            // 必须用 0A/0B/0C 已写入 calibration_config.json 的成果覆盖后再解算。
            ApplyConfigTo0D(inp, configPath, out string cfgNote);
            ApplyThresholdsTo0D(inp);
            effectiveInputJson = Json.ToJson(inp);

            var o = Steps.Run0D(inp);
            outputJson = Json.ToJson(o); summary = o.Message;
            if (!string.IsNullOrEmpty(cfgNote)) Console.WriteLine(cfgNote);

            // 自动生成出厂校准报告(Markdown)
            try
            {
                // 先把台基准证书从 report_supplement.json 同步进 calibration_config.json(复检可追溯)
                SyncCertsToConfig(configPath, deviceRoot, deviceId);

                CalibrationConfig cfg = (configPath != null && File.Exists(configPath))
                    ? Json.ReadFile<CalibrationConfig>(configPath) : new CalibrationConfig { DeviceId = inp.DeviceId };
                ReportSupplement sup = CollectSupplement(deviceRoot, deviceId, o);
                string md = ReportWriter.Build(cfg, o, sup);

                string target = reportPath;
                if (target == null && deviceRoot != null && deviceId != null)
                {
                    string dir = Path.Combine(deviceRoot, "device_info", deviceId, "factory_verification", "output");
                    Directory.CreateDirectory(dir);
                    target = Path.Combine(dir, "calibration_report_" + Paths.Timestamp() + ".md");
                }
                if (target != null)
                {
                    EnsureDir(target);
                    File.WriteAllText(target, md, new UTF8Encoding(false));
                    Console.WriteLine("出厂报告: " + target);
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("报告生成警告: " + ex.Message); }

            // 0D 通过后写 Verified=true 到 config：只有经过综合验证的标定成果才允许 dsat 导入放行
            if (o.Passed && configPath != null)
            {
                UpdateConfig(configPath, deviceId, cfg =>
                {
                    cfg.Verified = true;
                    cfg.VerifiedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
                    // 同步角标间距到 config（dsat 导入时用 CrosshairSpacingMm 反推尺度）
                    if (inp.Meta != null)
                        cfg.CrosshairSpacingMm = inp.Meta.CrosshairSpacingMm;
                    // 持久化角标反推尺度：后续复检/现场算法直接复用，无需重新测量
                    if (inp.ScaleMmPerPixel > 0)
                        cfg.ScaleMmPerPixel = inp.ScaleMmPerPixel;
                });
            }
            else if (!o.Passed && configPath != null && File.Exists(configPath))
            {
                // 0D 未通过：清除 Verified 标记，防止未验证的标定成果被 dsat 导入
                try
                {
                    UpdateConfig(configPath, deviceId, cfg => cfg.Verified = false);
                }
                catch (Exception ex) { Console.Error.WriteLine("清除 Verified 标记失败: " + ex.Message); }
            }

            return o.Passed;
        }

        // ---------- APPLY_CONFIG: 把 0A/0B/0C 归档输出回填 config(结果确认后调用) ----------
        /// <summary>
        /// UI 结果确认流程的落盘步骤：--input 指向 0A/0B/0C 的输出 JSON(归档或 0X_output.json)，
        /// 按该步骤合格时的同逻辑回填 calibration_config.json。输出 JSON 的 Passed=false 时拒绝写入。
        /// </summary>
        private static int DoApplyConfig(string inputPath, string configPath, ref string deviceId, string inputJsonPath = null)
        {
            if (configPath == null) { Console.Error.WriteLine("APPLY_CONFIG 需要 --config。"); return 1; }

            string json = File.ReadAllText(inputPath);

            // 按输出 JSON 的特征字段判别步骤类型
            if (json.Contains("\"Intrinsics\"") && json.Contains("\"ReprojRms\""))
            {
                var o = Json.ReadFile<Step0AOutput>(inputPath);
                if (!o.Passed) { Console.Error.WriteLine("该 0A 输出为未通过判据，拒绝写入 config。"); return 2; }
                UpdateConfig(configPath, deviceId, cfg =>
                {
                    var k = o.Intrinsics;
                    cfg.Fx = k.Fx; cfg.Fy = k.Fy; cfg.Cx = k.Cx; cfg.Cy = k.Cy;
                    cfg.K1 = k.K1; cfg.K2 = k.K2; cfg.P1 = k.P1; cfg.P2 = k.P2;
                    cfg.ImageWidth = k.ImageWidth; cfg.ImageHeight = k.ImageHeight;
                    cfg.HasIntrinsics = true;
                });
                Console.WriteLine("已把 0A 内参写入 config。");
                return 0;
            }

            if (json.Contains("\"DeltaPitch\"") && json.Contains("\"MaxDeviationDeg\""))
            {
                var o = Json.ReadFile<Step0BOutput>(inputPath);
                if (!o.Passed) { Console.Error.WriteLine("该 0B 输出为未通过判据，拒绝写入 config。"); return 2; }
                UpdateConfig(configPath, deviceId, cfg => { cfg.NadirU = o.NadirU; cfg.NadirV = o.NadirV; cfg.DeltaPitch = o.DeltaPitch; cfg.DeltaRoll = o.DeltaRoll; cfg.HasMounting = true; });
                Console.WriteLine("已把 0B 天底点坐标(均值) + 安装角写入 config。");
                return 0;
            }

            if (json.Contains("\"PsiOffsetDeg\""))
            {
                var o = Json.ReadFile<Step0COutput>(inputPath);
                if (!o.Passed) { Console.Error.WriteLine("该 0C 输出为未通过判据，拒绝写入 config。"); return 2; }
                // 0C 还需要 α_board/D(来自输入 JSON)：优先用 --input-json 指定的原始输入，
                // 其次找输出同目录/上一级的 0C_input*.json，都找不到时用 config 现值
                double alpha = 0, decl = 0;
                TryRead0CBounds(inputJsonPath, inputPath, out alpha, out decl);
                UpdateConfig(configPath, deviceId, cfg =>
                {
                    cfg.PsiOffset = o.PsiOffsetDeg;
                    if (alpha != 0 || decl != 0) { cfg.AlphaBoard = alpha; cfg.MagneticDeclination = decl; }
                    cfg.HasHeading = true;
                });
                Console.WriteLine("已把 0C 航向写入 config。");
                return 0;
            }

            Console.Error.WriteLine("无法识别输出 JSON 类型(需 0A/0B/0C 输出)。0D 无 config 写入。");
            return 1;
        }

        /// <summary>回读 0C 输入里的 α_board 与 D：优先 --input-json 指定文件；
        /// 其次找输出同目录/上一级的 0C_input*.json(UI 流程输入在 acquired\、输出在 acquired\output\)。
        /// 都找不到时保持 0，调用方沿用 config 现值。</summary>
        private static void TryRead0CBounds(string inputJsonPath, string outputPath, out double alphaDeg, out double declDeg)
        {
            alphaDeg = 0; declDeg = 0;
            try
            {
                if (!string.IsNullOrEmpty(inputJsonPath) && File.Exists(inputJsonPath))
                {
                    string j = File.ReadAllText(inputJsonPath);
                    double a, dd;
                    if (TryExtractJsonNumber(j, "AlphaBoardDeg", out a)) alphaDeg = a;
                    if (TryExtractJsonNumber(j, "MagneticDeclinationDeg", out dd)) declDeg = dd;
                    if (alphaDeg != 0 || declDeg != 0) return;
                }
                string dir = Path.GetDirectoryName(outputPath);
                var searchDirs = new System.Collections.Generic.List<string> { dir ?? "." };
                string parent = (dir != null && !string.IsNullOrEmpty(Path.GetDirectoryName(dir)))
                    ? Path.GetDirectoryName(dir) : null;
                if (parent != null) searchDirs.Add(parent);
                foreach (var d in searchDirs)
                {
                    foreach (var f in Directory.GetFiles(d, "0C_input*.json"))
                    {
                        string j = File.ReadAllText(f);
                        double a, dd;
                        if (TryExtractJsonNumber(j, "AlphaBoardDeg", out a)) alphaDeg = a;
                        if (TryExtractJsonNumber(j, "MagneticDeclinationDeg", out dd)) declDeg = dd;
                        if (alphaDeg != 0 || declDeg != 0) return;
                    }
                }
            }
            catch { }
        }

        private static bool TryExtractJsonNumber(string json, string key, out double value)
        {
            value = 0;
            int idx = json.IndexOf("\"" + key + "\"", StringComparison.OrdinalIgnoreCase);
            if (idx < 0) return false;
            int colon = json.IndexOf(':', idx);
            if (colon < 0) return false;
            int start = colon + 1;
            while (start < json.Length && (char.IsWhiteSpace(json[start]) || json[start] == '"')) start++;
            int end = start;
            while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-' || json[end] == '+' ||
                                         json[end] == '.' || json[end] == 'e' || json[end] == 'E')) end++;
            return end > start && double.TryParse(json.Substring(start, end - start),
                System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out value);
        }

        // ---------- REPORT: 仅生成出厂校准报告(不重算) ----------
        /// <summary>
        /// 仅生成出厂校准报告：input 指向 0D 输出 JSON(或 0D 输入 JSON)，不重算 0D。
        /// 从 device_root/device_info/&lt;id&gt;/ 各步骤归档输出中自动汇总 0A RMS / 0B 最大偏差 / 0C 残差。
        /// </summary>
        private static int DoReport(string inputPath, string configPath, string deviceRoot, string deviceId, string reportPath)
        {
            if (string.IsNullOrEmpty(deviceId))
            {
                Console.Error.WriteLine("REPORT 步骤需要 --device-id 以定位归档与报告目录。");
                return 1;
            }

            Step0DOutput d0d = null;
            try { d0d = Json.ReadFile<Step0DOutput>(inputPath); }
            catch
            {
                // 输入可能是 0D 输入 JSON(含 Frames 而非结果)，此时无法出报告
                Console.Error.WriteLine("无法解析 0D 输出: " + inputPath + "（请选择 0D_output*.json）");
                return 1;
            }

            CalibrationConfig cfg = (configPath != null && File.Exists(configPath))
                ? Json.ReadFile<CalibrationConfig>(configPath)
                : new CalibrationConfig { DeviceId = deviceId };

            ReportSupplement sup = CollectSupplement(deviceRoot, deviceId, d0d);
            string md = ReportWriter.Build(cfg, d0d, sup);

            string target = reportPath;
            if (target == null && deviceRoot != null)
            {
                string dir = Path.Combine(deviceRoot, "device_info", deviceId, "factory_verification", "output");
                Directory.CreateDirectory(dir);
                target = Path.Combine(dir, "calibration_report_" + Paths.Timestamp() + ".md");
            }
            if (target == null)
            {
                Console.Error.WriteLine("无法确定报告输出路径，请指定 --report 或 --device-root。");
                return 1;
            }

            EnsureDir(target);
            File.WriteAllText(target, md, new UTF8Encoding(false));
            Console.WriteLine("出厂报告: " + target);
            Console.WriteLine(d0d != null && d0d.Passed ? "结果: 合格放行" : "结果: 未通过");
            return 0;
        }

        /// <summary>从各步骤归档输出中汇总报告补充信息。</summary>
        private static ReportSupplement CollectSupplement(string deviceRoot, string deviceId, Step0DOutput d0d)
        {
            var sup = new ReportSupplement();
            // 判据阈值兜底：归档输出缺回显字段时用当次 thresholds（§6.2 报告判据列显示实际值）
            sup.RmsLimitPx = Thresholds.RmsLimitPx;
            sup.ToleranceDegB = Thresholds.ToleranceDegB;
            sup.ToleranceDegC = Thresholds.ToleranceDegC;
            sup.AzimuthCountMin = Thresholds.AzimuthCountMin;
            sup.SigmaRotLimit_mm = Thresholds.SigmaRotLimit_mm;
            sup.AbsDevLimit_mm = Thresholds.AbsDevLimit_mm;
            sup.FinalAccuracyReq_mm = Thresholds.FinalAccuracyReq_mm;
            sup.Overridden = Thresholds.Overridden;
            if (d0d != null && d0d.PerAzimuth != null) sup.AzimuthCount = d0d.PerAzimuth.Count;

            if (string.IsNullOrEmpty(deviceRoot)) return sup;
            string baseDir = Path.Combine(deviceRoot, "device_info", deviceId);

            // 0A：重投影 RMS
            try
            {
                string f = FindLatestArchive(baseDir, "camera_calibration", "0A_output_");
                if (f != null)
                {
                    var o = Json.ReadFile<Step0AOutput>(f);
                    if (o.ReprojRms >= 0) sup.ReprojRms = o.ReprojRms;
                    if (o.RmsLimitPx > 0) sup.RmsLimitPx = o.RmsLimitPx;   // 归档回显优先于兜底
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("读取 0A 归档失败: " + ex.Message); }

            // 0B：各次最大偏差
            try
            {
                string f = FindLatestArchive(baseDir, "mounting_calibration", "0B_output_");
                if (f != null)
                {
                    var o = Json.ReadFile<Step0BOutput>(f);
                    if (o.MaxDeviationDeg >= 0) sup.MaxDeviationDeg = o.MaxDeviationDeg;
                    if (o.ToleranceDeg > 0) sup.ToleranceDegB = o.ToleranceDeg; // 归档回显优先于兜底
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("读取 0B 归档失败: " + ex.Message); }

            // 0C：最大残差
            try
            {
                string f = FindLatestArchive(baseDir, "heading_calibration", "0C_output_");
                if (f != null)
                {
                    var o = Json.ReadFile<Step0COutput>(f);
                    if (o.ResidualDeg >= 0) sup.HeadingResidualDeg = o.ResidualDeg;
                    if (o.PerAzimuth != null) sup.AzimuthCount = o.PerAzimuth.Count;
                    if (o.ToleranceDeg > 0) sup.ToleranceDegC = o.ToleranceDeg;   // 归档回显优先于兜底
                    if (o.AzimuthCountMin > 0) sup.AzimuthCountMin = o.AzimuthCountMin;
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("读取 0C 归档失败: " + ex.Message); }

            // 台基准溯源与作业信息：从 report_supplement.json 读取(可选)
            try
            {
                string f = Path.Combine(baseDir, "report_supplement.json");
                if (File.Exists(f))
                {
                    var s = Json.ReadFile<ReportSupplement>(f);
                    if (s != null)
                    {
                        sup.TargetBoardCertNo = s.TargetBoardCertNo;
                        sup.TargetBoardCertExpiry = s.TargetBoardCertExpiry;
                        sup.AlphaBoardCertNo = s.AlphaBoardCertNo;
                        sup.AlphaBoardCertExpiry = s.AlphaBoardCertExpiry;
                        sup.Model = s.Model;
                        sup.SerialNumber = s.SerialNumber;
                        sup.CameraModel = s.CameraModel;
                        sup.Operator = s.Operator;
                        sup.AmbientTemp = s.AmbientTemp;
                        sup.AmbientHumidity = s.AmbientHumidity;
                        if (s.AzimuthCount > 0) sup.AzimuthCount = s.AzimuthCount;
                    }
                }
            }
            catch (Exception ex) { Console.Error.WriteLine("读取 report_supplement.json 失败: " + ex.Message); }

            return sup;
        }

        /// <summary>查找指定目录下最新的匹配前缀的归档文件。</summary>
        private static string FindLatestArchive(string baseDir, string stepDir, string prefix)
        {
            string dir = Path.Combine(baseDir, stepDir, "output");
            if (!Directory.Exists(dir)) return null;
            string[] files = Directory.GetFiles(dir, prefix + "*.json");
            if (files.Length == 0) return null;
            string latest = null; DateTime best = DateTime.MinValue;
            foreach (var f in files)
            {
                var t = File.GetLastWriteTime(f);
                if (t > best) { best = t; latest = f; }
            }
            return latest;
        }

        // ---------- 配置读写 ----------
        private static void UpdateConfig(string configPath, string deviceId, Action<CalibrationConfig> mutate)
        {
            CalibrationConfig cfg;
            if (File.Exists(configPath))
            {
                // 读失败必须中止：静默重建会用空白 config 覆盖文件，0A/0B/0C 已有成果与证书全部丢失(T15)。
                try { cfg = Json.ReadFile<CalibrationConfig>(configPath); }
                catch (Exception ex)
                {
                    throw new InvalidOperationException(
                        "calibration_config.json 解析失败，拒绝写入以免覆盖已有标定成果。请修复或移走该文件后重试：" + configPath
                        + " (" + ex.Message + ")");
                }
            }
            else cfg = new CalibrationConfig();
            if (string.IsNullOrEmpty(cfg.DeviceId)) cfg.DeviceId = deviceId;
            mutate(cfg);
            cfg.CalibratedAtUtc = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ");
            Json.WriteFile(configPath, cfg);
            Console.WriteLine("已更新配置: " + configPath);
        }

        /// <summary>
        /// 把台基准证书从 device_info/&lt;id&gt;/report_supplement.json 同步进 calibration_config.json。
        /// 证书属于台基准溯源，写进 config 后复检可直接从 config 追溯；缺失则不写。
        /// </summary>
        private static void SyncCertsToConfig(string configPath, string deviceRoot, string deviceId)
        {
            if (configPath == null || deviceRoot == null || deviceId == null) return;
            string f = Path.Combine(deviceRoot, "device_info", deviceId, "report_supplement.json");
            if (!File.Exists(f)) return;

            ReportSupplement s;
            try { s = Json.ReadFile<ReportSupplement>(f); }
            catch { return; }
            if (s == null) return;

            bool any = !string.IsNullOrEmpty(s.TargetBoardCertNo) || !string.IsNullOrEmpty(s.AlphaBoardCertNo);
            if (!any) return;

            UpdateConfig(configPath, deviceId, cfg =>
            {
                if (!string.IsNullOrEmpty(s.TargetBoardCertNo))
                { cfg.TargetBoardCertNo = s.TargetBoardCertNo; cfg.TargetBoardCertExpiry = s.TargetBoardCertExpiry; }
                if (!string.IsNullOrEmpty(s.AlphaBoardCertNo))
                { cfg.AlphaBoardCertNo = s.AlphaBoardCertNo; cfg.AlphaBoardCertExpiry = s.AlphaBoardCertExpiry; }
            });
        }

        // ---------- 工具 ----------
        private static void EnsureDir(string path)
        {
            var d = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(d)) Directory.CreateDirectory(d);
        }

        private static System.Collections.Generic.Dictionary<string, string> ParseArgs(string[] args)
        {
            var d = new System.Collections.Generic.Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith("--"))
                {
                    string key = args[i].Substring(2);
                    string val = (i + 1 < args.Length && !args[i + 1].StartsWith("--")) ? args[++i] : "true";
                    d[key] = val;
                }
            }
            return d;
        }

        private static void PrintUsage()
        {
            Console.Error.WriteLine("用法: dsat_cal.Engine.exe --step 0A|0B|0C|0D|APPLY_CONFIG|REPORT --input in.json --output out.json [--config cfg.json] [--device-root DIR] [--device-id ID] [--report report.md] [--no-config] [--thresholds thresholds.json]");
            Console.Error.WriteLine("  --no-config: 0A/0B/0C 只解算+归档，不写 config(供 UI 结果确认流程)。");
            Console.Error.WriteLine("  APPLY_CONFIG: --input 指向 0A/0B/0C 输出 JSON，把合格结果回填 config(Passed=false 拒绝)。");
            Console.Error.WriteLine("  REPORT: 仅生成出厂校准报告。--input 指向 0D 输出 JSON(如 0D_output_*.json)，不重算 0D。");
            Console.Error.WriteLine("  --thresholds: 约束指标文件(calibration_thresholds.json)；缺省用内置默认(§6.2)。");
        }
    }
}
