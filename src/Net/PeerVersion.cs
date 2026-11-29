using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The mod version each player adds to the end of its join message (Hello, Welcome), and the reminder shown
    /// when two players' versions differ. Engine-free, so it is tested outside the game.
    ///
    /// Rail contract
    ///   Text      A version is 1 to 20 characters of digits and dots with at least one digit. Anything else is
    ///             Unknown (""): never an error. The mod version never decides who may join; the protocol
    ///             number, the game build and the player limit do.
    ///   Reading   The field is the last one in the message. A message without it (0.5.6 or older) or with a
    ///             damaged one reads as Unknown.
    ///   Compare   Equal or not, nothing more. The reminder never says who is behind: after a release is
    ///             withdrawn, the newer build is the one to replace.
    ///   Names     Runs of spaces and control characters become one space, none at the start or end; at most
    ///             32 characters and never half of a two-part character; "a player" when nothing is left.
    /// </summary>
    internal static class PeerVersion
    {
        public const string Unknown = "";
        private const string kUnknownText = "0.5.6 or older"; // builds before 0.5.7 do not say
        private const int kMaxLength = 20;
        private const int kMaxName = 32;

        public static string Clean(string raw)
        {
            string s = (raw ?? string.Empty).Trim();
            if (s.Length == 0 || s.Length > kMaxLength)
            {
                return Unknown;
            }
            bool anyDigit = false;
            foreach (char c in s)
            {
                if (c >= '0' && c <= '9')
                {
                    anyDigit = true;
                }
                else if (c != '.')
                {
                    return Unknown;
                }
            }
            return anyDigit ? s : Unknown;
        }

        /// <summary>Reads the version if it is there: a 16-bit length, then UTF-8, as every string in a message.</summary>
        public static string TryRead(BinaryReader r)
        {
            try
            {
                Stream s = r.BaseStream;
                if (s.Length - s.Position < 2)
                {
                    return Unknown;
                }
                int length = r.ReadUInt16();
                if (length > kMaxLength * 4 || length > s.Length - s.Position)
                {
                    return Unknown;
                }
                return Clean(Encoding.UTF8.GetString(r.ReadBytes(length)));
            }
            catch (Exception)
            {
                return Unknown;
            }
        }

        public static string Describe(string version)
        {
            string v = Clean(version);
            return v == Unknown ? kUnknownText : v;
        }

        /// <summary>
        /// One line naming every player (name, version) whose version is not ours, or "" when all match.
        /// A single player is a list of one.
        /// </summary>
        public static string Reminder(string mine, IEnumerable<KeyValuePair<string, string>> others)
        {
            if (others == null)
            {
                return string.Empty;
            }
            mine = Clean(mine);
            StringBuilder sb = null;
            foreach (KeyValuePair<string, string> other in others)
            {
                string theirs = Clean(other.Value);
                if (theirs == mine)
                {
                    continue;
                }
                if (sb == null)
                {
                    sb = new StringBuilder("Mod versions differ: you have ").Append(Describe(mine));
                }
                sb.Append(", ").Append(Name(other.Key)).Append(" has ").Append(Describe(theirs));
            }
            return sb == null ? string.Empty : sb.Append(". Install the latest version on every PC.").ToString();
        }

        private static string Name(string raw)
        {
            var sb = new StringBuilder(kMaxName);
            bool gap = false;
            foreach (char c in raw ?? string.Empty)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c))
                {
                    gap = sb.Length > 0;
                    continue;
                }
                if (sb.Length + (gap ? 1 : 0) >= kMaxName)
                {
                    break;
                }
                if (gap)
                {
                    sb.Append(' ');
                    gap = false;
                }
                sb.Append(c);
            }
            if (sb.Length > 0 && char.IsHighSurrogate(sb[sb.Length - 1]))
            {
                sb.Length--; // never half of a two-part character
            }
            return sb.Length == 0 ? "a player" : sb.ToString();
        }
    }
}
