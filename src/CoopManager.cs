using System;
using System.Collections.Generic;
using System.IO;
using BBI.Unity.Game;
using Steamworks;
using UnityEngine;

namespace ShipbreakerCoop
{
    /// <summary>Where a client is in getting the host's ship.</summary>
    internal enum WorldState
    {
        NotReady,       // not in a Free Play bay
        WaitingForShip, // ready, host has no ship to share yet
        Receiving,      // downloading the ship
        Loading,        // spawning the ship
        Synced,         // in the shared world
        Failed
    }

    internal sealed class Peer
    {
        public CSteamID Id;
        public byte Index;
        public string Name = "?";
        public string ModVersion = PeerVersion.Unknown;
        public bool Handshaken;
        public float LastHeard;
        public bool Ready;
        public bool InWorldStream;
        public WorldState World = WorldState.NotReady;
        public bool TriedLite;
        public readonly Queue<byte[]> Outbox = new Queue<byte[]>();
        public int OutboxBytes;

        /// <summary>While the ship snapshot is being compressed, world events for this peer wait here so they arrive after it.</summary>
        public bool Holding;
        public readonly List<byte[]> Held = new List<byte[]>();

        /// <summary>Snapshot transfer this peer is waiting on (0 = none) and the last one sent.</summary>
        public int PendingTransfer;
        public int LastTransfer;

        /// <summary>Host: the earliest time another stats line from this peer is written to the log.</summary>
        public float NextStatsLine;
    }

    /// <summary>Owns the session: roles, peers, message routing and the per-frame tick of every subsystem.</summary>
    internal sealed class CoopManager : MonoBehaviour
    {
        public static CoopManager Instance { get; private set; }

        public SteamNet Net { get; private set; }
        public Role Role { get; private set; } = Role.None;
        public readonly List<Peer> Peers = new List<Peer>();
        public Peer HostPeer { get; private set; }
        public byte MyIndex { get; private set; }
        public WorldState MyWorld { get; set; } = WorldState.NotReady;
        public string Status { get; private set; } = "Not connected";

        /// <summary>Says which players here have a different mod version than ours; empty while all match.</summary>
        public string VersionReminder { get; private set; } = string.Empty;

        public ShipSync Ship { get; private set; }
        public EventSync Events { get; private set; }
        public PoseSync Poses { get; private set; }
        public GroupRepair Groups { get; private set; }
        public CareerSync Career { get; private set; }
        public InteractSync Interactions { get; private set; }
        public RemotePlayers Players { get; private set; }
        public CoopWindow Window { get; private set; }
        public BayLoader Bay { get; private set; }
        public JoinFlow MenuJoin { get; private set; }
        public NativeMenus Menus { get; private set; }

        private readonly Dictionary<byte, string> mNames = new Dictionary<byte, string>();
        private readonly MsgWriter mW = new MsgWriter();
        private readonly List<KeyValuePair<float, string>> mToasts = new List<KeyValuePair<float, string>>();
        private CSteamID mPendingJoin = CSteamID.Nil;
        private FriendLobbyFinder mFriends;
        private string mLastFriendLine = string.Empty;
        private bool mJoinGaveUpTold;
        private MemberPlace mPublishedPlace = MemberPlace.Unknown;
        private string mPublishedShift;
        private float mNextPublish;
        private bool mHelloSent;
        private float mHelloTime;
        private float mLastHeardHost;
        private float mJoinStarted;
        private float mNextVersionCheck;
        private readonly List<KeyValuePair<string, string>> mVersions = new List<KeyValuePair<string, string>>(8);

        public bool IsConnected => Role == Role.Host ? Peers.Count > 0 : (Role == Role.Client && HostPeer != null && HostPeer.Handshaken);
        public bool IsHost => Role == Role.Host;
        public bool IsClient => Role == Role.Client;
        public static bool ClientSynced => Instance != null && Instance.Role == Role.Client && Instance.MyWorld == WorldState.Synced;
        public static bool HostWithWorldPeers => Instance != null && Instance.Role == Role.Host && Instance.AnyWorldPeers();

        public IReadOnlyList<KeyValuePair<float, string>> Toasts => mToasts;

        private void Awake()
        {
            Instance = this;
            Net = new SteamNet();
            Net.LobbyCreated += OnLobbyCreated;
            Net.LobbyEntered += OnLobbyEntered;
            Net.MemberLeft += OnMemberLeft;
            Net.PacketReceived += OnPacket;
            Net.AcceptSessionFrom = AcceptSession;
            Ship = new ShipSync(this);
            Events = new EventSync(this);
            Poses = new PoseSync(this);
            Groups = new GroupRepair(this);
            Career = new CareerSync(this);
            Interactions = new InteractSync(this);
            Players = new RemotePlayers(this);
            Window = new CoopWindow(this);
            Bay = new BayLoader();
            MenuJoin = new JoinFlow();
            Menus = new NativeMenus(this);
        }

