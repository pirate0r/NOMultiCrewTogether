using System.Linq;
using HarmonyLib;
using NuclearOption.UIStyleSystem;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The actual terrain for the map on the back screens. The game's own map, also the small one in the corner, keeps the original
    /// picture, so this only makes the picture; the Medusa's back screens draw it. Nothing here changes the game's map.
    /// The picture is the colour map of the terrain the game ships with each map (MapSettings.TerrainColorMap), which covers
    /// exactly the map's size, as the game's own GetTerrainColorAtCoordinate reads it. It colours the seabed like land, so
    /// the game's own sea colours (MapSettings.OceanBasecolor, the same size) go over it wherever they're bluer than red.
    /// A map without terrain colours stays green.
    /// </summary>
    internal static class TerrainMap
    {
        /// <summary>How much of the terrain's brightness is kept. This mod's number.</summary>
        private const float Brightness = 0.8f;
        private static readonly Color Tint = new Color(Brightness, Brightness, Brightness, 1f);

        /// <summary>The longest side of the picture made, in pixels. This mod's number.</summary>
        private const int Largest = 2048;

        /// <summary>
        /// How strongly the game's green picture, with its roads, towns and airfields, is drawn over the terrain: 0 is not at
        /// all. Mixed in once per map, so a later change of colour theme doesn't reach it.
        /// </summary>
        private const float OldPicture = 0f;

        /// <summary>Maps that keep the game's green picture in the cockpit, by the name of their settings object.</summary>
        private static readonly string[] KeepGreen = { };

        private static Sprite? terrain;
        private static Texture2D? from, made;

        /// <summary>The flat picture is tinted darker; the relief has its brightness in it already.</summary>
        private static Color tint = Tint;

        /// <summary>The relief for this map's picture is in place.</summary>
        private static bool finished;

        /// <summary>The terrain picture and its tint, for the back screens, whatever the game's map is showing; else null.</summary>
        public static (Sprite Sprite, Color Colour)? Picture => terrain != null ? (terrain, tint) : ((Sprite, Color)?)null;

        /// <summary>The game has loaded a map's pictures: make the terrain one for the back screens.</summary>
        private static void Loaded(MapSettings settings)
        {
            Texture2D? colours = KeepGreen.Contains(settings.name) ? null : settings.TerrainColorMap;
            // Not Unity's comparison: an unloaded texture from the last map would count as null.
            // The same map again after its relief was stopped half way: start it again.
            if (ReferenceEquals(colours, from) && made != null && !finished && !TerrainRelief.Running)
                TerrainRelief.Start(settings, colours!, made.width, made.height, Relief);
            if (!ReferenceEquals(colours, from))
            {
                if (terrain != null)
                    Object.Destroy(terrain);
                if (made != null)
                    Object.Destroy(made);
                terrain = null;
                tint = Tint;
                TerrainRelief.Cancel();
                made = colours == null ? null : Make(colours, settings.OceanBasecolor, OldPicture > 0f ? settings.MapImage : null);
                if (made != null)
                    terrain = Sprite.Create(made, new Rect(0f, 0f, made.width, made.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
                from = colours;
                finished = false;
                // The relief takes a moment; the flat picture shows until it's ready.
                if (made != null)
                    TerrainRelief.Start(settings, colours!, made.width, made.height, Relief);
                Plugin.Log.LogInfo(made == null ? $"Terrain map: {settings.name} keeps the game's picture in the cockpit."
                    : $"Terrain map: {settings.name}, terrain {colours!.width} by {colours.height}, sea {(settings.OceanBasecolor == null ? "none" : $"{settings.OceanBasecolor.width} by {settings.OceanBasecolor.height}")}, made {made.width} by {made.height}.");
            }
        }

        /// <summary>The relief picture is ready: it takes the flat one's place.</summary>
        private static void Relief(Texture2D picture)
        {
            if (terrain != null)
                Object.Destroy(terrain);
            if (made != null)
                Object.Destroy(made);
            made = picture;
            terrain = Sprite.Create(made, new Rect(0f, 0f, made.width, made.height), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
            tint = Color.white;
            finished = true;
        }

        /// <summary>The terrain with the sea over it, and the old picture faintly if OldPicture is above 0. Once per map.</summary>
        private static Texture2D Make(Texture2D land, Texture2D? sea, Sprite? old)
        {
            Texture2D size = sea != null ? sea : land;
            float down = Mathf.Min(1f, (float)Largest / Mathf.Max(size.width, size.height));
            int width = Mathf.Max(1, Mathf.RoundToInt(size.width * down)), height = Mathf.Max(1, Mathf.RoundToInt(size.height * down));
            Color32[] pixels = Read(land, width, height);
            if (sea != null)
            {
                Color32[] water = Read(sea, width, height);
                for (int i = 0; i < pixels.Length; i++)
                    if (water[i].b > water[i].r)
                        pixels[i] = water[i];
            }
            if (old != null)
            {
                Color32[] lines = Read(old.texture, width, height);
                Color tint = ThemeManager.Active.ColorTheme.MapBackground;
                for (int i = 0; i < pixels.Length; i++)
                    pixels[i] = Color32.Lerp(pixels[i], (Color)lines[i] * tint, OldPicture);
            }
            // Solid everywhere, land and sea, whatever the textures hold in their alpha.
            for (int i = 0; i < pixels.Length; i++)
                pixels[i].a = 255;
            // Mipmaps, so it doesn't shimmer when zoomed out.
            var picture = new Texture2D(width, height, TextureFormat.RGBA32, true) { name = land.name + " (cockpit map)", wrapMode = TextureWrapMode.Clamp };
            picture.SetPixels32(pixels);
            picture.Apply(true, true);
            return picture;
        }

        /// <summary>A sprite's own part of its texture at this size.</summary>
        internal static Color32[] Read(Sprite sprite, int width, int height)
        {
            Texture2D sheet = sprite.texture;
            Rect part = sprite.textureRect;
            return Read(sheet, width, height, new Vector2(part.width / sheet.width, part.height / sheet.height), new Vector2(part.x / sheet.width, part.y / sheet.height));
        }

        /// <summary>A texture's pixels at this size, through the graphics card, so it works whether or not the game left it readable.</summary>
        internal static Color32[] Read(Texture texture, int width, int height) => Read(texture, width, height, Vector2.one, Vector2.zero);

        /// <summary>A texture's values as stored, whether it holds colours (sRGB) or data such as a mask (linear).</summary>
        internal static Color32[] ReadStored(Texture texture, int width, int height) =>
            Read(texture, width, height, Vector2.one, Vector2.zero, texture.isDataSRGB ? RenderTextureReadWrite.sRGB : RenderTextureReadWrite.Linear);

        internal static Color32[] Read(Texture texture, int width, int height, Vector2 scale, Vector2 offset, RenderTextureReadWrite space = RenderTextureReadWrite.sRGB)
        {
            RenderTexture copy = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32, space);
            RenderTexture before = RenderTexture.active;
            try
            {
                Graphics.Blit(texture, copy, scale, offset);
                RenderTexture.active = copy;
                var read = new Texture2D(width, height, TextureFormat.RGBA32, false);
                read.ReadPixels(new Rect(0f, 0f, width, height), 0, 0, false);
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

        [HarmonyPatch(typeof(DynamicMap), nameof(DynamicMap.LoadMapImage))]
        private static class OnLoad
        {
            private static void Postfix(MapSettings mapSettings) => CrewScreens.Try("terrain map", () => Loaded(mapSettings));
        }
    }
}
