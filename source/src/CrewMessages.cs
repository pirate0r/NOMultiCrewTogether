using System;
using System.Linq;
using Mirage.Serialization;
using UnityEngine;

namespace NOMultiCrewTogether
{
    /// <summary>Sent by the host first, then answered. Nothing else goes to a player until they've answered.</summary>
    /// <summary>AiCrew, from a player to the host: this PC has AI crew switched on.</summary>
    internal struct CrewHello { public byte Protocol; public bool AiCrew; }

    /// <summary>Host to everyone with the mod, after the hello: the host's options. They only change between missions (AiCrew.Apply).</summary>
    internal struct CrewHostOptions { public bool AiCrew; }

    // CrewAction, what a request asks for, is in Crew.cs with the rule for who may ask what (Crew.MayAsk).

    /// <summary>
    /// Player to host. Value is an aircraft id, a player id, a unit id, a limit, seconds, flight modes, a place, 0 and 1, or a turret counted from 1 with 0 for none, depending on the action.
    /// For SetNumber it's the place times 256, plus the number. System is only used by SetPermission, AskControl and DenyControl.
    /// </summary>
    internal struct CrewRequest { public CrewAction Action; public CrewSystem System; public uint Value; }

    /// <summary>
    /// Orders for an AI pilot. Not used in this version, which only knows the message so that one from another PC does no harm.
    /// </summary>
    internal struct CrewAiOrders { public uint Aircraft; public byte Seat; public bool HasPoint; public float X; public float Z; public ushort Altitude; public ushort Speed; public byte Roe; }

    /// <summary>Pilot to host: several SetPermission at once. Who each of the systems goes to.</summary>
    internal struct CrewHand { public uint[] Systems; public uint[] To; }

    /// <summary>Host to one aircraft's crew only. AircraftId 0 means "you aren't in a crew".</summary>
    internal struct CrewState
    {
        public uint AircraftId;
        public byte Limit;
        public uint[] Seats;
        public uint[] Turrets;
        public TurretKind[] Kinds;
        public uint[] Permissions;
        public uint[] Pending;
        public uint[] Invited;
        /// <summary>Who the pilot could invite now. Only the pilot gets this, like Pending and Invited.</summary>
        public uint[] CanInvite;
        /// <summary>See Crew.Asking, in two lists.</summary>
        public uint[] Asking;
        public uint[] AskingFor;
        public uint[] Numbers;
        /// <summary>See Crew.Guided, LaserBusy and Laser, the last in four lists.</summary>
        public uint[] Guided;
        public uint[] LaserBusy;
        public byte LaserTotal;
        public uint[] LaserPlayers;
        public uint[] LaserCounts;
        public uint[] LaserBorrowed;
        public uint[] LaserLent;
        public FlightModes Modes;
        /// <summary>Nobody flies it any more.</summary>
        public bool Adrift;
        /// <summary>See Crew.AiPilot and Crew.AiOwner.</summary>
        public bool AiPilot;
        public uint AiOwner;
        /// <summary>See Crew.CopilotCantFly.</summary>
        public bool PilotMouseAim;
        public bool CopilotMouseAim;
        public bool EveryoneOut;
        /// <summary>See Crew.Loaded and Crew.Drones, the latter in two lists.</summary>
        public uint[] Loaded;
        public uint[] Drones;
        public uint[] DronePilots;
        public bool DronesOff;
        /// <summary>See Crew.Fitted. Only the pilot gets this.</summary>
        public string[] Fitted;
    }

    internal enum CrewNotice : byte { Asked, Full, Denied, NotPossible, PilotHasNoMod, NotAtAirfield, AskedTooSoon, InviteDeclined, InviteGone, ControlDenied, Removed, AirCut, Killed, NowhereToGo, LaserInUse, AiCrewOff, CopilotSeatTaken, AiNoWeapon, AiAttacks, AiRefused, NotYourSeat, CopilotSeatLost, AiNotAtAirfield, MouseAim, PilotOlder, PilotNewer, DropRefused }

