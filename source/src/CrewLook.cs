using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>The colors and text sizes of the crew window and the crew list.</summary>
    internal static class CrewLook
    {
        public static readonly Color Orange = Hex(0xf0b84a);
        private static readonly Color Text = Hex(0xe8edf0);
        private static readonly Color Muted = Hex(0x9fb0ba);

        private static GUISkin? skin;
        private static Texture2D windowBox = null!;
        private static Texture2D barBox = null!;
        private static Texture2D listBox = null!;
        private static float opacity;
        private static float listOpacity;

        // Each style makes the skin first if it isn't there yet: a window may measure its text before anything has drawn.
        private static GUIStyle _window = null!;
        private static GUIStyle _bar = null!;
        private static GUIStyle _title = null!;
        private static GUIStyle _tab = null!;
        private static GUIStyle _page = null!;
        private static GUIStyle _heading = null!;
        private static GUIStyle _urgent = null!;
        private static GUIStyle _small = null!;
        private static GUIStyle _note = null!;
        private static GUIStyle _row = null!;
        private static GUIStyle _number = null!;
        private static GUIStyle _list = null!;
        private static GUIStyle _line = null!;
        private static GUIStyle _strong = null!;
        private static GUIStyle _quiet = null!;
        private static GUIStyle _target = null!;
        private static GUIStyle _ask = null!;

        public static GUIStyle Window { get { _ = Skin; return _window; } private set => _window = value; }
        public static GUIStyle Bar { get { _ = Skin; return _bar; } private set => _bar = value; }
        public static GUIStyle Title { get { _ = Skin; return _title; } private set => _title = value; }
        public static GUIStyle Tab { get { _ = Skin; return _tab; } private set => _tab = value; }
        public static GUIStyle Page { get { _ = Skin; return _page; } private set => _page = value; }
        /// <summary>A section's name, with a line under it.</summary>
        public static GUIStyle Heading { get { _ = Skin; return _heading; } private set => _heading = value; }
        public static GUIStyle Urgent { get { _ = Skin; return _urgent; } private set => _urgent = value; }
        public static GUIStyle Small { get { _ = Skin; return _small; } private set => _small = value; }
        public static GUIStyle Note { get { _ = Skin; return _note; } private set => _note = value; }
        /// <summary>One row of a table.</summary>
        public static GUIStyle Row { get { _ = Skin; return _row; } private set => _row = value; }
        public static GUIStyle Number { get { _ = Skin; return _number; } private set => _number = value; }

        /// <summary>The crew list on the screen, and what's in it.</summary>
        public static GUIStyle List { get { _ = Skin; return _list; } private set => _list = value; }
        public static GUIStyle Line { get { _ = Skin; return _line; } private set => _line = value; }
        public static GUIStyle Strong { get { _ = Skin; return _strong; } private set => _strong = value; }
        public static GUIStyle Quiet { get { _ = Skin; return _quiet; } private set => _quiet = value; }
        public static GUIStyle Target { get { _ = Skin; return _target; } private set => _target = value; }
        public static GUIStyle Ask { get { _ = Skin; return _ask; } private set => _ask = value; }

        /// <summary>The game's own skin with ours over it, made once. Only while the window is drawn.</summary>
        public static GUISkin Skin
        {
            get
            {
                // Unity drops what isn't saved with a scene when it loads the next one, unless told not to.
                if (skin == null)
                    Make();
                return skin!;
            }
        }

        /// <summary>How much the window covers what's behind it. Its text and buttons stay as they are.</summary>
        public static void SetOpacity(float value)
        {
            _ = Skin;
            Fade(ref opacity, value, windowBox, barBox);
        }

        /// <summary>The same for the crew list.</summary>
        public static void SetListOpacity(float value)
        {
            _ = Skin;
            Fade(ref listOpacity, value, listBox);
        }

        private static void Fade(ref float now, float value, params Texture2D[] boxes)
        {
            if (value == now)
                return;
            now = value;
            foreach (Texture2D box in boxes)
            {
                Color[] colors = box.GetPixels();
                for (int i = 0; i < colors.Length; i++)
                    colors[i].a = value;
                box.SetPixels(colors);
                box.Apply();
            }
        }

        private static Color Hex(int rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);

        /// <summary>One color, or none, with a line of another on the sides asked for.</summary>
        private static Texture2D Box(int? fill, int? line, bool top = true, bool sides = true, bool bottom = true)
        {
            var box = new Texture2D(3, 3, TextureFormat.RGBA32, false) { filterMode = FilterMode.Point, hideFlags = HideFlags.HideAndDontSave };
            for (int x = 0; x < 3; x++)
            {
                for (int y = 0; y < 3; y++)
                {
                    bool edge = (y == 2 && top) || (y == 0 && bottom) || (x != 1 && sides);
                    box.SetPixel(x, y, (edge ? line : fill) is int rgb ? Hex(rgb) : Color.clear);
                }
            }
            box.Apply();
            return box;
        }

        private static void Paint(GUIStyle style, Texture2D back, Color text)
        {
            style.border = new RectOffset(1, 1, 1, 1);
            foreach (GUIStyleState state in new[] { style.normal, style.hover, style.active, style.focused, style.onNormal, style.onHover, style.onActive, style.onFocused })
            {
                state.background = back;
                state.textColor = text;
            }
        }

        private static void Make()
        {
            skin = Object.Instantiate(GUI.skin);
            skin.hideFlags = HideFlags.HideAndDontSave;
            var none = new RectOffset(0, 0, 0, 0);

            GUIStyle label = skin.label;
            label.fontSize = 12;
            label.alignment = TextAnchor.MiddleLeft;
            label.wordWrap = true;
            label.richText = false;
            label.padding = new RectOffset(0, 0, 3, 3);
            label.margin = new RectOffset(0, 4, 0, 0);
            label.normal.textColor = label.hover.textColor = Text;

            GUIStyle button = skin.button;
            button.fontSize = 12;
            button.alignment = TextAnchor.MiddleCenter;
            button.richText = false;
            button.wordWrap = false;
            button.clipping = TextClipping.Clip;
            button.padding = new RectOffset(7, 7, 1, 2);
            button.margin = new RectOffset(0, 4, 2, 2);
            Paint(button, Box(0x28323a, 0x46535c), Text);
            button.hover.background = button.active.background = Box(0x35424c, 0x6b7c87);
            Texture2D chosen = Box(0x2f7d4f, 0x4fae76);
            foreach (GUIStyleState on in new[] { button.onNormal, button.onHover, button.onActive, button.onFocused })
            {
                on.background = chosen;
                on.textColor = Color.white;
            }

            GUIStyle slider = skin.horizontalSlider;
            Paint(slider, Box(0x46535c, 0x46535c), Text);
            slider.fixedHeight = 4f;
            slider.margin = new RectOffset(0, 8, 9, 5);
            GUIStyle thumb = skin.horizontalSliderThumb;
            Paint(thumb, Box(0xe8edf0, 0xe8edf0), Text);
            thumb.fixedWidth = 6f;
            thumb.fixedHeight = 12f;
            thumb.overflow = none;
            thumb.padding = new RectOffset(3, 3, 0, 0);
            thumb.margin = new RectOffset(0, 0, -4, 0);

            Window = new GUIStyle { padding = none };
            windowBox = Box(0x14191d, 0x3b464e);
            Paint(Window, windowBox, Text);
            Bar = new GUIStyle { padding = new RectOffset(8, 4, 1, 1) };
            barBox = Box(0x1e262b, 0x3b464e, bottom: false);
            Paint(Bar, barBox, Text);
            opacity = 1f;
            Title = new GUIStyle(label) { fontSize = 13, fontStyle = FontStyle.Bold, wordWrap = false };
            Tab = new GUIStyle(button) { padding = new RectOffset(8, 8, 2, 3), margin = new RectOffset(0, 0, 0, 0) };
            Paint(Tab, Box(null, null), Muted);
            Tab.hover.textColor = Color.white;
            Texture2D current = Box(0x3c4a54, 0x3c4a54);
            foreach (GUIStyleState on in new[] { Tab.onNormal, Tab.onHover, Tab.onActive, Tab.onFocused })
            {
                on.background = current;
                on.textColor = Color.white;
            }
            Page = new GUIStyle { padding = new RectOffset(8, 8, 2, 6) };
            Heading = new GUIStyle(label) { fontSize = 11, fontStyle = FontStyle.Bold, padding = new RectOffset(0, 0, 1, 2), margin = new RectOffset(0, 0, 5, 1) };
            Paint(Heading, Box(null, 0x3b464e, top: false, sides: false), Muted);
            Urgent = new GUIStyle(Heading);
            Paint(Urgent, Heading.normal.background, Orange);
            Small = new GUIStyle(label) { fontSize = 11 };
            Small.normal.textColor = Small.hover.textColor = Muted;
            Note = new GUIStyle(label);
            Note.normal.textColor = Note.hover.textColor = Orange;
            Row = new GUIStyle { padding = new RectOffset(0, 0, 0, 1) };
            Paint(Row, Box(null, 0x2a343a, top: false, sides: false), Text);
            Number = new GUIStyle(label) { fontSize = 11, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(0, 0, 1, 1), margin = new RectOffset(0, 5, 2, 2), wordWrap = false };
            Paint(Number, Box(0x28323a, 0x46535c), Text);

            List = new GUIStyle { padding = new RectOffset(8, 8, 3, 5) };
            listBox = Box(0x14191d, 0x3b464e);
            Paint(List, listBox, Text);
            listOpacity = 1f;
            Line = new GUIStyle(label) { wordWrap = false, clipping = TextClipping.Clip };
            Strong = new GUIStyle(Line) { fontStyle = FontStyle.Bold };
            Quiet = new GUIStyle(Line);
            Quiet.normal.textColor = Quiet.hover.textColor = Muted;
            Target = new GUIStyle(Line);
            Target.normal.textColor = Target.hover.textColor = Orange;
            Ask = new GUIStyle(label) { fontStyle = FontStyle.Bold };
            Ask.normal.textColor = Ask.hover.textColor = Orange;
        }
    }
}
