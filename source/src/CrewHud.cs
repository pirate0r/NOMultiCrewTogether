using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>The crew list, the join prompt and the pilot's accept prompt.</summary>
    internal static class CrewHud
    {
        private const int WindowId = 0x4E4F4D4C;
        private const float Width = 360f;

        public static readonly DockedPanel Panel = new DockedPanel(WindowId, Width, () => OptionsPage.ListX, () => OptionsPage.ListY);

        // What's in it, put together once per frame because the game asks for it several times.
        private static readonly List<(string Number, string Seat, string Who, bool Mine, string Runs, string Target)> Rows = new List<(string, string, string, bool, string, string)>();
        private static readonly List<(string Text, bool Ask)> Lines = new List<(string, bool)>();
        private static readonly List<(string Key, string Does)> Keys = new List<(string, string)>();
        /// <summary>For each row of Keys that answers a question, what Yes or No does, else null.</summary>
        private static readonly List<(string Word, Action Do)?> Answers = new List<(string, Action)?>();
        private static string notice = "";
        private static bool placed;

        /// <summary>How often what the list shows is collected again, in seconds. This mod's number.</summary>
        internal const float Refresh = 0.2f;
        private static float nextCompose, seatsWidth, keysWidth;

        /// <summary>Whether it's on the screen now.</summary>
        public static bool Shown { get; private set; }

        /// <summary>How much wider a Yes or No button is than the key alone.</summary>
        private static float AnswerExtra;

        /// <summary>The game's own name for the seat, such as "WSO", "Loadmaster" or "Rear Seater 1".</summary>
        public static string SeatName(Aircraft aircraft, int seat)
        {
            string name = CrewRules.SeatName(aircraft, seat);
            if (name.Length == 0)
                return $"Seat {seat + 1}";
            name = Regex.Replace(name, "(?<=[a-z])(?=[A-Z0-9])", " ");
            return char.ToUpperInvariant(name[0]) + name.Substring(1);
        }

        /// <summary>Whether messages can be seen now.</summary>
        public static bool CanShow => CrewClient.HostHasMod && !GameplayUI.UIHidden;

        public static void Draw()
        {
            // Collected a few times a second, not on every GUI event; the events only draw.
            if (Event.current.type == EventType.Layout && Time.unscaledTime >= nextCompose)
            {
                nextCompose = Time.unscaledTime + Refresh;
                Shown = false;
                Rows.Clear();
                Lines.Clear();
                Keys.Clear();
                Answers.Clear();
                notice = CrewClient.Notice;
                if (!CanShow || !GameManager.GetLocalPlayer(out Player me))
                    return;
                Compose(me);
                Shown = Rows.Count > 0 || Lines.Count > 0 || Keys.Count > 0 || notice.Length > 0;
                seatsWidth = Widest(Rows.Select(r => r.Seat), CrewLook.Quiet);
                keysWidth = Mathf.Max(44f, Widest(Keys.Select(k => k.Key), CrewLook.Number) + 10f);
                AnswerExtra = Answers.Any(a => a != null) ? Widest(new[] { "Yes ()" }, CrewLook.Skin.button) : 0f;
            }
            if (!Shown)
                return;
            if (!placed)
                Panel.Place();
            placed = true;
            CrewLook.SetListOpacity(OptionsPage.ListOpacity.Value);
            // The mouse is only free for it while the crew window is open.
            Panel.Draw(CrewLook.List, Contents, CrewWindow.IsOpen);
        }

        private static void Contents()
        {
            float seats = seatsWidth;
            foreach ((string number, string seat, string who, bool mine, string runs, string target) in Rows)
            {
                GUILayout.BeginHorizontal(CrewLook.Row);
                if (number.Length > 0)
                    GUILayout.Label(number, CrewLook.Number, GUILayout.Width(17f));
                else
                    GUILayout.Space(22f);
                GUILayout.Label(seat, CrewLook.Quiet, GUILayout.Width(seats));
                GUILayout.Label(who, mine ? CrewLook.Strong : CrewLook.Line, GUILayout.MinWidth(40f), GUILayout.ExpandWidth(false));
                if (runs.Length > 0)
                    GUILayout.Label(runs, CrewLook.Small);
                else
                    GUILayout.FlexibleSpace();
                if (target.Length > 0)
                    GUILayout.Label(target, CrewLook.Target, GUILayout.MinWidth(60f), GUILayout.ExpandWidth(false));
                GUILayout.EndHorizontal();
            }
            foreach ((string text, bool ask) in Lines)
                GUILayout.Label(text, ask ? CrewLook.Ask : GUI.skin.label);
            float keys = keysWidth;
            for (int i = 0; i < Keys.Count; i++)
            {
                (string key, string does) = Keys[i];
                GUILayout.BeginHorizontal();
                // The mouse is only free while the crew window is open; otherwise it's the key.
                if (CrewWindow.IsOpen && i < Answers.Count && Answers[i] is (string word, Action answer))
                {
                    if (GUILayout.Button($"{word} ({key})", GUILayout.Width(keys + AnswerExtra)))
                        answer();
                }
                else
                    GUILayout.Label(key, CrewLook.Number, GUILayout.Width(keys));
                GUILayout.Label(does);
                GUILayout.EndHorizontal();
            }
            if (notice.Length > 0)
                GUILayout.Label(notice);
        }

        private static float Widest(IEnumerable<string> texts, GUIStyle style) =>
            texts.Select(text => Mathf.Ceil(style.CalcSize(new GUIContent(text)).x)).DefaultIfEmpty(0f).Max();

        private static void Say(string text, bool ask = false) => Lines.Add((text, ask));

        private static readonly List<KeyUses.Use> Uses = new List<KeyUses.Use>();

        /// <summary>What to show: who's aboard, lines of text, then only the keys that do something right now.</summary>
        private static void Compose(Player me)
        {
            Crew? crew = CrewClient.Crew;
            Aircraft? flying = CrewClient.Flying(me);

            // The keys come from the list CrewClient acts on, so a hint can't promise what its key won't do.
            KeyUses.Now(me, Uses);
            foreach (KeyUses.Use use in Uses)
            {
                if (use.Hint?.Invoke() is string does)
                {
                    Keys.Add((use.Label, does));
                    // Questions get Yes and No buttons too, for the mouse while the crew window is open.
                    bool yes = use.Key == CrewKeys.Accept, no = use.Key == CrewKeys.Deny;
                    while (Answers.Count < Keys.Count - 1)
                        Answers.Add(null);
                    Answers.Add((yes || no) && use.Do != null ? ((yes ? "Yes" : "No"), use.Do) : ((string, Action)?)null);
                }
            }
            Uses.Clear();

            if (crew != null)
            {
                if (!CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aboard))
                    return;
                Offers(crew);
                if (crew.IsAway(me.NetId))
                {
                    bool loaded = crew.MountOf(me.NetId) >= 0;
                    if (loaded && crew.Adrift)
                        Say("Nobody is flying");
                    else if (loaded && crew.AiPilot)
                        Say($"{DroneName(aboard, crew.MountOf(me.NetId))}: Drop it in the crew window ({CrewKeys.Label(CrewKeys.Window)})");
                    else if (loaded)
                        Say($"{DroneName(aboard, crew.MountOf(me.NetId))}: waiting for the pilot to drop it");
                    return;
                }
                if (crew.Adrift)
                {
                    if (CrewTakeover.IsUnflown(aboard) && CrewRules.SeatOffered(aboard, Crew.CopilotSeat))
                        Say("Nobody is flying");
                    return;
                }
                // A pilot who has opened the crew window has a crew of nobody from then on.
                if (OptionsPage.CrewList.Value && crew.CrewMembers.Any())
                    Aboard(crew, aboard, me.NetId);

                if (crew.Laser.Total > 0 && crew.Laser.Of(me.NetId) == 0 && CrewRules.IsGuided(CrewMates.StationOf(me.NetId, crew, aboard)))
                    Say($"Laser in use by {string.Join(", ", crew.Laser.Counts.Keys.Select(NameOf))}");

                if (flying != null)
                    ForPilot(crew, aboard);
                else if (crew.IsCrew(me.NetId))
                    ForCrew(crew, aboard, me.NetId);
            }
            else if (CrewClient.Waiting)
                Say("Waiting for the pilot to answer");

            if (crew == null && flying == null && CrewClient.Invites.Length > 0 && InviteText(CrewClient.Invites[0]) is string invite)
            {
                int more = CrewClient.Invites.Length - 1;
                Say($"{invite}{(more > 0 ? $" (+{more})" : "")}", true);
            }
        }

        /// <summary>
        /// An invite as the invited player reads it, or null while the aircraft or who flies it isn't known here.
        /// </summary>
        public static string? InviteText(uint aircraftId) =>
            !CrewRules.TryGetAircraft(aircraftId, out Aircraft inviting) ? null
            : inviting.Player != null ? $"{NameOf(inviting.Player.NetId)} invites you to crew their {inviting.definition.unitName}"
            : null;

        private static void ForPilot(Crew crew, Aircraft aboard)
        {
            if (crew.Pending.Count > 0)
                Say($"{NameOf(crew.Pending[0])} wants to join", true);
            else if (crew.Asking.Count > 0)
            {
                (uint player, CrewSystem system) = crew.Asking[0];
                Say($"{NameOf(player)} asks for the {SystemName(aboard, system, true)}{(crew.Asking.Count > 1 ? $" (+{crew.Asking.Count - 1})" : "")}", true);
            }
        }

        private static void ForCrew(Crew crew, Aircraft aboard, uint me)
        {
            if (crew.Controls(me, CrewSystem.FlightControl))
                Say("You have the controls");
            string asked = string.Join(", ", crew.Asking.Where(ask => ask.Player == me).Select(ask => SystemName(aboard, ask.System, true)));
            if (asked.Length > 0)
                Say($"Asked the pilot for the {asked}");
        }

        /// <summary>Everyone in a seat or at a turret. What's free is in the crew window.</summary>
        private static void Aboard(Crew crew, Aircraft aircraft, uint me)
        {
            void Add(int place, string name, uint id, string runs, bool target)
            {
                string number = place < crew.Numbers.Length && crew.Numbers[place] != 0 ? $"{crew.Numbers[place] % Crew.NumberCount}" : "";
                if (id != 0)
                    Rows.Add((number, name, id == me ? "You" : NameOf(id), id == me, runs, target ? LockedOn(id, " ") : ""));
                // Its number sends it targets.
                else if (place == Crew.PilotSeat && crew.AiPilot)
                    Rows.Add((number, name, "AI", false, "", ""));
            }

            for (int seat = 0; seat < crew.Seats.Length; seat++)
            {
                uint id = crew.Seats[seat];
                Add(seat, SeatName(aircraft, seat), id, id == 0 ? "" : crew.IsAway(id) ? DroneName(aircraft, crew.MountOf(id)) : Systems(crew, id), true);
            }
            for (int turret = 0; turret < crew.Turrets.Length; turret++)
                Add(crew.Seats.Length + turret, CrewRules.TurretName(aircraft, turret), crew.Turrets[turret], "", crew.SeatOf(crew.Turrets[turret]) < 0);
        }

        /// <summary>Targets someone sent this player, answered with the game's own keys.</summary>
        private static void Offers(Crew crew)
        {
            if (crew.Adrift || TargetOffers.Count == 0 || TargetOffers.First.Unit == null)
                return;
            (uint from, Unit unit) = TargetOffers.First;
            int count = TargetOffers.Count;
            Say($"{NameOf(from)} sends you {unit.unitName}{(count > 1 ? $" (+{count - 1})" : "")}", true);
            Keys.Add(("Target select", count > 1 ? $"Lock it, hold for all {count}" : "Lock it"));
            Keys.Add(("Target cancel", count > 1 ? $"Refuse it, hold for all {count}" : "Refuse it"));
        }

        /// <summary>The last target someone locked and how far off it is, or nothing.</summary>
        public static string LockedOn(uint player, string between = ", ")
        {
            List<Unit> units = CrewMates.UnitsOf(player);
            if (units.Count == 0)
                return "";
            Aircraft? from = SceneSingleton<CombatHUD>.i != null ? SceneSingleton<CombatHUD>.i.aircraft : null;
            string distance = from != null && from.NetworkHQ != null && from.NetworkHQ.TryGetKnownPosition(units[0], out GlobalPosition known)
                ? between + UnitConverter.DistanceReading(FastMath.Distance(known, from.GlobalPosition())) : "";
            return $"{units[0].unitName}{distance}{(units.Count > 1 ? $" (+{units.Count - 1})" : "")}";
        }

        /// <summary>The weapon someone has selected, and for crew the systems they run.</summary>
        public static string Using(Crew crew, Aircraft aircraft, uint player)
        {
            if (crew.IsAway(player))
                return DroneName(aircraft, crew.MountOf(player));
            var uses = new List<string>();
            if (CrewMates.StationOf(player, crew, aircraft) is WeaponStation station && station.WeaponInfo != null)
                uses.Add(WeaponName(station));
            if (player != crew.Pilot)
                uses.AddRange(Runs(crew, player).Select(system => SystemName(aircraft, system)));
            return uses.Count == 0 ? "Nothing" : string.Join(", ", uses);
        }

        private static string WeaponName(WeaponStation station) =>
            station.WeaponInfo.gun || station.HasTurret() || CrewRules.IsJammer(station) ? station.WeaponInfo.weaponName : $"{station.WeaponInfo.weaponName} x{station.Ammo}";

        /// <summary>A system's or weapon's name, for a list or in the middle of a sentence.</summary>
        public static string SystemName(Aircraft aircraft, CrewSystem system, bool inSentence = false)
        {
            int station = Crew.StationOf(system);
            if (station >= 0)
                return station >= aircraft.weaponStations.Count || aircraft.weaponStations[station].WeaponInfo == null ? "?"
                    : inSentence ? aircraft.weaponStations[station].WeaponInfo.weaponName : WeaponName(aircraft.weaponStations[station]);
            string name = system == CrewSystem.FlightControl ? "Flight controls" : system == CrewSystem.LaserSpot ? "Laser spot" : system.ToString();
            return inSentence ? name.ToLowerInvariant() : name;
        }

        public static bool IsMany(Aircraft aircraft, CrewSystem system)
        {
            int station = Crew.StationOf(system);
            return station < 0 ? system == CrewSystem.FlightControl || system == CrewSystem.Countermeasures
                : station < aircraft.weaponStations.Count && !aircraft.weaponStations[station].WeaponInfo.gun && aircraft.weaponStations[station].Ammo != 1;
        }

        private static IEnumerable<CrewSystem> Runs(Crew crew, uint id) =>
            new[] { CrewSystem.FlightControl, CrewSystem.Countermeasures, CrewSystem.Radar, CrewSystem.Jamming }.Where(system => crew.Controls(id, system));

        /// <summary>The systems a crew member runs right now.</summary>
        private static string Systems(Crew crew, uint id)
        {
            string[] runs = Runs(crew, id)
                .Select(system => system == CrewSystem.FlightControl ? "flying" : system.ToString().ToLowerInvariant()).ToArray();
            return string.Join(", ", runs);
        }

        /// <summary>With its number while it's still loaded, otherwise just what it is.</summary>
        public static string DroneName(Aircraft aircraft, int index)
        {
            List<MountedUnit> mounts = CrewDrones.MountsOf(aircraft);
            return index >= 0 && index < mounts.Count ? $"{mounts[index].definition.unitName} {index + 1}" : mounts.FirstOrDefault()?.definition.unitName ?? "Drone";
        }

        public static string NameOf(uint id)
        {
            Player? player = id == 0 ? null : UnitRegistry.playerLookup.Values.FirstOrDefault(p => p != null && p.NetId == id);
            // Only the AI pilot comes up as 0.
            return player == null ? (id == 0 ? "AI" : "?") : player.GetPlayerName().ToString();
        }
    }
}
