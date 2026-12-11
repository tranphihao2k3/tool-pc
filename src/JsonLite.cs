using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace LapDoctor
{
    public static class JsonLite
    {
        public static string Serialize(object obj)
        {
            var sb = new StringBuilder(4096);
            WriteValue(sb, obj);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object val)
        {
            if (val == null || val is DBNull)
            {
                sb.Append("null");
                return;
            }
            string s = val as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }
            if (val is bool)
            {
                sb.Append(((bool)val) ? "true" : "false");
                return;
            }
            if (val is int || val is long || val is short || val is byte || val is uint || val is ulong || val is ushort || val is sbyte)
            {
                sb.Append(Convert.ToString(val, CultureInfo.InvariantCulture));
                return;
            }
            if (val is float)
            {
                float f = (float)val;
                if (float.IsNaN(f) || float.IsInfinity(f)) sb.Append("0");
                else sb.Append(f.ToString("0.##", CultureInfo.InvariantCulture));
                return;
            }
            if (val is double)
            {
                double d = (double)val;
                if (double.IsNaN(d) || double.IsInfinity(d)) sb.Append("0");
                else sb.Append(d.ToString("0.##", CultureInfo.InvariantCulture));
                return;
            }
            if (val is decimal)
            {
                sb.Append(((decimal)val).ToString(CultureInfo.InvariantCulture));
                return;
            }
            IDictionary dict = val as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry de in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(de.Key));
                    sb.Append(':');
                    WriteValue(sb, de.Value);
                }
                sb.Append('}');
                return;
            }
            IEnumerable enumerable = val as IEnumerable;
            if (enumerable != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in enumerable)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item);
                }
                sb.Append(']');
                return;
            }

            // Reflection fallback for anonymous / POCO types
            var type = val.GetType();
            var props = type.GetProperties();
            sb.Append('{');
            bool firstProp = true;
            foreach (var p in props)
            {
                if (!p.CanRead) continue;
                if (!firstProp) sb.Append(',');
                firstProp = false;
                WriteString(sb, p.Name);
                sb.Append(':');
                object pv = null;
                try { pv = p.GetValue(val, null); } catch { }
                WriteValue(sb, pv);
            }
            sb.Append('}');
        }

        public static void WriteString(StringBuilder sb, string s)
        {
            if (s == null) { sb.Append("null"); return; }
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32)
                            sb.AppendFormat("\\u{0:x4}", (int)c);
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        // Simple flat JSON object reader for POST requests
        public static Dictionary<string, string> ParseFlatObject(string json)
        {
            var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrWhiteSpace(json)) return res;
            int i = 0, n = json.Length;
            while (i < n && json[i] != '{') i++;
            i++;
            while (i < n)
            {
                while (i < n && (char.IsWhiteSpace(json[i]) || json[i] == ',')) i++;
                if (i >= n || json[i] == '}') break;
                string key = ReadJsonToken(json, ref i);
                while (i < n && (char.IsWhiteSpace(json[i]) || json[i] == ':')) i++;
                string val = ReadJsonToken(json, ref i);
                if (key != null) res[key] = val ?? "";
            }
            return res;
        }

        private static string ReadJsonToken(string s, ref int i)
        {
            int n = s.Length;
            while (i < n && char.IsWhiteSpace(s[i])) i++;
            if (i >= n) return null;
            if (s[i] == '"')
            {
                i++;
                var sb = new StringBuilder();
                while (i < n)
                {
                    char c = s[i++];
                    if (c == '"') break;
                    if (c == '\\' && i < n)
                    {
                        char esc = s[i++];
                        if (esc == 'n') sb.Append('\n');
                        else if (esc == 'r') sb.Append('\r');
                        else if (esc == 't') sb.Append('\t');
                        else if (esc == 'u' && i + 4 <= n)
                        {
                            int code;
                            if (int.TryParse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                sb.Append((char)code);
                            i += 4;
                        }
                        else sb.Append(esc);
                    }
                    else sb.Append(c);
                }
                return sb.ToString();
            }
            else if (s[i] == '[')
            {
                int depth = 0;
                int start = i;
                while (i < n)
                {
                    if (s[i] == '[') depth++;
                    else if (s[i] == ']') { depth--; if (depth == 0) { i++; break; } }
                    i++;
                }
                return s.Substring(start, i - start);
            }
            else
            {
                int start = i;
                while (i < n && s[i] != ',' && s[i] != '}' && !char.IsWhiteSpace(s[i])) i++;
                string raw = s.Substring(start, i - start);
                return raw == "null" ? "" : raw;
            }
        }
    }
}
