using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using NuclearOption.Networking;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// What each crew key does right now, and what the HUD says it does: one list for both, so the two can't drift apart.
    /// CrewClient runs the first one pressed, CrewHud shows every one that has something to say.
    ///
    /// A use without a hint is meant: the key still answers, with a notice that says why not ("Crew can only join on the
    /// ground at an airfield", "Use your eject key to get out"), or with nothing where the host turns it down. A row
    /// without an action is a key that is handled elsewhere and only named here.
    /// </summary>
    internal static class KeyUses
    {
        internal enum Press
        {
            /// <summary>One of our keys going down.</summary>
            Key,
            /// <summary>The leave key tapped twice (CrewKeys.LeaveTwice).</summary>
            LeaveTwice,
            /// <summary>The game's own eject button.</summary>
            Eject,
            /// <summary>Not ours to read: only named in the list.</summary>
            None,
        }

        internal readonly struct Use
        {
            public readonly Press How;
            public readonly ConfigEntry<KeyCode>? Key;
            private readonly string shown;
            /// <summary>What the HUD says it does, or null to leave it out. Only the HUD asks, a few times a second.</summary>
            public readonly Func<string?>? Hint;
            public readonly Action? Do;

            public Use(Press how, ConfigEntry<KeyCode>? key, string shown, Func<string?>? hint, Action? action)
            {
                How = how;
                Key = key;
                this.shown = shown;
                Hint = hint;
                Do = action;
            }

            /// <summary>How the HUD names the key.</summary>
            public string Label => Key != null ? CrewKeys.Label(Key) : shown;
        }

        private static readonly List<Use> Pressed = new List<Use>();

        private static bool EjectDown =>
            GameManager.flightControlsEnabled && GameManager.playerInput != null && GameManager.playerInput.GetButtonDown("Eject");

        /// <summary>Every frame from CrewClient: the first use whose key went down.</summary>
        public static void Run(Player me, bool leaveTwice)
        {
            bool eject = EjectDown;
            if (!leaveTwice && !eject && !Input.anyKeyDown)
                return;
            Now(me, Pressed);
            foreach (Use use in Pressed)
            {
                bool down = use.How switch
                {
                    Press.Key => use.Key != null && CrewKeys.Pressed(use.Key),
                    Press.LeaveTwice => leaveTwice,
                    Press.Eject => eject,
                    _ => false,
                };
                if (down && use.Do != null)
                {
                    use.Do();
                    break;
                }
            }
            Pressed.Clear();
        }

        /// <summary>The uses that hold for this player right now, in the order the HUD lists them.</summary>
        public static void Now(Player me, List<Use> uses)
        {
            uses.Clear();
            Crew? crew = CrewClient.Crew;
            uint id = me.NetId;
            if (CrewClient.Flying(me) is Aircraft flying)
                Pilot(uses, crew, flying);
            else if (crew == null)
                Outside(uses, me);
            else if (crew.IsAway(id))
                Away(uses, crew, id);
            else
                Member(uses, crew, me);
        }

        private static void Add(List<Use> uses, ConfigEntry<KeyCode> key, Func<string?>? hint, Action action) =>
            uses.Add(new Use(Press.Key, key, "", hint, action));

        /// <summary>Flying a crewed aircraft: answering who asks, and taking the controls back.</summary>
        private static void Pilot(List<Use> uses, Crew? crew, Aircraft flying)
        {
            // Someone asking to join comes first, then crew asking for something.
            uint joining = crew?.Pending.FirstOrDefault() ?? 0;
            (uint asker, CrewSystem system) = crew?.Asking.FirstOrDefault() ?? default;
            if (joining != 0)
            {
                Add(uses, CrewKeys.Accept, () => $"Let {CrewHud.NameOf(joining)} join", () => CrewClient.Send(CrewAction.Approve, joining));
                Add(uses, CrewKeys.Deny, () => $"Say no to {CrewHud.NameOf(joining)}", () => CrewClient.Send(CrewAction.Deny, joining));
            }
            else if (asker != 0)
            {
                Aircraft Own() => CrewRules.TryGetAircraft(crew!.AircraftId, out Aircraft own) ? own : flying;
                Add(uses, CrewKeys.Accept, () => $"Give {CrewHud.NameOf(asker)} the {CrewHud.SystemName(Own(), system, true)}", () =>
                {
                    if (CrewRules.TryGetAircraft(crew!.AircraftId, out Aircraft own))
                        HandOver.Give(crew, own, system, asker);
                });
                Add(uses, CrewKeys.Deny, () => $"Say no to {CrewHud.NameOf(asker)}", () => CrewClient.Send(CrewAction.DenyControl, asker, system));
            }

            bool handed = crew?.CrewControls(CrewSystem.FlightControl) == true;
            if (handed)
                Add(uses, CrewKeys.NextSeat, () => $"Take the controls back from {CrewHud.NameOf(crew!.Seats[Crew.CopilotSeat])}", CrewClient.TakeControls);
            // Only where there are crew seats, so it never shows alone in a single-seater, where K may be another key of theirs.
            // Not once they've handed the flying to the copilot. No hint: the key only says why not.
            else if (flying.pilots.Length > 1)
                Add(uses, CrewKeys.TurretView, null,
                    () => CrewClient.Show(CrewView.HasCamera(flying, CrewView.Targeting) ? CrewClient.NotWhileFlying : CrewClient.NoCamera));
        }

        /// <summary>In no crew: asking to join, and answering an invite.</summary>
        private static void Outside(List<Use> uses, Player me)
        {
            if (CrewClient.Waiting)
                Add(uses, CrewKeys.Ask, () => "Cancel", () => CrewClient.Send(CrewAction.Leave));
            else
                // Away from an airfield there's no hint, and the host answers the key with why not.
                Add(uses, CrewKeys.Ask,
                    () => CrewClient.Watching(me) is Aircraft aircraft && (aircraft.Player == null ? AiCrew.RightPlace(aircraft) : CrewRules.AtAirfield(aircraft))
                        ? aircraft.Player == null
                            ? $"Join the AI's {aircraft.definition.unitName}"
                            : $"Ask to join {CrewHud.NameOf(aircraft.Player.NetId)}'s {aircraft.definition.unitName}"
                        : null,
                    () =>
                    {
                        if (CrewClient.Watching(me) is Aircraft aircraft)
                            CrewClient.Send(CrewAction.Join, aircraft.persistentID.Id);
                    });

            if (CrewClient.Invites.Length > 0)
            {
                uint invite = CrewClient.Invites[0];
                // Named in the HUD only while the aircraft and who flies it are known here; the host answers either way.
                bool Known() => CrewHud.InviteText(invite) != null;
                Add(uses, CrewKeys.Accept, () => Known() ? "Accept the invite" : null, () => CrewClient.Send(CrewAction.AcceptInvite, invite));
                Add(uses, CrewKeys.Deny, () => Known() ? "Decline the invite" : null, () => CrewClient.Send(CrewAction.DeclineInvite, invite));
            }
        }

        /// <summary>Sitting in a loaded Hammerhead, or flying one.</summary>
        private static void Away(List<Use> uses, Crew crew, uint id)
        {
            uses.Add(new Use(Press.LeaveTwice, CrewKeys.Leave, "",
                () => crew.MountOf(id) >= 0 ? "Back to your seat" : "Give it to the AI and go back to your seat",
                () => CrewClient.Send(CrewAction.LeaveDrone)));
            // Flying one, the game's eject key comes in by itself.
            if (DroneView.On)
                uses.Add(new Use(Press.Eject, null, "Eject key", null, () => CrewClient.Send(CrewAction.LeaveDrone)));
        }

        /// <summary>Aboard as crew, with a pilot or with nobody flying.</summary>
        private static void Member(List<Use> uses, Crew crew, Player me)
        {
            uint id = me.NetId;
            bool adrift = crew.Adrift;
            bool isCrew = crew.IsCrew(id);
            Aircraft? Aboard() => CrewRules.TryGetAircraft(crew.AircraftId, out Aircraft aboard) ? aboard : null;
            bool CanLeave() => Aboard() is Aircraft aboard && CrewExit.CanLeave(crew, aboard);

            // The game's own key, read in CrewScreens.
            uses.Add(new Use(Press.None, null, "Next weapon",
                () => !adrift && isCrew && Aboard() != null && CrewView.InSeat && CrewScreens.NextWeaponText(id, crew) is string weapon && weapon.Length > 0 ? weapon : null,
                null));

            // With nobody flying the camera key still works, without a hint.
            Add(uses, CrewKeys.TurretView,
                () => !adrift && isCrew && Aboard() != null && TurretView.CanUse(crew, id)
                    ? $"{(TurretView.CameraOf(crew, id) >= 0 ? "Turret" : "Targeting")} camera {(TurretView.On ? "off" : "on")}"
                    : null,
                () =>
                {
                    if (TurretView.CanUse(crew, id))
                        CrewClient.SwitchTurretView(me);
                    else if (crew.Controls(id, CrewSystem.FlightControl))
                        // No camera at all says so first.
                        CrewClient.Show(CrewView.Crewed is Aircraft aboard && aboard != null && !CrewView.HasCamera(aboard, TurretView.CameraOf(crew, id))
                            ? CrewClient.NoCamera : CrewClient.NotWhileFlying);
                });

            // Where there's nowhere to go there's no hint, and the host says so.
            Add(uses, CrewKeys.NextSeat, () =>
            {
                if (!(Aboard() is Aircraft aboard))
                    return null;
                if (adrift)
                    return CrewTakeover.IsUnflown(aboard) && CrewRules.SeatOffered(aboard, Crew.CopilotSeat)
                        ? CrewView.InSeat ? "Take the copilot seat and fly" : "Back to your seat"
                        : null;
                if (!isCrew)
                    return null;
                if (!CrewView.InSeat)
                    return "Back to your seat";
                return crew.NextPlace(id, seat => CrewRules.SeatOffered(aboard, seat), turret => CrewRules.TurretUsable(aboard, turret)) is (int nextSeat, int nextTurret)
                    ? nextSeat >= 0 ? $"Go to the {CrewHud.SeatName(aboard, nextSeat)} seat" : $"Go to the {CrewRules.TurretName(aboard, nextTurret)}"
                    : null;
            }, CrewClient.NextSeat);

            uses.Add(new Use(Press.LeaveTwice, CrewKeys.Leave, "",
                () => (adrift || isCrew) && CanLeave() ? "Leave the aircraft" : null,
                () =>
                {
                    if (isCrew && Aboard() != null && !CanLeave())
                        CrewClient.Show("Use your eject key to get out.");
                    else
                        CrewClient.Send(CrewAction.Leave);
                }));

            // Named only with nobody flying, where it's the one way out.
            uses.Add(new Use(Press.Eject, null, "Eject key",
                () => adrift && Aboard() != null && !CanLeave() ? "Get out" : null,
                () =>
                {
                    if (isCrew)
                        CrewClient.Send(CrewAction.Eject);
                }));
        }
    }
}
