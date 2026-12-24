using System;
using System.Collections.Generic;
using System.Linq;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// Which seat the pilot last gave each system and weapon to, for one kind of aircraft. Kept as text. No game types, so it
    /// can be tested without the game.
    /// </summary>
    internal sealed class SeatMemory
    {
        /// <summary>In place of a seat: whoever sits where it can be used.</summary>
        public const int Anyone = -1;

        /// <summary>The pilot kept it, or took it back.</summary>
        public const int Nobody = 0;

        private readonly SortedDictionary<string, int> seats = new SortedDictionary<string, int>(StringComparer.Ordinal);

        public SeatMemory(string text)
        {
            foreach (string part in text.Split(';'))
            {
                int at = part.LastIndexOf('=');
                if (at > 0 && int.TryParse(part.Substring(at + 1), out int seat))
                    Set(part.Substring(0, at).Trim(), seat);
            }
        }

        public bool IsEmpty => seats.Count == 0;

        public int SeatOf(string what) => seats.TryGetValue(Plain(what), out int seat) ? seat : Nobody;

        public void Set(string what, int seat)
        {
            if (seat == Nobody)
                seats.Remove(Plain(what));
            else
                seats[Plain(what)] = seat;
        }

        private static string Plain(string what) => what.Replace(';', ',');

        public override string ToString() => string.Join("; ", seats.Select(p => $"{p.Key}={p.Value}"));

        /// <summary>
        /// What the crew should be handed now: whoever has just taken a seat gets what it had last time, and after a rearm so does
        /// everyone who was seated already, for what's new on the aircraft. Not what somebody else in the crew has.
        /// </summary>
        public List<(CrewSystem System, uint To)> Due(Crew? before, Crew crew, IEnumerable<CrewSystem> systems)
        {
            Crew? last = before?.AircraftId == crew.AircraftId ? before : null;
            var known = new HashSet<string>(last == null ? Enumerable.Empty<string>() : Enumerable.Range(0, last.Fitted.Length).Select(i => last.NameOf((CrewSystem)i)));
            int[] seated = Enumerable.Range(Crew.CopilotSeat, crew.MaxCrew).Where(seat => crew.InSystemSeat(crew.Seats[seat])).ToArray();
            int[] taken = seated.Where(seat => last == null || last.Seats[seat] != crew.Seats[seat]).ToArray();
            var due = new List<(CrewSystem, uint)>();
            foreach (CrewSystem system in systems.Where(system => crew.Permissions[(int)system] == Crew.PilotOnly))
            {
                int seat = SeatOf(crew.NameOf(system));
                // Only the pilot hears what's fitted, so someone who has just taken over can't tell what's new.
                int[] able = last != null && (last.Pilot != crew.Pilot || known.Contains(crew.NameOf(system))) ? taken : seated;
                // "Everyone" from an older version is no longer handed out: a system goes to one seat.
                if (seat != Anyone && able.Contains(seat))
                    due.Add((system, Crew.InSeat(seat)));
            }
            return due;
        }
    }
}
