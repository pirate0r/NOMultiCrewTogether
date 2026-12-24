using System;
using System.Collections.Generic;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// How much each player may send the host, refilled over time like the game's own limits. Without it one player
    /// could make the host message the whole match as fast as they can send.
    /// </summary>
    internal sealed class RequestBudget
    {
        private readonly float perSecond;
        private readonly float max;
        private readonly Dictionary<uint, (float Left, float At)> players = new Dictionary<uint, (float, float)>();

        public RequestBudget(float perSecond, float max)
        {
            this.perSecond = perSecond;
            this.max = max;
        }

        /// <summary>Takes one from the player's budget. False when it's empty, and the message should be ignored.</summary>
        public bool Spend(uint player, float now)
        {
            float left = players.TryGetValue(player, out (float Left, float At) last)
                ? Math.Min(max, last.Left + (now - last.At) * perSecond)
                : max;
            bool enough = left >= 1f;
            players[player] = (enough ? left - 1f : left, now);
            return enough;
        }

        public void Clear() => players.Clear();
    }
}
