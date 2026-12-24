using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Puts each crew member's name under the last target they locked, over the HUD, and their initial under the others.
    /// </summary>
    internal static class TargetNames
    {
        private static readonly AccessTools.FieldRef<FlightHud, Canvas> HudCanvas = AccessTools.FieldRefAccess<FlightHud, Canvas>("canvas");

        private static GUIStyle? style;

        public static void Draw()
        {
            if (Event.current.type != EventType.Repaint || GameplayUI.UIHidden || DynamicMap.mapMaximized || BootHandler.IsBooting
                || CrewScreens.Dark || !(CrewClient.Crew is Crew crew) || crew.Adrift || !GameManager.GetLocalPlayer(out Player me))
                return;
            FlightHud flight = SceneSingleton<FlightHud>.i;
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            CameraStateManager view = SceneSingleton<CameraStateManager>.i;
            if (flight == null || HudCanvas(flight) == null || !HudCanvas(flight).gameObject.activeInHierarchy
                || hud == null || hud.aircraft == null || hud.aircraft.NetworkHQ == null || view == null)
                return;

            style ??= new GUIStyle(GUI.skin.label) { alignment = TextAnchor.UpperCenter, wordWrap = false, richText = false };
            style.fontSize = Mathf.Max(11, Screen.height / 80);
            foreach (IGrouping<Unit, string> target in crew.Members.Where(id => id != 0 && id != me.NetId).SelectMany(Marks).GroupBy(mark => mark.Unit, mark => mark.Text))
            {
                // Where the game has it, which isn't where it is once nobody sees it any more.
                if (!hud.aircraft.NetworkHQ.TryGetKnownPosition(target.Key, out GlobalPosition known))
                    continue;
                Vector3 at = view.mainCamera.WorldToScreenPoint(known.ToLocalPosition());
                if (at.z <= 0f)
                    continue;
                var text = new GUIContent(string.Join(", ", target));
                Vector2 size = style.CalcSize(text);
                var area = new Rect(at.x - size.x / 2f, Screen.height - at.y + Screen.height * 0.015f, size.x, size.y);
                style.normal.textColor = Color.black;
                style.Draw(new Rect(area.position + Vector2.one, area.size), text, false, false, false, false);
                style.normal.textColor = CrewLook.Orange;
                style.Draw(area, text, false, false, false, false);
            }
        }

        private static IEnumerable<(Unit Unit, string Text)> Marks(uint player)
        {
            string name = CrewHud.NameOf(player);
            // Not the bracket of a clan tag.
            string initial = name.Where(char.IsLetterOrDigit).DefaultIfEmpty('?').First().ToString();
            return CrewMates.UnitsOf(player).Select((unit, i) => (unit, i == 0 ? name : initial));
        }
    }
}
