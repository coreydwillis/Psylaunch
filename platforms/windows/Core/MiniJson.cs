// MIT License - Copyright (c) 2026 Psylaunch contributors
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Psylaunch
{
    public static class MiniJson
    {
        const int MaxDepth = 64;

        public static object Parse(string text)
        {
            if (text == null) throw new FormatException("JSON text is null");
            int i = 0;
            object v = ReadValue(text, ref i, 0);
            Skip(text, ref i);
            if (i != text.Length)
                throw Error(text, i, "unexpected text after value");
            return v;
        }

        static FormatException Error(string s, int i, string what)
        {
            int line = 1;
            for (int k = 0; k < i && k < s.Length; k++)
                if (s[k] == '\n') line++;
            return new FormatException("JSON line " + line + ": " + what);
        }

        static void Skip(string s, ref int i)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i])) i++;
        }

        static object ReadValue(string s, ref int i, int depth)
        {
            if (depth > MaxDepth) throw Error(s, i, "nested too deeply");
            Skip(s, ref i);
            if (i >= s.Length) throw Error(s, i, "value expected");
            char c = s[i];
            if (c == '{') return ReadObject(s, ref i, depth);
            if (c == '[') return ReadArray(s, ref i, depth);
            if (c == '"') return ReadString(s, ref i);
            if (MatchWord(s, ref i, "true")) return true;
            if (MatchWord(s, ref i, "false")) return false;
            if (MatchWord(s, ref i, "null")) return null;
            return ReadNumber(s, ref i);
        }

        static object ReadNumber(string s, ref int i)
        {
            int start = i;
            bool isFloat = false;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0)
            {
                if (s[i] == '.' || s[i] == 'e' || s[i] == 'E') isFloat = true;
                i++;
            }
            if (i == start) throw Error(s, start, "value expected");
            string token = s.Substring(start, i - start);
            if (!isFloat)
            {
                long lv;
                if (long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out lv))
                    return lv;
            }
            double dv;
            if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out dv))
                return dv;
            throw Error(s, start, "invalid number");
        }

        static bool MatchWord(string s, ref int i, string word)
        {
            if (i + word.Length > s.Length) return false;
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0) return false;
            i += word.Length;
            return true;
        }

        static Dictionary<string, object> ReadObject(string s, ref int i, int depth)
        {
            var dict = new Dictionary<string, object>(StringComparer.Ordinal);
            i++;
            Skip(s, ref i);
            if (i < s.Length && s[i] == '}') { i++; return dict; }
            while (true)
            {
                Skip(s, ref i);
                if (i >= s.Length || s[i] != '"') throw Error(s, i, "name expected");
                string k = ReadString(s, ref i);
                Skip(s, ref i);
                if (i >= s.Length || s[i] != ':') throw Error(s, i, "':' expected");
                i++;
                dict[k] = ReadValue(s, ref i, depth + 1);
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == '}') { i++; return dict; }
                throw Error(s, i, "',' or '}' expected");
            }
        }

        static List<object> ReadArray(string s, ref int i, int depth)
        {
            var list = new List<object>();
            i++;
            Skip(s, ref i);
            if (i < s.Length && s[i] == ']') { i++; return list; }
            while (true)
            {
                list.Add(ReadValue(s, ref i, depth + 1));
                Skip(s, ref i);
                if (i < s.Length && s[i] == ',') { i++; continue; }
                if (i < s.Length && s[i] == ']') { i++; return list; }
                throw Error(s, i, "',' or ']' expected");
            }
        }

        static string ReadString(string s, ref int i)
        {
            var sb = new StringBuilder();
            i++;
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case '"': sb.Append('"'); break;
                    case '\\': sb.Append('\\'); break;
                    case '/': sb.Append('/'); break;
                    case 'u':
                        if (i + 4 > s.Length) throw Error(s, i, "bad \\u escape");
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: throw Error(s, i, "invalid escape");
                }
            }
            throw Error(s, i, "unterminated string");
        }

        public static string Write(object value, bool indented = true)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, indented ? 0 : -1);
            if (indented) sb.Append('\n');
            return sb.ToString();
        }

        static void WriteValue(StringBuilder sb, object v, int indent)
        {
            if (v == null) { sb.Append("null"); return; }
            if (v is bool) { sb.Append((bool)v ? "true" : "false"); return; }
            if (v is string) { Quote(sb, (string)v); return; }
            if (v is long || v is int || v is short || v is byte)
            {
                sb.Append(Convert.ToInt64(v, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (v is double || v is float)
            {
                double d = Convert.ToDouble(v, CultureInfo.InvariantCulture);
                if (double.IsNaN(d) || double.IsInfinity(d)) { sb.Append("null"); return; }
                sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            var dict = v as IDictionary<string, object>;
            if (dict != null)
            {
                if (dict.Count == 0) { sb.Append("{}"); return; }
                sb.Append(indent >= 0 ? "{\n" : "{");
                int n = 0;
                string pad = indent >= 0 ? new string(' ', indent + 2) : "";
                string end = indent >= 0 ? new string(' ', indent) : "";
                foreach (var kv in dict)
                {
                    if (indent >= 0) sb.Append(pad);
                    Quote(sb, kv.Key);
                    sb.Append(indent >= 0 ? ": " : ":");
                    WriteValue(sb, kv.Value, indent >= 0 ? indent + 2 : -1);
                    n++;
                    if (n < dict.Count) sb.Append(indent >= 0 ? ",\n" : ",");
                    else if (indent >= 0) sb.Append('\n');
                }
                if (indent >= 0) sb.Append(end);
                sb.Append('}');
                return;
            }
            var strDict = v as IDictionary<string, string>;
            if (strDict != null)
            {
                var box = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in strDict) box[kv.Key] = kv.Value;
                WriteValue(sb, box, indent);
                return;
            }
            var list = v as IList<object>;
            if (list != null)
            {
                if (list.Count == 0) { sb.Append("[]"); return; }
                sb.Append(indent >= 0 ? "[\n" : "[");
                string pad = indent >= 0 ? new string(' ', indent + 2) : "";
                string end = indent >= 0 ? new string(' ', indent) : "";
                for (int i = 0; i < list.Count; i++)
                {
                    if (indent >= 0) sb.Append(pad);
                    WriteValue(sb, list[i], indent >= 0 ? indent + 2 : -1);
                    if (i + 1 < list.Count) sb.Append(indent >= 0 ? ",\n" : ",");
                    else if (indent >= 0) sb.Append('\n');
                }
                if (indent >= 0) sb.Append(end);
                sb.Append(']');
                return;
            }
            var strList = v as IList<string>;
            if (strList != null)
            {
                var box = new List<object>(strList.Count);
                foreach (var s in strList) box.Add(s);
                WriteValue(sb, box, indent);
                return;
            }
            Quote(sb, v.ToString());
        }

        static void Quote(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    default:
                        if (c < ' ')
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        else
                            sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public static object DeepClone(object value)
        {
            if (value == null || value is bool || value is string || value is long || value is int || value is double || value is float)
                return value;
            var dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                var copy = new Dictionary<string, object>(StringComparer.Ordinal);
                foreach (var kv in dict) copy[kv.Key] = DeepClone(kv.Value);
                return copy;
            }
            var list = value as IList<object>;
            if (list != null)
            {
                var copy = new List<object>(list.Count);
                foreach (var item in list) copy.Add(DeepClone(item));
                return copy;
            }
            return value;
        }

        public static bool ValuesEqual(object a, object b)
        {
            if (ReferenceEquals(a, b)) return true;
            if (a == null || b == null) return false;
            if (a is bool || b is bool) return (a is bool) && (b is bool) && (bool)a == (bool)b;
            if (IsNumber(a) && IsNumber(b))
                return Math.Abs(Convert.ToDouble(a, CultureInfo.InvariantCulture) - Convert.ToDouble(b, CultureInfo.InvariantCulture)) < 1e-9;
            if (a is string && b is string) return string.Equals((string)a, (string)b, StringComparison.Ordinal);
            var da = a as IDictionary<string, object>;
            var db = b as IDictionary<string, object>;
            if (da != null && db != null)
            {
                if (da.Count != db.Count) return false;
                foreach (var kv in da)
                {
                    object bv;
                    if (!db.TryGetValue(kv.Key, out bv) || !ValuesEqual(kv.Value, bv)) return false;
                }
                return true;
            }
            var la = a as IList<object>;
            var lb = b as IList<object>;
            if (la != null && lb != null)
            {
                if (la.Count != lb.Count) return false;
                for (int i = 0; i < la.Count; i++)
                    if (!ValuesEqual(la[i], lb[i])) return false;
                return true;
            }
            return a.Equals(b);
        }

        public static bool IsNumber(object v)
        {
            return v is long || v is int || v is short || v is byte || v is double || v is float;
        }
    }
}
