using System;
using BBI.Unity.Game;
using Doozy.Engine.UI;
using HarmonyLib;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace ShipbreakerCoop
{
    /// <summary>
    /// Builds the mod's menu pieces out of the game's own widgets, so they look and behave like the rest of the
    /// menu (sounds, highlight, mouse, keyboard and controller).
    ///
    /// Contract: a clone keeps nothing of its template's wiring except what lives inside the clone itself (its
    /// sound, its highlight). Everything that pointed at the rest of the game (menu navigation events, the
    /// template's click target) is switched off, and the one click handler given here is bound once. Callers build
    /// inside a try block and destroy what they made on failure: a menu piece either works or is not there.
    /// </summary>
    internal static class NativeUi
    {
        public static readonly Color Yellow = new Color(0.906f, 0.729f, 0.161f);
        public static readonly Color White = new Color(0.93f, 0.93f, 0.93f);
        public static readonly Color Dim = new Color(0.66f, 0.68f, 0.7f);
        public static readonly Color Warn = new Color(1f, 0.45f, 0.3f);
        private const string kCategory = "ShipbreakerCoop";

        /// <summary>A copy of a native menu button under parent, with its own label and click.</summary>
        /// <summary>
        /// Gives a copy its template's resting colours. A pause-menu button keeps its highlight while its sub-screen
        /// was the last one used, and a copy takes whatever colours it wakes up with for its resting ones: without
        /// this, every copy of such a button would look selected for good. The template's own resting colours are
        /// stored on it (by the game, when it woke up) and travel with every copy.
        /// </summary>
        private static void RestColors(GameObject template, GameObject copy)
        {
            ButtonTextSelectionOptions from = template.GetComponent<ButtonTextSelectionOptions>();
            ButtonTextSelectionOptions to = copy.GetComponent<ButtonTextSelectionOptions>();
            if (from == null || to == null)
            {
                return; // not that kind of button (the front end's buttons are not)
            }
            Color text = Traverse.Create(from).Field("mDefaultTextColor").GetValue<Color>();
            if (text.a <= 0.01f)
            {
                return; // the template never woke up, so it has nothing stored: keep the colours as copied
            }
            Traverse.Create(to).Field("mDefaultTextColor").SetValue(text);
            Traverse.Create(to).Field("mDefaultFrameColor").SetValue(Traverse.Create(from).Field("mDefaultFrameColor").GetValue<Color>());
            to.ResetColor();
        }

        public static GameObject CloneButton(GameObject template, Transform parent, string name, string label, Action onClick)
        {
            GameObject go = UnityEngine.Object.Instantiate(template, parent, false);
            try
            {
                go.name = name;
                go.SetActive(true);
                foreach (LocalizedTextMeshProUGUI loc in go.GetComponentsInChildren<LocalizedTextMeshProUGUI>(true))
                {
                    UnityEngine.Object.DestroyImmediate(loc); // or the game's translation would write the old label back
                }
                SetLabel(go, label);
                UIButton ui = go.GetComponent<UIButton>();
                Button button = go.GetComponent<Button>();
                if (ui == null || button == null)
                {
                    throw new InvalidOperationException("the template '" + template.name + "' is not a menu button");
                }
                button.onClick = new Button.ButtonClickedEvent();
                button.interactable = true;
                ui.ButtonCategory = kCategory;
                ui.ButtonName = name; // a name the game's menu graph does not know, so it never reacts to this button
                foreach (UIButtonBehavior b in new[] { ui.OnPointerEnter, ui.OnPointerExit, ui.OnPointerDown, ui.OnPointerUp, ui.OnClick, ui.OnDoubleClick, ui.OnLongClick, ui.OnRightClick, ui.OnSelected, ui.OnDeselected })
                {
                    Detach(b, go.transform);
                }
                ui.OnClick.Enabled = true;
                ui.OnClick.OnTrigger.SetAction(_ => Click(name, onClick));
                MainMenuButton main = go.GetComponent<MainMenuButton>();
                if (main != null)
                {
                    main.Interactable = true; // also repaints a copy of a greyed-out template
                }
                RestColors(template, go);
                // The template may have been highlighted when it was copied.
                ExecuteEvents.Execute(go, new BaseEventData(EventSystem.current), ExecuteEvents.deselectHandler);
                return go;
            }
            catch
            {
                UnityEngine.Object.Destroy(go);
                throw;
            }
        }

        /// <summary>Switches off everything a copied button behaviour does outside the copy itself.</summary>
        private static void Detach(UIButtonBehavior behavior, Transform owner)
        {
            if (behavior == null || behavior.OnTrigger == null)
            {
                return;
            }
            behavior.OnTrigger.GameEvents?.Clear();
            UnityEvent ev = behavior.OnTrigger.Event;
            if (ev == null)
            {
                return;
            }
            for (int i = 0; i < ev.GetPersistentEventCount(); i++)
            {
                UnityEngine.Object target = ev.GetPersistentTarget(i);
                Transform t = target is Component c ? c.transform : (target is GameObject g ? g.transform : null);
                if (t == null || !t.IsChildOf(owner))
                {
                    ev.SetPersistentListenerState(i, UnityEventCallState.Off);
                }
            }
        }

        private static void Click(string name, Action onClick)
        {
            try
            {
                onClick();
            }
            catch (Exception ex)
            {
                CoopPlugin.Log.LogError("Menu button " + name + ": " + ex);
            }
        }

        public static void SetLabel(GameObject button, string label)
        {
            foreach (TextMeshProUGUI text in button.GetComponentsInChildren<TextMeshProUGUI>(true))
            {
                text.parseCtrlCharacters = false; // a label may carry a name: its backslashes are not escape codes
                text.text = label;
            }
        }

        /// <summary>
        /// Lays a copied button out for another width than its template's. The part that holds the label keeps its
        /// place at the left edge and takes the extra width (a label longer than the game's own is then not shrunk
        /// to the template's width); other parts keep their place at the left edge; stretched parts (frame,
        /// highlight) follow the button by themselves.
        /// </summary>
        public static void Widen(GameObject button, float nativeWidth, float width)
        {
            if (nativeWidth <= 1f || width <= 1f)
            {
                return;
            }
            TextMeshProUGUI label = button.GetComponentInChildren<TextMeshProUGUI>(true);
            foreach (Transform child in button.transform)
            {
                var part = child as RectTransform;
                if (part == null || part.anchorMin.x != part.anchorMax.x)
                {
                    continue;
                }
                bool holdsLabel = label != null && label.transform.IsChildOf(part);
                float extra = holdsLabel ? width - nativeWidth : 0f;
                float left = part.anchorMin.x * nativeWidth + part.anchoredPosition.x - part.pivot.x * part.sizeDelta.x;
                part.anchorMin = new Vector2(0f, part.anchorMin.y);
                part.anchorMax = new Vector2(0f, part.anchorMax.y);
                part.sizeDelta = new Vector2(part.sizeDelta.x + extra, part.sizeDelta.y);
                part.anchoredPosition = new Vector2(left + part.pivot.x * part.sizeDelta.x, part.anchoredPosition.y);
                RectTransform text = holdsLabel && label.transform != part ? label.rectTransform : null;
                if (text != null && text.anchorMin.x == text.anchorMax.x)
                {
                    text.sizeDelta = new Vector2(text.sizeDelta.x + extra, text.sizeDelta.y);
                }
            }
        }

        public static TMP_FontAsset FontOf(GameObject button)
        {
            TextMeshProUGUI text = button != null ? button.GetComponentInChildren<TextMeshProUGUI>(true) : null;
            return text != null ? text.font : null;
        }

        /// <summary>
        /// The test "can this font draw the character" for LobbyRules.CleanText: the font, its fallbacks, and the
        /// glyphs a dynamic font can still add (what drawing the text would do anyway). The capital form has to be
        /// drawable too, because headlines and buttons show names in capitals. No font: no test.
        /// </summary>
        public static Func<char, bool> Drawable(TMP_FontAsset font)
        {
            if (font == null)
            {
                return null;
            }
            return c => font == null || (font.HasCharacter(c, true, true) && font.HasCharacter(char.ToUpperInvariant(c), true, true));
        }

        public static GameObject Rect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform)) { layer = 5 };
            go.transform.SetParent(parent, false);
            return go;
        }

        public static TextMeshProUGUI Text(Transform parent, string name, TMP_FontAsset font, float size, Color color)
        {
            TextMeshProUGUI t = Rect(name, parent).AddComponent<TextMeshProUGUI>();
            if (font != null)
            {
                t.font = font;
            }
            t.fontSize = size;
            t.color = color;
            t.alignment = TextAlignmentOptions.TopLeft;
            t.raycastTarget = false;
            t.enableWordWrapping = true;
            t.parseCtrlCharacters = false; // text from outside may contain backslashes: they are not escape codes
            return t;
        }

        public static VerticalLayoutGroup Column(GameObject go, float spacing, int padding)
        {
            VerticalLayoutGroup v = go.AddComponent<VerticalLayoutGroup>();
            v.spacing = spacing;
            v.padding = new RectOffset(padding, padding, padding, padding);
            v.childAlignment = TextAnchor.UpperLeft;
            v.childControlWidth = true;
            v.childControlHeight = true;
            v.childForceExpandWidth = true;
            v.childForceExpandHeight = false;
            return v;
        }

        /// <summary>A canvas of the mod's own that outlives scene changes. Below the game's cursor (order 20000).</summary>
        public static Canvas OverlayCanvas(string name, int order, bool clickable)
        {
            var go = new GameObject(name) { layer = 5, hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            Canvas canvas = go.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = order;
            CanvasScaler scaler = go.AddComponent<CanvasScaler>();
            scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
            scaler.referenceResolution = new Vector2(1920f, 1080f);
            scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.Expand;
            if (clickable)
            {
                go.AddComponent<GraphicRaycaster>();
            }
            return canvas;
        }
    }
}
