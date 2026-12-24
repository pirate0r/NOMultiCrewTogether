using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Back screens: the cursor over the map screen.</summary>
    internal static partial class BackScreens
    {
        /// <summary>
        /// While the mouse is on a back screen's map, the cursor is a cross, so it's clear the map can be moved. The same
        /// while dragging. Everywhere else the normal
        /// one, which the game never changes: it has no cursor picture of its own.
        /// </summary>
        private const int CrossSize = 32;
        private static Texture2D? cross;
        private static bool crossShown;

        /// <summary>Every frame, apart from the screens, so a failure there can't leave the cross on.</summary>
        public static void UpdateCursor()
        {
            bool want = Application.isFocused && MapHasMouse();
            if (want == crossShown)
                return;
            crossShown = want;
            if (want)
                Cursor.SetCursor(Cross(), new Vector2(CrossSize / 2f, CrossSize / 2f), CursorMode.Auto);
            else
                Cursor.SetCursor(null, Vector2.zero, CursorMode.Auto);
        }

        /// <summary>
        /// Four arms with a gap around the middle and a dot in it, white, 2 px wide with round ends, over the same in near-black
        /// 4.6 px wide as an outline.
        /// </summary>
        private static Texture2D Cross()
        {
            if (cross != null)
                return cross;
            var lines = new (Vector2 From, Vector2 To)[]
            {
                (new Vector2(16f, 4f), new Vector2(16f, 12f)), (new Vector2(16f, 20f), new Vector2(16f, 28f)),
                (new Vector2(4f, 16f), new Vector2(12f, 16f)), (new Vector2(20f, 16f), new Vector2(28f, 16f)),
                (new Vector2(16f, 16f), new Vector2(16f, 16f)),
            };
            var dark = new Color(0x11 / 255f, 0x11 / 255f, 0x11 / 255f);
            cross = new Texture2D(CrossSize, CrossSize, TextureFormat.RGBA32, false) { name = Made + " cursor", filterMode = FilterMode.Point };
            var pixels = new Color[CrossSize * CrossSize];
            for (int y = 0; y < CrossSize; y++)
                for (int x = 0; x < CrossSize; x++)
                {
                    // Texture rows count from the bottom and the cursor's from the top; the picture is the same either way up.
                    var at = new Vector2(x + 0.5f, y + 0.5f);
                    float near = float.MaxValue;
                    foreach ((Vector2 from, Vector2 to) in lines)
                        near = Mathf.Min(near, ToLine(at, from, to));
                    // Soft over the last pixel, so the round ends stay round.
                    float outline = Mathf.Clamp01(2.3f + 0.5f - near), white = Mathf.Clamp01(1f + 0.5f - near);
                    Color colour = Color.Lerp(dark, Color.white, white);
                    colour.a = Mathf.Max(outline, white);
                    pixels[y * CrossSize + x] = colour;
                }
            cross.SetPixels(pixels);
            cross.Apply(false, false);
            return cross;
        }

        private static float ToLine(Vector2 point, Vector2 from, Vector2 to)
        {
            Vector2 along = to - from;
            float t = along.sqrMagnitude > 0f ? Mathf.Clamp01(Vector2.Dot(point - from, along) / along.sqrMagnitude) : 0f;
            return Vector2.Distance(point, from + along * t);
        }
    }
}
