using HarmonyLib;
using Mirage;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Missiles and bombs crew launch. In the game the host makes every missile anyway, once the pilot's PC says so. For crew
    /// the host launches right away. The game then tells every PC but the pilot's, so the mod tells that one.
    /// </summary>
    internal static class CrewLaunches
    {
        /// <summary>True while this PC launches what the host has launched already.</summary>
        private static readonly Mark following = new Mark();

        /// <summary>Whether the host launches these. The rest only works on the pilot's PC.</summary>
        public static bool ByHost(WeaponStation station)
        {
            foreach (Weapon weapon in station.Weapons)
            {
                if (!(weapon is MountedMissile))
                    return false;
            }
            // Without a time between launches the game sets off the whole station at once, as with a gun.
            return station.Weapons.Count > 0 && station.WeaponInfo.fireInterval > 0f;
        }

        public static void Launch(Aircraft aircraft, WeaponStation station, Unit? target, GlobalPosition aimpoint)
        {
            station.LaunchMount(aircraft, target, aimpoint);
            INetworkPlayer? pilot = aircraft.Identity.Owner;
            if (ByHost(station) && aircraft.IsServer && !aircraft.LocalSim && pilot != null && !pilot.IsHost)
                pilot.Send(new CrewLaunch { Aircraft = aircraft.persistentID.Id, Station = station.Number, Target = target != null ? target.persistentID.Id : 0 });
        }

        /// <summary>On the pilot's PC: the missile leaves the rail here too, with its weight and the ammunition.</summary>
        public static void Follow(CrewLaunch launch)
        {
            if (!CrewRules.TryGetAircraft(launch.Aircraft, out Aircraft aircraft) || launch.Station >= aircraft.weaponStations.Count)
                return;
            CrewRules.TryGetUnit(launch.Target, out Unit target);
            using (following.Begin())
                aircraft.weaponStations[launch.Station].LaunchMount(aircraft, target, default);
        }

        /// <summary>The game would ask the host to launch it, which it has.</summary>
        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.CmdLaunchMissile))]
        private static class LaunchedAlready
        {
            private static bool Prefix() => !following.On;
        }
    }
}
