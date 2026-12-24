namespace NOMultiCrewTogether
{
    /// <summary>Why an aircraft gets a new pilot, as the host's message about it says (CrewNewPilot).</summary>
    internal enum PilotLost : byte { Ejecting, Killed, Ejected, Disconnected, Drone, Ai }

    /// <summary>
    /// The four things a hand-over can be, and a dropped aircraft's two. Every PC works it out the same way from the
    /// host's message: why, and who the new pilot is, 0 for nobody.
    /// </summary>
    internal enum Handing
    {
        /// <summary>A crew member becomes the pilot: the copilot after the pilot was lost, whoever took the copilot seat of one nobody flew, or the owner taking the seat back from the AI.</summary>
        ToCrew,
        /// <summary>The pilot hands it to the AI and stays aboard.</summary>
        ToAi,
        /// <summary>The pilot is lost and nobody takes over: it flies on with its crew and nobody at the controls.</summary>
        ToNobody,
        /// <summary>A dropped aircraft goes from the AI to a crew member. Nobody leaves a seat for it.</summary>
        DroneToCrew,
        /// <summary>A dropped aircraft goes back to the AI.</summary>
        DroneToAi,
    }

    internal static class HandOverRule
    {
        public static Handing Of(PilotLost why, uint pilot)
        {
            if (why == PilotLost.Drone)
                return pilot != 0 ? Handing.DroneToCrew : Handing.DroneToAi;
            if (pilot != 0)
                return Handing.ToCrew;
            return why == PilotLost.Ai ? Handing.ToAi : Handing.ToNobody;
        }

        public static bool IsDrone(Handing handing) => handing == Handing.DroneToCrew || handing == Handing.DroneToAi;

        /// <summary>
        /// How far the aircraft's count of hand-overs goes on. An odd step swaps the pilot's and the copilot's body, which
        /// is only when a crew member becomes the pilot: they flew from the copilot's. Otherwise two, so the bodies stay
        /// where they are.
        /// </summary>
        public static int Steps(Handing handing) => handing == Handing.ToCrew ? 1 : 2;
    }
}
