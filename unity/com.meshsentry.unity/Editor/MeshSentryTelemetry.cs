using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace MeshSentry.Unity.Editor
{
    /// <summary>
    /// Tiny allocation-light reader for the flat JSON object emitted by the native core.
    /// Deliberately dependency-free: the Unity package must not pull in Newtonsoft/System.Text.Json.
    /// </summary>
    public sealed class MeshSentryTelemetry
    {
        private readonly Dictionary<string, string> _values = new Dictionary<string, string>(StringComparer.Ordinal);

        public bool Has(string key) => _values.ContainsKey(key);

        public string RawJson { get; private set; } = string.Empty;

        public static MeshSentryTelemetry Parse(string json)
        {
            var telemetry = new MeshSentryTelemetry { RawJson = json ?? string.Empty };
            if (string.IsNullOrEmpty(json)) return telemetry;

            int i = 0;
            SkipWhitespace(json, ref i);
            if (i >= json.Length || json[i] != '{') return telemetry;
            i++;

            while (i < json.Length)
            {
                SkipWhitespace(json, ref i);
                if (i >= json.Length) break;
                if (json[i] == '}') break;
                if (json[i] != '"') { i++; continue; }

                string key = ReadString(json, ref i);
                SkipWhitespace(json, ref i);
                if (i >= json.Length || json[i] != ':') break;
                i++;
                SkipWhitespace(json, ref i);
                if (i >= json.Length) break;

                string value;
                if (json[i] == '"')
                {
                    value = ReadString(json, ref i);
                }
                else
                {
                    int start = i;
                    while (i < json.Length && json[i] != ',' && json[i] != '}') i++;
                    value = json.Substring(start, i - start).Trim();
                }

                telemetry._values[key] = value;

                SkipWhitespace(json, ref i);
                if (i < json.Length && json[i] == ',') i++;
            }

            return telemetry;
        }

        public string GetString(string key, string fallback = "")
            => _values.TryGetValue(key, out string value) ? Unescape(value) : fallback;

        public double GetDouble(string key, double fallback = 0.0)
        {
            if (!_values.TryGetValue(key, out string value)) return fallback;
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
                ? parsed
                : fallback;
        }

        public int GetInt(string key, int fallback = 0)
        {
            double value = GetDouble(key, fallback);
            if (double.IsNaN(value) || double.IsInfinity(value)) return fallback;
            if (value > int.MaxValue) return int.MaxValue;
            if (value < int.MinValue) return int.MinValue;
            return (int)Math.Round(value);
        }

        public bool GetBool(string key, bool fallback = false)
        {
            if (!_values.TryGetValue(key, out string value)) return fallback;
            if (string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)) return true;
            if (string.Equals(value, "false", StringComparison.OrdinalIgnoreCase)) return false;
            return GetDouble(key, fallback ? 1.0 : 0.0) != 0.0;
        }

        public IEnumerable<KeyValuePair<string, string>> All => _values;

        private static void SkipWhitespace(string json, ref int i)
        {
            while (i < json.Length && char.IsWhiteSpace(json[i])) i++;
        }

        private static string ReadString(string json, ref int i)
        {
            // caller guarantees json[i] == '"'
            i++;
            var sb = new StringBuilder();
            while (i < json.Length)
            {
                char c = json[i++];
                if (c == '"') break;
                if (c == '\\' && i < json.Length)
                {
                    char esc = json[i++];
                    switch (esc)
                    {
                        case '"': sb.Append('"'); break;
                        case '\\': sb.Append('\\'); break;
                        case '/': sb.Append('/'); break;
                        case 'b': sb.Append('\b'); break;
                        case 'f': sb.Append('\f'); break;
                        case 'n': sb.Append('\n'); break;
                        case 'r': sb.Append('\r'); break;
                        case 't': sb.Append('\t'); break;
                        case 'u':
                            if (i + 4 <= json.Length)
                            {
                                string hex = json.Substring(i, 4);
                                if (ushort.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort code))
                                    sb.Append((char)code);
                                i += 4;
                            }
                            break;
                        default: sb.Append(esc); break;
                    }
                }
                else
                {
                    sb.Append(c);
                }
            }
            return sb.ToString();
        }

        private static string Unescape(string value)
            => value.IndexOf('\\') >= 0 ? value.Replace("\\\"", "\"").Replace("\\\\", "\\") : value;
    }
}
