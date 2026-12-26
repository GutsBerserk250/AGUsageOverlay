using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace AgUsage.Core
{
    /// <summary>
    /// Minimal RFC 8259 JSON parser and serializer compatible with both net48 and net8.0.
    /// Parse returns Dictionary&lt;string, object&gt;, List&lt;object&gt;, string, double, bool, or null.
    /// </summary>
    public static class Json
    {
        private const int MaxDepth = 128;

        public static object Parse(string s)
        {
            if (s == null)
                throw new FormatException("JSON input is null.");

            var parser = new Parser(s);
            parser.SkipWhitespace();
            object value = parser.ParseValue(0);
            parser.SkipWhitespace();
            if (!parser.IsAtEnd)
                throw new FormatException("Unexpected trailing characters at position " + parser.Pos + ".");
            return value;
        }

        public static string Serialize(object o)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, o, 0);
            return sb.ToString();
        }

        private sealed class Parser
        {
            private readonly string _s;
            public int Pos;

            public Parser(string s)
            {
                _s = s;
                Pos = 0;
            }

            public bool IsAtEnd => Pos >= _s.Length;

            public void SkipWhitespace()
            {
                while (Pos < _s.Length)
                {
                    char c = _s[Pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                        Pos++;
                    else
                        break;
                }
            }

            public object ParseValue(int depth)
            {
                if (depth > MaxDepth)
                    throw new FormatException("JSON nesting depth exceeded.");

                SkipWhitespace();
                if (IsAtEnd)
                    throw new FormatException("Unexpected end of JSON input.");

                char c = _s[Pos];
                switch (c)
                {
                    case '{':
                        return ParseObject(depth + 1);
                    case '[':
                        return ParseArray(depth + 1);
                    case '"':
                        return ParseString();
                    case 't':
                        ExpectLiteral("true");
                        return true;
                    case 'f':
                        ExpectLiteral("false");
                        return false;
                    case 'n':
                        ExpectLiteral("null");
                        return null;
                    default:
                        if (c == '-' || (c >= '0' && c <= '9'))
                            return ParseNumber();
                        throw new FormatException("Unexpected character '" + c + "' at position " + Pos + ".");
                }
            }

            private Dictionary<string, object> ParseObject(int depth)
            {
                Pos++; // skip '{'
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();
                if (!IsAtEnd && _s[Pos] == '}')
                {
                    Pos++;
                    return dict;
                }

                while (true)
                {
                    SkipWhitespace();
                    if (IsAtEnd || _s[Pos] != '"')
                        throw new FormatException("Expected string key at position " + Pos + ".");
                    string key = ParseString();

                    SkipWhitespace();
                    if (IsAtEnd || _s[Pos] != ':')
                        throw new FormatException("Expected ':' at position " + Pos + ".");
                    Pos++;

                    object value = ParseValue(depth);
                    dict[key] = value;

                    SkipWhitespace();
                    if (IsAtEnd)
                        throw new FormatException("Unterminated object.");
                    char sep = _s[Pos];
                    if (sep == ',')
                    {
                        Pos++;
                        continue;
                    }
                    if (sep == '}')
                    {
                        Pos++;
                        return dict;
                    }
                    throw new FormatException("Expected ',' or '}' at position " + Pos + ".");
                }
            }

            private List<object> ParseArray(int depth)
            {
                Pos++; // skip '['
                var list = new List<object>();
                SkipWhitespace();
                if (!IsAtEnd && _s[Pos] == ']')
                {
                    Pos++;
                    return list;
                }

                while (true)
                {
                    object value = ParseValue(depth);
                    list.Add(value);

                    SkipWhitespace();
                    if (IsAtEnd)
                        throw new FormatException("Unterminated array.");
                    char sep = _s[Pos];
                    if (sep == ',')
                    {
                        Pos++;
                        continue;
                    }
                    if (sep == ']')
                    {
                        Pos++;
                        return list;
                    }
                    throw new FormatException("Expected ',' or ']' at position " + Pos + ".");
                }
            }

            private string ParseString()
            {
                Pos++; // skip '"'
                var sb = new StringBuilder();
                while (Pos < _s.Length)
                {
                    char c = _s[Pos++];
                    if (c == '"')
                        return sb.ToString();
                    if (c == '\\')
                    {
                        if (Pos >= _s.Length)
                            throw new FormatException("Unterminated escape sequence.");
                        char esc = _s[Pos++];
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
                                int code = ParseHex4();
                                if (code >= 0xD800 && code <= 0xDBFF)
                                {
                                    // High surrogate: must be followed by \uXXXX low surrogate
                                    if (Pos + 6 <= _s.Length && _s[Pos] == '\\' && _s[Pos + 1] == 'u')
                                    {
                                        int saved = Pos;
                                        Pos += 2;
                                        int low = ParseHex4();
                                        if (low >= 0xDC00 && low <= 0xDFFF)
                                        {
                                            sb.Append((char)code);
                                            sb.Append((char)low);
                                        }
                                        else
                                        {
                                            Pos = saved;
                                            sb.Append((char)code);
                                        }
                                    }
                                    else
                                    {
                                        sb.Append((char)code);
                                    }
                                }
                                else
                                {
                                    sb.Append((char)code);
                                }
                                break;
                            default:
                                throw new FormatException("Invalid escape character '\\" + esc + "' at position " + (Pos - 1) + ".");
                        }
                    }
                    else if (c < 0x20)
                    {
                        throw new FormatException("Unescaped control character in string at position " + (Pos - 1) + ".");
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new FormatException("Unterminated string.");
            }

            private int ParseHex4()
            {
                if (Pos + 4 > _s.Length)
                    throw new FormatException("Incomplete \\uXXXX escape at position " + Pos + ".");
                int val = 0;
                for (int i = 0; i < 4; i++)
                {
                    char c = _s[Pos++];
                    int d;
                    if (c >= '0' && c <= '9') d = c - '0';
                    else if (c >= 'a' && c <= 'f') d = 10 + (c - 'a');
                    else if (c >= 'A' && c <= 'F') d = 10 + (c - 'A');
                    else throw new FormatException("Invalid hex digit '" + c + "' in \\u escape.");
                    val = (val << 4) | d;
                }
                return val;
            }

            private double ParseNumber()
            {
                int start = Pos;
                if (_s[Pos] == '-')
                    Pos++;

                if (Pos >= _s.Length)
                    throw new FormatException("Invalid number at position " + start + ".");

                if (_s[Pos] == '0')
                {
                    Pos++;
                }
                else if (_s[Pos] >= '1' && _s[Pos] <= '9')
                {
                    while (Pos < _s.Length && _s[Pos] >= '0' && _s[Pos] <= '9')
                        Pos++;
                }
                else
                {
                    throw new FormatException("Invalid number at position " + start + ".");
                }

                if (Pos < _s.Length && _s[Pos] == '.')
                {
                    Pos++;
                    if (Pos >= _s.Length || _s[Pos] < '0' || _s[Pos] > '9')
                        throw new FormatException("Invalid fractional number at position " + start + ".");
                    while (Pos < _s.Length && _s[Pos] >= '0' && _s[Pos] <= '9')
                        Pos++;
                }

                if (Pos < _s.Length && (_s[Pos] == 'e' || _s[Pos] == 'E'))
                {
                    Pos++;
                    if (Pos < _s.Length && (_s[Pos] == '+' || _s[Pos] == '-'))
                        Pos++;
                    if (Pos >= _s.Length || _s[Pos] < '0' || _s[Pos] > '9')
                        throw new FormatException("Invalid exponent in number at position " + start + ".");
                    while (Pos < _s.Length && _s[Pos] >= '0' && _s[Pos] <= '9')
                        Pos++;
                }

                string numStr = _s.Substring(start, Pos - start);
                double result;
                if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out result))
                    throw new FormatException("Failed to parse number '" + numStr + "'.");
                return result;
            }

            private void ExpectLiteral(string literal)
            {
                if (Pos + literal.Length > _s.Length)
                    throw new FormatException("Unexpected end of input while expecting '" + literal + "'.");
                for (int i = 0; i < literal.Length; i++)
                {
                    if (_s[Pos + i] != literal[i])
                        throw new FormatException("Invalid token at position " + Pos + ".");
                }
                Pos += literal.Length;
            }
        }

        private static void WriteValue(StringBuilder sb, object o, int depth)
        {
            if (depth > MaxDepth)
                throw new InvalidOperationException("JSON serialization depth exceeded.");

            if (o == null)
            {
                sb.Append("null");
                return;
            }

            var s = o as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }

            if (o is bool)
            {
                sb.Append((bool)o ? "true" : "false");
                return;
            }

            if (o is double)
            {
                double d = (double)o;
                if (double.IsNaN(d) || double.IsInfinity(d))
                    sb.Append("null");
                else
                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            if (o is float)
            {
                float f = (float)o;
                if (float.IsNaN(f) || float.IsInfinity(f))
                    sb.Append("null");
                else
                    sb.Append(f.ToString("R", CultureInfo.InvariantCulture));
                return;
            }

            if (o is decimal)
            {
                sb.Append(((decimal)o).ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (o is Enum)
            {
                sb.Append(Convert.ToInt64(o, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
                return;
            }

            if (o is int || o is long || o is short || o is sbyte || o is byte || o is ushort || o is uint || o is ulong)
            {
                sb.Append(Convert.ToString(o, CultureInfo.InvariantCulture));
                return;
            }

            var dictStr = o as IDictionary<string, object>;
            if (dictStr != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (var kv in dictStr)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, kv.Key ?? "");
                    sb.Append(':');
                    WriteValue(sb, kv.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }

            var dict = o as IDictionary;
            if (dict != null)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry de in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(de.Key, CultureInfo.InvariantCulture) ?? "");
                    sb.Append(':');
                    WriteValue(sb, de.Value, depth + 1);
                }
                sb.Append('}');
                return;
            }

            var enumerable = o as IEnumerable;
            if (enumerable != null)
            {
                sb.Append('[');
                bool first = true;
                foreach (var item in enumerable)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item, depth + 1);
                }
                sb.Append(']');
                return;
            }

            WriteString(sb, Convert.ToString(o, CultureInfo.InvariantCulture) ?? "");
        }

        private static void WriteString(StringBuilder sb, string s)
        {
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
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }
    }
}