    /// <summary>Seconds is only used by AskedTooSoon: how long is left.</summary>
    internal struct CrewNotify { public CrewNotice Notice; public ushort Seconds; }

    /// <summary>Host to a player: every aircraft they're invited to right now, oldest first.</summary>
    internal struct CrewInvites { public uint[] Aircraft; }

    /// <summary>Host's answer to ListAircraft: aircraft this player could ask to join now, and how many seats each has free.</summary>
    internal struct CrewJoinable { public uint[] Aircraft; public uint[] FreeSeats; }

    /// <summary>
    /// Host to everyone with the mod: who is in each of the aircraft's bodies, by the body's place when the aircraft
    /// spawned, and the gun each of them stands at, counted from 1.
    /// </summary>
    internal struct CrewSeating { public uint AircraftId; public uint[] Players; public uint[] Guns; }

    [Flags]
    internal enum CrewTriggers : byte { None = 0, Turret = 1, Jammer = 2, Countermeasures = 4, Weapon = 8 }

    /// <summary>
    /// Crew member to host, many times a second while they have something to control: which triggers are held and
    /// where they're looking. Each one replaces the last, so a lost one doesn't matter, except when a trigger changes or a
    /// slow gun fires. Those are sent so that they arrive.
    /// </summary>
    internal struct CrewInput
    {
        /// <summary>Counts up and wraps around, so one that arrives late can be told apart.</summary>
        public byte Sequence;
        public CrewTriggers Triggers;
        /// <summary>The weapon station the Weapon trigger is for.</summary>
        public byte Station;
        /// <summary>See CrewGuns.Shots.</summary>
        public byte Shots;
        public Vector3 Aim;
    }

    /// <summary>Crew member to host: a bullet of theirs hit something. The same as the game's own message, which only a pilot can send.</summary>
    internal struct CrewHit
    {
        public uint Aircraft;
        public byte Station;
        public uint Unit;
        /// <summary>Seen from the unit.</summary>
        public Vector3Compressed At;
        public Vector3Compressed Velocity;
    }

    /// <summary>Host to the pilot's PC: it has launched something for a crew member. The game tells everyone but the pilot. Target is 0 without one.</summary>
    internal struct CrewLaunch { public uint Aircraft; public byte Station; public uint Target; }

    /// <summary>Host to crew: who is firing a gun that more than one of them can use, or 0.</summary>
    internal struct CrewBusy { public uint Aircraft; public byte Station; public uint Player; }

    /// <summary>
    /// What a crew member has locked, newest first like the game's, and the weapon station they use, counted from 1 with 0
    /// for none. To the host when it changes, and from there to the rest of the crew with Player filled in.
    /// </summary>
    internal struct CrewTargets { public uint Player; public byte Station; public uint[] Units; }

    /// <summary>Targets one of the crew hands to another, newest first. Player is who they're for, and on the way from the host who they're from.</summary>
    internal struct CrewOffer { public uint Player; public uint[] Units; }

    /// <summary>Host to everyone with the mod: who holds each turret, so it's shown turning and firing right.</summary>
    internal struct CrewGunners { public uint AircraftId; public uint[] Turrets; }

    /// <summary>
    /// Host to everyone with the mod but the pilot and the gunner, as often as the game sends a turret's aim: what to
    /// show. Fired is whether the trigger was held since the last one.
    /// </summary>
    internal struct CrewTurretView { public uint Player; public bool Fired; public Vector3 Aim; }

    /// <summary>Host to the pilot's PC, which is the one that really fires: a crew member's input, already checked.</summary>
    internal struct CrewOrder
    {
        public uint Player;
        /// <summary>The one of the input it was made from.</summary>
        public byte Sequence;
        public CrewTriggers Triggers;
        public byte Station;
        /// <summary>See CrewGuns.Shots.</summary>
        public byte Shots;
        public Vector3 Aim;
        public uint Target;
    }

    // CrewStick, the copilot's stick while they fly, is in HeardStick.cs with what it puts on the controls.

