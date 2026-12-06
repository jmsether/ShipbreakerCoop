namespace ShipbreakerCoop
{
    // Which Steam lobby this player wants to be in. Engine-free; SteamNet owns one and asks it about
    // every answer Steam gives.
    //
    // The decision this owns: Steam answers a create or join request some time later, and by then the
    // player may have cancelled it, or asked for something else. An answer is kept only if it is the
    // answer to what was asked for last; any other lobby is to be left at once by the caller, without
    // telling the session. So a cancelled join can never bring its session back, and the failure of a
    // request that was dropped is nobody's failure.
    //
    // Rail contract: lobby id 0 is "no lobby" and is never asked for, kept or reported.
    internal sealed class LobbyIntent
    {
        /// <summary>The lobby this player is in; 0 when none.</summary>
        public ulong Held { get; private set; }

        private ulong mJoining; // asked to join, no answer yet
        private bool mCreating; // asked Steam for a lobby of our own, no answer yet

        /// <summary>A lobby of our own was asked for. Replaces whatever was held or asked for before.</summary>
        public void AskCreate()
        {
            Drop();
            mCreating = true;
        }

        /// <summary>A join was asked for. Replaces whatever was held or asked for before.</summary>
        public void AskJoin(ulong lobby)
        {
            Drop();
            mJoining = lobby;
        }

        /// <summary>The player wants no lobby: whatever was held or asked for is dropped.</summary>
        public void Drop()
        {
            Held = 0;
            mJoining = 0;
            mCreating = false;
        }

        /// <summary>Steam made the lobby. True: it is ours now. False: nobody wants it any more.</summary>
        public bool Created(ulong lobby)
        {
            if (lobby == 0 || !mCreating)
            {
                return false;
            }
            mCreating = false;
            Held = lobby;
            return true;
        }

        /// <summary>Steam could not make a lobby. True when that request was still wanted.</summary>
        public bool CreateFailed()
        {
            bool wanted = mCreating;
            mCreating = false;
            return wanted;
        }

        /// <summary>Steam let this player into a lobby. True: we are in it now. False: nobody wants it any more.</summary>
        public bool Entered(ulong lobby, bool ownedByMe)
        {
            if (lobby == 0)
            {
                return false;
            }
            if (lobby == Held)
            {
                return true;
            }
            if (lobby == mJoining)
            {
                mJoining = 0;
                Held = lobby;
                return true;
            }
            if (mCreating && ownedByMe)
            {
                Held = lobby; // our new lobby: its "entered" may come before its "created", which still follows
                return true;
            }
            return false;
        }

        /// <summary>Steam did not let this player in. True when that join was still wanted.</summary>
        public bool EnterFailed(ulong lobby)
        {
            if (lobby == 0 || lobby != mJoining)
            {
                return false;
            }
            mJoining = 0;
            return true;
        }
    }
}
