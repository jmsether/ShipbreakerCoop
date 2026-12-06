using System;
using BBI.Unity.Game;
using Doozy.Engine.UI;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The mod's place in the game's own menus: a "Join friend" entry on the profile screen and the main menu, a
    /// "Co-op" entry in the pause menu (both open the co-op dialog), and the line in the top-left corner that says
    /// the mod is loaded and how it is doing.
    ///
    /// Contract: the game's menus are looked for twice a second; a screen that was found is then watched every
    /// frame, and its entry is added in the first frame the screen is switched on (a copy made under a switched-off
    /// screen would never be woken up, and the entry must not pop in late). Scene changes destroy entries along
    /// with their screen; they are added again the same way. Each entry is built at most until it fails once: a
    /// screen the mod does not understand is left exactly as the game made it, with one line in the log.
    /// The co-op window (F7) and Steam invites do not depend on any of this.
    /// </summary>
    internal sealed class NativeMenus
    {
        private const float kPollInterval = 0.5f;
        private const string kVersionNote = "Mod versions differ - details in the co-op window";
        private const string kRestartNote = "A mod update was installed - restart the game to use it";
        private const string kSignFont = "Electrolize-Regular SDF";
        private const int kFontLooks = 40;
        private const int kDetailCap = 96;

        private sealed class Entry
        {
            public string Name;
            public string Label;
            public Func<Entry, bool> Locate; // fills Template, Parent and Index when the screen exists
            public GameObject Template;
            public Transform Parent;
            public int Index;
            public GameObject Clone;
            public bool Broken;
            public RectTransform Spacer; // a gap in a full button column that gives up the room the entry takes
            public float SpacerFull;
        }

        private readonly CoopManager mMgr;
        private readonly Entry[] mEntries;
        private readonly Entry mPauseEntry;
        private float mNextPoll;
        private Canvas mSignCanvas;
        private TextMeshProUGUI mSign;
        private string mSignText;
        private int mFontLooks;
        private bool mSignBroken;

        public CoopDialog Dialog { get; }

        public NativeMenus(CoopManager mgr)
        {
            mMgr = mgr;
            Dialog = new CoopDialog(mgr);
            mPauseEntry = new Entry { Name = "CoopPause", Label = "CO-OP", Locate = LocatePause };
            mEntries = new[]
            {
                new Entry { Name = "CoopJoinProfile", Label = "JOIN FRIEND", Locate = LocateProfileScreen },
                new Entry { Name = "CoopJoinMain", Label = "JOIN FRIEND", Locate = LocateMainMenu },
                mPauseEntry
            };
        }

        public void Tick()
        {
            float now = Time.unscaledTime;
            bool poll = now >= mNextPoll;
            if (poll)
            {
                mNextPoll = now + kPollInterval;
            }
            foreach (Entry e in mEntries)
            {
                Ensure(e, poll);
            }
            if (poll)
            {
                TryRefreshSign();
            }
            // The pause menu greys out its buttons while one of its sub-screens is open; ours follows the one it copies.
            if (mPauseEntry.Clone != null && mPauseEntry.Template != null && !Dialog.IsOpen)
            {
                Button own = mPauseEntry.Clone.GetComponent<Button>();
                Button theirs = mPauseEntry.Template.GetComponent<Button>();
                if (own != null && theirs != null && own.interactable != theirs.interactable)
                {
                    own.interactable = theirs.interactable;
                }
            }
            Dialog.Tick();
        }

        private void Ensure(Entry e, bool look)
        {
            if (e.Broken || e.Clone != null)
            {
                return;
            }
            try
            {
                if ((e.Template == null || e.Parent == null) && (!look || !e.Locate(e) || e.Template == null || e.Parent == null))
                {
                    return; // the screen does not exist (yet, or any more)
                }
                if (!e.Parent.gameObject.activeInHierarchy)
                {
                    return; // found but switched off: wait for it
                }
                GameObject template = e.Template;
                e.Clone = NativeUi.CloneButton(template, e.Parent, e.Name, e.Label, () => Dialog.Open(template));
                e.Clone.transform.SetSiblingIndex(Mathf.Clamp(e.Index, 0, e.Parent.childCount - 1));
                MakeRoom(e);
                CoopPlugin.Log.LogInfo("Menu entry added: " + e.Label + " (" + e.Name + ").");
            }
            catch (Exception ex)
            {
                e.Broken = true;
                if (e.Clone != null)
                {
                    UnityEngine.Object.Destroy(e.Clone);
                    e.Clone = null;
                }
                CoopPlugin.Log.LogWarning("Menu entry " + e.Name + " could not be added; that menu is left as it is. The co-op window (" + CoopPlugin.MenuKey.Value + ") still works. " + ex.Message);
            }
        }

        /// <summary>The profile screen's column is exactly full: its gap shrinks by one row, so nothing else moves.</summary>
        private static void MakeRoom(Entry e)
        {
            Transform gap = e.Parent.Find("Spacer");
            var spacer = gap as RectTransform;
            VerticalLayoutGroup column = e.Parent.GetComponent<VerticalLayoutGroup>();
            if (spacer == null || column == null || gap.GetComponent<Button>() != null)
            {
                return;
            }
            if (e.Spacer != spacer)
            {
                e.Spacer = spacer;
                e.SpacerFull = spacer.sizeDelta.y;
            }
            float row = ((RectTransform)e.Clone.transform).rect.height + column.spacing;
            spacer.sizeDelta = new Vector2(spacer.sizeDelta.x, Mathf.Max(0f, e.SpacerFull - row));
        }

        private static T Field<T>(object owner, string name) where T : class
        {
            return AccessTools.Field(owner.GetType(), name)?.GetValue(owner) as T;
        }

        /// <summary>The first screen after start: the profile list. The entry goes above its Quit button.</summary>
        private static bool LocateProfileScreen(Entry e)
        {
            FrontEndAutoNavigator nav = FrontEndAutoNavigator.Instance;
            if (nav == null)
            {
                return false;
            }
            FrontEndProfileUIController profiles = UnityEngine.Object.FindObjectOfType<FrontEndProfileUIController>();
            MainMenuButton past = profiles != null ? Field<MainMenuButton>(profiles, "m_PastProfilesButton") : null;
            if (past == null)
            {
                return false;
            }
            e.Parent = past.transform.parent;
            Transform quit = e.Parent.Find("Quit Button");
            bool quitIsButton = quit != null && quit.GetComponent<UIButton>() != null;
            e.Template = quitIsButton ? quit.gameObject : past.gameObject;
            e.Index = quitIsButton ? quit.GetSiblingIndex() : past.transform.GetSiblingIndex() + 1;
            return true;
        }

        /// <summary>The main menu: below Free Play.</summary>
        private static bool LocateMainMenu(Entry e)
        {
            FrontEndAutoNavigator nav = FrontEndAutoNavigator.Instance;
            Button freePlay = nav != null ? Field<Button>(nav, "m_freePlayButton") : null;
            if (freePlay == null)
            {
                return false;
            }
            e.Template = freePlay.gameObject;
            e.Parent = freePlay.transform.parent;
            e.Index = freePlay.transform.GetSiblingIndex() + 1;
            return true;
        }

        /// <summary>The pause menu: below Options.</summary>
        private static bool LocatePause(Entry e)
        {
            PauseMenuController pause = PauseMenuController.Instance;
            GameObject container = pause != null ? Field<GameObject>(pause, "m_ButtonContainer") : null;
            if (container == null)
            {
                return false;
            }
            foreach (UIButton b in container.GetComponentsInChildren<UIButton>(true))
            {
                if (b.ButtonName == "Options")
                {
                    e.Template = b.gameObject;
                    e.Parent = b.transform.parent;
                    e.Index = b.transform.GetSiblingIndex() + 1;
                    return true;
                }
            }
            return false;
        }

        // ------------------------------------------------------------------ the top-left line

        /// <summary>A sign that cannot be drawn is given up once, with one line in the log; nothing else depends on it.</summary>
        private void TryRefreshSign()
        {
            if (mSignBroken)
            {
                return;
            }
            try
            {
                RefreshSign();
            }
            catch (Exception ex)
            {
                mSignBroken = true;
                if (mSignCanvas != null)
                {
                    UnityEngine.Object.Destroy(mSignCanvas.gameObject);
                }
                CoopPlugin.Log.LogWarning("The corner sign could not be drawn and is switched off for this run: " + ex.Message);
            }
        }

        private void RefreshSign()
        {
            if (!CoopPlugin.ShowHud.Value)
            {
                if (mSignCanvas != null && mSignCanvas.enabled)
                {
                    mSignCanvas.enabled = false;
                }
                return;
            }
            if (mSign == null)
            {
                mSignCanvas = NativeUi.OverlayCanvas("ShipbreakerCoop Sign", 14000, false);
                mSign = NativeUi.Text(mSignCanvas.transform, "Sign", null, 20f, NativeUi.White);
                mSign.enableWordWrapping = false;
                RectTransform rt = mSign.rectTransform;
                rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0f, 1f);
                rt.anchoredPosition = new Vector2(18f, -12f);
                rt.sizeDelta = new Vector2(1200f, 120f);
                mSignText = null;
            }
            mSignCanvas.enabled = true;
            if (mFontLooks < kFontLooks && (mSign.font == null || mSign.font.name != kSignFont))
            {
                // The game's HUD font, once the game has loaded it; TextMesh Pro's built-in font until then.
                mFontLooks++;
                foreach (TMP_FontAsset font in Resources.FindObjectsOfTypeAll<TMP_FontAsset>())
                {
                    if (font != null && font.name == kSignFont)
                    {
                        mSign.font = font;
                        break;
                    }
                }
            }
            string text = SignText();
            if (text != mSignText)
            {
                mSignText = text;
                mSign.text = text;
            }
        }

        private string SignText()
        {
            Func<char, bool> drawable = NativeUi.Drawable(mSign.font);
            LobbyView view = mMgr.Lobby(drawable);
            bool established = view.Phase == LobbyPhase.Hosting || view.Phase == LobbyPhase.Joined;
            string host = string.Empty;
            foreach (LobbyMember m in view.Members)
            {
                if (m.IsHost)
                {
                    host = m.Name;
                }
            }
            SignLine line = SignRules.Line(CoopPlugin.Version, mMgr.Net.Initialized, Patches.FailedHooks, mMgr.Role, established, host, view.Members.Count, view.MaxPlayers);
            Color tone = line.Tone == SignTone.Warn ? NativeUi.Warn : (line.Tone == SignTone.Active ? NativeUi.Yellow : NativeUi.White);
            string text = "<color=#" + ColorUtility.ToHtmlStringRGB(tone) + ">" + line.Text + "</color>";
            string small = "<size=80%><color=#" + ColorUtility.ToHtmlStringRGB(NativeUi.Yellow) + ">";
            if (mMgr.Role != Role.None)
            {
                text += "<size=80%><color=#" + ColorUtility.ToHtmlStringRGB(NativeUi.Dim) + ">   [" + CoopPlugin.MenuKey.Value + "]</color></size>";
            }
            // A second line only for what the first does not say: a friend who is not in the ship yet, and the host's account.
            string detail = mMgr.Role == Role.Client && mMgr.MyWorld != WorldState.Synced ? LobbyRules.CleanText(mMgr.Status, kDetailCap, drawable) : string.Empty;
            if (CareerSync.ClientActive && !string.IsNullOrEmpty(mMgr.Career.HostMoneyText))
            {
                detail += (detail.Length > 0 ? "     " : string.Empty) + "Host's account - " + LobbyRules.CleanText(mMgr.Career.HostMoneyText, kDetailCap, drawable);
            }
            if (detail.Length > 0)
            {
                text += "\n" + small + detail + "</color></size>";
            }
            if (mMgr.VersionReminder.Length > 0)
            {
                text += "\n" + small + kVersionNote + "</color></size>";
            }
            if (SelfUpdate.RestartVersion.Length > 0)
            {
                text += "\n" + small + kRestartNote + "</color></size>";
            }
            return text;
        }
    }
}
