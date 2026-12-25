using System;
using System.Collections.Generic;
using System.Linq;

namespace NOMultiCrewTogether
{
    /// <summary>
    /// What a pilot can hand over. The aircraft's weapons come after these, see Crew.Weapon. LaserSpot is only asked for, see LaserSpots.
    /// </summary>
    internal enum CrewSystem : byte { FlightControl, Countermeasures, Radar, Jamming, LaserSpot = byte.MaxValue }

    /// <summary>
    /// How a turret is worked. Fitted ones are picked from any crew seat, like a weapon. So are built-in ones, but whoever
    /// gets the copilot seat starts with those. A manned one is a place of its own: the gunner stands at it, without a seat.
    /// </summary>
    internal enum TurretKind : byte { Fitted, BuiltIn, Manned }

    [Flags]
    internal enum FlightModes : byte { None = 0, Assist = 1, Hover = 2 }

    /// <summary>What a player asks the host for (CrewRequest). Sent as its number, so new ones go at the end.</summary>
    internal enum CrewAction : byte
    {
        Join, Leave, Approve, Deny, Next, SetLimit, SetPermission, OpenWindow, ToggleRadar, NextCountermeasure,
        SetNumber, SetCooldown, Invite, AcceptInvite, DeclineInvite, ListAircraft,
        AskControl, DenyControl, ReportModes, ToggleGear, ToggleFlightAssist, ToggleHover, ToggleEngine,
        Eject, Kick, RideDrone, FlyDrone, LeaveDrone, SetDrones, SelectTurret, MoveSpot,
        AiPilot, TakePilotSeat, Take, Release, MouseAim,
        TakeOrders, ReleaseOrders,
        DropDrone,
        EjectStandIn,
    }

    /// <summary>What the host does with a request from someone in a crew, before looking at what it asks (Crew.MayAsk).</summary>
    internal enum Asked
    {
        /// <summary>Dropped without an answer.</summary>
        No,
        /// <summary>With nobody flying, the next seat key: the copilot seat, and the controls with it.</summary>
        CopilotSeatAdrift,
        /// <summary>Goes on to its own rules.</summary>
        Yes,
    }

    /// <summary>Who flies a crewed aircraft (Crew.FlownBy).</summary>
    internal enum Flown
    {
        /// <summary>A crew made for an aircraft that has no player in it, before anyone is aboard.</summary>
        NobodyYet,
        /// <summary>The player in the pilot seat. With the copilot holding the stick it is still theirs.</summary>
        Player,
        /// <summary>The game's AI, for the crew aboard. The pilot seat is empty.</summary>
        Ai,
        /// <summary>The pilot is lost and nobody took over: adrift.</summary>
        Nobody,
    }

    /// <summary>
    /// The seat, turret and permission rules for one aircraft. The host owns the real one; crew get copies.
    /// No game types, so the rules can be tested without the game. Players are network ids, 0 means nobody.
    /// </summary>
    internal sealed class Crew
    {
        public const int PilotSeat = 0;
        public const int CopilotSeat = 1;
        public const int SystemCount = 4;

        /// <summary>The number row, with 0 as 10.</summary>
        public const int NumberCount = 10;

        /// <summary>Who a system is handed to: one of these, or a player's id.</summary>
        public const uint PilotOnly = 0;
        public const uint AnyoneInSeat = uint.MaxValue;

        /// <summary>
        /// A system or weapon handed to a seat: whoever sits there runs it, and while it's empty the pilot does.
        /// The numbers just under AnyoneInSeat.
        /// </summary>
        public static uint InSeat(int seat) => uint.MaxValue - (uint)seat;

        /// <summary>The seat a permission names, or -1 for a player, the pilot or anyone.</summary>
        public static int SeatIn(uint to) => to != AnyoneInSeat && to > uint.MaxValue - 64 ? (int)(uint.MaxValue - to) : -1;

        public bool IsSystemSeat(int seat) => seat > PilotSeat && seat < systemSeats.Length && systemSeats[seat];

        /// <summary>The seat a permission is for: the one it names, or the one that player sits in. -1 if neither.</summary>
        public int SeatFor(uint to) => SeatIn(to) >= 0 ? SeatIn(to) : to == PilotOnly || to == AnyoneInSeat ? -1 : SeatOf(to);

        public readonly uint AircraftId;
        public readonly uint[] Seats;
        public readonly List<uint> Pending = new List<uint>();

        /// <summary>Players the pilot invited who haven't answered. They may also just ignore it.</summary>
        public readonly List<uint> Invited = new List<uint>();

        /// <summary>Which seats can run the systems the pilot hands over: copilot and WSO.</summary>
        private readonly bool[] systemSeats;