        private void Start()
        {
            Events.RegisterGameHandlers();
            Interactions.RegisterGameHandlers();
            Players.RegisterGameHandlers();
        }

        private void OnDestroy()
        {
            try
            {
                Leave("Game closing");
            }
            catch (Exception)
            {
            }
        }

        private void OnApplicationQuit()
        {
            SelfUpdate.MarkRunningFine(); // closed normally: this start did not crash
            try
            {
                Leave("Game closing");
            }
            catch (Exception)
            {
            }
        }

        public string NameOf(byte index)
        {
            return mNames.TryGetValue(index, out string n) ? n : ("Player " + (index + 1));
        }

        public void Notify(string text)
        {
            CoopPlugin.Log.LogInfo("[notice] " + text);
            mToasts.Add(new KeyValuePair<float, string>(Time.unscaledTime, text));
            if (mToasts.Count > 6)
            {
                mToasts.RemoveAt(0);
            }
        }

        private bool AnyWorldPeers()
        {
            foreach (Peer p in Peers)
            {
                if (p.InWorldStream)
                {
                    return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------ lifecycle

        private void Update()
        {
            Safe(Window.Update, "window");
            Safe(Menus.Tick, "menus");
            Safe(TickUpdater, "updater");
            Net.TryInit();
            if (!Net.Initialized)
            {
                Status = "Waiting for Steam...";
                return;
            }
            CSteamID cmdLobby = Net.TakeCommandLineLobby();
            if (cmdLobby.IsValid())
            {
                RequestJoin(cmdLobby);
            }
            if (mPendingJoin.IsValid())
            {
                CSteamID lobby = mPendingJoin;
                mPendingJoin = CSteamID.Nil;
                DoJoin(lobby);
            }

            Net.Poll();
            Safe(TickSession, "session");
            KeepWorldRunning();
            Safe(TickMenuJoin, "menu join");
            Safe(PublishPresence, "presence");
            Safe(Ship.Tick, "ship");
            Safe(Events.Tick, "events");
            Safe(Poses.Tick, "poses");
            Safe(Groups.Tick, "groups");
            Safe(Interactions.Tick, "interactions");
            Safe(TickCareer, "career");
            Safe(Players.Tick, "players");
            FlushOutboxes();
            SyncStats.Tick(Role == Role.Host ? NetRegistry.Active && AnyWorldPeers() : ClientSynced);
            mToasts.RemoveAll(t => Time.unscaledTime - t.Key > 8f);
        }

        private void TickCareer()
        {
            if (Role == Role.Host)
            {
                Career.HostTick();
            }
            else if (Role == Role.Client)
            {
                Career.ClientTick();
            }
            else if (CareerSync.ClientActive)
            {
                Career.Deactivate("not connected");
            }
        }

        private void FixedUpdate()
        {
            Safe(Poses.FixedTick, "poses-fixed");
        }

        private void OnGUI()
        {
            Safe(Players.DrawNameTags, "nametags");
            Safe(Window.Draw, "window-gui");
        }

        private static void Safe(Action a, string what)
        {
            try
            {
                a();
            }
            catch (Exception ex)
            {
                CoopPlugin.Log.LogError($"Error in {what}: {ex}");
            }
        }

        /// <summary>
        /// Rebuilt from the players who are here now (the friends for a host, the host for a friend), so the reminder
        /// goes away, at most a second late, when the player it names leaves or comes back with our version.
        /// </summary>
        private void RefreshVersionReminder()
        {
            mVersions.Clear();
            if (Role == Role.Host)
            {
                foreach (Peer p in Peers)
                {
                    mVersions.Add(new KeyValuePair<string, string>(p.Name, p.ModVersion));
                }
            }
            else if (Role == Role.Client && HostPeer != null && HostPeer.Handshaken)
            {
                mVersions.Add(new KeyValuePair<string, string>(HostPeer.Name, HostPeer.ModVersion));
            }
            VersionReminder = PeerVersion.Reminder(CoopPlugin.Version, mVersions);
        }

        /// <summary>A player's join message just told us their mod version: note it in the log and say so if it is not ours.</summary>
        private void OnPeerVersion(Peer peer)
        {
            CoopPlugin.Log.LogInfo($"Mod versions: {SyncRails.LogText(peer.Name, 40)} has {PeerVersion.Describe(peer.ModVersion)}, this PC has {CoopPlugin.Version}.");
            RefreshVersionReminder();
            string reminder = PeerVersion.Reminder(CoopPlugin.Version, new[] { new KeyValuePair<string, string>(peer.Name, peer.ModVersion) });
            if (reminder.Length > 0)
            {
                Notify(reminder);
            }
        }

        /// <summary>Shows what the self-updater found, once, and tells it when this start has been running for a minute.</summary>
        private void TickUpdater()
        {
            if (SelfUpdate.TryTakeNotice(out string notice))
            {
                Notify(notice);
            }
            if (Time.realtimeSinceStartup > 60f)
            {
                SelfUpdate.MarkRunningFine();
            }
        }

        private void TickSession()
        {
            float now = Time.unscaledTime;
            if (now >= mNextVersionCheck)
            {
                mNextVersionCheck = now + 1f; // players come and go on several paths; once a second covers them all
                RefreshVersionReminder();
            }
            if (Role == Role.Host)
            {
                Status = $"Hosting - {Peers.Count + 1} player(s)";
                for (int i = Peers.Count - 1; i >= 0; i--)
                {
                    if (now - Peers[i].LastHeard > 30f)
                    {
                        Notify($"{Peers[i].Name} timed out.");
                        RemovePeer(Peers[i]);
                    }
                }
            }
            else if (Role == Role.Client)
            {
                if (HostPeer == null)
                {
                    Status = "Joining lobby...";
                    if (now - mJoinStarted > 30f)
                    {
                        Notify("Could not join the lobby.");
                        Leave("Lobby join timed out");
                    }
                    return;
                }
                if (!HostPeer.Handshaken)
                {
                    Status = "Connecting to " + HostPeer.Name + "...";
                    if (!mHelloSent || now - mHelloTime > 3f)
                    {
                        SendHello();
                    }
                    if (now - mJoinStarted > 30f)
                    {
                        Notify("Could not reach the host. Check that you both have the mod installed.");
                        Leave("Connection timed out");
                    }
                    return;
                }
                if (now - mLastHeardHost > 30f)
                {
                    Notify("Lost connection to the host.");
                    Leave("Host timed out");
                    return;
                }
                Status = "Connected to " + HostPeer.Name + " - " + DescribeJoin();
            }
            else
            {
                Status = "Not connected";
            }
        }

        /// <summary>Where a connected friend stands. A join from the menus needs nothing from the player.</summary>
        private string DescribeJoin()
        {
            if (MyWorld == WorldState.NotReady && MenuJoin.Step == JoinStep.Waiting)
            {
                return "waiting for the host to start a shift";
            }
            if (MyWorld == WorldState.NotReady && MenuJoin.Step == JoinStep.Loading)
            {
                return "opening a bay";
            }
            return DescribeWorld(MyWorld);
        }

        public static string DescribeWorld(WorldState s)
        {
            switch (s)
            {
                case WorldState.NotReady: return "load into Free Play to join the host's ship";
                case WorldState.WaitingForShip: return "waiting for the host's ship";
                case WorldState.Receiving: return "downloading ship";
                case WorldState.Loading: return "loading ship";
                case WorldState.Synced: return "in game";
                case WorldState.Failed: return "ship failed to load (see log)";
                default: return s.ToString();
            }
        }

        // ------------------------------------------------------------------ host / join / leave

        public void StartHosting()
        {
            if (!Net.Initialized)
            {
                Notify("Steam is not available.");
                return;
            }
            if (Role != Role.None)
            {
                Leave("Starting a new session");
            }
            Saves.SaveBackup.BeforeSession("hosting co-op");
            Ship.Reset(); // start from a clean slate even if an earlier attempt to host failed half way
            MenuJoin.Disarm();
            Role = Role.Host;
            MyIndex = 0;
            mNames.Clear();
            mNames[0] = Net.MyName;
            Status = "Creating lobby...";
            Net.CreateLobby(CoopPlugin.MaxPlayers.Value);
        }

        public void RequestJoin(CSteamID lobby)
        {
            mPendingJoin = lobby;
        }

        /// <summary>
        /// A pause menu must not freeze a world that others are in. Called when the game changes state and every
        /// frame, because the connection can also begin while a pause menu is already open (hosting from it, or a
        /// friend arriving while the host waits there).
        /// </summary>
        public void KeepWorldRunning()
        {
            if (IsConnected && CoopPlugin.KeepWorldRunningWhenPaused.Value && GameSession.CurrentGameState == GameSession.GameState.Paused && Time.timeScale == 0f)
            {
                Time.timeScale = 1f;
            }
        }

        // ------------------------------------------------------------------ what the menus show and do

        /// <summary>
        /// A snapshot of the session for the menus. Cheap: a handful of reads from Steam's local cache. Names are
        /// cleaned here (for the font that will draw them, when its test is given), so the menus show them as they are.
        /// </summary>
        public LobbyView Lobby(Func<char, bool> drawable = null)
        {
            var members = new List<LobbyMember>();
            bool inLobby = Role != Role.None && Net.LobbyId.IsValid();
            CSteamID owner = inLobby ? Net.LobbyOwner : CSteamID.Nil;
            if (inLobby)
            {
                CSteamID me = Net.Me;
                foreach (CSteamID id in Net.GetLobbyMembers())
                {
                    var m = new LobbyMember { Id = id.m_SteamID, Name = LobbyRules.CleanName(Net.NameOf(id), drawable: drawable), IsHost = id == owner, IsSelf = id == me, Place = LobbyRules.ParsePlace(Net.GetMemberData(id, LobbyRules.PlaceKey)) };
                    members.Insert(m.IsHost ? 0 : members.Count, m);
                }
            }
            bool established = Role == Role.Host ? inLobby : (HostPeer != null && HostPeer.Handshaken);
            int limit = Net.MemberLimit;
            return LobbyRules.Build(Net.Initialized, Role, established, inLobby ? LobbyRules.CleanName(Net.NameOf(owner), drawable: drawable) : string.Empty, members, limit > 0 ? limit : CoopPlugin.MaxPlayers.Value);
        }

        /// <summary>The friends hosting a session right now. Finding none is normal; the counts are logged when they change.</summary>
        public FriendScan ScanFriends()
        {
            if (!Net.Initialized)
            {
                return new FriendScan();
            }
            if (mFriends == null)
            {
                mFriends = new FriendLobbyFinder(Net.AppId, CoopPlugin.ProtocolVersion.ToString());
            }
            FriendScan scan = mFriends.Scan(Net);
            string line = scan.Friends + " friends, " + scan.InGame + " in this game, " + scan.WithLobby + " in a lobby, " + scan.Lobbies.Count + " listed";
            if (line != mLastFriendLine)
            {
                mLastFriendLine = line;
                CoopPlugin.Log.LogInfo("Join friend: " + line + ".");
            }
            return scan;
        }

        /// <summary>The menus' Join. Offered only while idle, so it never ends a session as a side effect.</summary>
        public void JoinFromMenu(ulong lobby)
        {
            if (Role == Role.None && Net.Initialized)
            {
                RequestJoin(new CSteamID(lobby));
            }
        }

        private void TickMenuJoin()
        {
            Bay.Tick();
            bool connected = Role == Role.Client;
            bool shiftOpen = connected && HostPeer != null && HostPeer.Handshaken && LobbyRules.ShiftOpen(Net.GetLobbyData(LobbyRules.ShiftKey));
            float now = Time.unscaledTime;
            switch (MenuJoin.Tick(connected, shiftOpen, Bay.Place, now))
            {
                case JoinAction.LoadBay:
                    MenuJoin.LoadResult(Bay.TryLoadBay(), now);
                    break;
                case JoinAction.ReturnToMenu:
                    Bay.TryReturnToMenu();
                    break;
                case JoinAction.LeaveSession:
                    Leave("Back at the main menu");
                    Notify("You left the co-op session.");
                    break;
            }
            if (MenuJoin.GaveUp != mJoinGaveUpTold)
            {
                mJoinGaveUpTold = MenuJoin.GaveUp;
                if (mJoinGaveUpTold)
                {
                    Notify("Couldn't open a bay for you. Start Free Play from the main menu to join the ship.");
                }
            }
        }

        /// <summary>Tells the lobby where this player is and, as host, whether a shift is open. Only on change.</summary>
        private void PublishPresence()
        {
            if (Role == Role.None || !Net.LobbyId.IsValid())
            {
                mPublishedPlace = MemberPlace.Unknown;
                mPublishedShift = null;
                return;
            }
            if (Time.unscaledTime < mNextPublish)
            {
                return;
            }
            mNextPublish = Time.unscaledTime + 0.5f;
            GamePlace where = Bay.Place;
            bool inBay = where == GamePlace.Level && GameInfo.InBay;
            bool loading = where == GamePlace.Busy || (IsClient && (MyWorld == WorldState.Receiving || MyWorld == WorldState.Loading));
            // A host is in the shared ship as soon as a shift is open that friends would be taken into: the object
            // registry only starts with the first friend, and a host alone in the ship is not "loading".
            bool shared = IsHost ? Ship.HostShiftOpen : MyWorld == WorldState.Synced;
            MemberPlace place = LobbyRules.LocalPlace(IsHost, inBay, loading, shared);
            if (place != mPublishedPlace)
            {
                mPublishedPlace = place;
                Net.SetMemberData(LobbyRules.PlaceKey, LobbyRules.PlaceTag(place));
            }
            if (IsHost)
            {
                string shift = Ship.HostShiftOpen ? "1" : "0";
                if (shift != mPublishedShift)
                {
                    mPublishedShift = shift;
                    Net.SetLobbyData(LobbyRules.ShiftKey, shift);
                }
            }
        }

        private void DoJoin(CSteamID lobby)
        {
            if (Role == Role.Host && Net.LobbyId == lobby)
            {
                return;
            }
            if (Role != Role.None)
            {
                Leave("Joining another session");
            }
            Saves.SaveBackup.BeforeSession("joining co-op");
            if (Bay.Place != GamePlace.Level)
            {
                // Joined from the menus (or while the game was still starting): take this player into the ship
                // once the host has a shift open. A join from inside a level stays where it is, as before.
                Bay.Prepare();
                MenuJoin.Arm(Time.unscaledTime);
            }
            Role = Role.Client;
            MyWorld = WorldState.NotReady;
            HostPeer = null;
            mHelloSent = false;
            mJoinStarted = Time.unscaledTime;
            Status = "Joining lobby...";
            Net.JoinLobby(lobby);
        }

        public void Leave(string reason)
        {
            if (Role == Role.None && !Net.LobbyId.IsValid())
            {
                return;
            }
            CoopPlugin.Log.LogInfo("Leaving co-op session: " + reason);
            byte[] bye = new byte[] { (byte)Msg.Bye };
            foreach (Peer p in Peers)
            {
                Net.Send(p.Id, bye, bye.Length, true);
            }
            if (HostPeer != null && !Peers.Contains(HostPeer))
            {
                Net.Send(HostPeer.Id, bye, bye.Length, true);
            }
            foreach (Peer p in Peers)
            {
                Net.CloseSession(p.Id);
            }
            if (HostPeer != null)
            {
                Net.CloseSession(HostPeer.Id);
            }
            Net.LeaveLobby();
            Peers.Clear();
            HostPeer = null;
            Role = Role.None;
            MyWorld = WorldState.NotReady;
            mNames.Clear();
            Ship.Reset();
            Events.Reset();
            Poses.Reset();
            Career.Deactivate("left the co-op session");
            Career.Reset();
            Interactions.Reset();
            Players.Clear();
            NetRegistry.Clear();
            Status = "Not connected";
        }

        private void OnLobbyCreated(bool ok, string error)
        {
            if (!ok)
            {
                Notify(error ?? "Could not create a lobby.");
                Role = Role.None;
                return;
            }
            Notify("Lobby ready. Use \"Invite friends\" to bring people in.");
        }

        private void OnLobbyEntered(CSteamID lobby)
        {
            CSteamID owner = Net.LobbyOwner;
            if (owner == Net.Me)
            {
                if (Role != Role.Host)
                {
                    // We were the only one left in a lobby we joined; treat it as closed.
                    Leave("Lobby has no host");
                }
                return;
            }
            if (Role != Role.Client)
            {
                Saves.SaveBackup.BeforeSession("joining co-op");
                Role = Role.Client;
            }
            HostPeer = new Peer { Id = owner, Name = Net.NameOf(owner), LastHeard = Time.unscaledTime };
            mLastHeardHost = Time.unscaledTime;
            mJoinStarted = Time.unscaledTime;
            mNames.Clear();
            mNames[0] = HostPeer.Name;
            Notify("Joined " + HostPeer.Name + "'s lobby. Connecting...");
            SendHello();
        }

        private void SendHello()
        {
            if (HostPeer == null)
            {
                return;
            }
            var w = mW.Begin(Msg.Hello);
            w.Write(CoopPlugin.ProtocolVersion);
            w.WriteStr(Application.version);
            w.WriteStr(Net.MyName);
            w.WriteStr(CoopPlugin.Version);
            byte[] data = mW.ToArray();
            Net.Send(HostPeer.Id, data, data.Length, true);
            mHelloSent = true;
            mHelloTime = Time.unscaledTime;
        }

        private void OnMemberLeft(CSteamID who)
        {
            if (Role == Role.Host)
            {
                Peer p = FindPeer(who);
                if (p != null)
                {
                    Notify(p.Name + " left.");
                    RemovePeer(p);
                }
            }
            else if (Role == Role.Client && HostPeer != null && who == HostPeer.Id)
            {
                Notify("The host closed the session.");
                Leave("Host left");
            }
        }

        public void OnPeerConnectionFailed(CSteamID who)
        {
            if (Role == Role.Client && HostPeer != null && who == HostPeer.Id && !HostPeer.Handshaken)
            {
                Notify("Could not connect to the host through Steam.");
            }
        }

        private bool AcceptSession(CSteamID from)
        {
            if (Role == Role.Host)
            {
                return Net.IsLobbyMember(from);
            }
            if (Role == Role.Client)
            {
                return HostPeer != null && from == HostPeer.Id;
            }
            return false;
        }

        private Peer FindPeer(CSteamID id)
        {
            foreach (Peer p in Peers)
            {
                if (p.Id == id)
                {
                    return p;
                }
            }
            return null;
        }

        private void RemovePeer(Peer p)
        {
            Peers.Remove(p);
            Net.CloseSession(p.Id);
            Players.Remove(p.Index);
            Poses.OnPeerRemoved(p);
            mNames.Remove(p.Index);
            BroadcastPeerList();
        }

        /// <summary>Host: stop sending world events to this peer and cancel any snapshot being prepared for it.</summary>
        public void StopWorldStream(Peer p)
        {
            p.InWorldStream = false;
            p.Holding = false;
            p.Held.Clear();
            p.PendingTransfer = 0;
        }

        // ------------------------------------------------------------------ sending

        public void SendReliable(Peer p, byte[] data)
        {
            if (p == null || data == null)
            {
                return;
            }
            p.Outbox.Enqueue(data);
            p.OutboxBytes += data.Length;
        }

        public void SendUnreliable(Peer p, byte[] data, int length)
        {
            if (p == null)
            {
                return;
            }
            Net.Send(p.Id, data, length, false);
        }

        public void SendToHost(byte[] data, bool reliable)
        {
            if (HostPeer == null || !HostPeer.Handshaken)
            {
                return;
            }
            if (reliable)
            {
                SendReliable(HostPeer, data);
            }
            else
            {
                Net.Send(HostPeer.Id, data, data.Length, false);
            }
        }

        /// <summary>Host: send to every client that is in (or joining) the shared world.</summary>
        public void BroadcastWorld(byte[] data, bool reliable, Peer except = null)
        {
            foreach (Peer p in Peers)
            {
                if (!p.InWorldStream || p == except)
                {
                    continue;
                }
                if (p.Holding)
                {
                    if (reliable)
                    {
                        p.Held.Add(data);
                    }
                    continue;
                }
                if (reliable)
                {
                    SendReliable(p, data);
                }
                else
                {
                    Net.Send(p.Id, data, data.Length, false);
                }
            }
        }

        /// <summary>Host: the snapshot for this peer is queued; release the events that happened meanwhile.</summary>
        public void ReleaseHeld(Peer p)
        {
            p.Holding = false;
            foreach (byte[] m in p.Held)
            {
                SendReliable(p, m);
            }
            p.Held.Clear();
        }

        /// <summary>Host: send to every handshaken client regardless of world state.</summary>
        public void BroadcastAll(byte[] data, bool reliable, Peer except = null)
        {
            foreach (Peer p in Peers)
            {
                if (!p.Handshaken || p == except)
                {
                    continue;
                }
                if (reliable)
                {
                    SendReliable(p, data);
                }
                else
                {
                    Net.Send(p.Id, data, data.Length, false);
                }
            }
        }

        private void FlushOutboxes()
        {
            int budget = 2 * 1024 * 1024;
            FlushPeer(HostPeer, ref budget);
            foreach (Peer p in Peers)
            {
                FlushPeer(p, ref budget);
            }
        }

        private void FlushPeer(Peer p, ref int budget)
        {
            if (p == null)
            {
                return;
            }
            while (p.Outbox.Count > 0 && budget > 0)
            {
                byte[] data = p.Outbox.Peek();
                if (!Net.Send(p.Id, data, data.Length, true))
                {
                    return; // Steam's buffer is full, try again next frame
                }
                p.Outbox.Dequeue();
                p.OutboxBytes -= data.Length;
                budget -= data.Length;
            }
        }

        public MsgWriter Writer => mW;

        /// <summary>For the stats log: every connected peer's Steam session and what is still waiting in its outbox.</summary>
        public string DescribePeers()
        {
            var sb = new System.Text.StringBuilder();
            if (HostPeer != null)
            {
                sb.Append(" | host: ").Append(Net.DescribeSession(HostPeer.Id)).Append(", outbox ").Append(HostPeer.OutboxBytes).Append(" B");
            }
            foreach (Peer p in Peers)
            {
                sb.Append(" | player ").Append(p.Index + 1).Append(": ").Append(Net.DescribeSession(p.Id)).Append(", outbox ").Append(p.OutboxBytes).Append(" B");
            }
            return sb.ToString();
        }

        // ------------------------------------------------------------------ receiving

        private void OnPacket(CSteamID from, byte[] buffer, int length, int channel)
        {
            Msg type = (Msg)buffer[0];
            Peer peer;
            if (Role == Role.Host)
            {
                peer = FindPeer(from);
                if (peer == null)
                {
                    if (type != Msg.Hello)
                    {
                        return;
                    }
                    if (!Net.IsLobbyMember(from))
                    {
                        CoopPlugin.Log.LogWarning($"Ignoring Hello from {from.m_SteamID}, not in our lobby.");
                        return;
                    }
                    peer = new Peer { Id = from, Name = Net.NameOf(from) };
                }
            }
            else if (Role == Role.Client)
            {
                if (HostPeer == null || from != HostPeer.Id)
                {
                    return;
                }
                peer = HostPeer;
                mLastHeardHost = Time.unscaledTime;
            }
            else
            {
                return;
            }
            peer.LastHeard = Time.unscaledTime;

            using (var ms = new MemoryStream(buffer, 1, length - 1, false))
            using (var r = new BinaryReader(ms))
            {
                switch (type)
                {
                    case Msg.Hello:
                        HostOnHello(peer, r);
                        break;
                    case Msg.Welcome:
                        ClientOnWelcome(r);
                        break;
                    case Msg.Reject:
                        string reason = r.ReadStr();
                        Notify("The host refused the connection: " + reason);
                        if (SelfUpdate.RestartVersion.Length > 0 && reason.StartsWith("mod version mismatch", StringComparison.Ordinal))
                        {
                            Notify("Version " + SelfUpdate.RestartVersion + " of the mod was installed while the game was running. Restart the game, then join again.");
                        }
                        Leave("Rejected: " + reason);
                        break;
                    case Msg.PeerList:
                        ClientOnPeerList(r);
                        break;
                    case Msg.Bye:
                        if (Role == Role.Host)
                        {
                            Notify(peer.Name + " left.");
                            RemovePeer(peer);
                        }
                        else
                        {
                            Notify("The host ended the session.");
                            Leave("Host said bye");
                        }
                        break;
                    case Msg.Toast:
                        Notify(r.ReadStr());
                        break;
                    case Msg.PlayerState:
                        if (peer.Handshaken || Role == Role.Client)
                        {
                            Players.OnPlayerState(peer, buffer, length, r);
                        }
                        break;
                    default:
                        if (Role == Role.Host && !peer.Handshaken)
                        {
                            return;
                        }
                        RouteWorld(type, peer, r, buffer, length);
                        break;
                }
            }
        }

        private void RouteWorld(Msg type, Peer peer, BinaryReader r, byte[] buffer, int length)
        {
            switch (type)
            {
                case Msg.ClientReady:
                case Msg.ShipLoaded:
                case Msg.ShipRequestLite:
                    if (Role == Role.Host)
                    {
                        Ship.HostOnMessage(type, peer, r);
                    }
                    break;
                case Msg.ShipBegin:
                case Msg.ShipChunk:
                case Msg.ShipTable:
                case Msg.ShipEnd:
                case Msg.ShipCleared:
                case Msg.ShipFailed:
                    if (Role == Role.Client)
                    {
                        Ship.ClientOnMessage(type, r);
                    }
                    break;
                case Msg.Split:
                case Msg.Destroy:
                case Msg.Explode:
                case Msg.Effect:
                case Msg.Dejoint:
                    if (Role == Role.Client)
                    {
                        Events.ClientOnWorldMessage(type, buffer, length);
                    }
                    break;
                case Msg.CutRequest:
                case Msg.StingerTick:
                case Msg.DejointRequest:
                    if (Role == Role.Host && peer.InWorldStream)
                    {
                        Events.HostOnClientAction(type, peer, r);
                    }
                    break;
                case Msg.StingerGlow:
                    if (Role == Role.Client)
                    {
                        Events.ClientOnStingerGlow(r);
                    }
                    break;
                case Msg.CareerState:
                    if (Role == Role.Client)
                    {
                        Career.ClientOnState(r);
                    }
                    break;
                case Msg.CareerSpend:
                    if (Role == Role.Host && peer.InWorldStream)
                    {
                        Career.HostOnSpend(peer, r);
                    }
                    break;
                case Msg.CareerDeath:
                    if (Role == Role.Host && peer.InWorldStream)
                    {
                        Career.HostOnDeath(peer);
                    }
                    break;
                case Msg.GroupQuery:
                    if (Role == Role.Host && peer.InWorldStream && NetRegistry.Active)
                    {
                        Groups.HostOnQuery(peer, r);
                    }
                    break;
                case Msg.GroupState:
                    if (Role == Role.Client)
                    {
                        Events.ClientOnWorldMessage(type, buffer, length); // in order with splits and joint breaks
                    }
                    break;
                case Msg.Interact:
                    if (Role == Role.Host && peer.InWorldStream && NetRegistry.Active)
                    {
                        Interactions.HostOnInteract(peer, r, buffer, length);
                    }
                    else if (Role == Role.Client)
                    {
                        Events.ClientOnWorldMessage(type, buffer, length); // after any cut the host made before it
                    }
                    break;
                case Msg.Poses:
                case Msg.PoseRest:
                    Poses.OnPoses(peer, type == Msg.PoseRest, r, buffer, length);
                    break;
                case Msg.Stats:
                    if (Role == Role.Host && peer.InWorldStream)
                    {
                        HostOnStats(peer, r);
                    }
                    break;
            }
        }

        /// <summary>
        /// Client: send our half-minute sync summary to the host, so one log file (the host's) shows both sides.
        /// Most sync problems are only visible in the friend's counters, and that log rarely gets sent along.
        /// </summary>
        public void SendStatsToHost(string text)
        {
            if (Role != Role.Client || string.IsNullOrEmpty(text))
            {
                return;
            }
            var w = mW.Begin(Msg.Stats);
            w.WriteStr(text); // capped at 1024 bytes by WriteStr
            SendToHost(mW.ToArray(), true);
        }

        /// <summary>Host: write a friend's summary into our log: cleaned, capped, and at most one line per 10 s per friend.</summary>
        private void HostOnStats(Peer peer, BinaryReader r)
        {
            float now = Time.unscaledTime;
            if (now < peer.NextStatsLine)
            {
                SyncStats.Add("statsLinesDropped");
                return;
            }
            peer.NextStatsLine = now + 10f;
            CoopPlugin.Log.LogInfo($"From {SyncRails.LogText(peer.Name, 40)} (player {peer.Index + 1}): {SyncRails.LogText(r.ReadStr(), 1000)}");
        }

        private void HostOnHello(Peer peer, BinaryReader r)
        {
            int protocol = r.ReadInt32();
            string build = r.ReadStr();
            string name = r.ReadStr();
            string modVersion = PeerVersion.TryRead(r);
            if (peer.Handshaken)
            {
                return;
            }
            string reject = null;
            if (protocol != CoopPlugin.ProtocolVersion)
            {
                reject = $"mod version mismatch (host protocol {CoopPlugin.ProtocolVersion}, yours {protocol}). Everyone needs the same mod version.";
            }
            else if (build != Application.version)
            {
                reject = $"game version mismatch (host {Application.version}, yours {build}). Update the game on both PCs.";
            }
            else if (Peers.Count + 1 >= CoopPlugin.MaxPlayers.Value)
            {
                reject = "the session is full.";
            }
            if (reject != null)
            {
                var wr = mW.Begin(Msg.Reject);
                wr.WriteStr(reject);
                byte[] data = mW.ToArray();
                Net.Send(peer.Id, data, data.Length, true);
                CoopPlugin.Log.LogWarning($"Rejected {name}: {reject}");
                return;
            }
            peer.Name = string.IsNullOrEmpty(name) ? Net.NameOf(peer.Id) : name;
            peer.ModVersion = modVersion;
            peer.Index = NextFreeIndex();
            peer.Handshaken = true;
            peer.LastHeard = Time.unscaledTime;
            Peers.Add(peer);
            mNames[peer.Index] = peer.Name;

            var w = mW.Begin(Msg.Welcome);
            w.Write(peer.Index);
            w.WriteStr(Net.MyName);
            w.WriteStr(CoopPlugin.Version);
            SendReliable(peer, mW.ToArray());
            BroadcastPeerList();
            Notify(peer.Name + " joined.");
            OnPeerVersion(peer);
        }

        private byte NextFreeIndex()
        {
            for (byte i = 1; i < 255; i++)
            {
                bool used = false;
                foreach (Peer p in Peers)
                {
                    if (p.Index == i)
                    {
                        used = true;
                        break;
                    }
                }
                if (!used)
                {
                    return i;
                }
            }
            return 254;
        }

        private void BroadcastPeerList()
        {
            if (Role != Role.Host)
            {
                return;
            }
            var w = mW.Begin(Msg.PeerList);
            w.Write((byte)(Peers.Count + 1));
            w.Write(Net.Me.m_SteamID);
            w.Write((byte)0);
            w.WriteStr(Net.MyName);
            foreach (Peer p in Peers)
            {
                w.Write(p.Id.m_SteamID);
                w.Write(p.Index);
                w.WriteStr(p.Name);
            }
            BroadcastAll(mW.ToArray(), true);
        }

        private void ClientOnWelcome(BinaryReader r)
        {
            MyIndex = r.ReadByte();
            string hostName = r.ReadStr();
            HostPeer.ModVersion = PeerVersion.TryRead(r);
            HostPeer.Handshaken = true;
            HostPeer.Name = hostName;
            mNames[0] = hostName;
            mNames[MyIndex] = Net.MyName;
            Notify("Connected to " + hostName + ".");
            OnPeerVersion(HostPeer);
            Ship.ClientOnConnected();
        }

        private void ClientOnPeerList(BinaryReader r)
        {
            int n = r.ReadByte();
            var present = new HashSet<byte>();
            mNames.Clear();
            for (int i = 0; i < n; i++)
            {
                r.ReadUInt64();
                byte idx = r.ReadByte();
                string name = r.ReadStr();
                mNames[idx] = name;
                present.Add(idx);
            }
            Players.RemoveAllExcept(present);
        }
    }
}
