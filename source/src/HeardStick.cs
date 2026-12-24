namespace NOMultiCrewTogether
{
    /// <summary>
    /// The copilot's stick while they fly: to the host, and from there to the pilot's PC with Player filled in. As often
    /// as the game sends an aircraft's position. Each one replaces the last, so a lost one doesn't matter.
    /// </summary>
    internal struct CrewStick
    {
        public uint Player;
        /// <summary>Counts up and wraps around, so one that arrives late can be told apart.</summary>
        public byte Sequence;
        public float Pitch, Roll, Yaw, Throttle, Brake, Axis;
        /// <summary>False until they've moved the throttle, so taking the controls leaves it where it was.</summary>
        public bool ThrottleUsed;
        /// <summary>The nozzle or wing axis, which the aircraft also moves by itself, so only while they move it.</summary>
        public bool AxisMoved;
    }

    /// <summary>
    /// What the copilot's stick puts on an aircraft's controls right now. Without news from them the stick and the brake
    /// centre; the throttle and the nozzle or wing axis stay as they are unless the copilot has moved theirs.
    /// </summary>
    internal readonly struct StickNow
    {
        public readonly float Pitch, Roll, Yaw, Brake;
        /// <summary>Null: stays where it is.</summary>
        public readonly float? Throttle;
        /// <summary>Null: stays where it is.</summary>
        public readonly float? Axis;

        public StickNow(bool heard, in CrewStick stick)
        {
            Pitch = heard ? stick.Pitch : 0f;
            Roll = heard ? stick.Roll : 0f;
            Yaw = heard ? stick.Yaw : 0f;
            Brake = heard ? stick.Brake : 0f;
            Throttle = heard && stick.ThrottleUsed ? stick.Throttle : (float?)null;
            Axis = heard && stick.AxisMoved ? stick.Axis : (float?)null;
        }
    }

    /// <summary>
    /// The latest stick heard from a copilot, on the PC that simulates the aircraft: the pilot's PC keeps one (CrewFlight),
    /// the host one for each aircraft the AI flies. The one routine for both: which message counts, how long,
    /// and what it puts on the controls.
    /// </summary>
    internal sealed class HeardStick
    {
        private CrewStick stick;
        private float heard = float.NegativeInfinity;

        /// <summary>Takes one in, unless it is older than the last from the same player: they can arrive out of order, and an older one would undo a newer one.</summary>
        public void Take(CrewStick from, float now, float timeout)
        {
            if (from.Player == stick.Player && Sequence.IsOld(from.Sequence, stick.Sequence, now - heard, timeout))
                return;
            stick = from;
            heard = now;
        }

        /// <summary>Nothing heard counts any more.</summary>
        public void Forget() => heard = float.NegativeInfinity;

        /// <summary>
        /// What it puts on the controls now. It counts while it is no older than the timeout and whoever sent it still
        /// has the flight controls in this crew. May is false where the flyer can't fly right now, as when blacked out.
        /// </summary>
        public StickNow Now(float now, float timeout, Crew? crew, bool may = true) =>
            new StickNow(may && now - heard < timeout && crew?.Controls(stick.Player, CrewSystem.FlightControl) == true, stick);
    }
}