        /// <summary>Who has each system, then each weapon station.</summary>
        private uint[] permissions = new uint[SystemCount];

        /// <summary>What's in each weapon station, to know it again after a rearm. Only the host's copy knows.</summary>
        private string[] weapons = Array.Empty<string>();

        /// <summary>
        /// What each system and weapon station is called, empty for what isn't fitted or can't be handed over. The host's copy
        /// and the pilot's have it.
        /// </summary>
        public string[] Fitted { get; set; } = Array.Empty<string>();

        /// <summary>A weapon goes by what it is, because another loadout has it on another station. Empty for what isn't fitted.</summary>
        public string NameOf(CrewSystem system)
        {
            string name = Fitted.ElementAtOrDefault((int)system) ?? "";
            int same = name.Length == 0 ? 0 : Fitted.Take((int)system).Count(other => other == name);
            return same == 0 ? name : $"{name} #{same + 1}";
        }

        /// <summary>Crew who asked the pilot for something and haven't been answered, oldest first.</summary>
        public readonly List<(uint Player, CrewSystem System)> Asking = new List<(uint, CrewSystem)>();

        /// <summary>Who can light up how many targets.</summary>
        public readonly LaserSpots Laser = new LaserSpots();

        /// <summary>The weapon stations with something laser-guided in them.</summary>
        public uint[] Guided { get; set; } = Array.Empty<uint>();

        /// <summary>Whose laser spots can't move right now, because a missile follows them.</summary>
        public uint[] LaserBusy { get; set; } = Array.Empty<uint>();

        /// <summary>The number row's key for each seat, then for each turret. 0 for a turret that isn't a place of its own.</summary>
        public uint[] Numbers { get; private set; }

        /// <summary>Flight assist and hover as the pilot's PC has them, which the game tells nobody else.</summary>
        public FlightModes Modes { get; set; }

        /// <summary>
        /// Who flies it: the one answer, read from Adrift, AiPilot and the pilot seat, which are what is stored and sent.
        /// Ask this where more than one of them would have to be looked at.
        /// </summary>
        public Flown FlownBy => Adrift ? Flown.Nobody : AiPilot ? Flown.Ai : Pilot != 0 ? Flown.Player : Flown.NobodyYet;

        /// <summary>
        /// The one gate for what someone in this crew may ask at all, whatever the request's own rules say after it:
        /// - With nobody flying there is nothing left to run: only getting out, by leaving, ejecting or coming back from a
        ///   Hammerhead. The next seat key is the way to the copilot seat and the controls.
        /// - Away in a Hammerhead they run nothing from a seat they aren't looking out of: only coming back, dropping one
        ///   (they may sit in it), and the Hammerhead switch of whoever owns the AI's aircraft. Not leaving the
        ///   aircraft: they come back to their seat first.
        /// </summary>
        public Asked MayAsk(uint player, CrewAction action)
        {
            bool wantsOut = action == CrewAction.Leave || action == CrewAction.Eject;
            if (Adrift && !wantsOut && action != CrewAction.LeaveDrone)
                return action == CrewAction.Next ? Asked.CopilotSeatAdrift : Asked.No;
            if (IsAway(player) && action != CrewAction.LeaveDrone && action != CrewAction.DropDrone && action != CrewAction.SetDrones)
                return Asked.No;
            return Asked.Yes;
        }

        /// <summary>Nobody flies it any more. The crew stay where they are until they leave or the aircraft is gone.</summary>
        public bool Adrift { get; set; }

        /// <summary>
        /// The game's AI flies it, with Pilot 0. Crew take the systems and weapons themselves, because the AI can't hand
        /// anything over. What nobody has taken is the AI's.
        /// </summary>
        public bool AiPilot { get; set; }

        /// <summary>The player who handed their own aircraft to the AI and may take the pilot seat back, or 0.</summary>
        public uint AiOwner { get; set; }

        /// <summary>Whether this is the player who handed the aircraft to the AI that flies it now.</summary>
        public bool HandedOverBy(uint player) => AiPilot && player != 0 && AiOwner == player;

        /// <summary>
        /// Who decides for the crew, or 0: the pilot, and with the AI flying the player who handed it over, while they are
        /// aboard. Nobody when the AI's aircraft was never a player's, or with nobody flying.
        /// </summary>
        public uint Leader => !AiPilot ? Pilot : IsCrew(AiOwner) ? AiOwner : 0;

        public bool Leads(uint player) => player != 0 && player == Leader;

        /// <summary>
        /// Who of the two has WT Mouse Aim on. It steers by itself, so while either has it on the copilot can't be given the
        /// controls (see OtherMods).
        /// </summary>
        public bool PilotMouseAim { get; set; }
        public bool CopilotMouseAim { get; set; }
        public bool CopilotCantFly => PilotMouseAim || CopilotMouseAim;

