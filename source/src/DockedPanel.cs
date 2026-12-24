using System;
using BepInEx.Configuration;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>A window of ours that can be dragged, sticks to the edges of the screen, and remembers where it was left.</summary>
    internal sealed class DockedPanel
    {
        /// <summary>This close to an edge of the screen, it goes to it and stays there.</summary>
        private const float DockWithin = 20f;

        private readonly int id;
        private readonly float width;
        private readonly Func<ConfigEntry<float>> across;
        private readonly Func<ConfigEntry<float>> down;

        private Rect area;

        /// <summary>Its size when last drawn, to put it in place before it's drawn again.</summary>
        private Vector2 drawn;

        /// <summary>The edges it's docked to: -1 for left or top, 1 for right or bottom, 0 for neither.</summary>
        private (int X, int Y) dock;
        private bool moved;
        private bool dragged;

        /// <summary>Where it goes each frame instead, in the panel's units, while this gives a place. Dragging it calls Dragged.</summary>
        public Func<Vector2?>? Follow;
        public Action? Dragged;

        /// <summary>In the panel's units, as Follow gives places.</summary>
        public static Vector2 Units(Vector2 pixels) => pixels / Scale;

        public static Vector2 ScreenUnits => ScreenSize;

        /// <summary>The mouse button went down on the window itself, not on something in it or on another one.</summary>
        private bool grabbed;

        public DockedPanel(int id, float width, Func<ConfigEntry<float>> across, Func<ConfigEntry<float>> down)
        {
            this.id = id;
            this.width = width;
            this.across = across;
            this.down = down;
            area = new Rect(0f, 0f, width, 0f);
        }

        private static float Scale => Mathf.Max(1f, Screen.height / 1080f);

        private static Vector2 ScreenSize => new Vector2(Screen.width, Screen.height) / Scale;

        /// <summary>In screen pixels from the top left.</summary>
        public Rect Pixels => new Rect(area.position * Scale, area.size * Scale);

        public bool UnderMouse => Pixels.Contains(new Vector2(Input.mousePosition.x, Screen.height - Input.mousePosition.y));

        /// <summary>To where it was left.</summary>
        public void Place()
        {
            float x = across().Value, y = down().Value;
            dock = (x <= 0f ? -1 : x >= 1f ? 1 : 0, y <= 0f ? -1 : y >= 1f ? 1 : 0);
            area.position = new Vector2(x, y) * ScreenSize;
        }

        public void SavePlace()
        {
            if (!moved)
                return;
            moved = false;
            Vector2 size = ScreenSize;
            across().Value = Part(dock.X, area.x / size.x);
            down().Value = Part(dock.Y, area.y / size.y);

            static float Part(int side, float at) => side == 0 ? Mathf.Clamp(at, 0.001f, 0.999f) : side < 0 ? 0f : 1f;
        }

        /// <summary>Along one direction: whether it's at an edge after being moved, and where that puts it.</summary>
        private static (int Side, float At) Dock(int side, float at, float most, bool dragged)
        {
            most = Mathf.Max(0f, most);
            if (dragged)
                side = at < DockWithin ? -1 : at > most - DockWithin ? 1 : 0;
            return (side, side == 0 ? Mathf.Clamp(at, 0f, most) : side < 0 ? 0f : most);
        }

        /// <param name="movable">Only then does holding the mouse button move it, which is also the trigger.</param>
        public void Draw(GUIStyle style, Action contents, bool movable)
        {
            Matrix4x4 before = GUI.matrix;
            GUISkin skin = GUI.skin;
            GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1f));
            GUI.skin = CrewLook.Skin;
            // Height 0 lets it fit what's in it, which changes as people come and go.
            area.height = 0f;
            if (Follow?.Invoke() is Vector2 follow && !grabbed)
            {
                // Docked to the right and kept on screen before it's drawn, at the size it had last time.
                float wide = Mathf.Max(width, drawn.x);
                area.position = new Vector2(Mathf.Max(0f, ScreenSize.x - wide), Mathf.Clamp(follow.y, 0f, Mathf.Max(0f, ScreenSize.y - drawn.y)));
                dock = (1, 0);
            }
            Vector2 from = area.position;
            grabbed &= Input.GetMouseButton(0);
            area = GUILayout.Window(id, area, _ =>
            {
                contents();
                if (!movable)
                    return;
                // A button or slider has used the click by now.
                if (Event.current.type == EventType.MouseDown)
                    grabbed = true;
                GUI.DragWindow();
            }, "", style, GUILayout.Width(width));
            if (Event.current.type != EventType.Layout)
                drawn = area.size;
            // The window also moves by itself when its content changes.
            dragged |= grabbed && movable && area.position != from;
            // Its height isn't known yet while it's being laid out.
            if (Event.current.type != EventType.Layout)
            {
                moved |= dragged;
                if (dragged)
                    Dragged?.Invoke();
                // Its real width: what's in it can make it wider than asked, and then the right edge was out of reach.
                (dock.X, area.x) = Dock(dock.X, area.x, ScreenSize.x - Mathf.Max(width, area.width), dragged);
                (dock.Y, area.y) = Dock(dock.Y, area.y, ScreenSize.y - area.height, dragged);
                dragged = false;
            }
            if (!Input.GetMouseButton(0))
                SavePlace();
            GUI.skin = skin;
            GUI.matrix = before;
        }
    }
}
