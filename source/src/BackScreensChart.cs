using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace NOMultiCrewTogether
{
    /// <summary>Back screens: drawing the map with its marks.</summary>
    internal static partial class BackScreens
    {
        private static void DrawChart(Aircraft? aircraft)
        {
            DynamicMap map = SceneSingleton<DynamicMap>.i;
            if (aircraft == null || chart == null || map == null || map.mapImage == null || map.mapDimension <= 0f || map.mapDisplayFactor <= 0f)
                return;
            Image image = map.mapImage.GetComponent<Image>();
            GlobalPosition at = aircraft.GlobalPosition();
            float perMetre = ChartWidth / across;
            Vector2 On(float x, float z) => new Vector2(ChartWidth / 2f + (x - at.x - moved.x) * perMetre, ChartHeight / 2f - (z - at.z - moved.y) * perMetre);

            RenderTexture before = RenderTexture.active;
            RenderTexture.active = chart;
            GL.PushMatrix();
            GL.LoadPixelMatrix(0f, ChartWidth, ChartHeight, 0f);
            GL.Clear(true, true, Color.black);
            try
            {
                if (image != null && image.sprite != null)
                {
                    // The picture is the whole map with the middle of the world in its middle, as DynamicMap.GetCursorCoordinates has it.
                    // Not always square: Ignus is twice as wide as it is tall.
                    Vector2 size = image.rectTransform.sizeDelta * (map.mapDimension / 900f);
                    span = Mathf.Max(size.x, size.y);
                    Vector2 corner = On(-size.x / 2f, size.y / 2f);
                    // The terrain, whether or not the game's own map is open full screen.
                    (Sprite sprite, Color colour) = TerrainMap.Picture ?? (image.sprite, image.color);
                    Draw(new Rect(corner.x, corner.y, size.x * perMetre, size.y * perMetre), sprite, colour);
                }
                foreach (MapIcon icon in map.mapIcons)
                {
                    if (!(icon is UnitMapIcon) || icon == null || !icon.gameObject.activeSelf || icon.iconImage == null || icon.iconImage.sprite == null || !icon.iconImage.enabled)
                        continue;
                    // Where the game's own map has it, which for the other side is where it was last seen.
                    Vector3 shown = icon.iconImage.transform.localPosition / map.mapDisplayFactor;
                    // With an outline and without a black square, as on the cockpit map.
                    Sprite drawn = MapIcons.Cockpit(icon.iconImage.sprite);
                    Mark(On(shown.x, shown.y), IconSize * MapIcons.Grow(drawn).x, drawn, icon.iconImage.color);
                }
            }
            finally
            {
                GL.PopMatrix();
                RenderTexture.active = before;
            }
        }

        private static Rect Around(Vector2 middle, float size) => new Rect(middle.x - size / 2f, middle.y - size / 2f, size, size);

        private static void Mark(Vector2 middle, float size, Sprite sprite, Color colour)
        {
            if (middle.x < -size || middle.y < -size || middle.x > ChartWidth + size || middle.y > ChartHeight + size)
                return;
            Draw(Around(middle, size), sprite, colour);
        }

        /// <summary>A sprite, which may be one of several on a sheet. Graphics.DrawTexture doubles its colour.</summary>
        private static void Draw(Rect where, Sprite sprite, Color colour)
        {
            Texture2D sheet = sprite.texture;
            Rect part = sprite.textureRect;
            var source = new Rect(part.x / sheet.width, part.y / sheet.height, part.width / sheet.width, part.height / sheet.height);
            Graphics.DrawTexture(where, sheet, source, 0, 0, 0, 0, colour * 0.5f);
        }
    }
}
