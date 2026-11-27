using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

namespace dsat.DataProcessing.PostProcessing
{
    /// <summary>
    /// CSV 解析统计（用于诊断坏行，避免"坏数据静默变 0"）。
    /// </summary>
    public sealed class CsvParseStats
    {
        public int TotalLines { get; set; }
        public int AcceptedLines { get; set; }
        public int SkippedNonDataLines { get; set; }
        public int SkippedBadColumnCount { get; set; }
        public int SkippedBadTimestamp { get; set; }
        public int SkippedStatusNotOk { get; set; }
        public int NumericFieldFailures { get; set; }

        public override string ToString()
        {
            return string.Format(CultureInfo.InvariantCulture,
                "total={0} accepted={1} nonData={2} badCols={3} badTime={4} badStatus={5} numFail={6}",
                TotalLines, AcceptedLines, SkippedNonDataLines, SkippedBadColumnCount,
                SkippedBadTimestamp, SkippedStatusNotOk, NumericFieldFailures);
        }
    }

    public static class CsvParser
    {
        private static double ParseDouble(string s, ref int failures)
        {
            if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double val))
                return val;
            if (!string.IsNullOrWhiteSpace(s))
                failures++;
            return 0.0;
        }

        private static long ParseLong(string s, ref int failures)
        {
            if (long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out long val))
                return val;
            if (!string.IsNullOrWhiteSpace(s))
                failures++;
            return 0L;
        }

        // Strip Excel ="..." formula wrapper if present
        private static string StripExcelQuote(string s)
        {
            s = s.Trim();
            if (s.StartsWith("=\"") && s.EndsWith("\""))
                return s.Substring(2, s.Length - 3);
            return s.Trim('"');
        }

        private static readonly string[] TimestampFormats = new string[]
        {
            "yyyy/MM/dd HH:mm:ss.fff",
            "yyyy-MM-dd HH:mm:ss.fff"
        };

        private static bool TryParseTimestamp(string raw, out DateTime result)
        {
            string clean = StripExcelQuote(raw);
            return DateTime.TryParseExact(clean, TimestampFormats,
                CultureInfo.InvariantCulture, DateTimeStyles.None, out result);
        }

        public static List<ImuSample> ParseImuCsv(string filePath)
        {
            return ParseImuCsv(filePath, null);
        }

        /// <summary>
        /// 流式解析 IMU CSV（逐行读取，避免整文件入内存）。
        /// </summary>
        public static List<ImuSample> ParseImuCsv(string filePath, CsvParseStats stats)
        {
            var results = new List<ImuSample>();
            bool headerSkipped = false;

            using (var reader = new StreamReader(filePath))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (stats != null) stats.TotalLines++;

                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                    {
                        if (stats != null) stats.SkippedNonDataLines++;
                        continue;
                    }

                    if (!headerSkipped)
                    {
                        headerSkipped = true;
                        if (stats != null) stats.SkippedNonDataLines++;
                        continue;
                    }

                    var parts = line.Split(',');
                    if (parts.Length < 21)
                    {
                        if (stats != null) stats.SkippedBadColumnCount++;
                        continue;
                    }

                    DateTime timestamp;
                    if (!TryParseTimestamp(parts[1], out timestamp))
                    {
                        if (stats != null) stats.SkippedBadTimestamp++;
                        continue;
                    }

                    int numFail = 0;
                    var sample = new ImuSample
                    {
                        Timestamp = timestamp,
                        AccX = ParseDouble(parts[4], ref numFail),
                        AccY = ParseDouble(parts[5], ref numFail),
                        AccZ = ParseDouble(parts[6], ref numFail),
                        GyroX = ParseDouble(parts[7], ref numFail),
                        GyroY = ParseDouble(parts[8], ref numFail),
                        GyroZ = ParseDouble(parts[9], ref numFail),
                        AngleX = ParseDouble(parts[10], ref numFail),
                        AngleY = ParseDouble(parts[11], ref numFail),
                        AngleZ = ParseDouble(parts[12], ref numFail),
                        MagX = ParseDouble(parts[13], ref numFail),
                        MagY = ParseDouble(parts[14], ref numFail),
                        MagZ = ParseDouble(parts[15], ref numFail),
                        Q0 = ParseDouble(parts[17], ref numFail),
                        Q1 = ParseDouble(parts[18], ref numFail),
                        Q2 = ParseDouble(parts[19], ref numFail),
                        Q3 = ParseDouble(parts[20], ref numFail)
                    };
                    if (stats != null)
                    {
                        stats.NumericFieldFailures += numFail;
                        stats.AcceptedLines++;
                    }
                    results.Add(sample);
                }
            }

            return results;
        }

        public static List<CameraFrame> ParseCameraCsv(string filePath)
        {
            return ParseCameraCsv(filePath, null);
        }

        /// <summary>
        /// 流式解析相机 CSV（逐行读取）。
        /// </summary>
        public static List<CameraFrame> ParseCameraCsv(string filePath, CsvParseStats stats)
        {
            var results = new List<CameraFrame>();
            bool headerSkipped = false;

            using (var reader = new StreamReader(filePath))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (stats != null) stats.TotalLines++;

                    if (string.IsNullOrWhiteSpace(line) || line.StartsWith("#"))
                    {
                        if (stats != null) stats.SkippedNonDataLines++;
                        continue;
                    }

                    if (!headerSkipped)
                    {
                        headerSkipped = true;
                        if (stats != null) stats.SkippedNonDataLines++;
                        continue;
                    }

                    var parts = line.Split(',');
                    if (parts.Length < 7)
                    {
                        if (stats != null) stats.SkippedBadColumnCount++;
                        continue;
                    }

                    if (parts[6].Trim() != "OK")
                    {
                        if (stats != null) stats.SkippedStatusNotOk++;
                        continue;
                    }

                    DateTime timestamp;
                    if (!TryParseTimestamp(parts[1], out timestamp))
                    {
                        if (stats != null) stats.SkippedBadTimestamp++;
                        continue;
                    }

                    int numFail = 0;
                    var frame = new CameraFrame
                    {
                        Timestamp = timestamp,
                        ElapsedMs = ParseDouble(parts[2], ref numFail),
                        FileName = parts[3].Trim(),
                        FilePath = parts[4].Trim(),
                        FileSize = ParseLong(parts[5], ref numFail),
                        Success = true
                    };
                    if (stats != null)
                    {
                        stats.NumericFieldFailures += numFail;
                        stats.AcceptedLines++;
                    }
                    results.Add(frame);
                }
            }

            return results;
        }
    }
}
