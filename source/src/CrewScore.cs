using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Host only: kills made with a crew member's turret or weapon pay them instead of the pilot. The game already splits a kill
    /// between aircraft by damage. This splits one aircraft's part the same way, so the total stays the game's.
    /// </summary>
    internal static class CrewScore
    {
        /// <summary>Who has been firing what, by aircraft. Only aircraft where a crew member has fired.</summary>
        private static readonly Dictionary<uint, Dictionary<WeaponInfo, Shooters>> Fired = new Dictionary<uint, Dictionary<WeaponInfo, Shooters>>();

        /// <summary>Goes with the game's own damage list of a unit, so both start over together when it's repaired.</summary>
        private static readonly ConditionalWeakTable<Dictionary<PersistentID, float>, KillShares> Shares =
            new ConditionalWeakTable<Dictionary<PersistentID, float>, KillShares>();

        private static readonly AccessTools.FieldRef<Unit, Dictionary<PersistentID, float>?> DamageTo =
            AccessTools.FieldRefAccess<Unit, Dictionary<PersistentID, float>?>("damageCredit");

        /// <summary>
        /// Stands for the AI as a shooter, in an aircraft a player handed to it. Its shots are kept apart like a crew
        /// member's, and its part of a kill is paid to nobody, since there is no player to pay. No player has this id.
        /// </summary>
        public const uint AiShooter = uint.MaxValue;

        /// <summary>Who fires that station: the crew member who holds it, the AI where it flies for a player, or 0 for the pilot.</summary>
        public static uint ShooterOf(Aircraft aircraft, WeaponStation station)
        {
            uint player = CrewPilot.ShooterOf(aircraft, station);
            return player == 0 && AiCrew.FliesFor(aircraft) ? AiShooter : player;
        }

        /// <summary>That aircraft, if the AI flies it for this player right now.</summary>
        private static Aircraft? FlownFor(Player player, PersistentID dealer) =>
            AiCrew.OwnerOf(dealer.Id) == player.NetId && UnitRegistry.TryGetUnit(dealer, out Unit unit)
            && unit is Aircraft aircraft && !aircraft.disabled && AiCrew.FliesFor(aircraft) ? aircraft : null;

        /// <summary>
        /// The aircraft the AI flies for this player, among those that damaged the target. What they earn themselves counts
        /// for its landing bonus, unless they fly another by now, which gets it as the game has it.
        /// </summary>
        private static Aircraft? FlownFor(Player player, Dictionary<PersistentID, float> damage)
        {
            if (player.Aircraft != null && !player.Aircraft.disabled)
                return null;
            foreach (PersistentID dealer in damage.Keys)
            {
                if (FlownFor(player, dealer) is Aircraft aircraft)
                    return aircraft;
            }
            return null;
        }

        // Whose hit it is: three marks (Mark), each on for as long as the game's code it belongs to runs.

        /// <summary>Whose shot is doing damage right now, or null when no crew member's gun is.</summary>
        private static readonly Mark<uint[]?> shooters = new Mark<uint[]?>();

        /// <summary>Which crew member launched each missile and bomb, for those that crew did.</summary>
        private static readonly Dictionary<uint, uint[]> Launchers = new Dictionary<uint, uint[]>();

        /// <summary>A big blast goes on doing damage after the bomb is gone.</summary>
        private static readonly ConditionalWeakTable<Shockwave, uint[]> Shockwaves = new ConditionalWeakTable<Shockwave, uint[]>();

        /// <summary>Who launched the missile that's hitting something right now, or null when it's none of the crew's.</summary>
        private static readonly Mark<uint[]?> launcher = new Mark<uint[]?>();

        /// <summary>Who fired each missile that's still on its rail, 0 for the pilot. By the time it's off, the weapon may have changed hands.</summary>
        private static readonly ConditionalWeakTable<MountedMissile, object> FiredBy = new ConditionalWeakTable<MountedMissile, object>();

        /// <summary>The missile that's coming off its rail right now, or null.</summary>
        private static readonly Mark<MountedMissile?> leavingRail = new Mark<MountedMissile?>();

        private static uint[]? LauncherOf(PersistentID missile) => Launchers.TryGetValue(missile.Id, out uint[] who) ? who : null;

        // What is being paid for: the loss, the payment and the landing, each on while the game's code for it runs.

        /// <summary>The unit whose loss is being settled right now.</summary>
        private static readonly Mark<Unit?> lost = new Mark<Unit?>();

        /// <summary>The one record of a kill payment under way. The game's own paying code runs inside it and is read from here.</summary>
        private readonly struct Payment
        {
            /// <summary>A crew member gets their part right now, which must not be split again.</summary>
            public readonly bool ToCrew;
            /// <summary>The pilot whose kill is being split, or null.</summary>
            public readonly Player? Pilot;
            /// <summary>The aircraft the AI flies that it was earned in, whose landing bonus it counts for, or null.</summary>
            public readonly Aircraft? EarnedIn;

            public Payment(bool toCrew, Player? pilot, Aircraft? earnedIn)
            {
                ToCrew = toCrew;
                Pilot = pilot;
                EarnedIn = earnedIn;
            }

            /// <summary>The same, as a crew member's part.</summary>
            public Payment AsCrewPart() => new Payment(true, Pilot, EarnedIn);
        }

        private static readonly Mark<Payment> payment = new Mark<Payment>();

        /// <summary>How much of each aircraft's landing bonus its gunners earned, in the game's own sortie score.</summary>
        private static readonly KillShares Sorties = new KillShares();

        /// <summary>The pilot being paid for a landing right now, and how much of it is theirs.</summary>
        private static readonly Mark<(Player? Pilot, float Part)> landing = new Mark<(Player? Pilot, float Part)>();

        /// <summary>Whatever hits is theirs until the scope ends.</summary>
        public static Mark<uint[]?>.Scope HitBy(uint[]? who) => launcher.Begin(who);

        public static void Clear()
        {
            Fired.Clear();
            Launchers.Clear();
            foreach (uint aircraft in Sorties.Aircraft)
                Sorties.Remove(aircraft);
        }

        /// <summary>Remembers a shot. The player is 0 for the pilot.</summary>
        public static void Shot(Aircraft aircraft, WeaponInfo gun, uint player)
        {
            if (gun == null)
                return;
            uint id = aircraft.persistentID.Id;
            if (!Fired.TryGetValue(id, out Dictionary<WeaponInfo, Shooters> guns))
            {
                if (player == 0)
                    return;
                guns = Fired[id] = new Dictionary<WeaponInfo, Shooters>();
            }
            // The pilot's other guns too, in case one hits with the same figures as a gunner's.
            if (!guns.TryGetValue(gun, out Shooters who))
                who = guns[gun] = new Shooters();
            who.Fired(player, Time.timeSinceLevelLoad);
        }

        private static Dictionary<WeaponInfo, Shooters>? GunsOf(PersistentID dealer) =>
            Fired.Count > 0 && Fired.TryGetValue(dealer.Id, out Dictionary<WeaponInfo, Shooters> guns) ? guns : null;

        /// <summary>Everyone who was firing a gun with these figures, or null.</summary>
        private static uint[]? WhoFired(PersistentID dealer, System.Func<WeaponInfo, bool> fits) =>
            GunsOf(dealer) is Dictionary<WeaponInfo, Shooters> guns
                ? Shooters.Current(guns.Where(gun => fits(gun.Key)).Select(gun => gun.Value))
                : null;

        /// <summary>The gunner, if there is someone else than the pilot to settle with. Otherwise it stays the pilot's.</summary>
        private static Player? Payee(uint id, Player pilot)
        {
            Player? gunner = id == pilot.NetId ? null : CrewHost.PlayerById(id);
            return gunner != null && gunner.HQ != null ? gunner : null;
        }

        /// <summary>
        /// A hit reaches the host without a word on which gun it came from once the damage is done, but with that gun's
        /// figures, and those tell.
        /// </summary>
        [HarmonyPatch(typeof(DamageEffects), nameof(DamageEffects.ArmorPenetrate))]
        private static class Hit
        {
            private static void Prefix(float muzzleVelocity, float pierceDamage, float blastDamage, PersistentID dealerID, out Mark<uint[]?>.Scope __state) =>
                __state = shooters.Begin(launcher.Value ?? WhoFired(dealerID, gun => gun.muzzleVelocity == muzzleVelocity
                    && gun.pierceDamage == pierceDamage && gun.blastDamage == blastDamage));

            private static void Finalizer(Mark<uint[]?>.Scope __state) => __state.Dispose();
        }

        /// <summary>Shells that go off near the target. Part of a hit, the shooter is known already. A missile's blast is whoever launched it.</summary>
        [HarmonyPatch(typeof(DamageEffects), nameof(DamageEffects.BlastFrag))]
        private static class Blast
        {
            private static void Prefix(float blastYield, PersistentID dealerID, PersistentID missileID, out Mark<uint[]?>.Scope __state)
            {
                __state = default;
                if (missileID.IsValid)
                    __state = shooters.Begin(LauncherOf(missileID));
                else if (shooters.Value == null)
                    __state = shooters.Begin(WhoFired(dealerID, gun => gun.blastDamage == blastYield));
            }

            private static void Finalizer(Mark<uint[]?>.Scope __state) => __state.Dispose();
        }

        /// <summary>A missile comes off the rail a moment after the launch, and the game then only knows which aircraft it's from.</summary>
        [HarmonyPatch]
        private static class Launch
        {
            private static IEnumerable<MethodBase> TargetMethods() =>
                AccessTools.GetDeclaredMethods(typeof(Spawner)).Where(method => method.Name == nameof(Spawner.SpawnMissile));

            private static void Postfix(Missile __result, Unit owner)
            {
                if (__result == null)
                    return;
                // Submunitions are whoever's that launched the missile they came in.
                uint[]? who = owner is Missile carrier ? LauncherOf(carrier.persistentID) : null;
                if (owner is Aircraft aircraft)
                {
                    WeaponInfo info = __result.GetWeaponInfo();
                    WeaponStation station = aircraft.weaponStations.FirstOrDefault(s => s.WeaponInfo == info);
                    uint player = leavingRail.Value != null && FiredBy.TryGetValue(leavingRail.Value, out object by) ? (uint)by
                        : station == null ? 0 : ShooterOf(aircraft, station);
                    if (player == 0)
                        return;
                    Shot(aircraft, info, player);
                    who = new[] { player };
                }
                if (who != null)
                    Launchers[__result.persistentID.Id] = who;
            }
        }

        [HarmonyPatch(typeof(MountedMissile), nameof(MountedMissile.Fire))]
        private static class OntoTheRail
        {
            private static void Prefix(MountedMissile __instance, bool ___fired, Unit owner, WeaponStation weaponStation)
            {
                if (!___fired && owner is Aircraft aircraft && aircraft.IsServer)
                    FiredBy.AddOrUpdate(__instance, ShooterOf(aircraft, weaponStation));
            }
        }

        /// <summary>The missile appears at the end of this, and the game doesn't say which one on the rail it was.</summary>
        [HarmonyPatch]
        private static class OffTheRail
        {
            private static readonly MethodInfo Spawn = AccessTools.Method(typeof(Spawner), nameof(Spawner.SpawnMissile),
                new[] { typeof(GameObject), typeof(Vector3), typeof(Quaternion), typeof(Vector3), typeof(Unit), typeof(Unit) });

            private static MethodBase TargetMethod() => AccessTools.Method(AccessTools.Method(typeof(MountedMissile), "RailLaunch")
                .GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType, "MoveNext");

            private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code, MethodBase original)
            {
                bool found = false;
                foreach (CodeInstruction instruction in code)
                {
                    if (instruction.Calls(Spawn))
                    {
                        found = true;
                        yield return new CodeInstruction(OpCodes.Ldarg_0);
                        yield return new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(original.DeclaringType, "<>4__this"));
                        instruction.opcode = OpCodes.Call;
                        instruction.operand = AccessTools.Method(typeof(OffTheRail), nameof(SpawnFrom));
                    }
                    yield return instruction;
                }
                if (!found)
                {
                    Plugin.Log.LogError("A missile doesn't come off its rail the way it did. The game has probably been updated.");
                    SelfCheck.Fail(typeof(CrewScore));
                }
            }

            private static Missile SpawnFrom(Spawner spawner, GameObject prefab, Vector3 position, Quaternion rotation, Vector3 velocity,
                Unit target, Unit owner, MountedMissile rail)
            {
                using (leavingRail.Begin(rail))
                    return spawner.SpawnMissile(prefab, position, rotation, velocity, target, owner);
            }
        }

        /// <summary>What a missile does without saying which one it is.</summary>
        [HarmonyPatch]
        private static class MissileHits
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(Missile), "PenetrateObject");
                yield return AccessTools.Method(AccessTools.Inner(typeof(Missile), "Warhead"), "Detonate");
            }

            private static void Prefix(object __instance, object[] __args, out Mark<uint[]?>.Scope __state)
            {
                __state = default;
                if (Launchers.Count == 0)
                    return;
                Missile? missile = __instance as Missile;
                if (missile == null && __args[0] is Rigidbody body && body != null)
                    missile = body.GetComponent<Missile>();
                __state = launcher.Begin(missile != null ? LauncherOf(missile.persistentID) : null);
            }

            private static void Finalizer(Mark<uint[]?>.Scope __state) => __state.Dispose();
        }

        /// <summary>A lock on an aircraft counts as a little damage in the game.</summary>
        [HarmonyPatch]
        private static class MissileLocks
        {
            private static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(ARHSeeker), "DatalinkMode");
                yield return AccessTools.Method(typeof(IRSeeker), "IRLockCheck");
            }

            private static void Prefix(Missile ___missile, out Mark<uint[]?>.Scope __state) =>
                __state = Launchers.Count > 0 && ___missile != null ? shooters.Begin(LauncherOf(___missile.persistentID)) : default;

            private static void Finalizer(Mark<uint[]?>.Scope __state) => __state.Dispose();
        }

        [HarmonyPatch(typeof(Shockwave))]
        private static class BigBlast
        {
            [HarmonyPostfix, HarmonyPatch(nameof(Shockwave.SetOwner))]
            private static void Owned(Shockwave __instance)
            {
                if (launcher.Value != null)
                    Shockwaves.AddOrUpdate(__instance, launcher.Value);
            }

            [HarmonyPrefix, HarmonyPatch("Update")]
            private static void Before(Shockwave __instance, out Mark<uint[]?>.Scope __state) =>
                __state = Launchers.Count > 0 && Shockwaves.TryGetValue(__instance, out uint[] who) ? shooters.Begin(who) : default;

            [HarmonyFinalizer, HarmonyPatch("Update")]
            private static void After(Mark<uint[]?>.Scope __state) => __state.Dispose();
        }

        [HarmonyPatch(typeof(Laser), "FixedUpdate")]
        private static class Beam
        {
            private static void Prefix(Laser __instance, out Mark<uint[]?>.Scope __state) =>
                __state = Fired.Count > 0 && __instance.attachedUnit != null
                    ? shooters.Begin(WhoFired(__instance.attachedUnit.persistentID, gun => gun == __instance.info))
                    : default;

            private static void Finalizer(Mark<uint[]?>.Scope __state) => __state.Dispose();
        }

        [HarmonyPatch(typeof(Unit), nameof(Unit.RecordDamage))]
        private static class Damage
        {
            private static void Postfix(Unit __instance, PersistentID lastDamagedBy, float damageAmount)
            {
                // Something that blows up because of the hit does its damage under its own name.
                if (shooters.Value != null && GunsOf(lastDamagedBy) != null)
                    Shares.GetOrCreateValue(DamageTo(__instance)!).Add(lastDamagedBy.Id, shooters.Value, damageAmount);
            }
        }

        /// <summary>
        /// The game pays a player for everything their aircraft did. Takes out what its gunners did and pays it to them
        /// the same way, kill message included.
        /// </summary>
        [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.ReportKillAction))]
        private static class Pay
        {
            private static bool Prefix(Player player, Unit target, ref float factor, out Mark<Payment>.Scope __state)
            {
                __state = default;
                if (payment.Value.ToCrew || player == null || !(DamageTo(target) is Dictionary<PersistentID, float> damage))
                    return true;
                // What they earn as crew of an aircraft the AI flies for them counts for its landing bonus.
                Aircraft? flown = FlownFor(player, damage);
                if (Shares.TryGetValue(damage, out KillShares shares))
                {
                    // The AI's part, which nobody is paid.
                    float nobody = 0f;
                    var parts = new Dictionary<Player, float>();
                    // The aircraft each gunner earned it in, where the AI flies it. It's not the one its owner flies by now.
                    var earnedIn = new Dictionary<Player, Aircraft>();
                    foreach ((uint dealer, uint shooter, float part) in CrewParts(damage, shares, unit => unit.player == player && unit.GetHQ() != target.NetworkHQ))
                    {
                        if (shooter == AiShooter)
                        {
                            nobody += part;
                            continue;
                        }
                        if (!(Payee(shooter, player) is Player gunner))
                            continue;
                        parts.TryGetValue(gunner, out float before);
                        parts[gunner] = before + part;
                        if (FlownFor(player, new PersistentID { Id = dealer }) is Aircraft theirs)
                            earnedIn[gunner] = theirs;
                    }
                    factor -= parts.Values.Sum() + nobody;
                    foreach (KeyValuePair<Player, float> part in parts)
                        PayCrew(part.Key, target, part.Value, player, earnedIn.TryGetValue(part.Key, out Aircraft theirs) ? theirs : null);
                    // Nothing left for the pilot means no message either. The rest is rounding.
                    if ((parts.Count > 0 || nobody > 0f) && factor <= 0.0001f)
                        return false;
                }
                // The pilot's own part, paid by the game's code that follows.
                if (flown != null)
                    __state = payment.Begin(new Payment(false, null, flown));
                return true;
            }

            private static void Finalizer(Mark<Payment>.Scope __state) => __state.Dispose();
        }

        /// <summary>
        /// Crew's parts of a kill, of the aircraft that count (KillShares.Parts), for a player's aircraft and for one the
        /// AI flies alike. Worked out before anyone is paid.
        /// </summary>
        private static List<(uint Dealer, uint Gunner, float Part)> CrewParts(Dictionary<PersistentID, float> damage, KillShares shares, System.Func<PersistentUnit, bool> counts) =>
            shares.Parts(damage.Select(dealer => new KeyValuePair<uint, float>(dealer.Key.Id, dealer.Value)),
                id => UnitRegistry.TryGetPersistentUnit(new PersistentID { Id = id }, out PersistentUnit unit) && counts(unit));

        /// <summary>
        /// Pays a crew member their part of a kill the game's own way, kill message included. Pilot is whose kill is
        /// being split, and earnedIn the aircraft the AI flies that it counts for the landing bonus of; either can be null.
        /// </summary>
        private static void PayCrew(Player gunner, Unit target, float part, Player? pilot, Aircraft? earnedIn)
        {
            using (payment.Begin(new Payment(true, pilot, earnedIn)))
                gunner.HQ.ReportKillAction(gunner, target, part);
        }

        /// <summary>
        /// The game saves up the landing bonus on the aircraft a player flies, which crew don't have. So it goes on the
        /// pilot's, as it would without the mod, with a note of whose it is.
        /// </summary>
        [HarmonyPatch(typeof(FactionHQ), nameof(FactionHQ.RewardPlayer))]
        private static class Save
        {
            private static void Postfix(Player player, float rewardAllocation, float rewardScore)
            {
                Payment now = payment.Value;
                if ((now.Pilot is null && now.EarnedIn is null) || (player.Aircraft != null && !player.Aircraft.disabled))
                    return;
                Aircraft? aircraft = now.EarnedIn ?? now.Pilot?.Aircraft;
                if (aircraft == null || aircraft.disabled)
                    return;
                float earned = Mathf.Max(rewardAllocation, rewardScore);
                aircraft.NetworksortieScore = aircraft.sortieScore + earned;
                Sorties.Add(aircraft.persistentID.Id, new[] { player.NetId }, earned);
            }
        }

        /// <summary>
        /// The landing bonus, split by who earned it. Someone who left the aircraft still gets theirs. The pilot gets the
        /// part of anyone who left the match or the side.
        /// </summary>
        [HarmonyPatch(typeof(Aircraft), nameof(Aircraft.SuccessfulSortie))]
        private static class Landed
        {
            private static void Prefix(Aircraft __instance, out (List<KeyValuePair<Player, float>>? Parts, Mark<(Player? Pilot, float Part)>.Scope Scope) __state)
            {
                __state = default;
                IReadOnlyDictionary<uint, float> gunners = Sorties.Gunners(__instance.persistentID.Id);
                float all = __instance.sortieScore;
                if (gunners.Count == 0 || all <= 0f || __instance.Player == null)
                    return;
                List<KeyValuePair<Player, float>> parts = LandingParts(__instance, __instance.Player);
                __state = (parts, landing.Begin((__instance.Player, Mathf.Clamp01(1f - parts.Sum(s => gunners[s.Key.NetId]) / all))));
            }

            private static void Finalizer(Aircraft __instance, (List<KeyValuePair<Player, float>>? Parts, Mark<(Player? Pilot, float Part)>.Scope Scope) __state)
            {
                __state.Scope.Dispose();
                // The game starts over once it has paid.
                if (__state.Parts == null || __instance.sortieScore != 0f)
                    return;
                Sorties.Remove(__instance.persistentID.Id);
                PayLanding(__state.Parts);
            }
        }

        /// <summary>
        /// Each gunner's part of an aircraft's landing bonus, for those still on its side, when a player lands it and when
        /// the AI does. With a pilot, the pilot's own isn't a gunner's part.
        /// </summary>
        private static List<KeyValuePair<Player, float>> LandingParts(Aircraft aircraft, Player? pilot)
        {
            float bonus = MissionManager.CurrentMission.missionSettings.successfulSortieBonus;
            var parts = new List<KeyValuePair<Player, float>>();
            foreach (KeyValuePair<uint, float> share in Sorties.Gunners(aircraft.persistentID.Id))
            {
                Player? gunner = pilot != null ? Payee(share.Key, pilot) : CrewHost.PlayerById(share.Key);
                if (gunner != null && gunner.HQ == aircraft.NetworkHQ)
                    parts.Add(new KeyValuePair<Player, float>(gunner, share.Value * bonus));
            }
            return parts;
        }

        private static void PayLanding(IEnumerable<KeyValuePair<Player, float>> parts)
        {
            foreach (KeyValuePair<Player, float> part in parts)
            {
                part.Key.RpcShowSortieBonus(part.Value);
                part.Key.AddScore(part.Value);
            }
        }

        [HarmonyPatch(typeof(Player), nameof(Player.RpcShowSortieBonus))]
        private static class ShowBonus
        {
            private static bool Prefix(Player __instance, ref float score)
            {
                if (!ReferenceEquals(landing.Value.Pilot, __instance))
                    return true;
                score *= landing.Value.Part;
                return landing.Value.Part > 0.0001f;
            }
        }

        [HarmonyPatch(typeof(Unit), nameof(Unit.ReportKilled), typeof(KillCause))]
        private static class Settling
        {
            private static void Prefix(Unit __instance, out (Mark<Unit?>.Scope Scope, Aircraft? Unflown) __state)
            {
                __state = (lost.Begin(__instance), null);
                PayAiCrews(__instance);
                // With nobody at the controls it's still the last pilot's, or the game has no penalty for a teammate.
                if (__instance is Aircraft aircraft && !aircraft.playerRef.Valid()
                    && UnitRegistry.TryGetPersistentUnit(aircraft.persistentID, out PersistentUnit known) && known.player != null)
                {
                    aircraft.playerRef = known.player.PlayerRef;
                    __state.Unflown = aircraft;
                }
                // After the last pilot is filled in, and before the game settles the loss: the penalty goes by what the
                // aircraft and its weapons are worth right now.
                ChargeCrewWithoutPilot(__instance);
            }

            private static void Finalizer((Mark<Unit?>.Scope Scope, Aircraft? Unflown) __state)
            {
                __state.Scope.Dispose();
                if (__state.Unflown is object)
                    __state.Unflown.playerRef = default;
            }
        }

        /// <summary>
        /// The game pays nobody for what an aircraft the AI flies shoots down. Its crew get paid for their part of it, as
        /// in an aircraft a player flies. The AI's part stays the game's. One a player handed to
        /// the AI is still that player's, so the game pays for it and Pay splits it.
        /// </summary>
        private static void PayAiCrews(Unit target)
        {
            if (payment.Value.ToCrew || !(DamageTo(target) is Dictionary<PersistentID, float> damage) || !Shares.TryGetValue(damage, out KillShares shares)
                || !UnitRegistry.TryGetPersistentUnit(target.persistentID, out PersistentUnit victim) || victim.GetHQ() is null)
                return;
            // As the game counts dealers.
            foreach ((uint dealer, uint shooter, float part) in CrewParts(damage, shares, unit => unit.player == null && unit.GetHQ() != victim.GetHQ() && unit.GetHQ() != null))
            {
                if (!(CrewHost.PlayerById(shooter) is Player gunner) || gunner.HQ == null)
                    continue;
                PayCrew(gunner, target, part, null, UnitRegistry.TryGetUnit(new PersistentID { Id = dealer }, out Unit dealt) ? dealt as Aircraft : null);
            }
        }

        /// <summary>
        /// Landed at a base with nobody flying it, the game pays nobody a landing bonus. Its crew get their part of it,
        /// the same as when a player lands.
        /// </summary>
        public static void PayCrewLanding(Aircraft aircraft)
        {
            uint id = aircraft.persistentID.Id;
            if (Sorties.Gunners(id).Count == 0)
                return;
            PayLanding(LandingParts(aircraft, null).Where(part => part.Value > 0f));
            Sorties.Remove(id);
        }

        /// <summary>
        /// The game's penalty for shooting down a teammate (Unit.ReportKilled) is for the player at the controls, so with the
        /// AI there, or nobody any more, it has none. The gunners aboard still pay their part of the same amounts, as with a
        /// player as the pilot, and the victim gets what they paid. The AI's part is nobody's.
        /// </summary>
        private static void ChargeCrewWithoutPilot(Unit target)
        {
            // Under the game's own conditions: a player's aircraft, lost to a live aircraft of its own side.
            if (payment.Value.ToCrew || !(target is Aircraft lostOne) || !(lostOne.Player is Player victim) || victim == null
                || !(DamageTo(target) is Dictionary<PersistentID, float> damage) || !Shares.TryGetValue(damage, out KillShares shares)
                || !(KillShares.Blamed(damage.Select(d => new KeyValuePair<uint, float>(d.Key.Id, d.Value)),
                    id => UnitRegistry.TryGetPersistentUnit(new PersistentID { Id = id }, out _)) is uint blamed)
                || !UnitRegistry.TryGetUnit(new PersistentID { Id = blamed }, out Unit unit) || !(unit is Aircraft dealer)
                || dealer.Player != null || dealer.NetworkHQ != lostOne.NetworkHQ)
                return;
            float score = Mathf.Sqrt(lostOne.definition.value);
            float money = lostOne.definition.value + lostOne.weaponManager.GetCurrentValue(includeCargo: true);
            foreach ((uint shooter, float part) in shares.PartsOf(blamed, damage[dealer.persistentID]))
            {
                if (!(CrewHost.PlayerById(shooter) is Player gunner) || gunner.HQ == null)
                    continue;
                using (payment.Begin(payment.Value.AsCrewPart()))
                {
                    gunner.AddScore(-score * part);
                    gunner.AddAllocation(-money * part);
                    victim.AddAllocation(money * part);
                }
            }
        }

        /// <summary>
        /// Losing score or money while a loss is settled is the game's penalty for shooting down a teammate. Gunners pay
        /// for their part of that aircraft's damage.
        /// </summary>
        private static void SplitPenalty(Player pilot, ref float amount, System.Action<Player, float> charge)
        {
            if (lost.Value is null || payment.Value.ToCrew || amount >= 0f || !(DamageTo(lost.Value) is Dictionary<PersistentID, float> damage)
                || !Shares.TryGetValue(damage, out KillShares shares))
                return;
            // The aircraft that did it, which may not be the one they fly by now.
            KeyValuePair<PersistentID, float> dealer = damage
                .Where(d => UnitRegistry.TryGetUnit(d.Key, out Unit unit) && unit is Aircraft aircraft && aircraft.Player == pilot)
                .OrderByDescending(d => d.Value).FirstOrDefault();
            float whole = amount;
            foreach ((uint shooter, float share) in shares.PartsOf(dealer.Key.Id, dealer.Value))
            {
                if (!(Payee(shooter, pilot) is Player gunner))
                    continue;
                float part = whole * share;
                amount -= part;
                using (payment.Begin(payment.Value.AsCrewPart()))
                    charge(gunner, part);
            }
        }

        [HarmonyPatch(typeof(Player), nameof(Player.AddScore))]
        private static class ScorePenalty
        {
            private static void Prefix(Player __instance, ref float score)
            {
                if (ReferenceEquals(landing.Value.Pilot, __instance))
                    score *= landing.Value.Part;
                else
                    SplitPenalty(__instance, ref score, (gunner, part) => gunner.AddScore(part));
            }
        }

        [HarmonyPatch(typeof(Player), nameof(Player.AddAllocation))]
        private static class MoneyPenalty
        {
            private static void Prefix(Player __instance, ref float amount) =>
                SplitPenalty(__instance, ref amount, (gunner, part) => gunner.AddAllocation(part));
        }
    }
}