        /// <summary>The game is sending everyone out, or has. Whoever is still on the crew only watches.</summary>
        public bool EveryoneOut { get; set; }

        /// <summary>In Loaded: not there any more.</summary>
        public const uint Gone = uint.MaxValue;

        /// <summary>The aircraft this one carries: who sits in each, 0 for nobody, or Gone.</summary>
        public uint[] Loaded { get; private set; } = Array.Empty<uint>();

        /// <summary>The ones it dropped that still fly, and which crew member flies each, or 0 for the AI.</summary>
        public IReadOnlyList<(uint Unit, uint Pilot)> Drones => drones;
        private readonly List<(uint Unit, uint Pilot)> drones = new List<(uint, uint)>();

        /// <summary>The pilot doesn't want crew to fly them.</summary>
        public bool DronesOff { get; set; }

        /// <summary>The copilot who left the seat for a manned turret and is still at one, or 0. Only the host's copy knows.</summary>
        private uint copilotAtTurret;

        /// <summary>Who flies on when the pilot is lost, or 0: the copilot, also while they stand at a turret.</summary>
        public uint Successor => Seats[CopilotSeat] != 0 ? Seats[CopilotSeat] : TurretOf(copilotAtTurret) >= 0 ? copilotAtTurret : 0;

        /// <summary>Who holds each turret.</summary>
        public uint[] Turrets { get; private set; } = Array.Empty<uint>();

        /// <summary>One for each turret.</summary>
        public TurretKind[] Kinds { get; set; } = Array.Empty<TurretKind>();

        /// <summary>How many people the pilot allows aboard, not counting the pilot.</summary>
        public int Limit { get; private set; }

        public Crew(uint aircraftId, bool[] systemSeats, TurretKind[] kinds, uint pilot)
        {
            AircraftId = aircraftId;
            this.systemSeats = systemSeats;
            Seats = new uint[systemSeats.Length];
            Seats[PilotSeat] = pilot;
            Kinds = kinds;
            Turrets = new uint[kinds.Length];
            Limit = MaxCrew;
            Numbers = Enumerable.Range(1, Seats.Length).Select(seat => (uint)seat).ToArray();
            NumberTurrets();
        }

        /// <summary>Rebuilds a copy from what the host sent.</summary>
        public Crew(uint aircraftId, bool[] systemSeats, uint[] seats, uint[] turrets, uint[] permissions, uint[] numbers, int limit,
            IEnumerable<uint> pending, IEnumerable<uint> invited, IEnumerable<(uint, CrewSystem)> asking)
        {
            AircraftId = aircraftId;
            this.systemSeats = systemSeats;
            Seats = seats;
            Turrets = turrets;
            this.permissions = permissions;
            Numbers = numbers;
            Limit = limit;
            Pending.AddRange(pending);
            Invited.AddRange(invited);
            Asking.AddRange(asking);
        }

        public uint Pilot => Seats[PilotSeat];
        public int MaxCrew => Seats.Length - 1;
        public bool IsFull => CrewMembers.Count() >= Limit;
        public IEnumerable<uint> CrewMembers => Seats.Skip(1).Concat(Turrets).Where(p => p != 0).Distinct();
        public IEnumerable<uint> Members => CrewMembers.Prepend(Pilot);
        public IReadOnlyList<uint> Permissions => permissions;

        /// <summary>The player's seat, or -1.</summary>
        public int SeatOf(uint player) => player == 0 ? -1 : Array.IndexOf(Seats, player);

        /// <summary>The player's turret, or -1.</summary>
        public int TurretOf(uint player) => player == 0 ? -1 : Array.IndexOf(Turrets, player);

        public bool IsCrew(uint player) => SeatOf(player) > PilotSeat || TurretOf(player) >= 0;

        public bool Has(uint player) => IsCrew(player) || SeatOf(player) == PilotSeat || Pending.Contains(player);

        public bool Request(uint player)
        {
            if (player == 0 || IsFull || Has(player))
                return false;
            Pending.Add(player);
            return true;
        }

        /// <summary>Not for someone who is asking already: the pilot can just accept them.</summary>
        public bool Invite(uint player)
        {
            if (player == 0 || IsFull || Has(player) || Invited.Contains(player))
                return false;
            Invited.Add(player);
            return true;
        }

        /// <summary>Seats a waiting or invited player in the first free seat, starting at copilot.</summary>
        public bool Approve(uint player, Func<int, bool> seatUsable, Func<int, bool> turretUsable)
        {
            if (IsFull || (!Pending.Contains(player) && !Invited.Contains(player)))
                return false;
            int seat = FreeSeat(seatUsable);
            if (seat < 0)
                return false;
            Pending.Remove(player);
            Invited.Remove(player);
            Seats[seat] = player;
            TakeBuiltIn(player, turretUsable);
            return true;
        }

