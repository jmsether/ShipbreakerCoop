using System.Collections.Generic;

namespace ShipbreakerCoop.Tests
{
    internal static partial class Program
    {
        private static void SessionTests()
        {
            LobbyRulesTests();
            NameTests();
            SignRulesTests();
            JoinFlowTests();
            FriendLobbyTests();
        }

        // ------------------------------------------------------------------ names from outside

        private static void NameTests()
        {
            Same("Ana", LobbyRules.CleanName("  Ana "), "name: trimmed");
            Same("jam", LobbyRules.CleanName("j\u030E\u0357a\u0363\u0489m\u0300"), "name: stacked accent marks are dropped (the game font has no such glyphs)");
            Same("A B", LobbyRules.CleanName("A\n\t\r B"), "name: line breaks and tabs become one space");
            Same("AB", LobbyRules.CleanName("A\u202E\u200B\uFEFFB"), "name: invisible direction and zero-width characters are dropped");
            Same("AB", LobbyRules.CleanName("A\uD83D\uDE00B"), "name: characters outside the basic plane are dropped");
            Same("AB", LobbyRules.CleanName("A\u0007\uE000B"), "name: control and private-use characters are dropped");
            Same("\u2039b\u203Ax", LobbyRules.CleanName("<b>x"), "name: angle brackets cannot start a text tag");
            Same(LobbyRules.NoName, LobbyRules.CleanName(null), "name: none given resolves to the named default");
            Same(LobbyRules.NoName, LobbyRules.CleanName("\u030E\u0357 \n"), "name: nothing printable resolves to the named default");
            Same(new string('x', 24), LobbyRules.CleanName(new string('x', 80)), "name: capped");
            Same("xxxxx", LobbyRules.CleanName(new string('x', 80), 5), "name: capped to what the caller has room for");
            Same("x", LobbyRules.CleanName("xyz", -3), "name: a cap below one is corrected to one");
            Same("ab", LobbyRules.CleanName("ab cd", 3), "name: a cap never leaves a space at the end");
            Same("AC", LobbyRules.CleanName("ABC", 24, c => c != 'B'), "name: characters the font cannot draw are dropped");
            Same("A C", LobbyRules.CleanName("A B C", 24, c => c != 'B'), "name: a dropped word leaves one space, not two");
            Same("A C", LobbyRules.CleanName("A C", 24, c => c != ' '), "name: the space between words does not depend on the font");
            Same(LobbyRules.NoName, LobbyRules.CleanName("\u4F60\u597D", 24, c => c < 128), "name: nothing the font can draw resolves to the named default");
            Same("Ana", LobbyRules.CleanName(LobbyRules.CleanName("  Ana\u030E ")), "name: cleaning twice changes nothing");
            Same("JAM", LobbyRules.ShortName("j\u030Ea\u0363m"), "name: the headline form is cleaned too");
            Same("THE HOST", LobbyRules.ShortName("\u030E"), "name: a headline without a printable name says THE HOST");
            Same("PLAYER", LobbyRules.ShortName("Player"), "name: a host really called Player keeps that name in the headline");
            Same("", LobbyRules.CleanText(null), "text: none given stays empty (only a name gets a stand-in)");
            Same("Connected to jam - loading ship", LobbyRules.CleanText("Connected to j\u030Ea\u0363m - loading\nship", 96), "text: a status line is cleaned like a name, with its own cap");
        }

        // ------------------------------------------------------------------ lobby snapshot

