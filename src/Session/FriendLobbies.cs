using System;
using System.Collections.Generic;
using System.Linq;

namespace ShipbreakerCoop
{
    // Which Steam friends are hosting a co-op session right now. Engine-free: Steam sits behind
    // IFriendSource (SteamNet implements it), so the rules run in tests against a fake.
    //
    // Rail contract: at most MaxFriends friends are looked at and MaxLobbies lobbies listed; names and
    // connect strings may be null or garbage; a lobby without the mod's tag is asked about MaxChecks
    // times and then left alone. Finding nothing is a normal result (an empty list), never an error:
    // Steam invites and Steam's own "Join game" work without this list.

    internal struct FriendPresence
    {
        public ulong Id;
        public string Name;
        public uint AppId;     // the game the friend is in, 0 if none
        public ulong Lobby;    // the lobby Steam reports for them, 0 if none
        public string Connect; // their rich-presence connect string, if any
    }

    internal interface IFriendSource
    {
        int Count { get; }
        FriendPresence Get(int index);
        /// <summary>The lobby's data for a key from Steam's local cache; "" when not known (yet).</summary>
        string LobbyData(ulong lobby, string key);
        /// <summary>Asks Steam to fetch that lobby's data; it shows up in LobbyData later.</summary>
        void RequestLobbyData(ulong lobby);
        int LobbyMemberCount(ulong lobby);
    }

    internal enum HostedState : byte
    {
        Joinable,
        Checking,     // the lobby's data has not arrived yet
        WrongVersion  // a co-op lobby, but another protocol
    }

    internal struct HostedLobby
    {
        public ulong Lobby;
        public string Label;
        public HostedState State;
        public int Players;
    }

    internal sealed class FriendScan
    {
        public readonly List<HostedLobby> Lobbies = new List<HostedLobby>();
        public int Friends;
        public int InGame;
        public int WithLobby;
    }

    internal sealed class FriendLobbyFinder
    {
        public const int MaxFriends = 2000;
        public const int MaxLobbies = 16;
        public const int MaxChecks = 3;
        public const string ProtocolKey = "sbcoop";
        public const string HostKey = "host";
        private const string kConnectPrefix = "+connect_lobby";

        private readonly uint mAppId;
        private readonly string mProtocol;
        // How often each untagged lobby was looked at. Only lobbies of in-game friends get in, capped below.
        private readonly Dictionary<ulong, int> mChecks = new Dictionary<ulong, int>();

        public FriendLobbyFinder(uint appId, string protocol)
        {
            mAppId = appId;
            mProtocol = protocol ?? "";
        }

        public FriendScan Scan(IFriendSource source)
        {
            var scan = new FriendScan();
            var seen = new HashSet<ulong>();
            int count = Math.Min(Math.Max(0, source.Count), MaxFriends);
            for (int i = 0; i < count; i++)
            {
                FriendPresence f = source.Get(i);
                scan.Friends++;
                if (f.AppId != mAppId || mAppId == 0)
                {
                    continue;
                }
                scan.InGame++;
                ulong lobby = f.Lobby != 0 ? f.Lobby : ParseConnect(f.Connect);
                if (lobby == 0)
                {
                    continue;
                }
                scan.WithLobby++;
                if (!seen.Add(lobby) || scan.Lobbies.Count >= MaxLobbies)
                {
                    continue;
                }
                if (TryDescribe(source, lobby, f, out HostedLobby entry))
                {
                    scan.Lobbies.Add(entry);
                }
            }
            // Joinable first; otherwise keep Steam's order (a stable sort, so the list does not shuffle between scans).
            List<HostedLobby> ordered = scan.Lobbies.OrderBy(l => (int)l.State).ToList();
            scan.Lobbies.Clear();
            scan.Lobbies.AddRange(ordered);
            return scan;
        }

        private bool TryDescribe(IFriendSource source, ulong lobby, FriendPresence friend, out HostedLobby entry)
        {
            string tag = source.LobbyData(lobby, ProtocolKey) ?? "";
            entry = new HostedLobby { Lobby = lobby, Label = Label(source.LobbyData(lobby, HostKey), friend.Name), Players = Math.Max(0, source.LobbyMemberCount(lobby)) };
            if (tag.Length > 0)
            {
                mChecks.Remove(lobby);
                entry.State = tag == mProtocol ? HostedState.Joinable : HostedState.WrongVersion;
                return true;
            }
            mChecks.TryGetValue(lobby, out int checks);
            if (checks >= MaxChecks)
            {
                return false; // no tag after several looks: some other lobby, not a co-op session
            }
            if (mChecks.Count < MaxFriends || mChecks.ContainsKey(lobby))
            {
                mChecks[lobby] = checks + 1;
            }
            source.RequestLobbyData(lobby);
            entry.State = HostedState.Checking;
            return true;
        }

        private static string Label(string hostName, string friendName)
        {
            string n = LobbyRules.CleanText(hostName);
            if (n.Length == 0)
            {
                n = LobbyRules.CleanText(friendName);
            }
            return n.Length == 0 ? "A friend" : n;
        }

        /// <summary>The lobby id in a "+connect_lobby 123" string; 0 for anything else.</summary>
        public static ulong ParseConnect(string connect)
        {
            string s = (connect ?? "").Trim();
            if (!s.StartsWith(kConnectPrefix + " ", StringComparison.Ordinal))
            {
                return 0;
            }
            return ulong.TryParse(s.Substring(kConnectPrefix.Length).Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong id) ? id : 0;
        }
    }
}
