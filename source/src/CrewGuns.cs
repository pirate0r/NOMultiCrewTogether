using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NuclearOption.Networking;
using NuclearOption.PhysicalHUD;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Guns in crew hands. The shooter's PC fires them at once and decides what they hit, like the game does for a pilot. The
    /// host fires its own copy as soon as it hears of the trigger, and checks the hits against that. The pilot's PC fires
    /// too, for the recoil, the ammunition and everyone without the mod, but its bullets don't count.
    /// Guns that shoot guided shells work like before: the host makes those when the pilot's PC fires.
    /// </summary>
    internal static class CrewGuns
    {
        /// <summary>Above this the game tells other PCs about every single shot, and below only when a gun starts and stops.</summary>
        private const float ShotByShot = 0.2f;

        private static readonly AccessTools.FieldRef<Gun, MissileDefinition> Guided = AccessTools.FieldRefAccess<Gun, MissileDefinition>("guidedProjectile");
        private static readonly AccessTools.FieldRef<Gun, float> Interval = AccessTools.FieldRefAccess<Gun, float>("fireInterval");
        private static readonly AccessTools.FieldRef<Gun, int> Loaded = AccessTools.FieldRefAccess<Gun, int>("bulletsLoaded");
        private static readonly AccessTools.FieldRef<Gun, int> Magazines = AccessTools.FieldRefAccess<Gun, int>("magazines");
        private static readonly AccessTools.FieldRef<Gun, int> Capacity = AccessTools.FieldRefAccess<Gun, int>("magazineCapacity");
        private static readonly AccessTools.FieldRef<Gun, float> Reload = AccessTools.FieldRefAccess<Gun, float>("timeUntilReload");

        /// <summary>A gun in crew hands. Turret is null for one that's fixed to the aircraft.</summary>
        public readonly struct Held
        {
            public readonly uint Player;
            public readonly WeaponStation Station;
            public readonly Turret? Turret;
            public readonly GunTrigger Trigger;

            public Held(uint player, WeaponStation station, Turret? turret, GunTrigger trigger)
            {
                Player = player;
                Station = station;
                Turret = turret;
                Trigger = trigger;
            }
        }

        /// <summary>
        /// For each weapon station, how many shots this player's slow guns have fired, and how often they pulled the trigger of
        /// anything else. Counts up and wraps around.
        /// </summary>
        private static readonly byte[] Shots = new byte[byte.MaxValue + 1];

        public static byte ShotsOf(byte station) => Shots[station];

        private static bool shotToTell;

        /// <summary>Whether a slow gun has fired since the last time this was asked, so the others should hear now.</summary>
        public static bool TakeShotToTell()
        {
            bool tell = shotToTell;
            shotToTell = false;
            return tell;
        }

        /// <summary>The trigger of something that isn't a gun. If that message comes too late to be used, the next one still tells.</summary>
        public static void Pulled(byte station) => Shots[station]++;

        private static bool IsMe(uint player) => player != 0 && GameManager.GetLocalPlayer(out Player me) && me.NetId == player;

        /// <summary>Whether every PC involved can fire this by itself.</summary>
        private static bool FiresAnywhere(WeaponStation station)
        {
            foreach (Weapon weapon in station.Weapons)
            {
                if (!(weapon is Gun gun) || gun == null || Guided(gun) != null)
                    return false;
            }
            return station.Weapons.Count > 0;
        }

        private static Fires KindOf(WeaponStation station) => FiresAnywhere(station) ? Fires.PlainGuns : Fires.Other;

        /// <summary>A gun the game tells other PCs about shot by shot.</summary>
        private static bool IsSlow(Gun gun) => Interval(gun) > ShotByShot;

        /// <summary>Whether this PC fires a crew member's gun or turret from their trigger (FiringRule).</summary>
        public static bool FiresHere(Aircraft aircraft, WeaponStation station, uint player) =>
            FiringRule.FiresHere(KindOf(station), aircraft.LocalSim, aircraft.IsServer, IsMe(player));

        /// <summary>
        /// The same for a weapon the pilot handed to a crew member, which can be missiles or bombs the host launches. A
        /// turret is never asked this way.
        /// </summary>
        public static bool FiresHandedHere(Aircraft aircraft, WeaponStation station, uint player) =>
            FiringRule.FiresHere(CrewLaunches.ByHost(station) ? Fires.HostLaunched : KindOf(station), aircraft.LocalSim, aircraft.IsServer, IsMe(player));

        /// <summary>The gun that stands for all that fire together, or null when they aren't guns.</summary>
        private static Gun? Lead(WeaponStation station, Turret? turret)
        {
            foreach (Weapon weapon in station.Weapons)
            {
                if (weapon is Gun gun && gun != null && gun.IsAttached() && (turret == null || CrewTurrets.TurretOf(station, gun) == turret))
                    return gun;
            }
            return null;
        }

        public static bool IsGun(WeaponStation station) => Lead(station, null) != null;

        /// <summary>Whether a crew member's trigger makes the gun fire this frame.</summary>
        public static bool WantsFire(Held held)
        {
            float now = Time.unscaledTime;
            Gun? lead = Lead(held.Station, held.Turret);
            switch (FiringRule.Read(lead == null ? Fires.Other : KindOf(held.Station), IsMe(held.Player), lead != null && IsSlow(lead)))
            {
                case TriggerRead.Held:
                    return held.Trigger.IsHeld(now);
                case TriggerRead.Owed:
                    return held.Trigger.Owes(now);
                case TriggerRead.UntilShot:
                    return held.Trigger.UntilShot(now);
                default:
                    return held.Trigger.Once(now);
            }
        }

        private static Held? HolderOf(Aircraft aircraft, Gun gun) => CrewTurrets.HolderOf(aircraft, gun) ?? CrewPilot.HolderOf(aircraft, gun);

        /// <summary>
        /// With slow guns other PCs don't keep track of the magazine while the pilot shoots, only of the total. So when a crew
        /// member gets the gun it's worked out from that: the game only changes magazines when one is empty. Fast guns fire
        /// on every PC and count for themselves.
        /// </summary>
        public static void CountMagazines(Aircraft aircraft, WeaponStation station)
        {
            if (aircraft.LocalSim || !FiresAnywhere(station) || !(Lead(station, null) is Gun lead) || !IsSlow(lead))
                return;
            List<Gun> guns = station.Weapons.Cast<Gun>().ToList();
            if (guns.Sum(gun => gun.GetCurrentAmmo()) == station.Ammo || guns.Any(gun => Reload(gun) > 0f || Capacity(gun) <= 0))
                return;
            for (int i = 0; i < guns.Count; i++)
            {
                int total = station.Ammo / guns.Count + (i < station.Ammo % guns.Count ? 1 : 0);
                int loaded = total == 0 ? 0 : (total - 1) % Capacity(guns[i]) + 1;
                guns[i].ammo = total;
                Loaded(guns[i]) = loaded;
                Magazines(guns[i]) = (total - loaded) / Capacity(guns[i]);
            }
        }

        [HarmonyPatch(typeof(Gun), "SpawnBullet")]
        private static class CountShot
        {
            private static void Prefix(Gun __instance)
            {
                if (!(__instance.attachedUnit is Aircraft aircraft) || !(HolderOf(aircraft, __instance) is Held held))
                    return;
                // The host makes guided shells, also when the pilot's PC fired. It only knows the pilot's target for the gun.
                if (aircraft.IsServer && held.Turret == null && Guided(__instance) != null)
                    __instance.SetTarget(CrewMates.TargetsOf(held.Player, aircraft).FirstOrDefault());
                if (!FiresAnywhere(held.Station) || Lead(held.Station, held.Turret) != __instance)
                    return;
                held.Trigger.Shot();
                // A fast gun goes by the trigger. Its last shots come after the release and would look like another pull.
                if (!IsMe(held.Player) || !IsSlow(__instance))
                    return;
                Shots[held.Station.Number]++;
                shotToTell = true;
            }
        }

        /// <summary>
        /// With slow guns the pilot's PC sends how much is left after every shot. Counting here as well would take it off twice.
        /// </summary>
        [HarmonyPatch(typeof(WeaponStation), nameof(WeaponStation.UpdateLastFired))]
        private static class PilotCountsAmmo
        {
            private static bool Prefix(WeaponStation __instance)
            {
                if (!(__instance.OwnerUnit is Aircraft aircraft) || aircraft.LocalSim || !CrewRules.HasCrewSeats(aircraft)
                    || !FiresAnywhere(__instance) || !(Lead(__instance, null) is Gun lead) || !IsSlow(lead))
                    return true;
                __instance.LastFiredTime = Time.timeSinceLevelLoad;
                return false;
            }
        }

        /// <summary>Whose a bullet is. It stays theirs when the gun changes hands before it lands.</summary>
        private sealed class Shot
        {
            public readonly uint Player;
            public readonly byte Station;
            /// <summary>Fired by the player at this PC, so this is where it counts.</summary>
            public readonly bool Mine;

            public Shot(uint player, byte station)
            {
                Player = player;
                Station = station;
                Mine = IsMe(player);
            }
        }

        private static readonly ConditionalWeakTable<BulletSim.Bullet, Shot> Bullets = new ConditionalWeakTable<BulletSim.Bullet, Shot>();

        /// <summary>The shot being made right now, and the one that's being moved along.</summary>
        private static Shot? firing;
        private static Shot? flying;

        /// <summary>
        /// The game believes a hit when it fits a shot it wrote down in the last 5 seconds, one every 0.1 seconds for each
        /// aircraft. On the host every crew member gets a log of their own for each gun, which is the game's with the game's
        /// limits. That also tells whether the gun was theirs when they fired.
        /// </summary>
        private sealed class Log
        {
            private static readonly Type LogType = AccessTools.Inner(typeof(HitValidator), "FiringLog");
            private static readonly MethodInfo WriteShot = AccessTools.Method(LogType, "LogFiring");
            private static readonly MethodInfo CheckHit = AccessTools.Method(LogType, "HitValidated");

            public readonly Action<Vector3, Vector3> Write;
            public readonly Func<Vector3, Vector3, bool> Fits;

            public Log()
            {
                object log = Activator.CreateInstance(LogType, 0f);
                Write = (Action<Vector3, Vector3>)Delegate.CreateDelegate(typeof(Action<Vector3, Vector3>), log, WriteShot);
                Fits = (Func<Vector3, Vector3, bool>)Delegate.CreateDelegate(typeof(Func<Vector3, Vector3, bool>), log, CheckHit);
            }
        }

        private static readonly Dictionary<(uint Aircraft, uint Player, byte Station), Log> Logs = new Dictionary<(uint, uint, byte), Log>();

        /// <summary>Where the shot being made is written down, or null for the game's own log.</summary>
        private static Log? writing;

        private static readonly List<(uint Player, Unit Unit, Vector3 At, Vector3 Velocity, CrewHit Hit)> Claims =
            new List<(uint, Unit, Vector3, Vector3, CrewHit)>();

        public static void Clear()
        {
            Logs.Clear();
            Claims.Clear();
        }

        [HarmonyPatch(typeof(BulletSim), nameof(BulletSim.AddBullet))]
        private static class WhoseBullet
        {
            private static void Prefix(Unit ___owner, Gun ___gun, ref bool ___visualOnly)
            {
                firing = null;
                writing = null;
                if (!(___owner is Aircraft aircraft) || !CrewRules.HasCrewSeats(aircraft))
                    return;
                if (!(HolderOf(aircraft, ___gun) is Held held))
                {
                    // The game decides this when a gun first fires. By now someone else may be flying.
                    ___visualOnly = ___gun.ForceServerAuthority ? !aircraft.IsServer : aircraft.remoteSim;
                    return;
                }
                if (!FiresAnywhere(held.Station))
                    return;
                if (aircraft.IsServer)
                {
                    (uint, uint, byte) key = (aircraft.persistentID.Id, held.Player, held.Station.Number);
                    if (!Logs.TryGetValue(key, out writing))
                        writing = Logs[key] = new Log();
                }
                // The host decides what these hit, whoever fires them.
                if (!___gun.ForceServerAuthority)
                    firing = new Shot(held.Player, held.Station.Number);
            }

            private static void Finalizer()
            {
                firing = null;
                writing = null;
            }
        }

        [HarmonyPatch(typeof(HitValidator), nameof(HitValidator.LogFiring))]
        private static class OwnLog
        {
            private static bool Prefix(Vector3 position, Vector3 velocity)
            {
                if (writing == null)
                    return true;
                writing.Write(position, velocity);
                return false;
            }
        }

        [HarmonyPatch(typeof(BulletSim.Bullet), nameof(BulletSim.Bullet.TrajectoryTrace))]
        private static class OnlyTheShootersCount
        {
            private static void Prefix(BulletSim.Bullet __instance, ref bool visualOnly)
            {
                flying = firing;
                if (flying != null)
                    Bullets.AddOrUpdate(__instance, flying);
                else if (!Bullets.TryGetValue(__instance, out flying))
                    return;
                visualOnly = !flying!.Mine;
            }

            private static void Finalizer() => flying = null;
        }

        /// <summary>The game only lets the PC that flies the aircraft report a hit.</summary>
        [HarmonyPatch(typeof(Unit), nameof(Unit.RegisterHit))]
        private static class ReportHit
        {
            private static bool Prefix(Unit __instance, Unit hitUnit, Vector3 relativePos, Vector3 bulletVelocity, out Mark<uint[]?>.Scope __state)
            {
                __state = default;
                if (flying == null)
                    return true;
                ShowHit(hitUnit, relativePos);
                if (__instance.IsServer)
                {
                    __state = CrewScore.HitBy(new[] { flying.Player });
                    return true;
                }
                CrewClient.Send(new CrewHit
                {
                    Aircraft = __instance.persistentID.Id,
                    Station = flying.Station,
                    Unit = hitUnit.persistentID.Id,
                    At = NetworkFloatHelper.CompressIfValid(relativePos, true, "relativePos"),
                    Velocity = NetworkFloatHelper.CompressIfValid(bulletVelocity, true, "bulletVelocity"),
                });
                return false;
            }

            private static void Finalizer(Mark<uint[]?>.Scope __state) => __state.Dispose();
        }

        /// <summary>What the game does for the pilot.</summary>
        private static void ShowHit(Unit unit, Vector3 relativePos)
        {
            GlobalPosition at = unit.transform.TransformPoint(relativePos).ToGlobalPosition();
            if (SceneSingleton<HUDModeManager>.i.IsPhysical3D)
                SceneSingleton<PhysicalHMDCenter>.i.DisplayHit(at, unit);
            else
                SceneSingleton<CombatHUD>.i.DisplayHit(at, unit);
            IntensityTracker.i.OnHitmarker();
        }

        /// <summary>Host only: a crew member's PC says they hit something.</summary>
        public static void Claim(uint player, CrewHit hit)
        {
            if (Logs.ContainsKey((hit.Aircraft, player, hit.Station)) && UnitRegistry.TryGetUnit(new PersistentID { Id = hit.Unit }, out Unit unit)
                && NetworkFloatHelper.TryDecompress(hit.At, out Vector3 at, false, null)
                && NetworkFloatHelper.TryDecompress(hit.Velocity, out Vector3 velocity, false, null))
                Claims.Add((player, unit, at, velocity, hit));
        }

        /// <summary>Like the game, hits are settled in step with the physics.</summary>
        public static void FixedUpdate()
        {
            if (Claims.Count == 0)
                return;
            (uint, Unit, Vector3, Vector3, CrewHit)[] claims = Claims.ToArray();
            Claims.Clear();
            foreach ((uint player, Unit unit, Vector3 at, Vector3 velocity, CrewHit hit) in claims)
                CrewScreens.Try("hit", () => Settle(player, unit, at, velocity, hit));
        }

        private static void Settle(uint player, Unit unit, Vector3 at, Vector3 velocity, CrewHit hit)
        {
            if (unit == null || !CrewRules.TryGetAircraft(hit.Aircraft, out Aircraft aircraft) || hit.Station >= aircraft.weaponStations.Count
                || !Logs.TryGetValue((hit.Aircraft, player, hit.Station), out Log log))
                return;
            Vector3 point = unit.transform.TransformPoint(at);
            if (!log.Fits(point - Datum.origin.position, velocity))
                return;
            WeaponInfo info = aircraft.weaponStations[hit.Station].WeaponInfo;
            using (CrewScore.HitBy(new[] { player }))
                DamageEffects.ArmorPenetrate(point, Vector3.ClampMagnitude(velocity, info.muzzleVelocity * 1.5f), info.muzzleVelocity,
                    info.pierceDamage, info.blastDamage, aircraft.persistentID);
        }
    }
}
