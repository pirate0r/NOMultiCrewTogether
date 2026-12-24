using System;
using NuclearOption.Networking;
using NuclearOption.UIStyleSystem;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The view goes to the aircraft's targeting camera, where crew pick a target or aim their turret by hand. A box low in
    /// the view shows the locked target, as on a Hammerhead's HUD. Not while they fly. With a turret, a second box under it
    /// shows what the gun can reach, where it points, what's in view and the target, also at a gun at the window.
    /// </summary>
    internal static class TurretView
    {
        /// <summary>Stays on from one weapon or seat to the next.</summary>
        public static bool On { get; private set; }

        public static void Toggle() => On = !On;

        public static void Check(Crew crew, uint me) => On &= CanUse(crew, me);

        /// <summary>From a seat, or at a gun at the window that's still there, and not while they fly.</summary>
        public static bool CanUse(Crew crew, uint me) =>
            !crew.IsAway(me) && !crew.Controls(me, CrewSystem.FlightControl)
            && (crew.SeatOf(me) > Crew.PilotSeat || (crew.TurretOf(me) >= 0 && !CrewTurrets.BrokenOff(me)));

        /// <summary>The turret whose camera they get, or CrewView.Targeting.</summary>
        public static int CameraOf(Crew crew, uint me) =>
            crew.TurretOf(me) >= 0 && !CrewTurrets.BrokenOff(me) ? crew.TurretOf(me) : CrewView.Targeting;

        /// <summary>Every frame. The view goes back to the seat when the gun or the camera has broken off.</summary>
        /// <returns>Whether it just went off.</returns>
        public static bool Lost(uint me)
        {
            bool gun = CrewView.AtTurret && CrewTurrets.BrokenOff(me);
            if (!On || !(gun || CrewView.CameraLost))
                return false;
            On = false;
            Plugin.Log.LogInfo($"Turret camera off: the {(gun ? "gun" : "camera")} is gone.");
            return true;
        }

        public static void Draw()
        {
            if (Event.current.type != EventType.Repaint || GameplayUI.UIHidden || !(CrewClient.Crew is Crew crew)
                || !GameManager.GetLocalPlayer(out Player player) || !CanUse(crew, player.NetId)
                || !CrewView.InSeat || DynamicMap.mapMaximized || !GameManager.flightControlsEnabled || RadialMenuMain.IsInUse())
                return;
            if (CrewScreens.Dark)
                return;
            Rect area = PictureArea();
            if (On && (CrewView.AtTurret || CrewView.AtTargetCamera))
                DrawPicture(area);
            if (CrewView.AtTurret && CrewTurrets.GunOf(player.NetId) is Turret gun && gun != null)
                GunLimits.Draw(gun, area.center.x, area.yMax + Gap * Screen.height, LimitsHeight * Screen.height);
        }

        // In parts of the screen's height: the box under the picture, and the space between the two and under both.
        private const float LimitsHeight = 0.11f;
        private const float Gap = 0.01f;

        /// <summary>
        /// The size of the PhysicalTargetScreen in the Hammerhead's own HUD, which is fixed to its nose. This one stays in
        /// the view, because a turret mostly looks elsewhere, and a bit higher, so the other box fits under it.
        /// </summary>
        private static Rect PictureArea()
        {
            float height = Screen.height * 0.202f;
            float width = height * 1.5f;
            return new Rect((Screen.width - width) / 2f, Screen.height * (1f - LimitsHeight - 2f * Gap) - height, width, height);
        }

        private static void DrawPicture(Rect area)
        {
            if (CrewScreens.TargetPicture(out Texture picture, out Texture? symbols))
            {
                // Without blending, because what a camera leaves in the picture's alpha means nothing here.
                GUI.DrawTexture(area, picture, ScaleMode.StretchToFill, false);
                if (symbols != null)
                    GUI.DrawTexture(area, symbols, ScaleMode.StretchToFill, true);
                return;
            }

            // The Hammerhead shows a crossed-out frame without a target.
            Color before = GUI.color;
            Matrix4x4 upright = GUI.matrix;
            float line = HudLines.Width;
            GUI.color = ThemeManager.Active.ColorTheme.AllClear;
            HudLines.Frame(area);
            float length = Mathf.Sqrt(area.width * area.width + area.height * area.height);
            float slope = Mathf.Atan2(area.height, area.width) * Mathf.Rad2Deg;
            foreach (float angle in new[] { slope, -slope })
            {
                GUIUtility.RotateAroundPivot(angle, area.center);
                HudLines.Fill(area.center.x - length / 2f, area.center.y - line / 2f, length, line);
                GUI.matrix = upright;
            }
            GUI.color = before;
        }
    }
}