        /// <summary>Every place a crew member can be, in the order the "next" key goes round them: the seats, then the manned turrets.</summary>
        private IEnumerable<(int Seat, int Turret)> Places() =>
            Enumerable.Range(CopilotSeat, MaxCrew).Select(seat => (seat, -1))
                .Concat(Enumerable.Range(0, Math.Min(Turrets.Length, Kinds.Length)).Where(turret => Kinds[turret] == TurretKind.Manned).Select(turret => (-1, turret)));

        /// <summary>The next place nobody else has, in which one of the two is -1, or null. Never the pilot's seat.</summary>
        public (int Seat, int Turret)? NextPlace(uint player, Func<int, bool> seatUsable, Func<int, bool> turretUsable)
        {
            if (!IsCrew(player))
                return null;
            List<(int Seat, int Turret)> places = Places().ToList();
            int from = places.IndexOf(SeatOf(player) >= 0 ? (SeatOf(player), -1) : (-1, TurretOf(player)));
            for (int step = 1; step < places.Count; step++)
            {
                (int seat, int turret) = places[(from + step) % places.Count];
                if (seat >= 0 ? Seats[seat] == 0 && seatUsable(seat) : Turrets[turret] == 0 && turretUsable(turret))
                    return (seat, turret);
            }
            return null;
        }

        /// <summary>The crew's one "next" key: on to the next place.</summary>
        public bool MoveNext(uint player, Func<int, bool> seatUsable, Func<int, bool> turretUsable)
        {
            if (!(NextPlace(player, seatUsable, turretUsable) is (int seat, int turret)))
                return false;
            int seated = SeatOf(player);
            int held = TurretOf(player);
            bool copilot = seated == CopilotSeat || copilotAtTurret == player;
            // Whoever leaves the seat has to ask for the controls again, so the pilot isn't surprised later.
            if (Controls(player, CrewSystem.FlightControl))
                SetPermission(CrewSystem.FlightControl, PilotOnly);
            Vacate(player);
            if (seat >= 0)
            {
                Seats[seat] = player;
                // A turret picked from a seat can be worked from the next one as well.
                if (seated >= 0 && held >= 0)
                    Turrets[held] = player;
                else
                    TakeBuiltIn(player, turretUsable);
            }
            else
            {
                Turrets[turret] = player;
                if (copilot)
                    copilotAtTurret = player;
            }
            return true;
        }

        /// <summary>Picks a turret from a seat, or none with -1. The one they had is free again.</summary>
        public bool SelectTurret(uint player, int turret, Func<int, bool> usable)
        {
            int held = TurretOf(player);
            if (SeatOf(player) <= PilotSeat || IsAway(player) || turret == held || turret >= Turrets.Length
                || (turret >= 0 && (Kinds[turret] == TurretKind.Manned || Turrets[turret] != 0 || !usable(turret))))
                return false;
            if (held >= 0)
                Turrets[held] = 0;
            if (turret >= 0)
                Turrets[turret] = player;
            return true;
        }

        private void TakeBuiltIn(uint player, Func<int, bool> usable)
        {
            for (int turret = 0; SeatOf(player) == CopilotSeat && turret < Turrets.Length; turret++)
            {
                if (Kinds[turret] != TurretKind.BuiltIn || Turrets[turret] != 0 || !usable(turret))
                    continue;
                Turrets[turret] = player;
                return;
            }
        }

        /// <summary>The aircraft's turrets changed, as when rearming. Nobody has one any more, and anyone standing at one goes back to a seat.</summary>
        public void ResetTurrets(TurretKind[] kinds, Func<int, bool> seatUsable, Func<int, bool> turretUsable)
        {
            uint[] holders = CrewMembers.ToArray();
            Kinds = kinds;
            Turrets = new uint[kinds.Length];
            NumberTurrets();
            copilotAtTurret = 0;
            foreach (uint player in holders)
            {
                if (SeatOf(player) < 0)
                {
                    int seat = FreeSeat(seatUsable);
                    // There are never more crew than seats, but a seat can be unusable.
                    Seats[seat < 0 ? FreeSeat(_ => true) : seat] = player;
                }
                TakeBuiltIn(player, turretUsable);
            }
        }

