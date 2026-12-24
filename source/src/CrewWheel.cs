using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;
using UnityEngine.UI;
using Object = UnityEngine.Object;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// The game's hold menus for crew: what they may do from their seat, and the turrets and weapons they may pick. Two more
    /// on the main one, with the game's own icons: the turret camera and next seat keys.
    /// They only show what works for that crew member right now. An empty one still opens.
    /// </summary>
    internal static class CrewWheel
    {
        private const RadialMenuAction.ActionType TurretCamera = (RadialMenuAction.ActionType)200;
        private const RadialMenuAction.ActionType ChangeSeat = (RadialMenuAction.ActionType)201;

        private static readonly AccessTools.FieldRef<RadialMenuMain, Aircraft> MenuAircraft = AccessTools.FieldRefAccess<RadialMenuMain, Aircraft>("aircraft");
        private static readonly AccessTools.FieldRef<RadialMenuMain, RadialMenuAction[]> Main = AccessTools.FieldRefAccess<RadialMenuMain, RadialMenuAction[]>("actionsMain");
        private static readonly AccessTools.FieldRef<RadialMenuMain, RadialMenuAction[]> Weapons = AccessTools.FieldRefAccess<RadialMenuMain, RadialMenuAction[]>("actionsWeapons");
        private static readonly AccessTools.FieldRef<RadialMenuMain, List<RadialMenuAction>> AllowedMain = AccessTools.FieldRefAccess<RadialMenuMain, List<RadialMenuAction>>("allowedActionsMain");
        private static readonly AccessTools.FieldRef<RadialMenuMain, List<RadialMenuAction>> AllowedWeapons = AccessTools.FieldRefAccess<RadialMenuMain, List<RadialMenuAction>>("allowedActionsWeapons");
        private static readonly AccessTools.FieldRef<RadialMenuMain, bool> ShowWeapons = AccessTools.FieldRefAccess<RadialMenuMain, bool>("showWeaponWheel");
        private static readonly AccessTools.FieldRef<RadialMenuMain, float> LastOpen = AccessTools.FieldRefAccess<RadialMenuMain, float>("lastOpen");
        private static readonly AccessTools.FieldRef<RadialMenuMain, Vector3> MousePos = AccessTools.FieldRefAccess<RadialMenuMain, Vector3>("mousePos");
        private static readonly AccessTools.FieldRef<RadialMenuAction, RadialMenuAction.ActionType> TypeOf = AccessTools.FieldRefAccess<RadialMenuAction, RadialMenuAction.ActionType>("actionType");
        private static readonly AccessTools.FieldRef<RadialMenuAction, Sprite> Icon = AccessTools.FieldRefAccess<RadialMenuAction, Sprite>("iconSprite");
        private static readonly Action<RadialMenuMain> SetupMain = AccessTools.MethodDelegate<Action<RadialMenuMain>>(AccessTools.Method(typeof(RadialMenuMain), "SetupMain"));
        private static readonly Action<RadialMenuMain> SetupWeapons = AccessTools.MethodDelegate<Action<RadialMenuMain>>(AccessTools.Method(typeof(RadialMenuMain), "SetupWeapons"));

        /// <summary>The menus are set up for this crew member, so their choices are theirs.</summary>
        private static bool open;
        private static bool building;
        private static RadialMenuAction? turretCamera, changeSeat;

        private static bool AsCrew(out Crew crew, out Player me, out Aircraft aircraft)
        {
            crew = CrewClient.Crew!;
            aircraft = null!;
            me = null!;
            return crew != null && GameManager.GetLocalPlayer(out me) && crew.IsCrew(me.NetId) && !crew.IsAway(me.NetId)
                && CrewRules.TryGetAircraft(crew.AircraftId, out aircraft) && aircraft != null;
        }

        [HarmonyPatch(typeof(RadialMenuMain), nameof(RadialMenuMain.OpenMenu))]
        private static class Opens
        {
            private static bool Prefix(RadialMenuMain __instance)
            {
                if (!AsCrew(out Crew crew, out Player me, out Aircraft aircraft))
                {
                    // Set up for the crew last time: the game sets them up again for its own aircraft.
                    if (open)
                        MenuAircraft(__instance) = null!;
                    open = false;
                    return true;
                }
                open = true;
                MenuAircraft(__instance) = aircraft;
                // What crew may do changes as the pilot hands things over, so every time.
                RadialMenuAction[] game = Main(__instance);
                List<WeaponStation> stations = aircraft.weaponStations;
                // The game makes an item for each weapon station when it sets the wheel up. It does that once per aircraft;
                // for crew it's every time, so last time's go.
                foreach (RadialMenuAction made in AllowedWeapons(__instance).Except(Weapons(__instance)).ToArray())
                {
                    if (made != null)
                        Object.Destroy(made);
                }
                building = true;
                try
                {
                    Main(__instance) = game.Concat(Extras(game.Concat(Weapons(__instance)).ToArray())).ToArray();
                    SetupMain(__instance);
                    aircraft.weaponStations = stations.Where(s => s != null && CrewScreens.CanPick(me.NetId, crew, s)).ToList();
                    SetupWeapons(__instance);
                }
                finally
                {
                    building = false;
                    Main(__instance) = game;
                    aircraft.weaponStations = stations;
                }
                // An empty one still opens, so they can see the key works.
                ShowWeapons(__instance) = true;
                foreach (RadialMenuAction action in AllowedMain(__instance).Concat(AllowedWeapons(__instance)))
                    action.UnHover();
                __instance.RefreshWeapons();
                LastOpen(__instance) = Time.realtimeSinceStartup;
                MousePos(__instance) = Input.mousePosition;
                return false;
            }
        }

        /// <summary>Turret camera and next seat, as copies of the game's turret and eject items from either menu, for their icons.</summary>
        private static IEnumerable<RadialMenuAction> Extras(RadialMenuAction[] game)
        {
            if (turretCamera == null && game.FirstOrDefault(a => a != null && TypeOf(a) == RadialMenuAction.ActionType.TurretAuto) is RadialMenuAction turret)
                turretCamera = Copy(turret, TurretCamera, "Turret camera");
            if (changeSeat == null && game.FirstOrDefault(a => a != null && TypeOf(a) == RadialMenuAction.ActionType.Eject) is RadialMenuAction eject)
                changeSeat = Copy(eject, ChangeSeat, "Change seat");
            if (turretCamera != null)
                yield return turretCamera;
            if (changeSeat != null)
                yield return changeSeat;
        }

        private static RadialMenuAction Copy(RadialMenuAction from, RadialMenuAction.ActionType type, string name)
        {
            RadialMenuAction copy = Object.Instantiate(from);
            Object.DontDestroyOnLoad(copy);
            TypeOf(copy) = type;
            copy.DisplayName = name;
            copy.Caution = false;
            return copy;
        }

        [HarmonyPatch(typeof(RadialMenuAction), nameof(RadialMenuAction.AllowedOnAircraft))]
        private static class Allowed
        {
            private static void Postfix(RadialMenuAction __instance, ref bool __result)
            {
                if (building && AsCrew(out Crew crew, out Player me, out Aircraft _))
                    __result = Shows(TypeOf(__instance), crew, me, __result);
            }
        }

        private static bool Shows(RadialMenuAction.ActionType type, Crew crew, Player me, bool game)
        {
            uint id = me.NetId;
            switch (type)
            {
                case RadialMenuAction.ActionType.Eject:
                case RadialMenuAction.ActionType.Nightvis:
                    return game;
                case RadialMenuAction.ActionType.Gear:
                case RadialMenuAction.ActionType.FlightAssist:
                case RadialMenuAction.ActionType.AutoHover:
                    return game && crew.Controls(id, CrewSystem.FlightControl);
                case RadialMenuAction.ActionType.Radar:
                    return game && crew.Controls(id, CrewSystem.Radar);
                case TurretCamera:
                    return TurretView.CanUse(crew, id);
                case ChangeSeat:
                    return true;
                // Engine is the pilot's. Turret auto and linked guns aren't in crew hands yet.
                default:
                    return false;
            }
        }

        [HarmonyPatch(typeof(RadialMenuAction), nameof(RadialMenuAction.TriggerAction))]
        private static class Chosen
        {
            private static bool Prefix(RadialMenuAction __instance, Aircraft aircraft)
            {
                if (!open || !AsCrew(out Crew crew, out Player me, out Aircraft aboard) || aircraft != aboard)
                    return true;
                CrewScreens.Try("hold menu", () => Do(__instance, crew, me, aboard));
                return false;
            }
        }

        /// <summary>What the same key does for crew.</summary>
        private static void Do(RadialMenuAction action, Crew crew, Player me, Aircraft aircraft)
        {
            switch (TypeOf(action))
            {
                case RadialMenuAction.ActionType.Eject:
                    CrewClient.Send(CrewAction.Eject);
                    break;
                case RadialMenuAction.ActionType.Nightvis:
                    NightVision.Toggle();
                    break;
                case RadialMenuAction.ActionType.Gear:
                    CrewClient.Send(CrewAction.ToggleGear);
                    break;
                case RadialMenuAction.ActionType.FlightAssist:
                    CrewClient.Send(CrewAction.ToggleFlightAssist);
                    break;
                case RadialMenuAction.ActionType.AutoHover:
                    CrewClient.Send(CrewAction.ToggleHover);
                    break;
                case RadialMenuAction.ActionType.Radar:
                    CrewClient.Send(CrewAction.ToggleRadar);
                    break;
                case RadialMenuAction.ActionType.SelectWeapon when action.weapon_number >= 0 && action.weapon_number < aircraft.weaponStations.Count:
                    CrewScreens.Pick(me.NetId, crew, aircraft.weaponStations[action.weapon_number]);
                    break;
                case TurretCamera when TurretView.CanUse(crew, me.NetId):
                    CrewClient.SwitchTurretView(me);
                    break;
                case ChangeSeat:
                    CrewClient.NextSeat();
                    break;
            }
        }

        /// <summary>The game's pointing at an item needs one, and an empty menu has none: it just closes when let go.</summary>
        [HarmonyPatch(typeof(RadialMenuMain), "CheckAction")]
        private static class Empty
        {
            private static bool Prefix(RadialMenuMain __instance, List<RadialMenuAction> allowedActions, string buttonName)
            {
                if (!open || allowedActions.Count > 0)
                    return true;
                if (!GameManager.playerInput.GetButton(buttonName))
                    __instance.CloseMenu();
                return false;
            }
        }
    }
}
