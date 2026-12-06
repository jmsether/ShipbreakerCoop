using System;
using System.Collections.Generic;
using BBI.Unity.Game;
using Steamworks;
using UnityEngine;

namespace ShipbreakerCoop
{
    /// <summary>
    /// Steam lobby + classic Steam P2P transport. Steam relays traffic, so nobody needs to open ports.
    /// Callbacks are dispatched by the game's own SteamManager (it calls SteamAPI.RunCallbacks every frame).
    /// </summary>
    internal sealed class SteamNet : IFriendSource
    {
        private const string kLobbyKey = "sbcoop";

        public bool Initialized { get; private set; }
        // Which lobby is wanted: Steam answers create and join requests later, and an answer to a request that
        // was cancelled or replaced in the meantime must not take effect (see LobbyIntent).
        private readonly LobbyIntent mIntent = new LobbyIntent();
        public CSteamID LobbyId => new CSteamID(mIntent.Held);
        public CSteamID LobbyOwner => LobbyId.IsValid() ? SteamMatchmaking.GetLobbyOwner(LobbyId) : CSteamID.Nil;
        public CSteamID Me => Initialized ? SteamUser.GetSteamID() : CSteamID.Nil;
        public string MyName => Initialized ? SteamFriends.GetPersonaName() : "Player";

        public event Action<bool, string> LobbyCreated;
        public event Action<CSteamID> LobbyEntered;
        public event Action<CSteamID> MemberLeft;
        public event Action<CSteamID, byte[], int, int> PacketReceived;

        /// <summary>Who we accept P2P sessions from. Set by CoopManager.</summary>
        public Func<CSteamID, bool> AcceptSessionFrom;

        private Callback<LobbyEnter_t> mLobbyEnter;
        private Callback<GameLobbyJoinRequested_t> mJoinRequested;
        private Callback<GameRichPresenceJoinRequested_t> mRichPresenceJoin;
        private Callback<LobbyChatUpdate_t> mChatUpdate;
        private Callback<P2PSessionRequest_t> mSessionRequest;
        private Callback<P2PSessionConnectFail_t> mSessionFail;
        private CallResult<LobbyCreated_t> mLobbyCreatedResult;

        private byte[] mRecvBuffer = new byte[64 * 1024];
        private bool mCheckedCommandLine;
        private float mNextInitCheck;
        private static System.Reflection.FieldInfo sInstanceField;

        public void TryInit()
        {
            if (Initialized)
            {
                return;
            }
            if (Time.unscaledTime < mNextInitCheck)
            {
                return;
            }
            mNextInitCheck = Time.unscaledTime + 1f;
            bool steamReady;
            try
            {
                // Don't be the one to create the game's SteamManager; wait until the game has done it.
                if (sInstanceField == null)
                {
                    sInstanceField = HarmonyLib.AccessTools.Field(typeof(SteamManager), "s_instance");
                }
                bool exists = sInstanceField == null || sInstanceField.GetValue(null) != null;
                steamReady = (exists || Time.unscaledTime > 60f) && SteamManager.Initialized;
            }
            catch (Exception)
            {
                steamReady = false;
            }
            if (!steamReady)
            {
                return;
            }
            mLobbyEnter = Callback<LobbyEnter_t>.Create(OnLobbyEnter);
            mJoinRequested = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
            mRichPresenceJoin = Callback<GameRichPresenceJoinRequested_t>.Create(OnRichPresenceJoin);
            mChatUpdate = Callback<LobbyChatUpdate_t>.Create(OnChatUpdate);
            mSessionRequest = Callback<P2PSessionRequest_t>.Create(OnSessionRequest);
            mSessionFail = Callback<P2PSessionConnectFail_t>.Create(OnSessionFail);
            mLobbyCreatedResult = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            SteamNetworking.AllowP2PPacketRelay(true);
            Initialized = true;
            CoopPlugin.Log.LogInfo($"Steam ready. You are {MyName} ({Me.m_SteamID}).");
        }

        /// <summary>When Steam launches the game from a "Join Game" click, the lobby id is on the command line.</summary>
        public CSteamID TakeCommandLineLobby()
        {
            if (mCheckedCommandLine)
            {
                return CSteamID.Nil;
            }
            mCheckedCommandLine = true;
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (args[i] == "+connect_lobby" && ulong.TryParse(args[i + 1], out ulong id))
                {
                    return new CSteamID(id);
                }
            }
            return CSteamID.Nil;
        }

