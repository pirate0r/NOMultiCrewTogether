using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// On the
    /// back screens only, each icon is drawn from a
    /// copy of its picture: a thin dark outline around its shape. Some icons are a picture on an opaque black square, which the additive material hides;
    /// for those, brightness becomes the shape. Icons that are dark in large part get no outline, so they don't turn into
    /// blobs. The numbers are this mod's own.
    /// </summary>
    internal static class MapIcons
    {
        /// <summary>The outline's darkness, and its width as a share of the icon's longest side.</summary>
        private const float OutlineAlpha = 0.6f, OutlineShare = 1f / 18f;

        /// <summary>A pixel this dark counts as dark; an icon with more of its shape dark than this share gets no outline.</summary>
        private const float Dark = 0.25f, MostlyDark = 0.1f;

        private static readonly Dictionary<Sprite, Sprite> Made = new Dictionary<Sprite, Sprite>();
        private static readonly Dictionary<Sprite, Sprite> Original = new Dictionary<Sprite, Sprite>();
        private static readonly Dictionary<Sprite, Vector2> Grown = new Dictionary<Sprite, Vector2>();

        /// <summary>The cockpit's copy of an icon picture, made once; the same sprite if it's one already or can't be made.</summary>
        public static Sprite Cockpit(Sprite sprite)
        {
            if (sprite == null || Original.ContainsKey(sprite))
                return sprite!;
            if (Made.TryGetValue(sprite, out Sprite made))
                return made != null ? made : sprite;
            made = sprite;
            CrewScreens.Try("map icons", () => made = Make(sprite));
            Made[sprite] = made;
            if (made != sprite)
                Original[made] = sprite;
            return made;
        }

        /// <summary>How much bigger to draw a copy so its shape is the size of the game's picture's.</summary>
        public static Vector2 Grow(Sprite sprite) => Grown.TryGetValue(sprite, out Vector2 grow) ? grow : Vector2.one;

        private static Sprite Make(Sprite sprite)
        {
            Rect part = sprite.textureRect;
            int w = Mathf.RoundToInt(part.width), h = Mathf.RoundToInt(part.height);
            if (w < 4 || h < 4)
                return sprite;
            Color32[] read = ReadPart(sprite.texture, part, w, h);
            int n = w * h;
            var alpha = new float[n];
            var colour = new Color[n];

            // An opaque black square around the picture: brightness is the shape, white so the game's tint colours it.
            bool boxed = true;
            foreach (int corner in new[] { 0, w - 1, n - w, n - 1 })
                boxed &= read[corner].a > 230 && Mathf.Max(read[corner].r, read[corner].g, read[corner].b) < 26;
            float brightest = 0f;
            if (boxed)
                for (int i = 0; i < n; i++)
                    brightest = Mathf.Max(brightest, Mathf.Max(read[i].r, read[i].g, read[i].b) / 255f);
            int visible = 0, dark = 0;
            for (int i = 0; i < n; i++)
            {
                Color c = read[i];
                if (boxed && brightest > 0f)
                {
                    alpha[i] = Mathf.Clamp01(Mathf.Max(c.r, c.g, c.b) / brightest);
                    colour[i] = Color.white;
                }
                else
                {
                    alpha[i] = c.a;
                    colour[i] = new Color(c.r, c.g, c.b, 1f);
                }
                if (alpha[i] > 0.5f)
                {
                    visible++;
                    if (colour[i].grayscale < Dark)
                        dark++;
                }
            }
            if (visible == 0)
                return sprite;
            bool outline = (float)dark / visible <= MostlyDark;
            int radius = Mathf.Max(1, Mathf.RoundToInt(Mathf.Max(w, h) * OutlineShare));

            // Room for the outline only where the shape reaches the edge of its picture.
            int margin = 0;
            if (outline)
                for (int y = 0; y < h && margin == 0; y++)
                    for (int x = 0; x < w; x++)
                        if (alpha[y * w + x] > 0.1f && (x < radius || y < radius || x >= w - radius || y >= h - radius))
                        {
                            margin = radius;
                            break;
                        }
            int W = w + 2 * margin, H = h + 2 * margin;
            float Shape(int x, int y)
            {
                x -= margin;
                y -= margin;
                return x < 0 || y < 0 || x >= w || y >= h ? 0f : alpha[y * w + x];
            }

            // The outline: the shape grown by the radius, in two passes, across then down, a square rather than a disc,
            // which at a pixel or two on screen looks the same and costs far less.
            var across = new float[W * H];
            var grown = new float[W * H];
            if (outline)
            {
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        float m = 0f;
                        for (int d = -radius; d <= radius; d++)
                            m = Mathf.Max(m, Shape(x + d, y));
                        across[y * W + x] = m;
                    }
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        float m = 0f;
                        for (int d = Mathf.Max(0, y - radius); d <= Mathf.Min(H - 1, y + radius); d++)
                            m = Mathf.Max(m, across[d * W + x]);
                        grown[y * W + x] = m;
                    }
            }
            var pixels = new Color32[W * H];
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    float a = Shape(x, y);
                    float ring = grown[y * W + x];
                    float o = OutlineAlpha * ring * (1f - a);
                    float total = a + o;
                    int sx = x - margin, sy = y - margin;
                    Color c = sx >= 0 && sy >= 0 && sx < w && sy < h ? colour[sy * w + sx] : Color.black;
                    Color mixed = total > 0f ? c * (a / total) : Color.black;
                    mixed.a = total;
                    pixels[y * W + x] = mixed;
                }
            var texture = new Texture2D(W, H, TextureFormat.RGBA32, true) { name = sprite.name + " (cockpit)", wrapMode = TextureWrapMode.Clamp };
            texture.SetPixels32(pixels);
            texture.Apply(true, true);
            Vector2 pivot = new Vector2((sprite.pivot.x + margin) / W, (sprite.pivot.y + margin) / H);
            Sprite copy = Sprite.Create(texture, new Rect(0f, 0f, W, H), pivot, sprite.pixelsPerUnit, 0, SpriteMeshType.FullRect);
            copy.name = texture.name;
            if (margin > 0)
                Grown[copy] = new Vector2((float)W / w, (float)H / h);
            Plugin.Log.LogInfo($"Map icons: {sprite.name} {w} by {h}{(boxed ? ", black square removed" : "")}, " +
                $"{(outline ? $"dark outline {radius} px{(margin > 0 ? ", margin added" : "")}" : $"no outline, {dark * 100 / visible}% dark")}.");
            return copy;
        }

        /// <summary>One sprite's part of its sheet, through the graphics card.</summary>
        private static Color32[] ReadPart(Texture2D sheet, Rect part, int w, int h)
        {
            RenderTexture copy = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
            RenderTexture before = RenderTexture.active;
            try
            {
                Graphics.Blit(sheet, copy, new Vector2(part.width / sheet.width, part.height / sheet.height), new Vector2(part.x / sheet.width, part.y / sheet.height));
                RenderTexture.active = copy;
                var read = new Texture2D(w, h, TextureFormat.RGBA32, false);
                read.ReadPixels(new Rect(0f, 0f, w, h), 0, 0, false);
                Color32[] pixels = read.GetPixels32();
                Object.Destroy(read);
                return pixels;
            }
            finally
            {
                RenderTexture.active = before;
                RenderTexture.ReleaseTemporary(copy);
            }
        }
    }
}
