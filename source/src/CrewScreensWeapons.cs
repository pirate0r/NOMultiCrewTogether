using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Mirage;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using UnityEngine;
using Object = UnityEngine.Object;

namespace NOMultiCrewTogether
{
    /// <summary>Crew screens: the weapon a crew member has picked, and picking the next one.</summary>
    internal static partial class CrewScreens
    {
        /// <summary>The jammers and weapons the pilot handed to this crew member.</summary>
        private static List<WeaponStation> Handed(uint me, Crew crew) => aircraft!.weaponStations
            .Where(s => crew.Controls(me, CrewRules.IsJammer(s) ? CrewSystem.Jamming : Crew.Weapon(s.Number))).ToList();

        /// <summary>What this crew member shoots with now: their turret, else something the pilot handed over.</summary>
        private static WeaponStation? CurrentStation(uint me, Crew crew)
        {
            if (crew.TurretOf(me) >= 0)
                return CrewTurrets.StationOf(me);
            return CurrentHanded(me, crew);
        }

        private static WeaponStation? CurrentHanded(uint me, Crew crew)
        {
            List<WeaponStation> handed = Handed(me, crew);
            return picked != null && handed.Contains(picked) ? picked : handed.FirstOrDefault();
        }

        /// <summary>
        /// What a weapon key gives from a seat: the next turret nobody else has, jammer or weapon. Without those there's an
        /// empty step, so the pilot can have the turret back. Held is the turret they have, Passed those others do.
        /// </summary>
        private static (int Turret, WeaponStation? Station, int Held, List<int> Passed) NextWeapon(uint me, Crew crew, int step)
        {
            List<(int Turret, WeaponStation? Station)> choices = Enumerable.Range(0, Math.Min(crew.Kinds.Length, crew.Turrets.Length))
                .Where(i => crew.Kinds[i] != TurretKind.Manned && CrewRules.TurretUsable(aircraft!, i))
                .Select(i => (i, (WeaponStation?)null))
                .Concat(Handed(me, crew).Select(station => (-1, (WeaponStation?)station)).DefaultIfEmpty((-1, null))).ToList();

            // The host's answer takes a moment, and a second press goes on from what the first one asked for.
            int held = Time.unscaledTime < asked.Until ? asked.Turret : crew.TurretOf(me);
            int at = Mathf.Max(0, choices.IndexOf(held >= 0 ? (held, null) : (-1, CurrentHanded(me, crew))));
            var passed = new List<int>();
            do
            {
                at = (at + step + choices.Count) % choices.Count;
                int next = choices[at].Turret;
                if (next < 0 || crew.Turrets[next] == 0 || crew.Turrets[next] == me)
                    break;
                passed.Add(next);
            }
            while (passed.Count < choices.Count);
            return (choices[at].Turret, choices[at].Station, held, passed);
        }

        private static void PickWeapon(uint me, Crew crew, int step)
        {
            (int turret, WeaponStation? next, int held, List<int> passed) = NextWeapon(me, crew, step);
            if (passed.Count > 0)
                CrewClient.Show(string.Join(" ", passed.Select(i => $"{CrewHud.NameOf(crew.Turrets[i])} has the {CrewRules.TurretName(aircraft!, i)}.")));
            else if (turret < 0 && held < 0 && next == null)
                CrewClient.Show(crew.Kinds.Any(kind => kind != TurretKind.Manned) ? "Turret destroyed." : "No turret fitted.");
            if (turret < 0)
                picked = next;
            if (turret == held)
                return;
            asked = (turret, Time.unscaledTime + AnswerTime);
            CrewClient.Send(CrewAction.SelectTurret, (uint)(turret + 1));
        }

        /// <summary>The turret of this station a crew member may take: theirs, else a free one. -1 for none.</summary>
        private static int TurretAt(uint me, Crew crew, WeaponStation station)
        {
            List<TurretMount> mounts = CrewRules.Turrets(aircraft!);
            return Enumerable.Range(0, Math.Min(mounts.Count, Math.Min(crew.Kinds.Length, crew.Turrets.Length)))
                .Where(i => mounts[i].Station == station && crew.Kinds[i] != TurretKind.Manned && CrewRules.TurretUsable(aircraft!, i))
                .OrderBy(i => crew.Turrets[i] == me ? 0 : crew.Turrets[i] == 0 ? 1 : 2).DefaultIfEmpty(-1).First();
        }

        /// <summary>For the weapon wheel: what a weapon key could give them.</summary>
        public static bool CanPick(uint me, Crew crew, WeaponStation station) =>
            aircraft != null && (TurretAt(me, crew, station) >= 0 || Handed(me, crew).Contains(station));

        /// <summary>For the weapon wheel: what a weapon key does, for the one they pointed at.</summary>
        public static void Pick(uint me, Crew crew, WeaponStation station)
        {
            if (aircraft == null)
                return;
            int turret = TurretAt(me, crew, station);
            if (turret >= 0)
            {
                if (crew.Turrets[turret] != 0 && crew.Turrets[turret] != me)
                    CrewClient.Show($"{CrewHud.NameOf(crew.Turrets[turret])} has the {CrewRules.TurretName(aircraft, turret)}.");
                else if (crew.TurretOf(me) != turret)
                {
                    asked = (turret, Time.unscaledTime + AnswerTime);
                    CrewClient.Send(CrewAction.SelectTurret, (uint)(turret + 1));
                }
                return;
            }
            if (!Handed(me, crew).Contains(station))
                return;
            picked = station;
            if (crew.TurretOf(me) >= 0)
            {
                asked = (-1, Time.unscaledTime + AnswerTime);
                CrewClient.Send(CrewAction.SelectTurret, 0);
            }
        }

        /// <summary>For the crew list: what the game's next weapon key does now, or nothing.</summary>
        public static string NextWeaponText(uint me, Crew crew)
        {
            if (aircraft == null || crew.SeatOf(me) < 0)
                return "";
            (int turret, WeaponStation? next, int held, _) = NextWeapon(me, crew, 1);
            if (turret >= 0)
                return turret == held ? "" : $"Use the {CrewRules.TurretName(aircraft, turret)}";
            if (next != null)
                return held < 0 && next == CurrentHanded(me, crew) ? "" : $"Use the {next.WeaponInfo.weaponName}";
            return held >= 0 ? $"Let go of the {CrewRules.TurretName(aircraft, held)}" : "";
        }

        private static void ShowStation(WeaponStation? show)
        {
            if (station != show)
            {
                station = show;
                Try("weapon display", () => CrewWeaponDisplay.Refresh(aircraft!.weaponManager, IsOurs));
                SendTargets();
            }
            // Against the HUD itself, because the game puts the pilot's weapon there after a rearm.
            CombatHUD hud = SceneSingleton<CombatHUD>.i;
            if (hud.GetWeaponStation() != show)
                hud.ShowWeaponStation(show);
        }
    }
}
