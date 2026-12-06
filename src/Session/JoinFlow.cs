namespace ShipbreakerCoop
{
    // Joining a friend from the menus: when to load the bay, and when to go back. Engine-free.
    //
    // The decision this owns: a player who joined from the menu is taken into a bay ONCE, when the host
    // has a shift open, and is brought back to the menu when that session ends. It is armed only by a
    // join action taken at the menu; a player who joined any other way, or who walked back to the menu
    // by their own choice, is never moved. The owner (CoopManager) calls Tick every frame and carries
    // out the returned action through the bay loader; this class touches nothing itself.
    //
    // Rail contract: time may be any float (NaN and backwards time only delay things); every loop of
    // retries is counted and bounded (MaxLoadTries, MaxReturnTries).

    /// <summary>Where the local game is, as the bay loader reports it.</summary>
    internal enum GamePlace : byte
    {
        FrontEnd, // at the menus, nothing loading
        Busy,     // a level or the menus are being loaded or torn down
        Level     // in a level (bay or hab), nothing loading
    }

    internal enum JoinStep : byte
    {
        Idle,
        Waiting,   // armed: in (or entering) the lobby, waiting for the host's shift and for the menus to be ready
        Loading,   // the bay was asked for
        Aboard,    // in the bay this flow loaded
        Returning  // the session ended: going back to the menus
    }

    internal enum JoinAction : byte
    {
        None,
        LoadBay,
        ReturnToMenu,
        LeaveSession
    }

    internal sealed class JoinFlow
    {
        public const int MaxLoadTries = 3;
        public const int MaxReturnTries = 30;
        private const float kJoinGrace = 5f;       // how long a join may take to show up as a connection
        private const float kLoadRetryDelay = 2f;
        private const float kLoadBounceTime = 10f; // a load that is still at the menus after this did not happen
        private const float kReturnRetryDelay = 1f;

        public JoinStep Step { get; private set; }
        /// <summary>The bay could not be loaded after every try; cleared by the next Arm.</summary>
        public bool GaveUp { get; private set; }

        private bool mSeenConnected;
        private float mArmedAt;
        private float mNextTry;
        private float mLoadAskedAt;
        private int mLoadTries;
        private int mReturnTries;

        /// <summary>A join was started from the menus.</summary>
        public void Arm(float now)
        {
            Step = JoinStep.Waiting;
            GaveUp = false;
            mSeenConnected = false;
            mArmedAt = now;
            mNextTry = now;
            mLoadTries = 0;
            mReturnTries = 0;
        }

        public void Disarm()
        {
            Step = JoinStep.Idle;
        }

        /// <summary>The loader's answer to LoadBay: whether the load really started.</summary>
        public void LoadResult(bool started, float now)
        {
            if (Step == JoinStep.Loading && !started)
            {
                LoadFailed(now);
            }
        }

        public JoinAction Tick(bool connected, bool hostShiftOpen, GamePlace place, float now)
        {
            switch (Step)
            {
                case JoinStep.Waiting:
                    mSeenConnected |= connected;
                    if (!connected)
                    {
                        // Not(<=) so that a NaN clock keeps waiting instead of giving up at once.
                        if (mSeenConnected || !(now - mArmedAt <= kJoinGrace))
                        {
                            Step = JoinStep.Idle;
                        }
                        return JoinAction.None;
                    }
                    if (place == GamePlace.Level)
                    {
                        Step = JoinStep.Idle; // the player loaded a level by hand: the in-place join takes over
                        return JoinAction.None;
                    }
                    if (hostShiftOpen && place == GamePlace.FrontEnd && now >= mNextTry)
                    {
                        Step = JoinStep.Loading;
                        mLoadAskedAt = now;
                        mLoadTries++;
                        return JoinAction.LoadBay;
                    }
                    return JoinAction.None;

                case JoinStep.Loading:
                    if (!connected)
                    {
                        return BeginReturn(place, now);
                    }
                    if (place == GamePlace.Level)
                    {
                        Step = JoinStep.Aboard;
                    }
                    else if (place == GamePlace.FrontEnd && now - mLoadAskedAt > kLoadBounceTime)
                    {
                        LoadFailed(now);
                    }
                    return JoinAction.None;

                case JoinStep.Aboard:
                    if (!connected)
                    {
                        return BeginReturn(place, now);
                    }
                    if (place == GamePlace.FrontEnd)
                    {
                        Step = JoinStep.Idle; // the player quit to the menus: that is leaving
                        return JoinAction.LeaveSession;
                    }
                    return JoinAction.None;

                case JoinStep.Returning:
                    return ContinueReturn(place, now);

                default:
                    return JoinAction.None;
            }
        }

        private void LoadFailed(float now)
        {
            if (mLoadTries >= MaxLoadTries)
            {
                Step = JoinStep.Idle;
                GaveUp = true;
                return;
            }
            Step = JoinStep.Waiting;
            mNextTry = now + kLoadRetryDelay;
        }

        private JoinAction BeginReturn(GamePlace place, float now)
        {
            Step = JoinStep.Returning;
            mReturnTries = 0;
            mNextTry = now;
            return ContinueReturn(place, now);
        }

        private JoinAction ContinueReturn(GamePlace place, float now)
        {
            if (place == GamePlace.FrontEnd)
            {
                Step = JoinStep.Idle;
                return JoinAction.None;
            }
            if (place != GamePlace.Level || now < mNextTry)
            {
                return JoinAction.None; // mid-load or mid-teardown: the game drops requests now, so wait
            }
            if (mReturnTries >= MaxReturnTries)
            {
                Step = JoinStep.Idle; // leave the player where they are rather than ask for ever
                return JoinAction.None;
            }
            mReturnTries++;
            mNextTry = now + kReturnRetryDelay;
            return JoinAction.ReturnToMenu;
        }
    }
}
