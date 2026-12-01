using System;
using System.IO;
using System.Runtime.Serialization.Json;
using System.Text;

namespace dsat_cal.Shared.Engine
{
    /// <summary>零依赖 JSON 读写（DataContractJsonSerializer）。</summary>
    public static class Json
    {
        public static T ReadFile<T>(string path)
        {
            using (var fs = File.OpenRead(path))
            {
                var ser = new DataContractJsonSerializer(typeof(T));
                return (T)ser.ReadObject(fs);
            }
        }

        /// <summary>
        /// 序列化为缩进格式的 JSON 文本。
        /// <para>WriteIndented=true：产物供人工查阅（校准台留档、报告溯源），压成一行不可读。</para>
        /// </summary>
        public static string ToJson<T>(T obj)
        {
            using (var ms = new MemoryStream())
            {
                var settings = new DataContractJsonSerializerSettings { UseSimpleDictionaryFormat = true };
                var ser = new DataContractJsonSerializer(typeof(T), settings);
                ser.WriteObject(ms, obj);
                return Format(Encoding.UTF8.GetString(ms.ToArray()));   // 缩进排版
            }
        }

        public static void WriteFile<T>(string path, T obj)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, ToJson(obj), new UTF8Encoding(false));
        }

        /// <summary>
        /// 格式化任意 JSON 文本（缩进 2 空格）。用于把外部/历史生成的一行式 JSON 归整为可读格式。
        /// <para>自实现最小缩进器：只按字符串外部的 { } [ ] , : 换行缩进，不改动字符串内容；
        /// 解析失败时原样返回（不因排版丢失数据）。</para>
        /// </summary>
        public static string Format(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return json;
            var sb = new StringBuilder();
            int indent = 0;
            bool inString = false, escaped = false;
            int i = 0;
            foreach (char c in json)
            {
                if (inString)
                {
                    sb.Append(c);
                    if (escaped) escaped = false;
                    else if (c == '\\') escaped = true;
                    else if (c == '"') inString = false;
                    i++;
                    continue;
                }
                switch (c)
                {
                    case '"':
                        inString = true; sb.Append(c); break;
                    case '{':
                    case '[':
                        sb.Append(c);
                        // 紧跟的 '}' / ']' 表示空容器，不换行
                        if (!IsEmptyContainerNext(json, i + 1)) { sb.Append('\n'); indent++; sb.Append(' ', indent * 2); }
                        break;
                    case '}':
                    case ']':
                        if (indent > 0) { indent--; sb.Append('\n').Append(' ', indent * 2); }
                        sb.Append(c);
                        break;
                    case ',':
                        sb.Append(c).Append('\n').Append(' ', indent * 2);
                        break;
                    case ':':
                        sb.Append(": ");
                        break;
                    case ' ':
                    case '\t':
                    case '\r':
                    case '\n':
                        // 字符串外的空白一律丢弃，避免重排版后出现多余空行
                        break;
                    default:
                        sb.Append(c);
                        break;
                }
                i++;
            }
            return sb.ToString();
        }

        /// <summary>判断 json 中指定位置之后是否紧跟与开括号配对的闭括号（空容器）。</summary>
        private static bool IsEmptyContainerNext(string json, int pos)
        {
            for (int i = pos; i < json.Length; i++)
            {
                char c = json[i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') continue;
                return c == '}' || c == ']';
            }
            return false;
        }
    }
}