        /// <summary>Takes a crew member or a waiting player off the aircraft.</summary>
        public bool Remove(uint player)
        {
            if (!IsCrew(player))
                return Pending.Remove(player);
            // Also when anyone in the seat may fly: whoever sits there next has to ask.
            if (Controls(player, CrewSystem.FlightControl))
                SetPermission(CrewSystem.FlightControl, PilotOnly);
            Return(player);
            Vacate(player);
            for (int i = 0; i < permissions.Length; i++)
            {
                if (permissions[i] == player)
                    permissions[i] = PilotOnly;
            }
            return true;
        }

        /// <summary>Sitting in one of the carried aircraft or flying one. They keep their seat, but run nothing from it.</summary>
        public bool IsAway(uint player) => player != 0 && player != Gone && (Loaded.Contains(player) || drones.Any(d => d.Pilot == player));

        public uint RiderOf(int index) => index >= 0 && index < Loaded.Length && Loaded[index] != Gone ? Loaded[index] : 0;

        /// <summary>The carried aircraft the player sits in, or -1.</summary>
        public int MountOf(uint player) => player == 0 || player == Gone ? -1 : Array.IndexOf(Loaded, player);

        /// <summary>Who flies it, or 0 for the AI.</summary>
        public uint DronePilot(uint unit) => drones.FirstOrDefault(d => d.Unit == unit).Pilot;

        /// <summary>The one the player flies, or 0.</summary>
        public uint DroneOf(uint player) => player == 0 ? 0 : drones.FirstOrDefault(d => d.Pilot == player).Unit;

        /// <summary>From a seat, one each, and not while flying the aircraft they sit in.</summary>
        public bool CanFlyDrone(uint player) =>
            !DronesOff && !Adrift && SeatOf(player) > PilotSeat && !IsAway(player) && !Controls(player, CrewSystem.FlightControl);

        /// <summary>
        /// With the AI flying: from a seat, or from inside a loaded one. Not while flying one that was dropped, where the
        /// crew window has no Drop buttons either.
        /// </summary>
        public bool CanDropDrone(uint player) => AiPilot && SeatOf(player) > PilotSeat && DroneOf(player) == 0;

        public bool Ride(uint player, int index)
        {
            if (!CanFlyDrone(player) || index < 0 || index >= Loaded.Length || Loaded[index] != 0)
                return false;
            GoAway(player);
            Loaded[index] = player;
            return true;
        }

        public bool FlyDrone(uint player, uint unit)
        {
            int at = drones.FindIndex(d => d.Unit == unit);
            if (!CanFlyDrone(player) || at < 0 || drones[at].Pilot != 0)
                return false;
            GoAway(player);
            drones[at] = (unit, player);
            return true;
        }

        /// <summary>Nobody else can have a turret they still hold.</summary>
        private void GoAway(uint player)
        {
            Asking.RemoveAll(ask => ask.Player == player);
            int turret = TurretOf(player);
            if (turret >= 0)
                Turrets[turret] = 0;
        }

        /// <summary>One was dropped, with a player in it or 0.</summary>
        public void Launch(int index, uint unit, uint player)
        {
            if (index >= 0 && index < Loaded.Length)
                Loaded[index] = Gone;
            drones.RemoveAll(d => d.Unit == unit);
            drones.Add((unit, player));
        }

        /// <summary>What's loaded and what flies now. Whoever flies one that's still there keeps it.</summary>
        /// <returns>Whether anything changed.</returns>
        public bool SetDrones(uint[] loaded, uint[] units)
        {
            (uint Unit, uint Pilot)[] now = units.Select(unit => (unit, DronePilot(unit))).ToArray();
            if (loaded.SequenceEqual(Loaded) && now.SequenceEqual(drones))
                return false;
            Loaded = loaded;
            drones.Clear();
            drones.AddRange(now);
            return true;
        }

        /// <summary>A copy of what the host sent.</summary>
        public void SetDrones(uint[] loaded, uint[] units, uint[] pilots)
        {
            Loaded = loaded;
            drones.Clear();
            for (int i = 0; i < units.Length && i < pilots.Length; i++)
                drones.Add((units[i], pilots[i]));
        }

        /// <summary>Back to their seat. The AI flies what they flew.</summary>
        public bool Return(uint player)
        {
            if (!IsAway(player))
                return false;
            for (int i = 0; i < Loaded.Length; i++)
            {
                if (Loaded[i] == player)
                    Loaded[i] = 0;
            }
            for (int i = 0; i < drones.Count; i++)
            {
                if (drones[i].Pilot == player)
                    drones[i] = (drones[i].Unit, 0);
            }
            return true;
        }

        public bool ReturnAll()
        {
            bool any = false;
            foreach (uint player in Loaded.Concat(drones.Select(d => d.Pilot)).ToArray())
                any |= Return(player);
            return any;
        }

