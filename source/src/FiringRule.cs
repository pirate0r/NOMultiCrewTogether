namespace NOMultiCrewTogether
{
    /// <summary>What a weapon station fires, as far as the question of which PC fires it for a crew member goes.</summary>
    internal enum Fires
    {
        /// <summary>Guns with guided shells, and whatever goes off all at once. Only the PC that simulates the aircraft can fire these.</summary>
        Other,
        /// <summary>Guns without guided shells. Every PC involved can fire them by itself.</summary>
        PlainGuns,
        /// <summary>Missiles and bombs with a time between launches, in a crew member's hands. The host makes every missile anyway (CrewLaunches).</summary>
        HostLaunched,
    }

    /// <summary>How a PC reads a crew member's trigger for something it fires (GunTrigger).</summary>
    internal enum TriggerRead
    {
        /// <summary>One shot or launch for each pull.</summary>
        Once,
        /// <summary>As long as it is held: their own PC, which sees the trigger itself.</summary>
        Held,
        /// <summary>Another PC and a slow gun: one shot for every shot their PC says it fired.</summary>
        Owed,
        /// <summary>Another PC and a fast gun: held, and after a pull that was let go of at once, until one shot is out.</summary>
        UntilShot,
    }

    /// <summary>
    /// The rule for firing what a crew member triggers, in one place. The classes around it (CrewGuns, CrewPilot,
    /// CrewTurrets, CrewLaunches) ask here and do the firing.
    /// </summary>
    internal static class FiringRule
    {
        /// <summary>
        /// Whether this PC fires it from the crew member's trigger.
        /// - The PC that simulates the aircraft, the pilot's, fires everything but what the host launches: for the recoil,
        ///   the ammunition and everyone without the mod.
        /// - The host and the shooter's own PC also fire plain guns, each for itself: the shooter's at once, the host's to
        ///   decide the hits.
        /// - Every other PC shows the shots the pilot's PC reports.
        /// </summary>
        public static bool FiresHere(Fires what, bool simulatesAircraft, bool host, bool shooter)
        {
            switch (what)
            {
                case Fires.HostLaunched:
                    return host;
                case Fires.PlainGuns:
                    return simulatesAircraft || host || shooter;
                default:
                    return simulatesAircraft;
            }
        }

        /// <summary>How a PC that fires it reads the trigger. A slow gun is one the game reports shot by shot.</summary>
        public static TriggerRead Read(Fires what, bool shooter, bool slowGun)
        {
            if (what != Fires.PlainGuns)
                return TriggerRead.Once;
            if (shooter)
                return TriggerRead.Held;
            return slowGun ? TriggerRead.Owed : TriggerRead.UntilShot;
        }
    }
}
