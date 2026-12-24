using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;

namespace NOMultiCrewTogether
{
    internal enum HandOverBy { Remember, Buttons }

    /// <summary>
    /// The pilot handing over systems and weapons. What they give each seat is remembered for each kind of aircraft on their
    /// PC, and by choice whoever takes that seat gets the same again. Never the aircraft itself.
    /// </summary>
    internal static class HandOver
    {
        public static void Give(Crew crew, Aircraft aircraft, CrewSystem system, uint to)
        {
            CrewClient.Send(CrewAction.SetPermission, to, system);
            if (IsRemembered(system))
                Remember(crew, aircraft, new[] { system }, to);
        }

        public static void GiveAll(Crew crew, Aircraft aircraft, uint to)
        {
            CrewSystem[] all = All(crew).ToArray();
            Send(all.Where(system => crew.Permissions[(int)system] != to).Select(system => (system, to)));
            Remember(crew, aircraft, all, to);
        }

        public static bool HasMemory(Aircraft aircraft) => !new SeatMemory(Entry(aircraft).Value).IsEmpty;

        /// <summary>On the pilot's PC after news from the host. See SeatMemory.Due.</summary>
        public static void Seated(Crew? before, Crew crew, Aircraft aircraft)
        {
            if (OptionsPage.HandingOver.Value == HandOverBy.Remember && !crew.Adrift)
                Send(new SeatMemory(Entry(aircraft).Value).Due(before, crew, All(crew)));
        }

        private static bool IsRemembered(CrewSystem system) => system != CrewSystem.FlightControl && system != CrewSystem.LaserSpot;

        /// <summary>Everything but flying.</summary>
        private static IEnumerable<CrewSystem> All(Crew crew) => Enumerable.Range(0, Math.Min(crew.Fitted.Length, crew.Permissions.Count))
            .Select(i => (CrewSystem)i).Where(system => IsRemembered(system) && crew.Fitted[(int)system].Length > 0);

        private static void Send(IEnumerable<(CrewSystem System, uint To)> items)
        {
            (CrewSystem System, uint To)[] all = items.ToArray();
            if (all.Length > 0)
                CrewClient.Send(new CrewHand { Systems = all.Select(item => (uint)item.System).ToArray(), To = all.Select(item => item.To).ToArray() });
        }

        private static void Remember(Crew crew, Aircraft aircraft, IEnumerable<CrewSystem> systems, uint to)
        {
            int seat = to == Crew.AnyoneInSeat ? SeatMemory.Anyone : to == Crew.PilotOnly ? SeatMemory.Nobody : crew.SeatFor(to);
            // Someone standing at a gun right now.
            if (to != Crew.AnyoneInSeat && seat < 0)
                return;
            ConfigEntry<string> entry = Entry(aircraft);
            var memory = new SeatMemory(entry.Value);
            foreach (CrewSystem system in systems)
                memory.Set(crew.NameOf(system), seat);
            entry.Value = memory.ToString();
        }

        private static ConfigEntry<string> Entry(Aircraft aircraft)
        {
            // These can't be in the name of a setting.
            string name = string.Concat(aircraft.definition.jsonKey.Select(c => "=\n\t\\\"'[]".IndexOf(c) >= 0 ? '_' : c)).Trim();
            return Plugin.Instance.Config.Bind("Remembered", name, "", "What you last handed to which seat in this aircraft. Seat 1 is the copilot, -1 is anyone in a seat for it.");
        }
    }
}
