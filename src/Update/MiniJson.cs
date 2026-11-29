using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShipbreakerCoop
{
    /// <summary>
    /// A small, strict JSON reader for the one thing the mod reads from the internet: GitHub's answer about a
    /// release. It does not use the JSON library the game happens to ship, so a game update cannot break it.
    /// Engine-free.
    ///
    /// Rail contract
    ///   Input     At most MaxLength characters and MaxDepth levels of nesting; more is refused.
    ///   Grammar   Exactly JSON: no comments, no trailing commas, no byte-order mark, no raw control characters
    ///             in strings, no duplicate field names (two readers could disagree about which one counts).
    ///   Output    Objects as Dictionary, arrays as List, strings, numbers as double, booleans, null.
    ///   Failure   Anything else is refused whole: false and no value, never a partial result or an exception.
    /// </summary>
    internal static class MiniJson
    {
        public const int MaxLength = 1 << 20;
        public const int MaxDepth = 32;

        public static bool TryParse(string text, out object value)
        {
            value = null;
            if (text == null || text.Length > MaxLength)
            {
                return false;
            }
            try
            {
                int i = 0;
                if (!Value(text, ref i, 0, out object v))
                {
                    return false;
                }
                Skip(text, ref i);
                if (i != text.Length)
                {
                    return false;
                }
                value = v;
                return true;
            }
            catch (Exception)
            {
                return false; // no path is meant to throw; untrusted input must still never get past this line as a crash
            }
        }

        private static void Skip(string s, ref int i)
        {
            while (i < s.Length && (s[i] == ' ' || s[i] == '\t' || s[i] == '\n' || s[i] == '\r'))
            {
                i++;
            }
        }

        private static bool Value(string s, ref int i, int depth, out object value)
        {
            value = null;
            Skip(s, ref i);
            if (i >= s.Length)
            {
                return false;
            }
            switch (s[i])
            {
                case '{':
                    return depth < MaxDepth && Object(s, ref i, depth + 1, out value);
                case '[':
                    return depth < MaxDepth && Array(s, ref i, depth + 1, out value);
                case '"':
                    bool ok = String(s, ref i, out string text);
                    value = text;
                    return ok;
                case 't':
                    value = true;
                    return Literal(s, ref i, "true");
                case 'f':
                    value = false;
                    return Literal(s, ref i, "false");
                case 'n':
                    return Literal(s, ref i, "null");
                default:
                    return Number(s, ref i, out value);
            }
        }

        private static bool Literal(string s, ref int i, string word)
        {
            if (string.CompareOrdinal(s, i, word, 0, word.Length) != 0)
            {
                return false;
            }
            i += word.Length;
            return true;
        }

        private static bool Object(string s, ref int i, int depth, out object value)
        {
            var fields = new Dictionary<string, object>(StringComparer.Ordinal);
            value = fields;
            i++; // {
            Skip(s, ref i);
            if (i < s.Length && s[i] == '}')
            {
                i++;
                return true;
            }
            while (true)
            {
                Skip(s, ref i);
                if (i >= s.Length || s[i] != '"' || !String(s, ref i, out string name) || fields.ContainsKey(name))
                {
                    return false;
                }
                Skip(s, ref i);
                if (i >= s.Length || s[i] != ':')
                {
                    return false;
                }
                i++;
                if (!Value(s, ref i, depth, out object field))
                {
                    return false;
                }
                fields[name] = field;
                Skip(s, ref i);
                if (i >= s.Length)
                {
                    return false;
                }
                if (s[i] == '}')
                {
                    i++;
                    return true;
                }
                if (s[i] != ',')
                {
                    return false;
                }
                i++;
            }
        }

        private static bool Array(string s, ref int i, int depth, out object value)
        {
            var items = new List<object>();
            value = items;
            i++; // [
            Skip(s, ref i);
            if (i < s.Length && s[i] == ']')
            {
                i++;
                return true;
            }
            while (true)
            {
                if (!Value(s, ref i, depth, out object item))
                {
                    return false;
                }
                items.Add(item);
                Skip(s, ref i);
                if (i >= s.Length)
                {
                    return false;
                }
                if (s[i] == ']')
                {
                    i++;
                    return true;
                }
                if (s[i] != ',')
                {
                    return false;
                }
                i++;
            }
        }

        private static bool String(string s, ref int i, out string value)
        {
            value = null;
            var sb = new StringBuilder();
            i++; // opening quote
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"')
                {
                    value = sb.ToString();
                    return true;
                }
                if (c < ' ')
                {
                    return false;
                }
                if (c != '\\')
                {
                    sb.Append(c);
                    continue;
                }
                if (i >= s.Length)
                {
                    return false;
                }
                switch (s[i++])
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
                        if (i + 4 > s.Length)
                        {
                            return false;
                        }
                        int code = 0;
                        for (int k = 0; k < 4; k++)
                        {
                            int digit = Hex(s[i++]);
                            if (digit < 0)
                            {
                                return false;
                            }
                            code = code * 16 + digit;
                        }
                        sb.Append((char)code);
                        break;
                    default:
                        return false;
                }
            }
            return false; // ran out before the closing quote
        }

        private static int Hex(char c)
        {
            return c >= '0' && c <= '9' ? c - '0' : c >= 'a' && c <= 'f' ? c - 'a' + 10 : c >= 'A' && c <= 'F' ? c - 'A' + 10 : -1;
        }

        private static bool Number(string s, ref int i, out object value)
        {
            value = null;
            int start = i;
            if (i < s.Length && s[i] == '-')
            {
                i++;
            }
            if (i >= s.Length || s[i] < '0' || s[i] > '9')
            {
                return false;
            }
            if (s[i] == '0')
            {
                i++;
            }
            else
            {
                Digits(s, ref i);
            }
            if (i < s.Length && s[i] == '.')
            {
                i++;
                if (!Digits(s, ref i))
                {
                    return false;
                }
            }
            if (i < s.Length && (s[i] == 'e' || s[i] == 'E'))
            {
                i++;
                if (i < s.Length && (s[i] == '+' || s[i] == '-'))
                {
                    i++;
                }
                if (!Digits(s, ref i))
                {
                    return false;
                }
            }
            if (!double.TryParse(s.Substring(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out double number) || double.IsInfinity(number) || double.IsNaN(number))
            {
                return false;
            }
            value = number;
            return true;
        }

        private static bool Digits(string s, ref int i)
        {
            int start = i;
            while (i < s.Length && s[i] >= '0' && s[i] <= '9')
            {
                i++;
            }
            return i > start;
        }
    }
}