    /// <summary>Host to the pilot's PC: the copilot pressed one of the game's flying keys, already checked.</summary>
    internal struct CrewFlightKey { public CrewAction Action; }

    /// <summary>Host to crew: what the aircraft's radar or optical scanner just found.</summary>
    internal struct CrewContacts { public uint[] Units; }

    /// <summary>
    /// Host to everyone with the mod: the copilot is the pilot now. Count is how often that has happened to this
    /// aircraft. Ejecting comes just before, and only means the canopy goes. Drone is a crew member taking a dropped
    /// aircraft from the AI, or giving it back. Ai is a pilot handing their own aircraft to the AI, or taking the pilot
    /// seat back from it.
    /// </summary>
    internal struct CrewNewPilot { public uint AircraftId; public uint Pilot; public byte Count; public PilotLost Why; }

    /// <summary>Host to everyone with the mod: one of an aircraft's doors comes off, as someone bails out through it.</summary>
    internal struct CrewDoor { public uint AircraftId; public byte Door; }

    /// <summary>Host to everyone: the next launch from that station is its weapon at Weapon, a bay dropped out of turn.</summary>
    internal struct CrewBay { public uint AircraftId; public byte Station; public byte Weapon; }

    internal static class CrewSerializers
    {
        public const byte Protocol = 41;

