using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;

namespace dsat_cal.UI.Acquisition
{
    /// <summary>读取 calibration_config.json 中的相机内参(供真实采集使用)。</summary>
    public static class ConfigLoader
    {
        [DataContract]
        private sealed class ConfigMirror
        {
#pragma warning disable 0649 // 由反序列化赋值
            [DataMember] public double Fx, Fy, Cx, Cy, K1, K2, P1, P2;
            [DataMember] public int ImageWidth, ImageHeight;
            [DataMember] public bool HasIntrinsics, HasMounting, HasHeading;
            [DataMember] public double DeltaPitch, DeltaRoll, PsiOffset;
            [DataMember] public double NadirU, NadirV;           // 天底点像素(0B 产出，对点方案原点)
            [DataMember] public double CrosshairSpacingMm;       // 角标点距(mm)
            [DataMember] public double ScaleMmPerPixel;          // 角标反推尺度(mm/px，0D 通过后由引擎持久化)
#pragma warning restore 0649
        }

        /// <summary>返回 config 中的内参(扁平顶层字段)；文件不存在/无内参/解析失败时返回 null。</summary>
        public static CameraIntrinsics LoadIntrinsics(string configPath)
        {
            try
            {
                if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath)) return null;
                using (var fs = File.OpenRead(configPath))
                {
                    var ser = new DataContractJsonSerializer(typeof(ConfigMirror));
                    var c = (ConfigMirror)ser.ReadObject(fs);
                    if (c == null || c.Fx <= 0) return null;
                    return new CameraIntrinsics
                    {
                        Fx = c.Fx, Fy = c.Fy, Cx = c.Cx, Cy = c.Cy,
                        K1 = c.K1, K2 = c.K2, P1 = c.P1, P2 = c.P2,
                        ImageWidth = c.ImageWidth, ImageHeight = c.ImageHeight
                    };
                }
            }
            catch (Exception ex)
            {
                // T15：区分"文件不存在"与"文件损坏"——损坏时明确告警，不能静默当没有
                System.Diagnostics.Trace.WriteLine("config 解析失败(" + configPath + "): " + ex.Message);
                LastError = "calibration_config.json 解析失败(文件损坏？): " + ex.Message;
                return null;
            }
        }

        /// <summary>最近一次加载失败的原因(损坏与不存在可区分)；null=无错误。</summary>
        public static string LastError { get; private set; }

        /// <summary>读取 config 的标定进度标志(0A/0B/0C 是否完成)；文件不存在/损坏返回全 false。供界面流程总览状态灯使用。</summary>
        public static bool[] LoadProgressFlags(string configPath)
        {
            var c = ReadConfig(configPath);
            return new[] { c != null && c.HasIntrinsics, c != null && c.HasMounting, c != null && c.HasHeading };
        }

        /// <summary>约束指标文件路径(与 config 同级)；UI/采集编排统一从这里读阈值。</summary>
        public static string ThresholdsPathFor(string configPath)
        {
            string dir = string.IsNullOrEmpty(configPath)
                ? AppDomain.CurrentDomain.BaseDirectory
                : System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(configPath));
            return System.IO.Path.Combine(dir ?? "", "calibration_thresholds.json");
        }

        /// <summary>加载约束指标(§6.2)：文件缺失用内置默认；损坏抛异常(改阈值=改放行门，不允许静默回默认)。</summary>
        public static CalibrationThresholds LoadThresholds(string configPath)
        {
            string p = ThresholdsPathFor(configPath);
            var t = CalibrationThresholds.Load(p);
            if (t == null) return new CalibrationThresholds(); // 规范默认(R=1mm)
            t.Validate();
            return t;
        }

        /// <summary>
        /// 前置依赖检查(T3 统一入口)。采集/执行前调用，返回缺失项列表(空 = 通过)。
        /// 真实数据源下内参缺失/台基准量未录入均属硬阻断——占位值解出的标定量整体作废。
        /// </summary>
        /// <param name="s">采集设置(含台基准量与数据源模式)。</param>
        /// <param name="step">"0A" | "0B" | "0C0D" | "0D"</param>
        public static List<string> CheckPrerequisites(AcquisitionSettings s, string step)
        {
            var missing = new List<string>();
            bool sim = s.SimulationMode;

            // 0B/0C/0D 依赖 0A 内参(真实源)
            if (step == "0B" || step == "0C0D" || step == "0D")
            {
                if (!sim)
                {
                    var k = LoadIntrinsics(ConfigPath);
                    if (k == null)
                        missing.Add("相机内参未就绪(calibration_config.json 无 Fx>0 的内参)。请先完成 Step 0A 相机内参标定。");
                }
            }

            // 0C/0D 依赖台基准量 α_board / D(真实源；录错直接污染 ψ_offset 与 offset_pnp 真值)
            if (step == "0C0D")
            {
                if (!sim)
                {
                    if (s.RealAlphaBoardDeg <= 0 || s.RealAlphaBoardDeg >= 360)
                        missing.Add("板真方位 α_board 未录入(须 0~360°，按台基准证书)。请在『采集编排』录入 α板方位°。");
                    if (s.RealDeclinationDeg < -30 || s.RealDeclinationDeg > 30)
                        missing.Add("磁偏角 D 未录入(东偏为正，典型 ±30° 内)。请在『采集编排』录入 磁偏角D°。");
                }
            }

            // 0D 执行前：0A/0B/0C 成果必须齐(config 的 Has* 标志；模拟源跳过)
            if (step == "0D" && !sim)
            {
                var c = ReadConfig(ConfigPath);
                if (c == null)
                {
                    missing.Add("calibration_config.json 不存在，0D 无法校验标定成果。请先完成 Step 0A/0B/0C。");
                }
                else
                {
                    if (!c.HasIntrinsics) missing.Add("Step 0A 未完成(config.HasIntrinsics=false)。");
                    if (!c.HasMounting) missing.Add("Step 0B 未完成(config.HasMounting=false)。");
                    if (!c.HasHeading) missing.Add("Step 0C 未完成(config.HasHeading=false)。");
                }
            }

            return missing;
        }

        /// <summary>加载 config 中的安装角与航向偏置(供 0D 输入预填)；文件不存在/未标定时返回 (0,0,0,false)。</summary>
        public static void LoadMountingHeading(string configPath, out double deltaPitch, out double deltaRoll, out double psiOffset, out bool hasAll)
        {
            deltaPitch = 0; deltaRoll = 0; psiOffset = 0; hasAll = false;
            try
            {
                if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath)) return;
                using (var fs = File.OpenRead(configPath))
                {
                    var ser = new DataContractJsonSerializer(typeof(ConfigMirror));
                    var c = (ConfigMirror)ser.ReadObject(fs);
                    if (c != null && c.HasMounting && c.HasHeading)
                    {
                        deltaPitch = c.DeltaPitch; deltaRoll = c.DeltaRoll; psiOffset = c.PsiOffset;
                        hasAll = true;
                    }
                }
            }
            catch { }
        }

        /// <summary>
        /// 读取 config 的天底点(0B) + 角标尺度(0D 持久化)（对点方案 0D 解算参数）。
        /// 文件不存在/未标定返回 (0,0,0)。
        /// </summary>
        public static void LoadNadirScale(string configPath, out double nadirU, out double nadirV, out double scaleMmPerPixel)
        {
            nadirU = 0; nadirV = 0; scaleMmPerPixel = 0;
            try
            {
                if (string.IsNullOrEmpty(configPath) || !File.Exists(configPath)) return;
                using (var fs = File.OpenRead(configPath))
                {
                    var ser = new DataContractJsonSerializer(typeof(ConfigMirror));
                    var c = (ConfigMirror)ser.ReadObject(fs);
                    if (c != null && c.HasMounting)
                    {
                        nadirU = c.NadirU; nadirV = c.NadirV;
                        if (c.ScaleMmPerPixel > 0) scaleMmPerPixel = c.ScaleMmPerPixel;
                    }
                }
            }
            catch { }
        }

        /// <summary>config 路径由主界面注入(供依赖检查读取)。</summary>
        public static string ConfigPath { get; set; }

        private static ConfigMirror ReadConfig(string path)
        {
            try
            {
                if (string.IsNullOrEmpty(path) || !File.Exists(path)) return null;
                using (var fs = File.OpenRead(path))
                {
                    var ser = new DataContractJsonSerializer(typeof(ConfigMirror));
                    return (ConfigMirror)ser.ReadObject(fs);
                }
            }
            catch { return null; }
        }
    }
}
