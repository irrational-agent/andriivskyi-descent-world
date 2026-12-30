using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using VRC.SDK3.Components;

namespace Descent.EditorTools
{
    /// The address on the poster about bugs (stand PosterStand_Bugs) can be taken out of the game: over the printed box lies an input field with
    /// the same address, read only. A click selects all of it, Ctrl+C copies it (a world cannot open a browser). Its letters are transparent,
    /// because the printed ones are sharper from far, so nothing is drawn until somebody clicks. Idempotent.
    ///
    /// The stands leave the root of the world for a root of their own: the shadow tiles and the visibility map belong to an exact list of the things
    /// under /Descent, and one more stand there would ask for both to be made anew (about an hour). Here they are simply always shown and throw their own shadow.
    public static class DescentPoster
    {
        public const string RootName = "Posters", Groups = "Props_PosterStand", ObjectName = "PosterField_Bugs", StandName = "PosterStand_Bugs", Address = "https://bugs.irrational-agent.dev";
        const float SheetW = 1.1f, SheetBottom = .78f, PageW = 1024f, PageH = 1536f;      // build.py; poster.html
        static readonly Rect Box = new Rect(60, 1234, 688, 190), Letters = new Rect(94, 1310, 607, 74);       // on the page, from its top left corner

        /// known: the groups of placements.d; a group of stands that is no longer among them goes.
        public static string Build(System.Collections.Generic.List<string> known = null)
        {
            var world = GameObject.Find("/" + DescentSceneBuilder.RootName); var top = GameObject.Find("/" + RootName); if (top == null) top = new GameObject(RootName);
            for (int i = world.transform.childCount - 1; i >= 0; i--)
            {
                var g = world.transform.GetChild(i); if (!g.name.StartsWith(Groups)) continue; var was = top.transform.Find(g.name); if (was != null) Object.DestroyImmediate(was.gameObject); g.SetParent(top.transform, true);
            }
            if (known != null) for (int i = top.transform.childCount - 1; i >= 0; i--) if (!known.Contains(top.transform.GetChild(i).name)) Object.DestroyImmediate(top.transform.GetChild(i).gameObject);
            Transform stand = null; foreach (var t in Object.FindObjectsOfType<Transform>()) if (t.name == StandName) { stand = t; break; }
            if (stand == null) return "poster field: ERROR no " + StandName + " in the scene";
            var old = GameObject.Find("/" + ObjectName); if (old != null) Object.DestroyImmediate(old);
            float k = SheetW / PageW; System.Func<Vector2, Vector3> at = p => stand.TransformPoint(new Vector3(SheetW / 2 - p.x * k, SheetBottom + (PageH - p.y) * k, .012f));
            var go = new GameObject(ObjectName, typeof(RectTransform), typeof(Canvas), typeof(GraphicRaycaster), typeof(VRCUiShape));
            var canvas = go.GetComponent<Canvas>(); canvas.renderMode = RenderMode.WorldSpace; canvas.additionalShaderChannels = AdditionalCanvasShaderChannels.None;
            var rt = (RectTransform)go.transform; rt.sizeDelta = Box.size; rt.localScale = Vector3.one * k; rt.position = at(Box.center); rt.rotation = stand.rotation * Quaternion.Euler(0f, 180f, 0f);

            var field = New("Address", rt, Vector2.zero, Box.size); var back = field.gameObject.AddComponent<Image>(); back.color = Color.clear; back.canvasRenderer.cullTransparentMesh = true;
            var text = New("Text", field, Letters.center - Box.center, Letters.size).gameObject.AddComponent<Text>();
            text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); text.fontSize = 40; text.supportRichText = false; text.color = Color.clear; text.raycastTarget = false; text.alignment = TextAnchor.MiddleLeft;
            text.horizontalOverflow = HorizontalWrapMode.Overflow; text.canvasRenderer.cullTransparentMesh = true;
            var f = field.gameObject.AddComponent<InputField>(); f.textComponent = text; f.targetGraphic = back; f.transition = Selectable.Transition.None; f.navigation = new Navigation { mode = Navigation.Mode.None };
            f.lineType = InputField.LineType.SingleLine; f.readOnly = true; f.customCaretColor = true; f.caretColor = Color.clear; f.selectionColor = new Color(.1f, .62f, .62f, .4f); f.text = Address;
            field.gameObject.AddComponent<VRCInputFieldKeyboardOverride>();      // no keyboard of the game over a field in which nothing can be written
            if (Object.FindObjectsOfType<EventSystem>(true).Length == 0) new GameObject("EventSystem", typeof(EventSystem), typeof(StandaloneInputModule));
            EditorSceneManager.MarkSceneDirty(go.scene);
            return $"poster field: {Address} at {rt.position:F2}, {top.transform.childCount} groups under /{RootName}, {Box.width * k:F2} x {Box.height * k:F2} m";
        }

        static RectTransform New(string name, RectTransform parent, Vector2 pagePos, Vector2 size)
        {
            var r = (RectTransform)new GameObject(name, typeof(RectTransform)).transform; r.SetParent(parent, false);
            r.anchorMin = r.anchorMax = r.pivot = Vector2.one * .5f; r.sizeDelta = size; r.anchoredPosition = new Vector2(pagePos.x, -pagePos.y); return r;
        }
    }
}
