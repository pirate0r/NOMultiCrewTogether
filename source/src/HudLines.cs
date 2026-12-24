using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Plain lines over the view, in whatever GUI.color is.</summary>
    internal static class HudLines
    {
        public static float Width => Mathf.Max(1f, Screen.height / 720f);

        public static void Fill(float x, float y, float width, float height) => GUI.DrawTexture(new Rect(x, y, width, height), Texture2D.whiteTexture);

        private static Texture2D? soft;

        /// <summary>From one point to the other, with soft edges, as it may be at an angle.</summary>
        public static void Line(Vector2 from, Vector2 to)
        {
            if (soft == null)
            {
                soft = new Texture2D(1, 4, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                soft.SetPixels(new[] { new Color(1f, 1f, 1f, 0f), Color.white, Color.white, new Color(1f, 1f, 1f, 0f) });
                soft.Apply();
            }
            Vector2 along = to - from;
            float length = along.magnitude, wide = Width * 2.5f;
            if (length < 0.01f)
                return;
            Matrix4x4 before = GUI.matrix;
            GUIUtility.RotateAroundPivot(Mathf.Atan2(along.y, along.x) * Mathf.Rad2Deg, from);
            GUI.DrawTexture(new Rect(from.x, from.y - wide * 0.5f, length, wide), soft);
            GUI.matrix = before;
        }

        public static void Frame(Rect box)
        {
            float line = Width;
            Fill(box.x, box.y, box.width, line);
            Fill(box.x, box.yMax - line, box.width, line);
            Fill(box.x, box.y, line, box.height);
            Fill(box.xMax - line, box.y, line, box.height);
        }
    }
}