        private static void LobbyRulesTests()
        {
            var none = new List<LobbyMember>();

            LobbyView v = LobbyRules.Build(false, Role.None, false, "", none, 4);
            Check(v.Phase == LobbyPhase.Unavailable && !v.CanHost && !v.CanJoin && !v.CanLeave, "lobby: without Steam nothing can be started");

            v = LobbyRules.Build(true, Role.None, false, "", none, 4);
            Check(v.Phase == LobbyPhase.Idle && v.CanHost && v.CanJoin && !v.CanInvite && !v.CanStop && !v.CanLeave, "lobby: idle offers host and join only");

            var two = new List<LobbyMember>
            {
                new LobbyMember { Id = 1, Name = "Ana", IsHost = true, IsSelf = true, Place = MemberPlace.Aboard },
                new LobbyMember { Id = 2, Name = "Bo", Place = MemberPlace.Loading }
            };
            v = LobbyRules.Build(true, Role.Host, true, "Ana", two, 4);
            Check(v.Phase == LobbyPhase.Hosting && v.CanInvite && v.CanStop && !v.CanHost && !v.CanJoin && !v.CanLeave, "lobby: a host can invite and stop, not join");
            Same("HOSTING  2 / 4", v.Headline, "lobby: host headline counts players");
            Check(v.Members.Count == 2 && v.Members[0].Name == "Ana", "lobby: members are carried in order");

            v = LobbyRules.Build(true, Role.Host, false, "", none, 4);
            Check(v.Phase == LobbyPhase.Connecting && v.CanStop && !v.CanInvite, "lobby: a lobby still being created can be cancelled but not invited to");

            v = LobbyRules.Build(true, Role.Client, false, "", none, 4);
            Check(v.Phase == LobbyPhase.Connecting && v.CanLeave && !v.CanHost && !v.CanJoin, "lobby: a join in progress can only be left");

            v = LobbyRules.Build(true, Role.Client, true, "Ana", two, 4);
            Check(v.Phase == LobbyPhase.Joined && v.CanLeave && !v.CanInvite && !v.CanStop, "lobby: a client can only leave");
            Same("IN ANA'S SESSION  2 / 4", v.Headline, "lobby: client headline names the host");

            v = LobbyRules.Build(true, Role.Client, true, null, null, -3);
            Check(v.Members.Count == 0 && v.Headline.Length > 0 && v.MaxPlayers == 1, "lobby: missing host name, members and a bad cap resolve to safe values");

            // What each player publishes about where they are.
            foreach (MemberPlace p in new[] { MemberPlace.Away, MemberPlace.Loading, MemberPlace.Aboard })
            {
                Check(LobbyRules.ParsePlace(LobbyRules.PlaceTag(p)) == p, "lobby: place " + p + " survives the round trip");
                Check(LobbyRules.PlaceLabel(p).Length > 0, "lobby: place " + p + " has a label");
            }
            Check(LobbyRules.ParsePlace(null) == MemberPlace.Unknown && LobbyRules.ParsePlace("") == MemberPlace.Unknown
                  && LobbyRules.ParsePlace("SHIP ") == MemberPlace.Aboard && LobbyRules.ParsePlace("\u0000zz") == MemberPlace.Unknown,
                  "lobby: place text is trimmed, case-folded, and garbage is Unknown");
            Same("", LobbyRules.PlaceLabel(MemberPlace.Unknown), "lobby: an unknown place shows nothing rather than a guess");

            Check(LobbyRules.LocalPlace(false, false, false) == MemberPlace.Away, "lobby: at the menu is away");
            Check(LobbyRules.LocalPlace(false, true, false) == MemberPlace.Loading, "lobby: a level load is loading");
            Check(LobbyRules.LocalPlace(true, false, false) == MemberPlace.Loading, "lobby: in a bay without the shared ship is loading");
            Check(LobbyRules.LocalPlace(true, false, true) == MemberPlace.Aboard, "lobby: in the shared ship is aboard");
            Check(LobbyRules.LocalPlace(true, true, true) == MemberPlace.Loading, "lobby: a load in progress wins over a stale ship flag");

            // The host's "shift open" flag: only an explicit "0" means closed, so an older host still lets friends in.
            Check(LobbyRules.ShiftOpen("1") && LobbyRules.ShiftOpen("") && LobbyRules.ShiftOpen(null) && LobbyRules.ShiftOpen("x") && !LobbyRules.ShiftOpen("0") && !LobbyRules.ShiftOpen(" 0 "),
                  "lobby: only an explicit 0 closes the shift flag");
        }

        // ------------------------------------------------------------------ top-left sign

