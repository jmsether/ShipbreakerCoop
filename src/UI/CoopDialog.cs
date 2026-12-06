using System;
using System.Collections.Generic;
using System.Text;
using BBI.Unity.Game;
using Doozy.Engine.UI;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ShipbreakerCoop
{
    /// <summary>
    /// The co-op dialog the native menu entries open: who is in the session, which friends are hosting, and the
    /// actions that fit (host, invite, join, stop, leave). One dialog for the profile screen, the main menu and
    /// the pause menu; its buttons are copies of the button it was opened from, so it matches each screen.
    ///
    /// State it owns while open, and gives back on Close whatever happens to the screen underneath:
    ///   - keyboard/controller focus (kept on its own buttons; the previous one is re-selected on Close),
    ///   - the game's Back handling (off while open, so Esc closes the dialog and nothing behind it),
    ///   - the pause menu's main buttons (locked while open, the way the game's own sub-screens do it),
    ///   - the profile screen's own keys (its hold-to-delete among them), locked the way the game's popups do it.
    /// It is rebuilt from nothing each time it opens and destroyed on Close, so no state survives a scene change.
    /// If it cannot be built it closes again and the co-op window (F7) is opened instead.
    /// </summary>
    internal sealed class CoopDialog
    {
        private const float kRefreshInterval = 0.5f;
        private const float kFriendScanInterval = 2f;
        private const float kWidth = 760f;
        private const int kPadding = 32;
        private const float kLineSize = 22f;
        private const float kStateWidth = 290f; // the right-hand column of a row: "host - not in the shift" fits
        private const int kStatusCap = 96;

        private readonly CoopManager mMgr;
        private Canvas mCanvas;
        private GameObject mRoot;
        private GameObject mTemplate; // the native button we were opened from: gone means our screen is gone
        private GameObject mSource;   // a copy of it taken before anything was locked; the dialog's buttons are copies of this
        private ILockedByPopup mProfileScreen;
        private TMP_FontAsset mFont;
        private Func<char, bool> mDrawable; // what mFont can draw; names are cleaned against it
        private Vector2 mNativeSize;        // the template's size on its own screen
        private bool mOverPause;
        private TextMeshProUGUI mHeadline;
        private TextMeshProUGUI mStatus;
        private Transform mRows;
        private Transform mActions;
        private readonly List<Button> mButtons = new List<Button>();
        private string mShape;
        private float mNextRefresh;
        private float mNextScan;
        private FriendScan mScan;
        private GameObject mPrevSelected;
        private bool mBackOff;
        private int mBackOnFrame;
        private bool mBroken;

        public CoopDialog(CoopManager mgr)
        {
            mMgr = mgr;
        }

        public bool IsOpen => mRoot != null;

        /// <summary>Opens the dialog over the current screen, styled after the given native button.</summary>
        public void Open(GameObject template)
        {
            if (IsOpen)
            {
                return;
            }
            if (mBroken || template == null)
            {
                mMgr.Window.Show();
                return;
            }
            try
            {
                Build(template);
                Refresh();
            }
            catch (Exception ex)
            {
                mBroken = true;
                CoopPlugin.Log.LogWarning("The in-menu co-op dialog could not be built, using the co-op window (" + CoopPlugin.MenuKey.Value + ") instead: " + ex);
                Close();
                mMgr.Window.Show();
            }
        }

        public void Close()
        {
            bool wasOpen = mRoot != null;
            if (wasOpen)
            {
                UnityEngine.Object.Destroy(mRoot);
            }
            mRoot = null;
            mButtons.Clear();
            mShape = null;
            mScan = null;
            if (!wasOpen)
            {
                return;
            }
            mBackOnFrame = Time.frameCount + 1; // not in the frame of the key press that closed us
            if (mProfileScreen as UnityEngine.Object != null && !UIPopup.AnyPopupVisible)
            {
                mProfileScreen.TogglePopupLock(false); // a popup of the game's that is up right now keeps its own lock
            }
            mProfileScreen = null;
            if (mOverPause)
            {
                PauseMenuController pause = PauseMenuController.Instance;
                if (pause != null)
                {
                    pause.EnableMainButtonNavigation();
                }
            }
            EventSystem events = EventSystem.current;
            if (events != null && mPrevSelected != null && mPrevSelected.activeInHierarchy)
            {
                events.SetSelectedGameObject(mPrevSelected);
            }
            mPrevSelected = null;
        }

        public void Tick()
        {
            if (!IsOpen)
            {
                RestoreBack();
                return;
            }
            try
            {
                if (!ScreenStillThere() || DeclinePressed())
                {
                    Close();
                    return;
                }
                BackButtonService back = BackButtonService.Instance;
                if (back != null && back.Enabled)
                {
                    back.Enabled = false; // also covers a service the game re-created under us
                    mBackOff = true;
                }
                if (mProfileScreen as UnityEngine.Object != null)
                {
                    mProfileScreen.TogglePopupLock(true); // every frame: a popup of the game's closing must not unlock it under us
                }
                if (Time.unscaledTime >= mNextRefresh)
                {
                    Refresh();
                }
                KeepFocus();
            }
            catch (Exception ex)
            {
                mBroken = true;
                CoopPlugin.Log.LogWarning("The in-menu co-op dialog failed and was closed: " + ex);
                Close();
            }
        }

        private void RestoreBack()
        {
            if (mBackOff && Time.frameCount >= mBackOnFrame)
            {
                mBackOff = false;
                BackButtonService back = BackButtonService.Instance;
                if (back != null)
                {
                    back.Enabled = true;
                }
            }
        }

        private static bool PauseShowing()
        {
            PauseMenuController pause = PauseMenuController.Instance;
            return pause != null && pause.IsShowing;
        }

        private bool ScreenStillThere()
        {
            if (mTemplate == null)
            {
                return false; // the screen we were opened from was unloaded
            }
            if (mOverPause)
            {
                return PauseShowing();
            }
            FrontEndAutoNavigator nav = FrontEndAutoNavigator.Instance;
            return nav != null && (nav.IsMainMenuViewVisible || nav.IsProfileSelectViewVisible);
        }

        private bool DeclinePressed()
        {
            LynxControls c = LynxControls.Instance;
            if (c == null)
            {
                return false;
            }
            if (mOverPause)
            {
                bool pressed = c.GetInputWasPressed(PausedActions.PausedActionSet.Decline) || c.GetInputWasPressed(PausedActions.PausedActionSet.Back) || c.GetInputWasPressed(PausedActions.PausedActionSet.Unpause);
                if (pressed)
                {
                    // The pause menu reads the same keys this frame; without this it would close along with us.
                    c.ClearInputState(PausedActions.PausedActionSet.Decline);
                    c.ClearInputState(PausedActions.PausedActionSet.Back);
                    c.ClearInputState(PausedActions.PausedActionSet.Unpause);
                }
                return pressed;
            }
            bool front = c.GetInputWasPressed(FrontEndActions.FrontEndActionSet.Decline) || c.GetInputWasPressed(FrontEndActions.FrontEndActionSet.Back);
            if (front)
            {
                c.ClearInputState(FrontEndActions.FrontEndActionSet.Decline);
                c.ClearInputState(FrontEndActions.FrontEndActionSet.Back);
            }
            return front;
        }

        private void KeepFocus()
        {
            EventSystem events = EventSystem.current;
            if (events == null || mButtons.Count == 0)
            {
                return;
            }
            GameObject selected = events.currentSelectedGameObject;
            if (selected == null || !selected.transform.IsChildOf(mRoot.transform))
            {
                Resting.Select();
            }
        }

        /// <summary>
        /// Where focus goes when the button it was on is gone or focus was lost: CLOSE, the last button, which starts
        /// nothing. A confirm key pressed a moment later must never land on another friend's JOIN.
        /// </summary>
        private Button Resting => mButtons[mButtons.Count - 1];

        // ------------------------------------------------------------------ building

        private void Build(GameObject template)
        {
            if (mCanvas == null)
            {
                mCanvas = NativeUi.OverlayCanvas("ShipbreakerCoop Dialog", 15000, true);
            }
            mTemplate = template;
            mFont = NativeUi.FontOf(template);
            mDrawable = NativeUi.Drawable(mFont);
            mNativeSize = ((RectTransform)template.transform).rect.size;
            mOverPause = PauseShowing();
            EventSystem events = EventSystem.current;
            mPrevSelected = events != null ? events.currentSelectedGameObject : null;

            mRoot = NativeUi.Rect("CoopDialog", mCanvas.transform);
            Stretch(mRoot);
            // Kept switched off, so the copy never runs: it stays exactly as the game made the button.
            GameObject shelf = NativeUi.Rect("Source", mRoot.transform);
            shelf.SetActive(false);
            mSource = UnityEngine.Object.Instantiate(template, shelf.transform, false);
            Image shade = mRoot.AddComponent<Image>();
            shade.color = new Color(0f, 0f, 0f, 0.66f);
            shade.raycastTarget = true; // swallows clicks and hover meant for the menu behind

            GameObject panel = NativeUi.Rect("Panel", mRoot.transform);
            var rt = (RectTransform)panel.transform;
            rt.anchorMin = rt.anchorMax = rt.pivot = new Vector2(0.5f, 0.5f);
            rt.sizeDelta = new Vector2(kWidth, 0f);
            panel.AddComponent<Image>().color = new Color(0.07f, 0.08f, 0.09f, 0.97f);
            NativeUi.Column(panel, 12f, kPadding);
            panel.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            NativeUi.Text(panel.transform, "Title", mFont, 34f, NativeUi.Yellow).text = "CO-OP";
            mHeadline = NativeUi.Text(panel.transform, "Headline", mFont, 24f, NativeUi.White);
            GameObject rows = NativeUi.Rect("Rows", panel.transform);
            NativeUi.Column(rows, 8f, 0).padding = new RectOffset(0, 0, 8, 8);
            mRows = rows.transform;
            GameObject actions = NativeUi.Rect("Actions", panel.transform);
            NativeUi.Column(actions, 8f, 0);
            mActions = actions.transform;
            mStatus = NativeUi.Text(panel.transform, "Status", mFont, 18f, NativeUi.Dim);

            if (mOverPause)
            {
                PauseMenuController.Instance.DisableMainButtonNavigation();
            }
            else
            {
                mProfileScreen = UnityEngine.Object.FindObjectOfType<FrontEndProfileUIController>();
                mProfileScreen?.TogglePopupLock(true);
            }
        }

        private static void Stretch(GameObject go)
        {
            var rt = (RectTransform)go.transform;
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = rt.offsetMax = Vector2.zero;
        }

        private void Refresh()
        {
            float now = Time.unscaledTime;
            mNextRefresh = now + kRefreshInterval;
            LobbyView view = mMgr.Lobby(mDrawable);
            if (!view.CanJoin)
            {
                mScan = null;
            }
            else if (mScan == null || now >= mNextScan)
            {
                mNextScan = now + kFriendScanInterval;
                mScan = mMgr.ScanFriends();
            }
            mHeadline.text = view.Headline;
            mStatus.text = StatusLine(view);
            string shape = Shape(view, mScan);
            if (shape != mShape)
            {
                mShape = shape;
                Rebuild(view, mScan);
            }
        }

        private string StatusLine(LobbyView view)
        {
            switch (view.Phase)
            {
                case LobbyPhase.Unavailable: return "Start the game through Steam to play co-op.";
                case LobbyPhase.Idle: return "Friends can also join through a Steam invite, or with \"Join Game\" on your name in Steam.";
                case LobbyPhase.Hosting: return "Invites open in the Steam overlay. Friends can join from their main menu, too.";
                default: return LobbyRules.CleanText(mMgr.Status, kStatusCap, mDrawable);
            }
        }

        /// <summary>Everything the rows and buttons depend on, as text: they are rebuilt only when this changes.</summary>
        private static string Shape(LobbyView view, FriendScan scan)
        {
            var sb = new StringBuilder(128);
            sb.Append((int)view.Phase);
            foreach (LobbyMember m in view.Members)
            {
                sb.Append('|').Append(m.Id).Append(':').Append((int)m.Place).Append(m.IsHost ? 'h' : '-').Append(m.Name);
            }
            if (scan != null)
            {
                foreach (HostedLobby l in scan.Lobbies)
                {
                    sb.Append('#').Append(l.Lobby).Append(':').Append((int)l.State).Append(':').Append(l.Players).Append(l.Label);
                }
            }
            return sb.ToString();
        }

        private void Rebuild(LobbyView view, FriendScan scan)
        {
            EventSystem events = EventSystem.current;
            GameObject selected = events != null ? events.currentSelectedGameObject : null;
            string selectedName = selected != null && selected.transform.IsChildOf(mRoot.transform) ? selected.name : null;
            bool opening = mButtons.Count == 0; // Close empties the list; a built dialog always has CLOSE in it
            Clear(mRows);
            Clear(mActions);
            mButtons.Clear();

            foreach (LobbyMember m in view.Members)
            {
                string place = LobbyRules.PlaceLabel(m.Place);
                Line(m.Name + (m.IsSelf ? "  (you)" : string.Empty), m.IsHost ? (place.Length > 0 ? "host - " + place : "host") : place, NativeUi.White);
            }
            if (view.CanJoin)
            {
                List<HostedLobby> lobbies = scan != null ? scan.Lobbies : new List<HostedLobby>();
                // Each row is named after a friend (see FriendLobbyFinder); rows that would read the same are numbered.
                List<string> names = LobbyRules.Distinct(lobbies.ConvertAll(l => LobbyRules.CleanName(l.Label, drawable: mDrawable)));
                for (int i = 0; i < lobbies.Count; i++)
                {
                    HostedLobby l = lobbies[i];
                    if (l.State == HostedState.Joinable)
                    {
                        ulong lobby = l.Lobby;
                        Add(mRows, "Join" + lobby, "JOIN " + names[i].ToUpperInvariant() + (l.Players > 0 ? "   (" + l.Players + ")" : string.Empty), () => mMgr.JoinFromMenu(lobby));
                    }
                    else
                    {
                        Line(names[i], l.State == HostedState.Checking ? "checking..." : "different mod version", NativeUi.Dim);
                    }
                }
                if (lobbies.Count == 0)
                {
                    Line("No friend is hosting a session right now.", string.Empty, NativeUi.Dim);
                }
            }

            if (view.CanHost)
            {
                Add(mActions, "Host", "HOST CO-OP SESSION", mMgr.StartHosting);
            }
            if (view.CanInvite)
            {
                Add(mActions, "Invite", "INVITE FRIENDS", mMgr.Net.OpenInviteDialog);
            }
            if (view.CanStop)
            {
                Add(mActions, "Stop", view.Phase == LobbyPhase.Hosting ? "STOP HOSTING" : "CANCEL", () => mMgr.Leave("Stopped from the menu"));
            }
            if (view.CanLeave)
            {
                Add(mActions, "Leave", view.Phase == LobbyPhase.Joined ? "LEAVE SESSION" : "CANCEL", () => mMgr.Leave("Left from the menu"));
            }
            Add(mActions, "Close", "CLOSE", Close);

            // Focus moves between the dialog's own buttons only. It starts on the first one when the dialog opens and
            // then stays on the button it is on, by name; if that button is gone it goes to the resting place.
            Button focus = opening ? mButtons[0] : Resting;
            for (int i = 0; i < mButtons.Count; i++)
            {
                mButtons[i].navigation = new Navigation
                {
                    mode = Navigation.Mode.Explicit,
                    selectOnUp = i > 0 ? mButtons[i - 1] : null,
                    selectOnDown = i + 1 < mButtons.Count ? mButtons[i + 1] : null
                };
                if (mButtons[i].name == selectedName)
                {
                    focus = mButtons[i];
                }
            }
            focus.Select();
        }

        private static void Clear(Transform parent)
        {
            for (int i = parent.childCount - 1; i >= 0; i--)
            {
                GameObject child = parent.GetChild(i).gameObject;
                child.SetActive(false); // gone from layout and focus now; destroyed at the end of the frame
                UnityEngine.Object.Destroy(child);
            }
        }

        /// <summary>
        /// A text row: what it is about on the left, its state in a fixed column on the right. A left text too long
        /// for its room is cut short with dots, so the two can never run into each other.
        /// </summary>
        private void Line(string left, string right, Color color)
        {
            if (right.Length == 0)
            {
                NativeUi.Text(mRows, "Line", mFont, kLineSize, color).text = left;
                return;
            }
            GameObject row = NativeUi.Rect("Line", mRows);
            HorizontalLayoutGroup columns = row.AddComponent<HorizontalLayoutGroup>();
            columns.spacing = 16f;
            columns.childControlWidth = columns.childControlHeight = true;
            columns.childForceExpandWidth = columns.childForceExpandHeight = false;
            TextMeshProUGUI what = NativeUi.Text(row.transform, "What", mFont, kLineSize, color);
            what.enableWordWrapping = false;
            what.overflowMode = TextOverflowModes.Ellipsis;
            what.text = left;
            LayoutElement rest = what.gameObject.AddComponent<LayoutElement>();
            rest.preferredWidth = 0f; // takes what the state column leaves, however long the text is
            rest.flexibleWidth = 1f;
            TextMeshProUGUI state = NativeUi.Text(row.transform, "State", mFont, kLineSize, color);
            state.enableWordWrapping = false;
            state.text = right;
            LayoutElement column = state.gameObject.AddComponent<LayoutElement>();
            column.minWidth = column.preferredWidth = kStateWidth;
        }

        private void Add(Transform parent, string name, string label, Action onClick)
        {
            // The session changes with the click; show it at once instead of at the next half second.
            GameObject go = NativeUi.CloneButton(mSource, parent, name, label, () => { onClick(); mNextRefresh = 0f; });
            NativeUi.Widen(go, mNativeSize.x, kWidth - 2 * kPadding);
            LayoutElement size = go.GetComponent<LayoutElement>();
            if (size == null)
            {
                size = go.AddComponent<LayoutElement>();
            }
            size.ignoreLayout = false;
            size.minHeight = size.preferredHeight = mNativeSize.y > 1f ? mNativeSize.y : 40f;
            mButtons.Add(go.GetComponent<Button>());
        }
    }
}
