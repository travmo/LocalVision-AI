using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace CodeProject.AI.Server.Backend
{
    /// <summary>Bounded CSV writer for telemetry aggregates and raw resource samples.</summary>
    public sealed class TelemetryCsv
    {
        private readonly StringBuilder _output = new();
        private readonly string _kind;
        private readonly string? _series;
        private const int MaxCharacters = 16 * 1024 * 1024;
        private static readonly string[] ResourceFields = { "cpuPercent", "workingSetBytes", "managedHeapBytes",
            "cgroupCpuPercent", "cgroupMemoryBytes", "cgroupMemoryLimitBytes", "cgroupCpuQuotaCores",
            "workerWorkingSetBytes", "workerCpuPercent" };

        /// <summary>Creates a bounded export writer for the requested telemetry type.</summary>
        public TelemetryCsv(string kind, string? series)
        {
            _kind = kind;
            _series = series;
            _output.Append(kind switch
            {
                "inference" => "timestampUtc,source,series,requests,successes,failures,meanMs,maxMs",
                "resources" => "timestampUtc,source," + string.Join(",", ResourceFields),
                "workers" => "timestampUtc,source,moduleId,pid,startedUtc,workingSetBytes,cpuPercent,observedReplacements",
                _ => throw new ArgumentException("Unknown export type.")
            }).Append("\r\n");
        }

        // Protect untrusted text from spreadsheet formula interpretation, and quote CSV delimiters.
        /// <summary>Quotes text fields and protects against spreadsheet formula interpretation.</summary>
        public static string Escape(string value)
        {
            if (value.Length > 0 && ("=+-@\t\r\n".IndexOf(value[0]) >= 0 ||
                (value.TrimStart().Length > 0 && "=+-@".IndexOf(value.TrimStart()[0]) >= 0)))
                value = "'" + value;
            return "\"" + value.Replace("\"", "\"\"") + "\"";
        }

        private static string Field(JsonElement row, string key)
        {
            if (!row.TryGetProperty(key, out var value)) return "";
            return value.ValueKind switch
            {
                JsonValueKind.String => Escape(value.GetString() ?? ""),
                JsonValueKind.Number => value.GetRawText(),
                _ => ""
            };
        }

        private void Line(params string[] fields)
        {
            string line = string.Join(",", fields);
            if (_output.Length + line.Length + 2 > MaxCharacters)
                throw new IOException("CSV size limit exceeded; select a shorter window.");
            _output.Append(line).Append("\r\n");
        }

        /// <summary>Adds one original telemetry row from the archive or live session.</summary>
        public void Add(JsonElement row, string source)
        {
            if (_kind == "inference")
            {
                string? name = source == "archive" ? row.GetProperty("series").GetString() : _series;
                if (!string.Equals(name, _series, StringComparison.OrdinalIgnoreCase)) return;
                long count = row.GetProperty("requests").GetInt64();
                long success = row.GetProperty("successes").GetInt64();
                if (count <= 0 || success < 0 || success > count) return;
                double mean = source == "archive" ? row.GetProperty("totalMs").GetInt64() / (double)count :
                    row.GetProperty("meanMs").GetDouble();
                Line(Field(row,"minuteUtc"),source,Escape(name ?? ""),count.ToString(CultureInfo.InvariantCulture),
                    success.ToString(CultureInfo.InvariantCulture),(count-success).ToString(CultureInfo.InvariantCulture),
                    mean.ToString("R",CultureInfo.InvariantCulture),Field(row,"maxMs"));
            }
            else if (_kind == "resources")
            {
                var fields = new string[ResourceFields.Length+2];
                fields[0] = Field(row,"timestampUtc"); fields[1] = source;
                for (int i=0; i<ResourceFields.Length; i++) fields[i+2] = Field(row,ResourceFields[i]);
                Line(fields);
            }
            else if (row.TryGetProperty("workers", out var workers) && workers.ValueKind == JsonValueKind.Array)
            {
                foreach (var worker in workers.EnumerateArray())
                    Line(Field(row,"timestampUtc"),source,Field(worker,"moduleId"),Field(worker,"pid"),
                        Field(worker,"startedUtc"),Field(worker,"workingSetBytes"),Field(worker,"cpuPercent"),
                        Field(worker,"observedReplacements"));
            }
        }

        /// <summary>Returns the completed CSV encoded as UTF-8.</summary>
        public byte[] ToBytes() => Encoding.UTF8.GetBytes(_output.ToString());
    }
}