        /// <summary>The pilot is lost and the copilot flies on as the pilot. Everyone else keeps their place.</summary>
        public bool TakeOver()
        {
            uint next = Successor;
            if (next == 0)
                return false;
            Remove(next);
            Seats[PilotSeat] = next;
            Adrift = false;
            AiPilot = false;
            AiOwner = 0;
            permissions[(int)CrewSystem.FlightControl] = PilotOnly;
            Asking.Clear();
            return true;
        }

        /// <summary>With nobody flying, anyone aboard can go straight to the copilot seat, if it's free and whole.</summary>
        public bool SitAsCopilot(uint player, Func<int, bool> seatUsable)
        {
            if (!Adrift || !IsCrew(player) || Seats[CopilotSeat] != 0 || !seatUsable(CopilotSeat))
                return false;
            Vacate(player);
            Seats[CopilotSeat] = player;
            return true;
        }

        /// <summary>
        /// The pilot hands the aircraft to the AI and moves to the copilot seat, which has to be free and whole. Everything
        /// they had handed over goes back to the AI with it, and the crew take what they want themselves.
        /// </summary>
        public bool PilotToCopilot(Func<int, bool> seatUsable, Func<int, bool> turretUsable)
        {
            uint player = Pilot;
            if (player == 0 || Adrift || AiPilot || Seats[CopilotSeat] != 0 || !seatUsable(CopilotSeat))
                return false;
            Seats[PilotSeat] = 0;
            Seats[CopilotSeat] = player;
            AiPilot = true;
            AiOwner = player;
            Pending.Clear();
            Invited.Clear();
            Asking.Clear();
            Array.Clear(permissions, 0, permissions.Length);
            TakeBuiltIn(player, turretUsable);
            return true;
        }

        /// <summary>With the AI flying, a player gets in without anyone to ask, into the first free seat from the copilot's.</summary>
        public bool Board(uint player, Func<int, bool> seatUsable, Func<int, bool> turretUsable)
        {
            if (!AiPilot || player == 0 || Has(player))
                return false;
            Pending.Add(player);
            if (Approve(player, seatUsable, turretUsable))
                return true;
            Pending.Remove(player);
            return false;
        }

        /// <summary>With the AI flying: a crew member takes a system or weapon that nobody else has, if their seat can run it.</summary>
        public bool Take(uint player, CrewSystem system)
        {
            // Free is also what a seat has that nobody sits in now.
            if (!AiPilot || Adrift || (int)system >= permissions.Length || !CanRun(player, system) || IsAway(player)
                || (permissions[(int)system] != PilotOnly && (SeatIn(permissions[(int)system]) < 0 || CrewControls(system))))
                return false;
            permissions[(int)system] = ForSeat(system, player);
            Asking.RemoveAll(ask => ask.Player == player && ask.System == system);
            return true;
        }

        /// <summary>With the AI flying: gives back what they took, to the AI.</summary>
        public bool Release(uint player, CrewSystem system)
        {
            if (!AiPilot || (int)system >= permissions.Length || permissions[(int)system] != ForSeat(system, player))
                return false;
            permissions[(int)system] = PilotOnly;
            return true;
        }

        /// <summary>The pilot is gone and nobody takes over, so there's nothing left to run or to join.</summary>
        public void LosePilot()
        {
            Adrift = true;
            AiPilot = false;
            AiOwner = 0;
            Seats[PilotSeat] = 0;
            Pending.Clear();
            Invited.Clear();
            Asking.Clear();
            Array.Clear(permissions, 0, permissions.Length);
        }

        /// <summary>
        /// Who is in each of the aircraft's bodies. In a seat that's the seat's own. Someone standing at a turret keeps the one they
        /// had, or gets an empty one when somebody else took that seat. There are never more people than bodies.
        /// </summary>
        public uint[] Bodies(uint[] before, Func<int, bool> usable)
        {
            uint[] bodies = Seats.ToArray();
            foreach (uint player in CrewMembers.Where(p => SeatOf(p) < 0))
            {
                int body = Array.IndexOf(before, player);
                for (int i = bodies.Length - 1; i > PilotSeat && (body <= PilotSeat || bodies[body] != 0); i--)
                {
                    if (bodies[i] == 0 && usable(i))
                        body = i;
                }
                if (body > PilotSeat && bodies[body] == 0)
                    bodies[body] = player;
            }
            return bodies;
        }

        /// <summary>A lower limit stops new people joining; it doesn't remove anyone already aboard.</summary>
        public bool SetLimit(int limit)
        {
            if (limit < 0 || limit > MaxCrew || limit == Limit)
                return false;
            Limit = limit;
            return true;
        }