        private static void SignRulesTests()
        {
            SignLine s = SignRules.Line("0.5.9", true, 0, Role.None, false, "", 0, 4);
            Same("CO-OP 0.5.9  READY", s.Text, "sign: idle and healthy");
            Check(s.Tone == SignTone.Ok, "sign: healthy idle is the calm tone");

            s = SignRules.Line("0.5.9", false, 0, Role.None, false, "", 0, 4);
            Same("CO-OP 0.5.9  STEAM NOT CONNECTED", s.Text, "sign: Steam missing is said plainly");
            Check(s.Tone == SignTone.Warn, "sign: Steam missing warns");

            s = SignRules.Line("0.5.9", true, 3, Role.None, false, "", 0, 4);
            Same("CO-OP 0.5.9  3 GAME HOOKS FAILED", s.Text, "sign: failed hooks outrank ready");
            Check(s.Tone == SignTone.Warn, "sign: failed hooks warn");

            s = SignRules.Line("0.5.9", true, 0, Role.Host, true, "Ana", 2, 4);
            Same("CO-OP 0.5.9  HOSTING 2/4", s.Text, "sign: hosting shows the player count");
            Check(s.Tone == SignTone.Active, "sign: a live session is the active tone");

            s = SignRules.Line("0.5.9", true, 0, Role.Client, true, "Ana", 3, 4);
            Same("CO-OP 0.5.9  WITH ANA 3/4", s.Text, "sign: a client sees whose session it is");

            s = SignRules.Line("0.5.9", true, 0, Role.Client, false, "", 0, 4);
            Same("CO-OP 0.5.9  CONNECTING", s.Text, "sign: a join in progress");

            s = SignRules.Line(null, true, -2, Role.Host, true, null, -1, 0);
            Check(s.Text.StartsWith("CO-OP") && s.Text.Contains("HOSTING 1/1"), "sign: garbage numbers are clamped: " + s.Text);

            s = SignRules.Line("0.5.9", true, 0, Role.Client, true, new string('x', 200), 2, 4);
            Check(s.Text.Length <= 64, "sign: a long host name is capped (" + s.Text.Length + ")");
        }

        // ------------------------------------------------------------------ joining from the menu

