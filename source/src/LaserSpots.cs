using System;
using System.Collections.Generic;
using System.Linq;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// How an aircraft's targeting laser is shared. It lights up a set number of targets, one spot each. No game types, so it can
    /// be tested without the game.
    /// </summary>
    internal sealed class LaserSpots
    {
        private Dictionary<uint, int> counts = new Dictionary<uint, int>();

        /// <summary>Where the spots belong. They get there as soon as no missile needs them where they are.</summary>
        private Dictionary<uint, int> wanted = new Dictionary<uint, int>();

        /// <summary>Spots their owner has no target for, and who has the use of each until the owner locks something.</summary>
        private List<(uint Owner, uint User)> loans = new List<(uint, uint)>();

        /// <summary>How many of the spots someone has are on loan.</summary>
        private Dictionary<uint, int> borrowed = new Dictionary<uint, int>();

        /// <summary>How many of someone's own spots others have the use of.</summary>
        private Dictionary<uint, int> lent = new Dictionary<uint, int>();

        /// <summary>Who held what when the spots were last dealt.</summary>
        private string dealtFor = "";

        public int Total { get; private set; }

        public IReadOnlyDictionary<uint, int> Counts => counts;

        public int Of(uint player) => In(counts, player);

        public int Borrowed(uint player) => In(borrowed, player);

        public int Lent(uint player) => In(lent, player);

        /// <summary>Everyone who has a spot or has lent one.</summary>
        public uint[] Players => counts.Keys.Union(lent.Keys).ToArray();

        /// <summary>A copy of what the host sent.</summary>
        public void Set(int total, uint[] players, uint[] spots, uint[] fromOthers, uint[] toOthers)
        {
            Total = total;
            counts = Pairs(spots);
            borrowed = Pairs(fromOthers);
            lent = Pairs(toOthers);

            Dictionary<uint, int> Pairs(uint[] numbers) =>
                players.Zip(numbers, (player, count) => (player, (int)count)).Where(p => p.Item2 > 0).ToDictionary(p => p.player, p => p.Item2);
        }

        /// <summary>
        /// Deals the spots out one by one when the laser-guided weapons have changed hands, otherwise leaves them as the pilot
        /// put them.
        /// </summary>
        /// <param name="sharers">Who gets them, whoever goes first in front.</param>
        /// <param name="heldBy">Says who holds which weapon. Dealt again when it's different.</param>
        /// <param name="aboard">Whether a player still has targets on this aircraft.</param>
        /// <param name="keeps">Whether every missile on its way keeps its laser if the spots were like this.</param>
        /// <param name="use">How many targets a player has locked, and whether they have a laser-guided weapon selected. Without it nothing is lent.</param>
        /// <returns>Whether any spot moved, or there are more or fewer.</returns>
        public bool Settle(int total, uint[] sharers, string heldBy, Func<uint, bool> aboard, Func<IReadOnlyDictionary<uint, int>, bool> keeps,
            Func<uint, (int Locked, bool Guided)>? use = null)
        {
            Dictionary<uint, int> before = counts, borrowedBefore = borrowed, lentBefore = lent;
            int had = Total;
            counts = counts.Where(p => p.Value > 0 && aboard(p.Key)).ToDictionary(p => p.Key, p => p.Value);
            if (heldBy != dealtFor || total != Total)
            {
                dealtFor = heldBy;
                wanted = new Dictionary<uint, int>();
                for (int i = 0; i < total && sharers.Length > 0; i++)
                    wanted[sharers[i % sharers.Length]] = In(wanted, sharers[i % sharers.Length]) + 1;
            }
            if (total != Total)
                counts = new Dictionary<uint, int>(wanted);
            Total = total;

            loans = use == null ? new List<(uint, uint)>() : Lend(sharers, use);
            var target = new Dictionary<uint, int>(wanted);
            foreach ((uint owner, uint user) in loans)
            {
                target[owner]--;
                target[user] = In(target, user) + 1;
            }
            foreach (KeyValuePair<uint, int> due in target)
            {
                int free = Total - counts.Values.Sum();
                if (free > 0 && Of(due.Key) < due.Value)
                    counts[due.Key] = Math.Min(due.Value, Of(due.Key) + free);
            }
            while (NextMove(target, keeps) is Dictionary<uint, int> after)
                counts = after;
            // One that a missile keeps where it is isn't lent yet.
            loans = loans.GroupBy(loan => loan.User).SelectMany(g => g.Take(Math.Max(0, Of(g.Key) - In(wanted, g.Key)))).ToList();
            borrowed = loans.GroupBy(loan => loan.User).ToDictionary(g => g.Key, g => g.Count());
            lent = loans.GroupBy(loan => loan.Owner).ToDictionary(g => g.Key, g => g.Count());
            return had != Total || !Same(before, counts) || !Same(borrowedBefore, borrowed) || !Same(lentBefore, lent);
        }

        private static bool Same(Dictionary<uint, int> one, Dictionary<uint, int> other) =>
            one.Count == other.Count && other.All(p => In(one, p.Key) == p.Value);

        /// <summary>
        /// Idle spots go one at a time to whoever has a laser-guided weapon selected and more targets locked than spots, for as
        /// long as there are any of both.
        /// </summary>
        private List<(uint, uint)> Lend(uint[] sharers, Func<uint, (int Locked, bool Guided)> use)
        {
            var given = new List<(uint Owner, uint User)>();
            Dictionary<uint, int> idle = wanted.ToDictionary(p => p.Key, p => p.Value - use(p.Key).Locked);
            Dictionary<uint, int> missing = sharers.Where(id => use(id).Guided).ToDictionary(id => id, id => use(id).Locked - In(wanted, id));
            while (true)
            {
                // Not 0 for nobody: the AI flying is sharer 0.
                uint[] owners = idle.Keys.Where(id => idle[id] > 0).Take(1).ToArray();
                uint[] users = missing.Keys.Where(id => missing[id] > 0).OrderBy(id => given.Count(loan => loan.User == id)).Take(1).ToArray();
                if (owners.Length == 0 || users.Length == 0)
                    return given;
                uint owner = owners[0], user = users[0];
                idle[owner]--;
                missing[user]--;
                given.Add((owner, user));
            }
        }

        private Dictionary<uint, int>? NextMove(Dictionary<uint, int> target, Func<IReadOnlyDictionary<uint, int>, bool> keeps) =>
            counts.Keys.Where(from => Of(from) > In(target, from))
                .SelectMany(from => target.Keys.Where(to => Of(to) < target[to]).Select(to => Moved(from, to)))
                .FirstOrDefault(after => keeps(after));

        /// <summary>Who a spot for this player would come from: whoever has the most that aren't borrowed, or 0.</summary>
        public uint Source(uint to) => counts.Where(p => p.Key != to && p.Value > Borrowed(p.Key))
            .OrderByDescending(p => p.Value - Borrowed(p.Key)).Select(p => p.Key).FirstOrDefault();

        /// <summary>The pilot moves one. False when a missile needs it.</summary>
        public bool Move(uint from, uint to, Func<IReadOnlyDictionary<uint, int>, bool> keeps)
        {
            if (from == to || Of(from) <= 0)
                return false;
            Dictionary<uint, int> after = Moved(from, to);
            if (!keeps(after))
                return false;
            // One that was on its way there already changes nothing about the rest.
            bool due = Of(from) - Borrowed(from) > In(wanted, from) && Of(to) < In(wanted, to);
            counts = after;
            if (!due)
                wanted = WithoutLoans(after);
            return true;
        }

        private Dictionary<uint, int> WithoutLoans(Dictionary<uint, int> after)
        {
            var own = new Dictionary<uint, int>(after);
            foreach ((uint owner, uint user) in loans)
            {
                own[user]--;
                own[owner] = In(own, owner) + 1;
            }
            return own;
        }

        /// <summary>How it would be with one moved.</summary>
        public Dictionary<uint, int> Moved(uint from, uint to)
        {
            var after = new Dictionary<uint, int>(counts) { [to] = Of(to) + 1 };
            after[from]--;
            if (after[from] == 0)
                after.Remove(from);
            return after;
        }

        private static int In(Dictionary<uint, int> of, uint player) => of.TryGetValue(player, out int count) ? count : 0;
    }
}
