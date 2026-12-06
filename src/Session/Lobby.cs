using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShipbreakerCoop
{
    // What the menus show about the session, and what they may do about it. Engine-free.
    //
    // Rail contract: every input is taken as it comes (null names, null lists, negative counts, unknown
    // text) and resolved here to a safe value, so the menus draw a LobbyView without checking anything.
    // Names come from outside (Steam) and go through CleanName before they are shown: one line, capped,
    // drawable characters only, never empty.
    // The view is a snapshot: built once per refresh by the session's owner (CoopManager), never mutated.

    internal enum Role
    {
        None,
        Host,
        Client
    }

    /// <summary>Where a lobby member is, as the others see it. Published as lobby member data.</summary>
    internal enum MemberPlace : byte
    {
        Unknown,
        Away,     // at the menus, or anywhere without a shift
        Loading,  // loading a level, or in a bay without the shared ship yet
        Aboard    // in the shared ship
    }

    internal struct LobbyMember
    {
        public ulong Id;
        public string Name;
        public bool IsHost;
        public bool IsSelf;
        public MemberPlace Place;
    }

    internal enum LobbyPhase : byte
    {
        Unavailable, // Steam is not there: nothing can be started
        Idle,
        Connecting,  // creating a lobby, or joining one
        Hosting,
        Joined
    }

    internal sealed class LobbyView
    {
        public LobbyPhase Phase;
        public string Headline = "";
        public IReadOnlyList<LobbyMember> Members = Array.Empty<LobbyMember>();
        public int MaxPlayers = 1;

        public bool CanHost { get { return Phase == LobbyPhase.Idle; } }
        public bool CanJoin { get { return Phase == LobbyPhase.Idle; } }
        public bool CanInvite { get { return Phase == LobbyPhase.Hosting; } }
        public bool CanStop { get { return mRole == Role.Host; } }
        public bool CanLeave { get { return mRole == Role.Client; } }

        private readonly Role mRole;

        public LobbyView(Role role)
        {
            mRole = role;
        }
    }

    internal static class LobbyRules
    {
        /// <summary>Lobby data key: "0" while the host has no shift open. Anything else, or nothing, means open.</summary>
        public const string ShiftKey = "shift";
        /// <summary>Lobby member data key: where that player is (PlaceTag).</summary>
        public const string PlaceKey = "place";
        /// <summary>What a player without a printable name is called.</summary>
        public const string NoName = "Player";
        private const int kNameCap = 24;
        private const char kOpenMark = (char)0x2039;  // stands in for '<', which would start a text tag
        private const char kCloseMark = (char)0x203A; // stands in for '>'

        public static LobbyView Build(bool steamReady, Role role, bool established, string hostName, IReadOnlyList<LobbyMember> members, int maxPlayers)
        {
            members = members ?? Array.Empty<LobbyMember>();
            int max = Math.Max(1, maxPlayers);
            int count = Math.Max(1, members.Count);
            var v = new LobbyView(role) { Members = members, MaxPlayers = max };
            if (role == Role.Host)
            {
                v.Phase = established ? LobbyPhase.Hosting : LobbyPhase.Connecting;
                v.Headline = established ? "HOSTING  " + count + " / " + max : "STARTING SESSION";
            }
            else if (role == Role.Client)
            {
                v.Phase = established ? LobbyPhase.Joined : LobbyPhase.Connecting;
                v.Headline = established ? "IN " + Possessive(hostName) + " SESSION  " + count + " / " + max : "CONNECTING";
            }
            else
            {
                v.Phase = steamReady ? LobbyPhase.Idle : LobbyPhase.Unavailable;
                v.Headline = steamReady ? "NOT IN A SESSION" : "STEAM IS NOT CONNECTED";
            }
            return v;
        }

        /// <summary>A name from outside (Steam), safe to show (see CleanText) and never empty: NoName stands in.</summary>
        public static string CleanName(string name, int cap = kNameCap, Func<char, bool> drawable = null)
        {
            string n = CleanText(name, cap, drawable);
            return n.Length == 0 ? NoName : n;
        }

        /// <summary>A name for a headline: cleaned, capped, upper-cased; "THE HOST" when there is none.</summary>
        public static string ShortName(string name)
        {
            string n = CleanText(name);
            return n.Length == 0 ? "THE HOST" : n.ToUpperInvariant();
        }

        /// <summary>
        /// Text from outside made safe to show: one line, no text tags, at most cap characters, and only characters
        /// that can be drawn: no stacked accent marks, no invisible or control characters, nothing outside the basic
        /// plane, and nothing the font test (if given) turns down. May come out empty.
        ///
        /// One pass, bounded by the cap: words are kept, runs of white space become one space, and a space is only
        /// written together with the character after it, so the result never starts or ends with one.
        /// </summary>
        public static string CleanText(string text, int cap = kNameCap, Func<char, bool> drawable = null)
        {
            text = text ?? "";
            cap = Math.Max(1, cap);
            var sb = new StringBuilder(Math.Min(cap, text.Length));
            bool gap = false;
            foreach (char raw in text)
            {
                if (IsInvisible(raw))
                {
                    continue;
                }
                if (char.IsWhiteSpace(raw))
                {
                    gap = sb.Length > 0;
                    continue;
                }
                char c = raw == '<' ? kOpenMark : (raw == '>' ? kCloseMark : raw);
                if (!IsPrintable(c) || (drawable != null && !drawable(c)))
                {
                    continue;
                }
                if (sb.Length + (gap ? 2 : 1) > cap)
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
            return sb.ToString();
        }

        // Zero-width and text-direction characters, named here so the answer does not depend on the runtime's tables.
        /// <summary>
        /// The same entries with repeats numbered ("Ann", "Ann #2", "Ann #3"), so that no two rows read the same.
        /// A missing entry counts as an empty one. A number that is already taken is skipped.
        /// </summary>
        public static List<string> Distinct(IEnumerable<string> names)
        {
            var result = new List<string>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string raw in names ?? new string[0])
            {
                string name = raw ?? "";
                string unique = name;
                // Ends within count + 1 tries: each try that fails is a text some earlier entry already has.
                for (int n = 2; !taken.Add(unique); n++)
                {
                    unique = name + " #" + n;
                }
                result.Add(unique);
            }
            return result;
        }

        // Listed by code point on purpose: the game's runtime has older character tables than the one the tests run
        // on, so the category test below is not relied on for these.
        private static bool IsInvisible(char c)
        {
            return c == 0x00AD || (c >= 0x200B && c <= 0x200F) || (c >= 0x202A && c <= 0x202E) || (c >= 0x2060 && c <= 0x206F) || c == 0xFEFF;
        }

        private static bool IsPrintable(char c)
        {
            switch (char.GetUnicodeCategory(c))
            {
                case UnicodeCategory.NonSpacingMark:
                case UnicodeCategory.SpacingCombiningMark:
                case UnicodeCategory.EnclosingMark:
                case UnicodeCategory.Control:
                case UnicodeCategory.Format:
                case UnicodeCategory.Surrogate:
                case UnicodeCategory.PrivateUse:
                case UnicodeCategory.OtherNotAssigned:
                    return false;
                default:
                    return true;
            }
        }

        private static string Possessive(string name)
        {
            string n = ShortName(name);
            return n.EndsWith("S", StringComparison.Ordinal) ? n + "'" : n + "'S";
        }

        public static string PlaceTag(MemberPlace place)
        {
            switch (place)
            {
                case MemberPlace.Away: return "away";
                case MemberPlace.Loading: return "loading";
                case MemberPlace.Aboard: return "ship";
                default: return "";
            }
        }

        public static MemberPlace ParsePlace(string tag)
        {
            switch ((tag ?? "").Trim().ToLowerInvariant())
            {
                case "away": return MemberPlace.Away;
                case "loading": return MemberPlace.Loading;
                case "ship": return MemberPlace.Aboard;
                default: return MemberPlace.Unknown;
            }
        }

        public static string PlaceLabel(MemberPlace place)
        {
            switch (place)
            {
                case MemberPlace.Away: return "not in the shift";
                case MemberPlace.Loading: return "loading";
                case MemberPlace.Aboard: return "in the ship";
                default: return "";
            }
        }

        /// <summary>
        /// Where this player is, for the others to see. A guest in a level without the shared ship is waiting for it.
        /// The host owns the ship and waits for nothing: in a level without an open shift (the hab) the host is away.
        /// </summary>
        public static MemberPlace LocalPlace(bool isHost, bool inLevel, bool loading, bool inSharedShip)
        {
            if (loading)
            {
                return MemberPlace.Loading;
            }
            if (!inLevel)
            {
                return MemberPlace.Away;
            }
            if (inSharedShip)
            {
                return MemberPlace.Aboard;
            }
            return isHost ? MemberPlace.Away : MemberPlace.Loading;
        }

        /// <summary>Only an explicit "0" closes the shift: a host on an older version publishes nothing and still lets friends in.</summary>
        public static bool ShiftOpen(string flag)
        {
            return (flag ?? "").Trim() != "0";
        }
    }

    internal enum SignTone : byte
    {
        Ok,
        Active,
        Warn
    }

    internal struct SignLine
    {
        public string Text;
        public SignTone Tone;
    }

    /// <summary>The always-there line in the top-left corner: that the mod is loaded, and whether it is healthy.</summary>
    internal static class SignRules
    {
        private const int kTextCap = 64;

        public static SignLine Line(string version, bool steamReady, int failedHooks, Role role, bool established, string hostName, int players, int maxPlayers)
        {
            string head = "CO-OP " + (version ?? "").Trim();
            int max = Math.Max(1, maxPlayers);
            int count = Math.Min(max, Math.Max(1, players));
            string tail;
            SignTone tone;
            if (failedHooks > 0)
            {
                tail = failedHooks + (failedHooks == 1 ? " GAME HOOK FAILED" : " GAME HOOKS FAILED");
                tone = SignTone.Warn;
            }
            else if (!steamReady)
            {
                tail = "STEAM NOT CONNECTED";
                tone = SignTone.Warn;
            }
            else if (role == Role.None)
            {
                tail = "READY";
                tone = SignTone.Ok;
            }
            else if (!established)
            {
                tail = "CONNECTING";
                tone = SignTone.Active;
            }
            else
            {
                string size = " " + count + "/" + max;
                tone = SignTone.Active;
                if (role == Role.Host)
                {
                    tail = "HOSTING" + size;
                }
                else
                {
                    string name = LobbyRules.ShortName(hostName);
                    int room = kTextCap - head.Length - 2 - "WITH ".Length - size.Length;
                    tail = "WITH " + (name.Length > room ? name.Substring(0, Math.Max(1, room)) : name) + size;
                }
            }
            string text = head.TrimEnd() + "  " + tail;
            return new SignLine { Text = text.Length > kTextCap ? text.Substring(0, kTextCap) : text, Tone = tone };
        }
    }
}