        private static void JoinFlowTests()
        {
            // The plain path: join at the menu, wait for the host's shift, load once, arrive.
            var f = new JoinFlow();
            Check(f.Step == JoinStep.Idle && f.Tick(true, true, GamePlace.FrontEnd, 0f) == JoinAction.None, "join: an unarmed flow never loads anything");
            f.Arm(0f);
            Check(f.Tick(false, false, GamePlace.FrontEnd, 0.1f) == JoinAction.None && f.Step == JoinStep.Waiting, "join: armed waits while the join is still starting");
            Check(f.Tick(true, false, GamePlace.FrontEnd, 1f) == JoinAction.None && f.Step == JoinStep.Waiting, "join: connected but the host has no shift open: wait");
            Check(f.Tick(true, true, GamePlace.Busy, 2f) == JoinAction.None, "join: no load while the game is busy loading something else");
            Check(f.Tick(true, true, GamePlace.FrontEnd, 3f) == JoinAction.LoadBay && f.Step == JoinStep.Loading, "join: shift open at the menu: load the bay");
            f.LoadResult(true, 3f);
            Check(f.Tick(true, true, GamePlace.FrontEnd, 3.1f) == JoinAction.None, "join: the load is asked for once, not every frame");
            Check(f.Tick(true, true, GamePlace.Busy, 4f) == JoinAction.None && f.Step == JoinStep.Loading, "join: loading");
            Check(f.Tick(true, true, GamePlace.Level, 9f) == JoinAction.None && f.Step == JoinStep.Aboard, "join: arrived");

            // The shift flag flapping after arrival never causes another load.
            Check(f.Tick(true, false, GamePlace.Level, 10f) == JoinAction.None && f.Tick(true, true, GamePlace.Level, 11f) == JoinAction.None && f.Step == JoinStep.Aboard,
                  "join: a flapping shift flag does nothing once aboard");

            // The player quits to the menu with the game's own pause entry: that leaves the session, and nothing pulls them back.
            Check(f.Tick(true, true, GamePlace.Busy, 12f) == JoinAction.None, "join: the trip back to the menu is not acted on mid-way");
            Check(f.Tick(true, true, GamePlace.FrontEnd, 13f) == JoinAction.LeaveSession && f.Step == JoinStep.Idle, "join: back at the menu by the player's choice leaves the session");
            Check(f.Tick(true, true, GamePlace.FrontEnd, 14f) == JoinAction.None && f.Tick(false, true, GamePlace.FrontEnd, 15f) == JoinAction.None,
                  "join: after that the open shift does not pull the player back in");

            // The host ends the session while the friend is aboard: return them to the menu, retrying until it happens.
            f = Aboard();
            Check(f.Tick(false, false, GamePlace.Level, 20f) == JoinAction.ReturnToMenu && f.Step == JoinStep.Returning, "join: session over while aboard: go back to the menu");
            Check(f.Tick(false, false, GamePlace.Level, 20.2f) == JoinAction.None, "join: the return is not asked for every frame");
            Check(f.Tick(false, false, GamePlace.Level, 21.3f) == JoinAction.ReturnToMenu, "join: a dropped return is asked for again");
            Check(f.Tick(false, false, GamePlace.Busy, 22f) == JoinAction.None, "join: while the game is tearing down, wait");
            Check(f.Tick(false, false, GamePlace.FrontEnd, 24f) == JoinAction.None && f.Step == JoinStep.Idle, "join: back at the menu: done");

            // The host leaves, or Leave is pressed, in the middle of the load (also at the loading screen's end).
            f = new JoinFlow();
            f.Arm(0f);
            f.Tick(true, true, GamePlace.FrontEnd, 1f);
            f.LoadResult(true, 1f);
            Check(f.Tick(false, false, GamePlace.Busy, 2f) == JoinAction.None && f.Step == JoinStep.Returning, "join: session lost mid-load: return once the load lets go");
            Check(f.Tick(false, false, GamePlace.Busy, 3f) == JoinAction.None, "join: still loading, still waiting");
            Check(f.Tick(false, false, GamePlace.Level, 4f) == JoinAction.ReturnToMenu, "join: the load finished: now go back");
            Check(f.Tick(false, false, GamePlace.FrontEnd, 6f) == JoinAction.None && f.Step == JoinStep.Idle, "join: mid-load loss ends at the menu");

            // A return that never succeeds is given up on, not retried for ever.
            f = Aboard();
            int asks = 0;
            for (float t = 20f; t < 120f; t += 0.5f)
            {
                if (f.Tick(false, false, GamePlace.Level, t) == JoinAction.ReturnToMenu)
                {
                    asks++;
                }
            }
            Check(f.Step == JoinStep.Idle && asks > 3 && asks <= 31, "join: the return is retried a bounded number of times (" + asks + ")");

            // The load is refused (the game drops it without a word): retry a few times, then give up and say so.
            f = new JoinFlow();
            f.Arm(0f);
            int loads = 0;
            for (float t = 1f; t < 60f; t += 0.25f)
            {
                if (f.Tick(true, true, GamePlace.FrontEnd, t) == JoinAction.LoadBay)
                {
                    loads++;
                    f.LoadResult(false, t);
                }
            }
            Check(loads == JoinFlow.MaxLoadTries && f.Step == JoinStep.Idle && f.GaveUp, "join: a refused load is retried " + JoinFlow.MaxLoadTries + " times, then given up (" + loads + ")");
            f.Arm(60f);
            Check(!f.GaveUp && f.Step == JoinStep.Waiting, "join: arming again clears the failure");

            // A load that reports started but bounces back to the menu counts as a failed try too.
            f = new JoinFlow();
            f.Arm(0f);
            loads = 0;
            for (float t = 1f; t < 200f; t += 0.5f)
            {
                if (f.Tick(true, true, GamePlace.FrontEnd, t) == JoinAction.LoadBay)
                {
                    loads++;
                    f.LoadResult(true, t);
                }
            }
            Check(loads == JoinFlow.MaxLoadTries && f.Step == JoinStep.Idle && f.GaveUp, "join: a load that never leaves the menu is bounded as well (" + loads + ")");

            // The join itself fails or never starts.
            f = new JoinFlow();
            f.Arm(0f);
            f.Tick(true, false, GamePlace.FrontEnd, 1f);
            Check(f.Tick(false, false, GamePlace.FrontEnd, 2f) == JoinAction.None && f.Step == JoinStep.Idle, "join: a join that fails while waiting disarms");
            f = new JoinFlow();
            f.Arm(0f);
            Check(f.Tick(false, false, GamePlace.FrontEnd, 4f) == JoinAction.None && f.Step == JoinStep.Waiting, "join: a join gets a moment to start");
            Check(f.Tick(false, false, GamePlace.FrontEnd, 6f) == JoinAction.None && f.Step == JoinStep.Idle, "join: a join that never starts disarms");

            // The player starts Free Play by hand while waiting: the mod's in-place join takes over.
            f = new JoinFlow();
            f.Arm(0f);
            f.Tick(true, false, GamePlace.FrontEnd, 1f);
            Check(f.Tick(true, false, GamePlace.Level, 5f) == JoinAction.None && f.Step == JoinStep.Idle, "join: loading a level by hand disarms");
            Check(f.Tick(false, false, GamePlace.Level, 6f) == JoinAction.None, "join: and a later disconnect does not send that player to the menu");

            // Disarm is always safe.
            f = Aboard();
            f.Disarm();
            Check(f.Step == JoinStep.Idle && f.Tick(false, false, GamePlace.Level, 30f) == JoinAction.None, "join: disarmed means hands off");

            // Time running backwards or NaN never loads or loops.
            f = new JoinFlow();
            f.Arm(float.NaN);
            Check(f.Tick(true, true, GamePlace.FrontEnd, float.NaN) != JoinAction.ReturnToMenu, "join: NaN time is survivable");
        }