        public void CreateLobby(int maxMembers)
        {
            if (!Initialized)
            {
                LobbyCreated?.Invoke(false, "Steam is not running.");
                return;
            }
            LeaveLobby();
            mIntent.AskCreate();
            SteamAPICall_t call = SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, maxMembers);
            mLobbyCreatedResult.Set(call);
        }

        public void JoinLobby(CSteamID lobby)
        {
            if (!Initialized || !lobby.IsValid())
            {
                return;
            }
            if (LobbyId == lobby)
            {
                return;
            }
            LeaveLobby();
            mIntent.AskJoin(lobby.m_SteamID);
            CoopPlugin.Log.LogInfo($"Joining lobby {lobby.m_SteamID}...");
            SteamMatchmaking.JoinLobby(lobby);
        }

        public void LeaveLobby()
        {
            if (!Initialized)
            {
                return;
            }
            if (LobbyId.IsValid())
            {
                SteamMatchmaking.LeaveLobby(LobbyId);
                CoopPlugin.Log.LogInfo("Left lobby.");
            }
            mIntent.Drop(); // also forgets a create or join that Steam has not answered yet
            try
            {
                SteamFriends.ClearRichPresence();
            }
            catch (Exception)
            {
            }
        }

        public void OpenInviteDialog()
        {
            if (Initialized && LobbyId.IsValid())
            {
                SteamFriends.ActivateGameOverlayInviteDialog(LobbyId);
            }
        }

        public List<CSteamID> GetLobbyMembers()
        {
            var list = new List<CSteamID>();
            if (!Initialized || !LobbyId.IsValid())
            {
                return list;
            }
            int n = SteamMatchmaking.GetNumLobbyMembers(LobbyId);
            for (int i = 0; i < n; i++)
            {
                list.Add(SteamMatchmaking.GetLobbyMemberByIndex(LobbyId, i));
            }
            return list;
        }

        public bool IsLobbyMember(CSteamID id)
        {
            foreach (CSteamID m in GetLobbyMembers())
            {
                if (m == id)
                {
                    return true;
                }
            }
            return false;
        }

        public string NameOf(CSteamID id)
        {
            if (!Initialized)
            {
                return "?";
            }
            return id == Me ? MyName : SteamFriends.GetFriendPersonaName(id);
        }

        // ---- what the menus show about the lobby. Steam's lobby data, never part of the mod's own messages. ----

        public uint AppId => Initialized ? SteamUtils.GetAppID().m_AppId : 0;
        public int MemberLimit => Initialized && LobbyId.IsValid() ? SteamMatchmaking.GetLobbyMemberLimit(LobbyId) : 0;

        /// <summary>Sets a value on our lobby. Only the lobby's owner may; anyone else's call does nothing.</summary>
        public void SetLobbyData(string key, string value)
        {
            if (Initialized && LobbyId.IsValid() && LobbyOwner == Me)
            {
                SteamMatchmaking.SetLobbyData(LobbyId, key, value ?? string.Empty);
            }
        }

        public string GetLobbyData(string key)
        {
            return Initialized && LobbyId.IsValid() ? SteamMatchmaking.GetLobbyData(LobbyId, key) ?? string.Empty : string.Empty;
        }

        /// <summary>Sets a value about ourselves that every lobby member can read.</summary>
        public void SetMemberData(string key, string value)
        {
            if (Initialized && LobbyId.IsValid())
            {
                SteamMatchmaking.SetLobbyMemberData(LobbyId, key, value ?? string.Empty);
            }
        }

        public string GetMemberData(CSteamID member, string key)
        {
            return Initialized && LobbyId.IsValid() ? SteamMatchmaking.GetLobbyMemberData(LobbyId, member, key) ?? string.Empty : string.Empty;
        }

        // ---- IFriendSource: which friends are in a lobby of this game. Reads Steam's local cache only. ----

        int IFriendSource.Count => Initialized ? SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate) : 0;

        FriendPresence IFriendSource.Get(int index)
        {
            CSteamID id = SteamFriends.GetFriendByIndex(index, EFriendFlags.k_EFriendFlagImmediate);
            var p = new FriendPresence { Id = id.m_SteamID };
            if (SteamFriends.GetFriendGamePlayed(id, out FriendGameInfo_t game))
            {
                p.AppId = game.m_gameID.AppID().m_AppId;
                p.Lobby = game.m_steamIDLobby.IsValid() ? game.m_steamIDLobby.m_SteamID : 0;
                p.Name = SteamFriends.GetFriendPersonaName(id);
                p.Connect = SteamFriends.GetFriendRichPresence(id, "connect");
            }
            return p;
        }

        string IFriendSource.LobbyData(ulong lobby, string key)
        {
            return SteamMatchmaking.GetLobbyData(new CSteamID(lobby), key) ?? string.Empty;
        }

        void IFriendSource.RequestLobbyData(ulong lobby)
        {
            SteamMatchmaking.RequestLobbyData(new CSteamID(lobby));
        }

        int IFriendSource.LobbyMemberCount(ulong lobby)
        {
            return SteamMatchmaking.GetNumLobbyMembers(new CSteamID(lobby));
        }

        public bool Send(CSteamID to, byte[] data, int length, bool reliable)
        {
            if (!Initialized)
            {
                return false;
            }
            EP2PSend type = reliable ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliableNoDelay;
            bool sent = SteamNetworking.SendP2PPacket(to, data, (uint)length, type, reliable ? Channels.Reliable : Channels.Unreliable);
            if (length > 0)
            {
                NetStats.Count(sent ? NetStats.Sent : NetStats.Refused, data[0], length);
            }
            return sent;
        }

        /// <summary>For the stats log: whether Steam relays traffic to this peer and how much Steam still has to send.</summary>
        public string DescribeSession(CSteamID with)
        {
            if (!Initialized || !SteamNetworking.GetP2PSessionState(with, out P2PSessionState_t state))
            {
                return "no session";
            }
            return (state.m_bUsingRelay != 0 ? "relayed" : "direct")
                + ", Steam queue " + state.m_nBytesQueuedForSend + " B in " + state.m_nPacketsQueuedForSend + " packets"
                + (state.m_eP2PSessionError != 0 ? ", error " + state.m_eP2PSessionError : string.Empty);
        }

        public void CloseSession(CSteamID with)
        {
            if (Initialized)
            {
                SteamNetworking.CloseP2PSessionWithUser(with);
            }
        }

        public void Poll()
        {
            if (!Initialized)
            {
                return;
            }
            PollChannel(Channels.Reliable);
            PollChannel(Channels.Unreliable);
        }

        private void PollChannel(int channel)
        {
            int guard = 0;
            while (guard++ < 4096 && SteamNetworking.IsP2PPacketAvailable(out uint size, channel))
            {
                if (size > mRecvBuffer.Length)
                {
                    mRecvBuffer = new byte[Math.Max((int)size, mRecvBuffer.Length * 2)];
                }
                if (!SteamNetworking.ReadP2PPacket(mRecvBuffer, (uint)mRecvBuffer.Length, out uint read, out CSteamID from, channel))
                {
                    break;
                }
                if (read == 0)
                {
                    continue;
                }
                NetStats.Count(NetStats.Received, mRecvBuffer[0], (int)read);
                try
                {
                    PacketReceived?.Invoke(from, mRecvBuffer, (int)read, channel);
                }
                catch (Exception ex)
                {
                    CoopPlugin.Log.LogError($"Error handling packet {(Msg)mRecvBuffer[0]} from {from.m_SteamID}: {ex}");
                }
            }
        }

        private void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
        {
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                CoopPlugin.Log.LogError($"Lobby creation failed: {result.m_eResult} (ioFailure={ioFailure})");
                if (mIntent.CreateFailed())
                {
                    LobbyCreated?.Invoke(false, "Steam could not create a lobby (" + result.m_eResult + ").");
                }
                return;
            }
            if (!mIntent.Created(result.m_ulSteamIDLobby))
            {
                SteamMatchmaking.LeaveLobby(new CSteamID(result.m_ulSteamIDLobby));
                CoopPlugin.Log.LogInfo("Left a lobby that Steam created after hosting was cancelled.");
                return;
            }
            SteamMatchmaking.SetLobbyData(LobbyId, kLobbyKey, CoopPlugin.ProtocolVersion.ToString());
            SteamMatchmaking.SetLobbyData(LobbyId, "host", MyName);
            SetRichPresence();
            CoopPlugin.Log.LogInfo($"Lobby created: {LobbyId.m_SteamID}");
            LobbyCreated?.Invoke(true, null);
        }

        private void SetRichPresence()
        {
            try
            {
                SteamFriends.SetRichPresence("connect", "+connect_lobby " + LobbyId.m_SteamID);
                SteamFriends.SetRichPresence("status", "Shipbreaker co-op");
            }
            catch (Exception)
            {
            }
        }

        private void OnLobbyEnter(LobbyEnter_t ev)
        {
            var entered = new CSteamID(ev.m_ulSteamIDLobby);
            CoopManager mgr = CoopManager.Instance;
            // 1 == k_EChatRoomEnterResponseSuccess
            if (ev.m_EChatRoomEnterResponse != 1)
            {
                CoopPlugin.Log.LogWarning($"Could not enter lobby {ev.m_ulSteamIDLobby} (response {ev.m_EChatRoomEnterResponse}).");
                if (mIntent.EnterFailed(ev.m_ulSteamIDLobby) && mgr != null && mgr.IsClient && mgr.HostPeer == null)
                {
                    mgr.Notify("Could not join that lobby. It may be full or closed.");
                    mgr.Leave("Lobby enter failed");
                }
                return;
            }
            if (!mIntent.Entered(ev.m_ulSteamIDLobby, SteamMatchmaking.GetLobbyOwner(entered) == Me))
            {
                // A join that finished after it was cancelled, or after we chose to host or to join someone else:
                // leave it, and keep what is wanted now.
                SteamMatchmaking.LeaveLobby(entered);
                CoopPlugin.Log.LogInfo("Left a lobby whose join finished after it was no longer wanted.");
                return;
            }
            SetRichPresence();
            CoopPlugin.Log.LogInfo($"Entered lobby {LobbyId.m_SteamID}, owner {LobbyOwner.m_SteamID}");
            LobbyEntered?.Invoke(LobbyId);
        }

        private void OnJoinRequested(GameLobbyJoinRequested_t ev)
        {
            CoopPlugin.Log.LogInfo($"Steam join request for lobby {ev.m_steamIDLobby.m_SteamID} (from {ev.m_steamIDFriend.m_SteamID})");
            CoopManager.Instance?.RequestJoin(ev.m_steamIDLobby);
        }

        private void OnRichPresenceJoin(GameRichPresenceJoinRequested_t ev)
        {
            string connect = ev.m_rgchConnect ?? string.Empty;
            const string prefix = "+connect_lobby ";
            int idx = connect.IndexOf(prefix, StringComparison.Ordinal);
            if (idx >= 0 && ulong.TryParse(connect.Substring(idx + prefix.Length).Trim(), out ulong id))
            {
                CoopManager.Instance?.RequestJoin(new CSteamID(id));
            }
        }

        private void OnChatUpdate(LobbyChatUpdate_t ev)
        {
            if (ev.m_ulSteamIDLobby != LobbyId.m_SteamID)
            {
                return;
            }
            // 0x2 left, 0x4 disconnected, 0x8 kicked, 0x10 banned
            const uint leftMask = 0x2 | 0x4 | 0x8 | 0x10;
            if ((ev.m_rgfChatMemberStateChange & leftMask) != 0)
            {
                MemberLeft?.Invoke(new CSteamID(ev.m_ulSteamIDUserChanged));
            }
        }

        private void OnSessionRequest(P2PSessionRequest_t ev)
        {
            bool accept = AcceptSessionFrom != null && AcceptSessionFrom(ev.m_steamIDRemote);
            CoopPlugin.Verbose($"P2P session request from {ev.m_steamIDRemote.m_SteamID}: {(accept ? "accepted" : "ignored")}");
            if (accept)
            {
                SteamNetworking.AcceptP2PSessionWithUser(ev.m_steamIDRemote);
            }
        }

        private void OnSessionFail(P2PSessionConnectFail_t ev)
        {
            CoopPlugin.Log.LogWarning($"P2P connection to {ev.m_steamIDRemote.m_SteamID} failed (error {ev.m_eP2PSessionError}).");
            CoopManager.Instance?.OnPeerConnectionFailed(ev.m_steamIDRemote);
        }
    }
}
