using System;
using System.Collections.Generic;
using BBI;
using BBI.Unity.Game;
using HarmonyLib;
using UnityEngine;
using UnityEngine.ResourceManagement.AsyncOperations;
using UnityEngine.SceneManagement;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The one door to the game's scene loader. It can take a player from the menus into an empty Free Play
    /// bay (the host's ship is put there by the ship transfer) and back to the menus, and says where the game is.
    ///
    /// Contract: both requests are attempts. The game drops a load without a word while another one runs, so
    /// each returns whether the loader really started, and the caller (JoinFlow) owns retrying. A bay this class
    /// loaded is carried past the "press any key" screen, because a session that ends there must be able to go
    /// back. Nothing here touches a save: Free Play uses the game's own throwaway profile, the way its menu does.
    /// </summary>
    internal sealed class BayLoader
    {
        private const string kFrontEndScene = "master_frontend";
        private const float kAdvanceDelay = 0.5f; // let the loading screen settle before leaving it, as a key press would

        private LevelAsset mLevel;
        private bool mQueryRunning;
        private AsyncOperationHandle<IList<LevelAsset>> mQuery; // kept for the whole run, so the level stays loaded
        private bool mOwnLoad;
        private float mCompleteSince = -1f;
        private bool mWarned;

        public GamePlace Place
        {
            get
            {
                SceneLoader loader = SceneLoader.Instance;
                if (loader == null || loader.IsExecutingTearDownAndLoad || loader.SceneLoadIsInProgress)
                {
                    return GamePlace.Busy;
                }
                GameSession.GameState state = GameSession.CurrentGameState;
                if (state == GameSession.GameState.LoadingInProgress || state == GameSession.GameState.LoadingComplete)
                {
                    return GamePlace.Busy;
                }
                SceneLoader.SceneType last = loader.LastLoadedSceneType;
                if (last == SceneLoader.SceneType.None || last == SceneLoader.SceneType.Splash)
                {
                    return GamePlace.Busy; // the game is still starting: neither the menus nor a level yet
                }
                if (last != SceneLoader.SceneType.FrontEnd)
                {
                    return GamePlace.Level;
                }
                return state == GameSession.GameState.None && SceneManager.GetSceneByName(kFrontEndScene).isLoaded ? GamePlace.FrontEnd : GamePlace.Busy;
            }
        }

        /// <summary>Looks up a Free Play level ahead of time (only possible at the menus). Safe to call often.</summary>
        public void Prepare()
        {
            if (mLevel != null || mQueryRunning || Place != GamePlace.FrontEnd)
            {
                return; // known, on its way, or not at the menus (yet): the level list only exists there
            }
            try
            {
                foreach (LevelSelectController c in Resources.FindObjectsOfTypeAll<LevelSelectController>())
                {
                    var list = AccessTools.Field(typeof(LevelSelectController), "m_LevelList")?.GetValue(c) as LevelListAsset;
                    if (list == null || list.LabelQuery == null)
                    {
                        continue;
                    }
                    mQuery = list.LabelQuery.LoadAssetsAsync((LevelAsset level) => { }, true, "Release");
                    mQueryRunning = true;
                    mQuery.Completed += OnLevels;
                    return;
                }
                WarnOnce("the game's Free Play level list was not found");
            }
            catch (Exception ex)
            {
                mQueryRunning = false;
                WarnOnce("looking up the Free Play levels failed: " + ex.Message);
            }
        }

        private void OnLevels(AsyncOperationHandle<IList<LevelAsset>> op)
        {
            mQueryRunning = false;
            if (op.Status != AsyncOperationStatus.Succeeded || op.Result == null)
            {
                WarnOnce("the Free Play level lookup did not succeed (" + op.Status + ")");
                return;
            }
            foreach (LevelAsset level in op.Result)
            {
                if (level == null)
                {
                    continue;
                }
                LevelAsset.LevelData d = level.Data;
                if (d.SessionType == GameSession.SessionType.FreeMode && d.IsUnlocked && !d.IsDeveloperLevel && (mLevel == null || d.SortOrder < mLevel.Data.SortOrder))
                {
                    mLevel = level;
                }
            }
            if (mLevel == null)
            {
                WarnOnce("no unlocked Free Play level among " + op.Result.Count);
            }
        }

        /// <summary>From the menus into an empty Free Play bay. False when the loader did not start.</summary>
        public bool TryLoadBay()
        {
            try
            {
                Prepare();
                if (mLevel == null || Place != GamePlace.FrontEnd)
                {
                    return false;
                }
                SceneLoader.Instance.TearDownAndLoadLevelWithShipPreviewAsync(mLevel.Data, null);
                mOwnLoad = SceneLoader.Instance.IsExecutingTearDownAndLoad;
                mCompleteSince = -1f;
                CoopPlugin.Log.LogInfo("Menu join: loading an empty Free Play bay (" + mLevel.name + "), started=" + mOwnLoad);
                return mOwnLoad;
            }
            catch (Exception ex)
            {
                CoopPlugin.Log.LogError("Menu join: the bay load threw: " + ex);
                return false;
            }
        }

        /// <summary>From a level back to the menus. False when the loader did not start.</summary>
        public bool TryReturnToMenu()
        {
            try
            {
                if (Place != GamePlace.Level)
                {
                    return false;
                }
                SceneLoader.Instance.TearDownAndLoadFrontEndAsync();
                bool started = SceneLoader.Instance.IsExecutingTearDownAndLoad;
                CoopPlugin.Log.LogInfo("Menu join: returning to the menus, started=" + started);
                return started;
            }
            catch (Exception ex)
            {
                CoopPlugin.Log.LogError("Menu join: the return to the menus threw: " + ex);
                return false;
            }
        }

        /// <summary>Carries a bay this class loaded past the loading screen's "press any key".</summary>
        public void Tick()
        {
            if (!mOwnLoad)
            {
                return;
            }
            SceneLoader loader = SceneLoader.Instance;
            if (loader == null || !loader.IsExecutingTearDownAndLoad)
            {
                mOwnLoad = false;
                return;
            }
            if (GameSession.CurrentGameState != GameSession.GameState.LoadingComplete)
            {
                mCompleteSince = -1f;
                return;
            }
            float now = Time.unscaledTime;
            if (mCompleteSince < 0f)
            {
                mCompleteSince = now;
            }
            if (now - mCompleteSince < kAdvanceDelay)
            {
                return;
            }
            mOwnLoad = false;
            try
            {
                // What the loading screen itself does on a key press.
                Main.EventSystem.Post(GameStateChangedEvent.GetEvent(GameSession.GameState.Gameplay));
                SplashScreenController splash = UnityEngine.Object.FindObjectOfType<SplashScreenController>();
                var done = splash != null ? AccessTools.Field(typeof(SplashScreenController), "m_GoToSplashFinished")?.GetValue(splash) as DoozyEventSender : null;
                if (done != null)
                {
                    done.SendEvent();
                }
                else
                {
                    WarnOnce("the loading screen's own 'finished' signal was not found; the screen may need a key press");
                }
            }
            catch (Exception ex)
            {
                CoopPlugin.Log.LogError("Menu join: leaving the loading screen threw: " + ex);
            }
        }

        private void WarnOnce(string what)
        {
            if (!mWarned)
            {
                mWarned = true;
                CoopPlugin.Log.LogWarning("Menu join: " + what + ". Joining still works by starting Free Play yourself.");
            }
        }
    }
}