        private static JoinFlow Aboard()
        {
            var f = new JoinFlow();
            f.Arm(0f);
            f.Tick(true, true, GamePlace.FrontEnd, 1f);
            f.LoadResult(true, 1f);
            f.Tick(true, true, GamePlace.Level, 5f);
            return f;
        }

        // ------------------------------------------------------------------ which friends are hosting

        private sealed class FakeFriends : IFriendSource
        {
            public readonly List<FriendPresence> Friends = new List<FriendPresence>();
            public readonly Dictionary<string, string> Data = new Dictionary<string, string>();
            public readonly Dictionary<ulong, int> Members = new Dictionary<ulong, int>();
            public readonly List<ulong> Requested = new List<ulong>();

            public int Count { get { return Friends.Count; } }
            public FriendPresence Get(int index) { return Friends[index]; }
            public string LobbyData(ulong lobby, string key) { return Data.TryGetValue(lobby + "/" + key, out string v) ? v : ""; }
            public void RequestLobbyData(ulong lobby) { Requested.Add(lobby); }
            public int LobbyMemberCount(ulong lobby) { return Members.TryGetValue(lobby, out int n) ? n : 0; }
        }

        private static void FriendLobbyTests()
        {
            const uint app = 1161580;
            var src = new FakeFriends();
            var finder = new FriendLobbyFinder(app, "6");

            FriendScan scan = finder.Scan(src);
            Check(scan.Lobbies.Count == 0 && scan.Friends == 0 && scan.InGame == 0, "friends: no friends, no lobbies, no crash");

            src.Friends.Add(new FriendPresence { Id = 10, Name = "Offline Ollie" });
            src.Friends.Add(new FriendPresence { Id = 11, Name = "Other Game", AppId = 440, Lobby = 900 });
            src.Friends.Add(new FriendPresence { Id = 12, Name = "Solo Sam", AppId = app });
            src.Friends.Add(new FriendPresence { Id = 13, Name = "Host Hana", AppId = app, Lobby = 500 });
            src.Friends.Add(new FriendPresence { Id = 14, Name = "Guest Gus", AppId = app, Lobby = 500 });
            src.Friends.Add(new FriendPresence { Id = 15, Name = "Rich Rae", AppId = app, Connect = "+connect_lobby 600" });
            src.Friends.Add(new FriendPresence { Id = 16, Name = "Old Olga", AppId = app, Lobby = 700 });
            src.Data["500/sbcoop"] = "6";
            src.Data["500/host"] = "Host Hana";
            src.Members[500] = 2;
            src.Data["700/sbcoop"] = "5";

            scan = finder.Scan(src);
            Check(scan.Friends == 7 && scan.InGame == 5 && scan.WithLobby == 4, "friends: counters " + scan.Friends + "/" + scan.InGame + "/" + scan.WithLobby);
            Check(scan.Lobbies.Count == 3, "friends: two friends in one lobby are one entry (" + scan.Lobbies.Count + ")");
            HostedLobby hana = scan.Lobbies.Find(l => l.Lobby == 500);
            Check(hana.State == HostedState.Joinable && hana.Label == "Host Hana" && hana.Players == 2, "friends: a matching lobby is joinable and named after its host");
            HostedLobby rae = scan.Lobbies.Find(l => l.Lobby == 600);
            Check(rae.State == HostedState.Checking && rae.Label == "Rich Rae" && src.Requested.Contains(600), "friends: a lobby known only from rich presence is looked up");
            HostedLobby olga = scan.Lobbies.Find(l => l.Lobby == 700);
            Check(olga.State == HostedState.WrongVersion, "friends: another protocol is shown as not joinable");
            Check(scan.Lobbies[0].State == HostedState.Joinable, "friends: joinable lobbies come first");

            // The data arrives: Rae's lobby becomes joinable.
            src.Data["600/sbcoop"] = "6";
            scan = finder.Scan(src);
            Check(scan.Lobbies.Find(l => l.Lobby == 600).State == HostedState.Joinable, "friends: a looked-up lobby becomes joinable when its data arrives");

            // A lobby that never shows the mod's tag is some other lobby: dropped after a few looks, and not asked about for ever.
            src.Friends.Add(new FriendPresence { Id = 17, Name = "Vanilla Vic", AppId = app, Lobby = 800 });
            int shown = 0;
            for (int i = 0; i < 10; i++)
            {
                if (finder.Scan(src).Lobbies.Exists(l => l.Lobby == 800))
                {
                    shown++;
                }
            }
            int asked = src.Requested.FindAll(l => l == 800).Count;
            Check(shown == FriendLobbyFinder.MaxChecks && asked == FriendLobbyFinder.MaxChecks, "friends: an untagged lobby is dropped after " + FriendLobbyFinder.MaxChecks + " looks (shown " + shown + ", asked " + asked + ")");

            // Rails.
            Check(FriendLobbyFinder.ParseConnect("+connect_lobby 123") == 123 && FriendLobbyFinder.ParseConnect("  +connect_lobby   42  ") == 42, "friends: connect strings parse");
            Check(FriendLobbyFinder.ParseConnect(null) == 0 && FriendLobbyFinder.ParseConnect("") == 0 && FriendLobbyFinder.ParseConnect("+connect_lobby") == 0
                  && FriendLobbyFinder.ParseConnect("+connect_lobby -5") == 0 && FriendLobbyFinder.ParseConnect("+connect 77") == 0
                  && FriendLobbyFinder.ParseConnect("+connect_lobby 99999999999999999999999") == 0, "friends: anything else is no lobby");

            var many = new FakeFriends();
            for (int i = 0; i < 5000; i++)
            {
                many.Friends.Add(new FriendPresence { Id = (ulong)(1000 + i), Name = null, AppId = app, Lobby = (ulong)(5000 + i) });
                many.Data[(5000 + i) + "/sbcoop"] = "6";
            }
            scan = new FriendLobbyFinder(app, "6").Scan(many);
            Check(scan.Lobbies.Count == FriendLobbyFinder.MaxLobbies && scan.Friends <= FriendLobbyFinder.MaxFriends, "friends: the list and the scan are bounded");
            Check(scan.Lobbies[0].Label.Length > 0, "friends: a missing name still gets a label");

            var marks = new FakeFriends();
            marks.Friends.Add(new FriendPresence { Id = 20, Name = "Friend Fay", AppId = app, Lobby = 800 });
            marks.Data["800/sbcoop"] = "6";
            marks.Data["800/host"] = "\u030E\u0357 ";
            Same("Friend Fay", new FriendLobbyFinder(app, "6").Scan(marks).Lobbies[0].Label, "friends: a host name with nothing printable falls back to the friend's name");
            marks.Data["800/host"] = "  H\u030Eost  Hana ";
            Same("Host Hana", new FriendLobbyFinder(app, "6").Scan(marks).Lobbies[0].Label, "friends: the label is cleaned like any name");
        }
    }
}