        /// <summary>
        /// What handing something to a player comes to: their seat, so it stays with the seat when they leave it. The
        /// aircraft itself stays with the person, who has to ask again after leaving the seat.
        /// </summary>
        private uint ForSeat(CrewSystem system, uint player) =>
            system != CrewSystem.FlightControl && IsSystemSeat(SeatOf(player)) ? InSeat(SeatOf(player)) : player;

        public bool SetPermission(CrewSystem system, uint to)
        {
            if (SeatIn(to) >= 0 ? !IsSystemSeat(SeatIn(to)) || system == CrewSystem.FlightControl : to != PilotOnly && to != AnyoneInSeat && !IsCrew(to))
                return false;
            if (SeatIn(to) < 0 && to != PilotOnly && to != AnyoneInSeat)
                to = ForSeat(system, to);
            if ((int)system >= permissions.Length || permissions[(int)system] == to)
                return false;
            permissions[(int)system] = to;
            Asking.RemoveAll(ask => Controls(ask.Player, ask.System));
            return true;
        }

        public static CrewSystem Weapon(int station) => (CrewSystem)(SystemCount + station);

        /// <summary>The weapon station this is, or -1 for a system.</summary>
        public static int StationOf(CrewSystem system) => (int)system < SystemCount || system == CrewSystem.LaserSpot ? -1 : (int)system - SystemCount;

        /// <summary>
        /// What's in each weapon station now, with an empty name for what can't be handed over. After a rearm, whoever had
        /// a weapon has it again if it's still fitted.
        /// </summary>
        /// <returns>Whether anything changed.</returns>
        public bool SetWeapons(string[] names)
        {
            if (names.SequenceEqual(weapons))
                return false;
            string[] before = weapons;
            uint[] had = permissions;
            int[] from = new int[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                from[i] = -1;
                for (int old = 0; old < before.Length && names[i].Length > 0 && from[i] < 0; old++)
                {
                    if (before[old] == names[i] && Array.IndexOf(from, old, 0, i) < 0)
                        from[i] = old;
                }
            }
            weapons = names;
            permissions = had.Take(SystemCount).Concat(from.Select(old => old < 0 ? PilotOnly : had[SystemCount + old])).ToArray();
            (uint Player, CrewSystem System)[] asked = Asking.ToArray();
            Asking.Clear();
            foreach ((uint player, CrewSystem system) in asked)
            {
                int station = StationOf(system) < 0 ? -1 : Array.IndexOf(from, StationOf(system));
                if (StationOf(system) < 0)
                    Asking.Add((player, system));
                else if (station >= 0)
                    Asking.Add((player, Weapon(station)));
            }
            return true;
        }

        /// <summary>For what their seat can run and they don't have.</summary>
        public bool Ask(uint player, CrewSystem system)
        {
            if (((int)system >= permissions.Length && system != CrewSystem.LaserSpot) || Asking.Contains((player, system)) || !CanRun(player, system)
                || IsAway(player) || Controls(player, system))
                return false;
            Asking.Add((player, system));
            return true;
        }

        /// <summary>Whether they have any laser-guided weapon. What nobody in the crew has is the pilot's.</summary>
        /// <summary>The AI flying counts as the pilot, with player 0.</summary>
        public bool HoldsGuided(uint player) =>
            (player != 0 || FlownBy == Flown.Ai) && Guided.Any(station => player == Pilot ? !CrewControls(Weapon((int)station)) : Controls(player, Weapon((int)station)));

        /// <summary>
        /// Shares the laser's spots between everyone with a laser-guided weapon, the pilot first. The pilot has them all while
        /// nobody else has such a weapon.
        /// </summary>
        /// <param name="use">See LaserSpots.Settle.</param>
        /// <returns>Whether anything changed.</returns>
        public bool ShareLaser(int total, uint[] guided, Func<IReadOnlyDictionary<uint, int>, bool> keeps, Func<uint, (int Locked, bool Guided)>? use = null)
        {
            bool changed = !guided.SequenceEqual(Guided);
            Guided = guided;
            uint[] sharers = Members.Where(HoldsGuided).DefaultIfEmpty(Pilot).ToArray();
            string heldBy = $"{Pilot}: " + string.Join(", ", Guided.Select(station =>
                $"{station} {string.Join(" ", CrewMembers.Where(id => Controls(id, Weapon((int)station))).OrderBy(id => id))}"));
            changed |= Laser.Settle(total, sharers, heldBy, id => Members.Contains(id) && !IsAway(id), keeps, use);
            changed |= Asking.RemoveAll(ask => ask.System == CrewSystem.LaserSpot && !CanRun(ask.Player, ask.System)) > 0;
            // Anyone it could go to has a say in it: they may have the same target locked.
            uint[] busy = Laser.Counts.Keys.Where(from => Members.Any(to => to != from && (to == Pilot || HoldsGuided(to)) && !keeps(Laser.Moved(from, to)))).ToArray();
            changed |= !busy.SequenceEqual(LaserBusy);
            LaserBusy = busy;
            return changed;
        }