        public static void Register()
        {
            Writer<CrewHello>.Write = (w, m) =>
            {
                w.WriteByte(m.Protocol);
                w.WriteByte((byte)(m.AiCrew ? 1 : 0));
            };
            Reader<CrewHello>.Read = r => new CrewHello { Protocol = r.ReadByte(), AiCrew = r.ReadByte() != 0 };

            Writer<CrewHostOptions>.Write = (w, m) => w.WriteByte((byte)(m.AiCrew ? 1 : 0));
            Reader<CrewHostOptions>.Read = r => new CrewHostOptions { AiCrew = (r.ReadByte() & 1) != 0 };

            Writer<CrewRequest>.Write = (w, m) =>
            {
                w.WriteByte((byte)m.Action);
                w.WriteByte((byte)m.System);
                w.WriteUInt32(m.Value);
            };
            Reader<CrewRequest>.Read = r => new CrewRequest
            {
                Action = (CrewAction)r.ReadByte(),
                System = (CrewSystem)r.ReadByte(),
                Value = r.ReadUInt32(),
            };

            Writer<CrewHand>.Write = (w, m) => { WriteIds(w, m.Systems); WriteIds(w, m.To); };
            Reader<CrewHand>.Read = r => new CrewHand { Systems = ReadIds(r), To = ReadIds(r) };

            Writer<CrewState>.Write = (w, m) =>
            {
                w.WriteUInt32(m.AircraftId);
                w.WriteByte(m.Limit);
                WriteIds(w, m.Seats);
                WriteIds(w, m.Turrets);
                WriteIds(w, (m.Kinds ?? Array.Empty<TurretKind>()).Select(kind => (uint)kind).ToArray());
                WriteIds(w, m.Permissions);
                WriteIds(w, m.Pending);
                WriteIds(w, m.Invited);
                WriteIds(w, m.CanInvite);
                WriteIds(w, m.Asking);
                WriteIds(w, m.AskingFor);
                WriteIds(w, m.Numbers);
                WriteIds(w, m.Guided);
                WriteIds(w, m.LaserBusy);
                w.WriteByte(m.LaserTotal);
                WriteIds(w, m.LaserPlayers);
                WriteIds(w, m.LaserCounts);
                WriteIds(w, m.LaserBorrowed);
                WriteIds(w, m.LaserLent);
                w.WriteByte((byte)m.Modes);
                w.WriteByte((byte)((m.Adrift ? 1 : 0) | (m.DronesOff ? 2 : 0) | (m.EveryoneOut ? 4 : 0) | (m.AiPilot ? 8 : 0)
                    | (m.PilotMouseAim ? 16 : 0) | (m.CopilotMouseAim ? 32 : 0)));
                w.WriteUInt32(m.AiOwner);
                WriteIds(w, m.Loaded);
                WriteIds(w, m.Drones);
                WriteIds(w, m.DronePilots);
                string[] fitted = m.Fitted ?? Array.Empty<string>();
                w.WriteUInt16((ushort)fitted.Length);
                foreach (string name in fitted)
                    w.WriteString(name);
            };
            Reader<CrewState>.Read = r =>
            {
                var state = new CrewState
                {
                    AircraftId = r.ReadUInt32(),
                    Limit = r.ReadByte(),
                    Seats = ReadIds(r),
                    Turrets = ReadIds(r),
                    Kinds = ReadIds(r).Select(kind => (TurretKind)kind).ToArray(),
                    Permissions = ReadIds(r),
                    Pending = ReadIds(r),
                    Invited = ReadIds(r),
                    CanInvite = ReadIds(r),
                    Asking = ReadIds(r),
                    AskingFor = ReadIds(r),
                    Numbers = ReadIds(r),
                    Guided = ReadIds(r),
                    LaserBusy = ReadIds(r),
                    LaserTotal = r.ReadByte(),
                    LaserPlayers = ReadIds(r),
                    LaserCounts = ReadIds(r),
                    LaserBorrowed = ReadIds(r),
                    LaserLent = ReadIds(r),
                    Modes = (FlightModes)r.ReadByte(),
                };
                byte flags = r.ReadByte();
                state.Adrift = (flags & 1) != 0;
                state.DronesOff = (flags & 2) != 0;
                state.EveryoneOut = (flags & 4) != 0;
                state.AiPilot = (flags & 8) != 0;
                state.PilotMouseAim = (flags & 16) != 0;
                state.CopilotMouseAim = (flags & 32) != 0;
                state.AiOwner = r.ReadUInt32();
                state.Loaded = ReadIds(r);
                state.Drones = ReadIds(r);
                state.DronePilots = ReadIds(r);
                state.Fitted = new string[r.ReadUInt16()];
                for (int i = 0; i < state.Fitted.Length; i++)
                    state.Fitted[i] = r.ReadString();
                return state;
            };

            Writer<CrewSeating>.Write = (w, m) => { w.WriteUInt32(m.AircraftId); WriteIds(w, m.Players); WriteIds(w, m.Guns); };
            Reader<CrewSeating>.Read = r => new CrewSeating { AircraftId = r.ReadUInt32(), Players = ReadIds(r), Guns = ReadIds(r) };

            Writer<CrewNotify>.Write = (w, m) => { w.WriteByte((byte)m.Notice); w.WriteUInt16(m.Seconds); };
            Reader<CrewNotify>.Read = r => new CrewNotify { Notice = (CrewNotice)r.ReadByte(), Seconds = r.ReadUInt16() };

            Writer<CrewInvites>.Write = (w, m) => WriteIds(w, m.Aircraft);
            Reader<CrewInvites>.Read = r => new CrewInvites { Aircraft = ReadIds(r) };

            Writer<CrewJoinable>.Write = (w, m) => { WriteIds(w, m.Aircraft); WriteIds(w, m.FreeSeats); };
            Reader<CrewJoinable>.Read = r => new CrewJoinable { Aircraft = ReadIds(r), FreeSeats = ReadIds(r) };

            Writer<CrewInput>.Write = (w, m) => { w.WriteByte(m.Sequence); w.WriteByte((byte)m.Triggers); w.WriteByte(m.Station); w.WriteByte(m.Shots); WriteAim(w, m.Aim); };
            Reader<CrewInput>.Read = r => new CrewInput { Sequence = r.ReadByte(), Triggers = (CrewTriggers)r.ReadByte(), Station = r.ReadByte(), Shots = r.ReadByte(), Aim = ReadAim(r) };

            Writer<CrewTargets>.Write = (w, m) => { w.WriteUInt32(m.Player); w.WriteByte(m.Station); WriteIds(w, m.Units); };
            Reader<CrewTargets>.Read = r => new CrewTargets { Player = r.ReadUInt32(), Station = r.ReadByte(), Units = ReadIds(r) };

            Writer<CrewOffer>.Write = (w, m) => { w.WriteUInt32(m.Player); WriteIds(w, m.Units); };
            Reader<CrewOffer>.Read = r => new CrewOffer { Player = r.ReadUInt32(), Units = ReadIds(r) };

            Writer<CrewOrder>.Write = (w, m) =>
            {
                w.WriteUInt32(m.Player);
                w.WriteByte(m.Sequence);
                w.WriteByte((byte)m.Triggers);
                w.WriteByte(m.Station);
                w.WriteByte(m.Shots);
                WriteAim(w, m.Aim);
                w.WriteUInt32(m.Target);
            };
            Reader<CrewOrder>.Read = r => new CrewOrder
            {
                Player = r.ReadUInt32(),
                Sequence = r.ReadByte(),
                Triggers = (CrewTriggers)r.ReadByte(),
                Station = r.ReadByte(),
                Shots = r.ReadByte(),
                Aim = ReadAim(r),
                Target = r.ReadUInt32(),
            };

            Writer<CrewHit>.Write = (w, m) =>
            {
                w.WriteUInt32(m.Aircraft);
                w.WriteByte(m.Station);
                w.WriteUInt32(m.Unit);
                w.Write(m.At);
                w.Write(m.Velocity);
            };
            Reader<CrewHit>.Read = r => new CrewHit
            {
                Aircraft = r.ReadUInt32(),
                Station = r.ReadByte(),
                Unit = r.ReadUInt32(),
                At = r.Read<Vector3Compressed>(),
                Velocity = r.Read<Vector3Compressed>(),
            };

            Writer<CrewLaunch>.Write = (w, m) => { w.WriteUInt32(m.Aircraft); w.WriteByte(m.Station); w.WriteUInt32(m.Target); };
            Reader<CrewLaunch>.Read = r => new CrewLaunch { Aircraft = r.ReadUInt32(), Station = r.ReadByte(), Target = r.ReadUInt32() };

            Writer<CrewAiOrders>.Write = (w, m) =>
            {
                w.WriteUInt32(m.Aircraft); w.WriteByte(m.Seat); w.WriteByte((byte)(m.HasPoint ? 1 : 0)); w.WriteSingle(m.X); w.WriteSingle(m.Z);
                w.WriteUInt16(m.Altitude); w.WriteUInt16(m.Speed); w.WriteByte(m.Roe);
            };
            Reader<CrewAiOrders>.Read = r => new CrewAiOrders
            {
                Aircraft = r.ReadUInt32(), Seat = r.ReadByte(), HasPoint = r.ReadByte() != 0, X = r.ReadSingle(), Z = r.ReadSingle(),
                Altitude = r.ReadUInt16(), Speed = r.ReadUInt16(), Roe = r.ReadByte(),
            };

            Writer<CrewBusy>.Write = (w, m) => { w.WriteUInt32(m.Aircraft); w.WriteByte(m.Station); w.WriteUInt32(m.Player); };
            Reader<CrewBusy>.Read = r => new CrewBusy { Aircraft = r.ReadUInt32(), Station = r.ReadByte(), Player = r.ReadUInt32() };

            Writer<CrewGunners>.Write = (w, m) => { w.WriteUInt32(m.AircraftId); WriteIds(w, m.Turrets); };
            Reader<CrewGunners>.Read = r => new CrewGunners { AircraftId = r.ReadUInt32(), Turrets = ReadIds(r) };

            Writer<CrewTurretView>.Write = (w, m) =>
            {
                w.WriteUInt32(m.Player);
                w.WriteByte((byte)(m.Fired ? 1 : 0));
                WriteAim(w, m.Aim);
            };
            Reader<CrewTurretView>.Read = r => new CrewTurretView { Player = r.ReadUInt32(), Fired = r.ReadByte() != 0, Aim = ReadAim(r) };

            Writer<CrewStick>.Write = (w, m) =>
            {
                w.WriteUInt32(m.Player);
                w.WriteByte(m.Sequence);
                w.WriteByte((byte)((m.ThrottleUsed ? 1 : 0) | (m.AxisMoved ? 2 : 0)));
                foreach (float value in new[] { m.Pitch, m.Roll, m.Yaw, m.Throttle, m.Brake, m.Axis })
                    w.WriteUInt16(Mathf.FloatToHalf(value));
            };
            Reader<CrewStick>.Read = r =>
            {
                uint player = r.ReadUInt32();
                byte sequence = r.ReadByte();
                byte flags = r.ReadByte();
                return new CrewStick
                {
                    Sequence = sequence,
                    Player = player,
                    ThrottleUsed = (flags & 1) != 0,
                    AxisMoved = (flags & 2) != 0,
                    Pitch = ReadAxis(r, -1f),
                    Roll = ReadAxis(r, -1f),
                    Yaw = ReadAxis(r, -1f),
                    Throttle = ReadAxis(r, 0f),
                    Brake = ReadAxis(r, 0f),
                    Axis = ReadAxis(r, 0f),
                };
            };

            Writer<CrewFlightKey>.Write = (w, m) => w.WriteByte((byte)m.Action);
            Reader<CrewFlightKey>.Read = r => new CrewFlightKey { Action = (CrewAction)r.ReadByte() };

            Writer<CrewNewPilot>.Write = (w, m) =>
            {
                w.WriteUInt32(m.AircraftId);
                w.WriteUInt32(m.Pilot);
                w.WriteByte(m.Count);
                w.WriteByte((byte)m.Why);
            };
            Writer<CrewDoor>.Write = (w, m) =>
            {
                w.WriteUInt32(m.AircraftId);
                w.WriteByte(m.Door);
            };
            Reader<CrewDoor>.Read = r => new CrewDoor { AircraftId = r.ReadUInt32(), Door = r.ReadByte() };
            Writer<CrewBay>.Write = (w, m) => { w.WriteUInt32(m.AircraftId); w.WriteByte(m.Station); w.WriteByte(m.Weapon); };
            Reader<CrewBay>.Read = r => new CrewBay { AircraftId = r.ReadUInt32(), Station = r.ReadByte(), Weapon = r.ReadByte() };

            Reader<CrewNewPilot>.Read = r => new CrewNewPilot
            {
                AircraftId = r.ReadUInt32(),
                Pilot = r.ReadUInt32(),
                Count = r.ReadByte(),
                Why = (PilotLost)r.ReadByte(),
            };

            Writer<CrewContacts>.Write = (w, m) => WriteIds(w, m.Units);
            Reader<CrewContacts>.Read = r => new CrewContacts { Units = ReadIds(r) };
        }

