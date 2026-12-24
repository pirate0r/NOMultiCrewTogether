using System;
using System.Collections.Generic;
using System.Linq;
using Mirage;
using Mirage.RemoteCalls;
using Mirage.Serialization;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Runs on the host. Shows crew turrets turning to players without the mod, with the game's own messages. The game
    /// only turns a turret by eye while its weapon is the selected one, so those players are told it is. One turret
    /// per aircraft, because only one weapon can be selected.
    /// </summary>
    internal static class VanillaView
    {
        /// <summary>How often the selected weapon is repeated, which covers players joining.</summary>
        private const float RepeatSeconds = 1f;

        private const string SelectStation = "Aircraft.RpcSetActiveStation";
        private const string TurretTarget = "Aircraft.RpcSetStationTurretTarget";
        private const string TurretAim = "Aircraft.RpcSetTurretVector";

        /// <summary>When each aircraft was last shown, when to repeat, and the pilot's real weapon at the time.</summary>
        private static readonly Dictionary<uint, (float Shown, float RepeatAt, WeaponStation PilotHas)> Showing =
            new Dictionary<uint, (float, float, WeaponStation)>();

        /// <summary>Set when a game update has changed the messages this needs.</summary>
        private static bool off;

        public static void Show(Aircraft aircraft, WeaponStation station, Vector3 aim, IEnumerable<(byte Index, uint Target)> crewTurrets, ICollection<INetworkPlayer> withMod)
        {
            if (off || !HasMessages(aircraft))
                return;
            float now = Time.unscaledTime;
            uint id = aircraft.persistentID.Id;
            WeaponStation pilotHas = aircraft.weaponManager.currentWeaponStation;
            float repeatAt = Showing.TryGetValue(id, out (float Shown, float RepeatAt, WeaponStation PilotHas) last) ? last.RepeatAt : 0f;
            // The game has just told everyone when the pilot switches, so that can't wait.
            if (now >= repeatAt || last.PilotHas != pilotHas)
            {
                repeatAt = now + RepeatSeconds;
                Select(aircraft, station, withMod);
                // Selecting points the whole station at the pilot's targets.
                foreach ((byte index, uint target) in crewTurrets)
                {
                    Send(aircraft, TurretTarget, withMod, w =>
                    {
                        w.WriteByte(station.Number);
                        w.WriteByte(index);
                        w.Write(new PersistentID { Id = target });
                    });
                }
            }
            Showing[id] = (now, repeatAt, pilotHas);
            Send(aircraft, TurretAim, withMod, w =>
            {
                w.WriteByte(station.Number);
                w.Write(NetworkFloatHelper.CompressIfValid(aim, false, null, Vector3.forward));
            });
        }

        /// <summary>Gives those players the pilot's real weapon back once nobody aims by eye.</summary>
        public static void Tick(ICollection<INetworkPlayer> withMod)
        {
            foreach (uint id in Showing.Where(a => Time.unscaledTime - a.Value.Shown > RepeatSeconds).Select(a => a.Key).ToArray())
            {
                Showing.Remove(id);
                if (CrewRules.TryGetAircraft(id, out Aircraft aircraft) && aircraft.weaponManager.currentWeaponStation != null)
                    Select(aircraft, aircraft.weaponManager.currentWeaponStation, withMod);
            }
        }

        public static void Clear() => Showing.Clear();

        private static void Select(Aircraft aircraft, WeaponStation station, ICollection<INetworkPlayer> withMod) =>
            Send(aircraft, SelectStation, withMod, w => w.WriteByte(station.Number));

        /// <summary>This runs while a gunner's message is handled, where an exception would count against them.</summary>
        private static bool HasMessages(Aircraft aircraft)
        {
            string[] missing = new[] { SelectStation, TurretTarget, TurretAim }.Where(name => Find(aircraft, name) == null).ToArray();
            if (missing.Length == 0)
                return true;
            off = true;
            Plugin.Log.LogError($"The game no longer has {string.Join(", ", missing)}. Players without the mod won't see crew turrets turn.");
            return false;
        }

        /// <summary>By name, because the numbers move when the game is updated.</summary>
        private static RemoteCall? Find(Aircraft aircraft, string message) =>
            aircraft.Identity.RemoteCallCollection.RemoteCalls.FirstOrDefault(c => c != null && c.Name == message);

        /// <summary>One of the aircraft's own messages, only to players without the mod.</summary>
        private static void Send(Aircraft aircraft, string message, ICollection<INetworkPlayer> withMod, Action<NetworkWriter> write)
        {
            INetworkPlayer[] players = aircraft.Identity.observers.Where(p => !p.IsHost && !withMod.Contains(p)).ToArray();
            if (players.Length == 0)
                return;
            int index = Find(aircraft, message)!.RelativeIndex;
            using PooledNetworkWriter writer = NetworkWriterPool.GetWriter();
            write(writer);
            foreach (INetworkPlayer player in players)
                ClientRpcSender.SendTarget(aircraft, index, writer, Channel.Reliable, player);
        }
    }
}