        /// <summary>The pilot gives someone one more spot, or takes one back. False when a missile needs it, or it isn't possible.</summary>
        public bool MoveSpot(uint to, Func<IReadOnlyDictionary<uint, int>, bool> keeps)
        {
            if ((to != Pilot && !HoldsGuided(to)) || !Laser.Move(Laser.Source(to), to, keeps))
                return false;
            Asking.Remove((to, CrewSystem.LaserSpot));
            return true;
        }

        private void NumberTurrets()
        {
            List<uint> numbers = Numbers.Take(Seats.Length).ToList();
            foreach (TurretKind kind in Kinds)
                numbers.Add(kind != TurretKind.Manned ? 0 : Enumerable.Range(1, NumberCount).Select(n => (uint)n).FirstOrDefault(n => !numbers.Contains(n)));
            Numbers = numbers.ToArray();
        }

        /// <summary>The player at the place with this number, or 0.</summary>
        public uint PlayerAt(uint number)
        {
            int place = number == 0 ? -1 : Array.IndexOf(Numbers, number);
            return place < 0 ? 0 : place < Seats.Length ? Seats[place] : Turrets[place - Seats.Length];
        }

        /// <summary>The number to reach this player by, or 0.</summary>
        public uint NumberOf(uint player) => SeatOf(player) >= 0 ? Numbers[SeatOf(player)]
            : TurretOf(player) >= 0 ? Numbers[Seats.Length + TurretOf(player)] : 0;

        /// <summary>Whoever had the number gets this place's old one.</summary>
        public bool SetNumber(int place, uint number)
        {
            if (place < 0 || place >= Numbers.Length || Numbers[place] == 0 || number == 0 || number > NumberCount || Numbers[place] == number)
                return false;
            int other = Array.IndexOf(Numbers, number);
            if (other >= 0)
                Numbers[other] = Numbers[place];
            Numbers[place] = number;
            return true;
        }

        /// <summary>True for someone in a seat that can be handed systems and weapons, which is every crew seat in the game's aircraft (CrewRules.SystemSeats), whatever the pilot has handed over. Not for someone at a gun without a seat.</summary>
        public bool InSystemSeat(uint player)
        {
            int seat = SeatOf(player);
            return seat > PilotSeat && systemSeats[seat];
        }

        /// <summary>Whether they're in a seat for it. Any crew seat can run the systems and weapons, but only the copilot can be handed the aircraft itself.</summary>
        public bool CanRun(uint player, CrewSystem system) =>
            system == CrewSystem.LaserSpot ? InSystemSeat(player) && HoldsGuided(player) && Laser.Of(player) < Laser.Total
            : system == CrewSystem.FlightControl ? SeatOf(player) == CopilotSeat : InSystemSeat(player);

        /// <summary>
        /// Whether this crew member runs the system or weapon right now. Leaving the seat hands it back to the pilot until
        /// they return, because the permission stays and the seat is what's missing. Not for the aircraft itself,
        /// which they have to ask for again.
        /// </summary>
        public bool Controls(uint player, CrewSystem system)
        {
            uint to = (int)system < permissions.Length ? permissions[(int)system] : PilotOnly;
            return CanRun(player, system) && (to == AnyoneInSeat || to == player || (SeatIn(to) > PilotSeat && SeatIn(to) == SeatOf(player))) && !IsAway(player);
        }

        /// <summary>Whether any crew member runs the system, which means the pilot doesn't.</summary>
        public bool CrewControls(CrewSystem system) => CrewMembers.Any(p => Controls(p, system));

        private void Vacate(uint player)
        {
            Asking.RemoveAll(ask => ask.Player == player);
            if (copilotAtTurret == player)
                copilotAtTurret = 0;
            int seat = SeatOf(player);
            if (seat > PilotSeat)
                Seats[seat] = 0;
            int turret = TurretOf(player);
            if (turret >= 0)
                Turrets[turret] = 0;
        }

        /// <summary>How many more people can get in, going by the pilot's limit and the seats themselves.</summary>
        public int FreeSeats(Func<int, bool> usable) =>
            Math.Max(0, Math.Min(Limit - CrewMembers.Count(), Enumerable.Range(CopilotSeat, MaxCrew).Count(seat => Seats[seat] == 0 && usable(seat))));

        private int FreeSeat(Func<int, bool> usable)
        {
            for (int seat = CopilotSeat; seat < Seats.Length; seat++)
            {
                if (Seats[seat] == 0 && usable(seat))
                    return seat;
            }
            return -1;
        }
    }
}