        private static void WriteIds(NetworkWriter w, uint[]? ids)
        {
            ids ??= Array.Empty<uint>();
            int count = Math.Min(ids.Length, ushort.MaxValue);
            w.WriteUInt16((ushort)count);
            foreach (uint id in ids.Take(count))
                w.WriteUInt32(id);
        }

        private static uint[] ReadIds(NetworkReader r)
        {
            var ids = new uint[r.ReadUInt16()];
            for (int i = 0; i < ids.Length; i++)
                ids[i] = r.ReadUInt32();
            return ids;
        }

        /// <summary>Comes from another player, so it's kept to what a stick can do.</summary>
        private static float ReadAxis(NetworkReader r, float min)
        {
            float value = Mathf.HalfToFloat(r.ReadUInt16());
            return float.IsNaN(value) ? 0f : Mathf.Clamp(value, min, 1f);
        }

        private static void WriteAim(NetworkWriter w, Vector3 aim)
        {
            w.WriteSingle(aim.x);
            w.WriteSingle(aim.y);
            w.WriteSingle(aim.z);
        }

        /// <summary>Comes from another player, so anything that isn't a direction becomes "none".</summary>
        private static Vector3 ReadAim(NetworkReader r)
        {
            var aim = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            float length = aim.sqrMagnitude;
            return length > 0.5f && length < 2f ? aim : Vector3.zero;
        }
    }
}
