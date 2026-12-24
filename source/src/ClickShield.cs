using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Keeps clicks on our windows from also reaching the game's map and menus, which don't know they're there. The game's
    /// buttons and map icons are stopped by an invisible panel behind each. The map also reads the mouse itself.
    /// </summary>
    internal static class ClickShield
    {
        private static GameObject? root;
        private static readonly RectTransform[] Panels = new RectTransform[2];

        /// <summary>The crew window and the crew list in screen pixels from the top left, or null where clicks go through.</summary>
        private static readonly Rect?[] Windows = new Rect?[2];

        public static void Set(Rect? window, Rect? list)
        {
            Windows[0] = window;
            Windows[1] = list;
            bool any = window.HasValue || list.HasValue;
            if (root == null)
            {
                if (!any)
                    return;
                Create();
            }
            root!.SetActive(any);
            for (int i = 0; i < Panels.Length; i++)
            {
                Panels[i].gameObject.SetActive(Windows[i].HasValue);
                if (Windows[i] is Rect rect)
                {
                    Panels[i].anchoredPosition = new Vector2(rect.x, -rect.y);
                    Panels[i].sizeDelta = rect.size;
                }
            }
        }

        private static void Create()
        {
            root = new GameObject("NOMultiCrewTogether click shield", typeof(Canvas), typeof(GraphicRaycaster));
            Object.DontDestroyOnLoad(root);
            Canvas canvas = root.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.ScreenSpaceOverlay;
            canvas.sortingOrder = short.MaxValue;

            for (int i = 0; i < Panels.Length; i++)
            {
                var image = new GameObject("Panel", typeof(Image));
                image.transform.SetParent(root.transform, false);
                image.GetComponent<Image>().color = Color.clear;
                Panels[i] = (RectTransform)image.transform;
                Panels[i].anchorMin = Panels[i].anchorMax = Panels[i].pivot = new Vector2(0f, 1f);
            }
        }

        [HarmonyPatch(typeof(DynamicMap), "MapControls")]
        private static class MapBehind
        {
            private static bool Prefix()
            {
                Vector3 mouse = Input.mousePosition;
                var at = new Vector2(mouse.x, Screen.height - mouse.y);
                foreach (Rect? window in Windows)
                {
                    if (window is Rect rect && rect.Contains(at))
                        return false;
                }
                return true;
            }
        }
    }
}
