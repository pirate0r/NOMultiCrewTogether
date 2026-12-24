using System;
using System.Collections.Generic;
using System.Linq;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Who fired one kind of gun on one aircraft lately. A hit only says which kind it came from, so everyone who was
    /// firing it shares the hit evenly. Player 0 stands for the pilot.
    /// </summary>
    internal sealed class Shooters
    {
        /// <summary>Roughly how long a shell flies. Whoever stopped this long before the latest shot is out.</summary>
        private const float Flight = 3f;

        private readonly Dictionary<uint, float> last = new Dictionary<uint, float>();

        public void Fired(uint player, float now) => last[player] = now;

        /// <summary>For a hit that fits several kinds of gun, everyone who was firing any of them. Null without any.</summary>
        public static uint[]? Current(IEnumerable<Shooters> guns)
        {
            List<KeyValuePair<uint, float>> shots = guns.SelectMany(gun => gun.last).ToList();
            if (shots.Count == 0)
                return null;
            float latest = shots.Max(shot => shot.Value);
            return shots.Where(shot => latest - shot.Value <= Flight).Select(shot => shot.Key).Distinct().ToArray();
        }
    }

    /// <summary>The damage gunners did to one target, by the aircraft they were on. The rest of an aircraft's damage is the pilot's.</summary>
    internal sealed class KillShares
    {
        private static readonly Dictionary<uint, float> Nobody = new Dictionary<uint, float>();

        private readonly Dictionary<uint, Dictionary<uint, float>> byAircraft = new Dictionary<uint, Dictionary<uint, float>>();

        public void Add(uint aircraft, uint[] shooters, float damage)
        {
            foreach (uint player in shooters.Where(p => p != 0))
            {
                if (!byAircraft.TryGetValue(aircraft, out Dictionary<uint, float>? gunners))
                    gunners = byAircraft[aircraft] = new Dictionary<uint, float>();
                gunners.TryGetValue(player, out float before);
                gunners[player] = before + damage / shooters.Length;
            }
        }

        /// <summary>
        /// Each gunner's part of the whole kill, from the aircraft that count: the damage they did from that aircraft, over
        /// all the damage done to the target. An aircraft with under 1 percent of the damage isn't counted by the game,
        /// so there's nothing of it to split. The one place kill pay for crew is worked out.
        /// </summary>
        /// <param name="damage">The game's damage list of the target: each aircraft that damaged it, and how much.</param>
        /// <param name="counts">Which of those aircraft are being paid for.</param>
        public List<(uint Dealer, uint Gunner, float Part)> Parts(IEnumerable<KeyValuePair<uint, float>> damage, Func<uint, bool> counts)
        {
            List<KeyValuePair<uint, float>> dealers = damage.ToList();
            float total = dealers.Sum(dealer => dealer.Value);
            var parts = new List<(uint, uint, float)>();
            foreach (KeyValuePair<uint, float> dealer in dealers)
            {
                if (dealer.Value / total < 0.01f || !counts(dealer.Key))
                    continue;
                foreach (KeyValuePair<uint, float> share in Gunners(dealer.Key))
                    parts.Add((dealer.Key, share.Key, share.Value / total));
            }
            return parts;
        }

        /// <summary>
        /// Each gunner's part of what one aircraft did, for the penalty for shooting down a teammate: their damage over that
        /// aircraft's. The rest is whoever flew it.
        /// </summary>
        public List<(uint Gunner, float Part)> PartsOf(uint aircraft, float dealt) =>
            Gunners(aircraft).Select(share => (share.Key, share.Value / dealt)).ToList();

        /// <summary>
        /// The aircraft the game blames for a loss: known to the match, with at least 1 percent of the damage, and the most of
        /// it, the later one when they're equal. Null when it blames none, which includes a target with hardly any damage.
        /// </summary>
        public static uint? Blamed(IEnumerable<KeyValuePair<uint, float>> damage, Func<uint, bool> known)
        {
            List<KeyValuePair<uint, float>> dealers = damage.ToList();
            float total = dealers.Sum(dealer => dealer.Value), most = 0f;
            uint? blamed = null;
            foreach (KeyValuePair<uint, float> dealer in dealers)
            {
                if (!known(dealer.Key) || dealer.Value / total < 0.01f || dealer.Value < most)
                    continue;
                most = dealer.Value;
                blamed = dealer.Key;
            }
            return total > 1f ? blamed : null;
        }

        public uint[] Aircraft => byAircraft.Keys.ToArray();

        public void Remove(uint aircraft) => byAircraft.Remove(aircraft);

        public IReadOnlyDictionary<uint, float> Gunners(uint aircraft) =>
            byAircraft.TryGetValue(aircraft, out Dictionary<uint, float>? gunners) ? gunners : Nobody;
    }
}
